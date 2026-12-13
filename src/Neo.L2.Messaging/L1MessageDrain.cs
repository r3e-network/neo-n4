using Neo.L2.Bridge;
using Neo.L2.State;

namespace Neo.L2.Messaging;

/// <summary>
/// Helpers for composing the batcher's synchronous L1-message drain from one or more
/// production sources (SharedBridge deposits, MessageRouter inbox, tests).
/// </summary>
/// <remarks>
/// See doc.md §15.1 / §15.2. Every drain must fail closed on null results. SharedBridge deposits
/// and MessageRouter inbox entries both arrive with <c>sourceChainId = 0</c> while advancing
/// independent per-target-chain counters, and the L2 applies them through separate native
/// contracts, so a combined drain may legitimately carry equal nonces from the two families.
/// What it may not carry is the same message twice, two messages claiming one
/// <c>(sourceChainId, nonce, messageType)</c> slot, or an order that is not total — the merged sequence feeds
/// <c>l1MessageHash</c>, so it must be reproducible across seal retries.
/// </remarks>
public static class L1MessageDrain
{
    private readonly record struct Source(
        Func<int, IReadOnlyList<CrossChainMessage>> Drain,
        Action<IReadOnlyList<CrossChainMessage>>? Rollback,
        uint? Target = null, MessageType? Type = null);

    // Release by source of reservation, even if the returned routing fields
    // themselves are the reason the selection must be rejected.
    internal static Func<int, IReadOnlyList<CrossChainMessage>> ForInbox(
        uint chainId, ISharedBridgeDepositSource? deposits, IMessageRouter? router)
    {
        var sources = new List<Source>(2);
        if (deposits is not null)
            sources.Add(new(FromDeposits(deposits),
                messages => deposits.ReleaseReservations(messages.Select(static m => m.Nonce)),
                chainId, MessageType.Deposit));
        if (router is not null)
            sources.Add(new(FromRouter(router, chainId), router.ReleaseL1MessageReservations,
                chainId, MessageType.Call));
        return ReservingDrain(sources.ToArray());
    }

    /// <summary>
    /// Combine one or more drains into a single <c>Func&lt;int, IReadOnlyList&lt;CrossChainMessage&gt;&gt;</c>
    /// suitable for <c>L2BatchPlugin.WithSealingInputs</c> / <c>BatchSealer</c>.
    /// </summary>
    public static Func<int, IReadOnlyList<CrossChainMessage>> Combine(
        params Func<int, IReadOnlyList<CrossChainMessage>>[] drains)
    {
        ArgumentNullException.ThrowIfNull(drains);
        if (drains.Length == 0)
            throw new ArgumentException("at least one L1 message drain is required", nameof(drains));
        var sources = new Source[drains.Length];
        for (var i = 0; i < drains.Length; i++)
        {
            var drain = drains[i]
                ?? throw new ArgumentNullException(nameof(drains), $"drains[{i}] is null");
            sources[i] = new(drain, null);
        }

        return max => DrainAll(sources, max, new L1ReservationRollback());
    }

    /// <summary>
    /// Combine one or more reserving drains paired with per-source rollback callbacks. If any
    /// later drain or post-drain canonical check throws, every source that already reserved
    /// messages in the same call is rolled back in reverse order before rethrowing.
    /// Independent calls are serialized. A source or release callback must finish
    /// before invoking the same combined drain again, including from an async continuation.
    /// </summary>
    public static Func<int, IReadOnlyList<CrossChainMessage>> CombineWithRollback(
        params (Func<int, IReadOnlyList<CrossChainMessage>> Drain, Action<IReadOnlyList<CrossChainMessage>>? Rollback)[] sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Length == 0)
            throw new ArgumentException("at least one L1 message drain is required", nameof(sources));
        var snapshot = new Source[sources.Length];
        for (var i = 0; i < sources.Length; i++)
        {
            if (sources[i].Drain is null)
                throw new ArgumentNullException(nameof(sources), $"sources[{i}].Drain is null");
            snapshot[i] = new(sources[i].Drain, sources[i].Rollback);
        }

        return ReservingDrain(snapshot);
    }

    private static Func<int, IReadOnlyList<CrossChainMessage>> ReservingDrain(Source[] snapshot)
    {
        var rollback = new L1ReservationRollback();
        var gate = new CallbackGate("L1 reservation drain");
        return max =>
        {
            using var scope = gate.EnterScope();
            return DrainAll(snapshot, max, rollback);
        };
    }

    /// <summary>
    /// Adapter for SharedBridge deposits used from the sealer's sync drain boundary.
    /// Discover finalized events at seal time, limiting RPC materialization to
    /// the available deposit quota. Proactive scans may still warm the full queue.
    /// </summary>
    public static Func<int, IReadOnlyList<CrossChainMessage>> FromDeposits(
        ISharedBridgeDepositSource deposits)
    {
        ArgumentNullException.ThrowIfNull(deposits);
        return max =>
        {
            ArgumentOutOfRangeException.ThrowIfNegative(max);
            if (max == 0) return [];
            return deposits.ScanAndDrainAsync(max).AsTask().GetAwaiter().GetResult()
                ?? throw new InvalidOperationException("SharedBridge deposit drain returned null");
        };
    }

    /// <summary>
    /// Adapter for an async MessageRouter dequeue used from the sealer's sync drain boundary.
    /// </summary>
    public static Func<int, IReadOnlyList<CrossChainMessage>> FromRouter(
        IMessageRouter router,
        uint chainId)
    {
        ArgumentNullException.ThrowIfNull(router);
        if (chainId == 0)
            throw new ArgumentOutOfRangeException(nameof(chainId), "chain id 0 is reserved for L1");
        return max =>
        {
            ArgumentOutOfRangeException.ThrowIfNegative(max);
            if (max == 0) return [];
            return router.DequeueL1MessagesAsync(chainId, max).AsTask().GetAwaiter().GetResult()
                ?? throw new InvalidOperationException("MessageRouter drain returned null");
        };
    }

    private static IReadOnlyList<CrossChainMessage> DrainAll(
        Source[] drains,
        int max, L1ReservationRollback reservations)
    {
        if (max < 0)
            throw new ArgumentOutOfRangeException(nameof(max));
        if (max == 0)
            return Array.Empty<CrossChainMessage>();

        reservations.Release();
        var merged = new List<CrossChainMessage>();
        var remaining = max;
        try
        {
            // A source's Drain is reserving, not peeking: never call every source with the full
            // global max and truncate afterwards, because the discarded tail would already be marked
            // reserved/consumed and could disappear from the next batch. Allocate the remaining
            // capacity round-robin; the total number of items requested from all sources is bounded
            // by max, so every returned item is eligible for this merged result.
            for (var d = 0; d < drains.Length && remaining > 0; d++)
            {
                var sourcesLeft = drains.Length - d;
                var quota = (int)Math.Min(remaining, Math.Max(1L, ((long)remaining + sourcesLeft - 1) / sourcesLeft));
                var selected = drains[d].Drain(quota)
                    ?? throw new InvalidOperationException($"L1 message drain[{d}] returned null");
                IReadOnlyList<CrossChainMessage> batch = reservations.Capture(selected, drains[d].Rollback, quota, d);
                for (var i = 0; i < batch.Count; i++)
                {
                    var message = batch[i]
                        ?? throw new InvalidOperationException(
                            $"L1 message drain[{d}] returned null at index {i}");
                    if (drains[d].Target is uint target
                        && (message.SourceChainId != 0 || message.TargetChainId != target
                            || message.MessageType != drains[d].Type))
                        throw new InvalidDataException(
                            $"L1 message drain[{d}] expected {drains[d].Type} from L1 to chain {target}");
                    var expectedHash = MessageHasher.HashMessage(message);
                    if (!expectedHash.Equals(message.MessageHash))
                        throw new InvalidDataException(
                            $"L1 message drain[{d}] returned message with non-canonical MessageHash");
                    merged.Add(message);
                }
                remaining -= batch.Count;
            }

            if (merged.Count == 0)
            {
                reservations.Accept();
                return Array.Empty<CrossChainMessage>();
            }

            merged.Sort(Compare);

            var seen = new Dictionary<(uint Source, ulong Nonce, MessageType Type), CrossChainMessage>();
            foreach (var message in merged)
            {
                var key = (message.SourceChainId, message.Nonce, message.MessageType);
                if (seen.TryAdd(key, message)) continue;
                if (seen[key].Equals(message))
                    throw new InvalidOperationException(
                        $"duplicate L1 inbox message (sourceChainId={message.SourceChainId}, " +
                        $"nonce={message.Nonce}, type={message.MessageType}) returned by combined drains");
                throw new InvalidOperationException(
                    $"two distinct {message.MessageType} messages claim slot " +
                    $"({message.SourceChainId}, {message.Nonce}) across combined drains");
            }
            reservations.Accept();
            return merged;
        }
        catch (Exception error)
        {
            reservations.Release(error);
            throw;
        }
    }

    /// <summary>
    /// Total ordering over the L1 inbox. <c>(SourceChainId, Nonce)</c> alone does not order a
    /// combined drain, and <c>List.Sort</c> is unstable, so every remaining field participates
    /// — otherwise two seals of identical inputs could emit different sequences and therefore
    /// different <c>l1MessageHash</c> values.
    /// </summary>
    private static int Compare(CrossChainMessage a, CrossChainMessage b)
    {
        var byChain = a.SourceChainId.CompareTo(b.SourceChainId);
        if (byChain != 0) return byChain;
        var byNonce = a.Nonce.CompareTo(b.Nonce);
        if (byNonce != 0) return byNonce;
        var byTarget = a.TargetChainId.CompareTo(b.TargetChainId);
        if (byTarget != 0) return byTarget;
        var byType = a.MessageType.CompareTo(b.MessageType);
        if (byType != 0) return byType;
        var bySender = a.Sender.GetSpan().SequenceCompareTo(b.Sender.GetSpan());
        if (bySender != 0) return bySender;
        var byReceiver = a.Receiver.GetSpan().SequenceCompareTo(b.Receiver.GetSpan());
        if (byReceiver != 0) return byReceiver;
        var byPayload = a.Payload.Span.SequenceCompareTo(b.Payload.Span);
        if (byPayload != 0) return byPayload;
        // Two messages that tie on every field above are still distinct records if their hashes
        // differ, and List.Sort is unstable — so the hash breaks the tie to keep one total order.
        return a.MessageHash.GetSpan().SequenceCompareTo(b.MessageHash.GetSpan());
    }
}
