using Neo.L2.State;
using Neo.L2.Telemetry;

namespace Neo.L2.Bridge;

/// <summary>
/// Consumes inbound L1 deposit messages and translates them to L2-side mint operations.
/// </summary>
/// <remarks>
/// See doc.md §15.2 (deposit flow). The actual mint happens in the on-L2 native bridge contract;
/// this class is the orchestration shim that decodes the payload, validates the canonical asset,
/// and hands off to the contract.
/// </remarks>
public sealed class DepositProcessor
{
    private readonly AssetRegistry _registry;
    private IL2Metrics _metrics;
    // Process-local deduplication. The native contract remains the authority
    // for deposits across restarts and canonical branch changes.
    private readonly NonceBitmap<uint> _consumed = new();
    private readonly Lock _gate = new();

    /// <summary>Identifier of the L2 chain this processor runs on.</summary>
    public uint LocalChainId { get; }

    /// <summary>Construct with the chain identifier and shared asset registry.</summary>
    /// <remarks>
    /// chainId is not range-checked at construction time because plugins (notably
    /// <c>L2BridgePlugin</c>) may need to construct the processor before config-loading
    /// completes. Validation happens at the plugin layer's <c>Configure()</c> step
    /// instead, where a missing/zero ChainId surfaces as a clear "set ChainId in config"
    /// error to the operator.
    /// </remarks>
    public DepositProcessor(uint localChainId, AssetRegistry registry, IL2Metrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        LocalChainId = localChainId;
        _registry = registry;
        _metrics = metrics ?? NoOpMetrics.Instance;
    }

    /// <summary>Swap the metrics sink in-place. Preserves consumed-nonce state, unlike re-constructing.</summary>
    public void WithMetrics(IL2Metrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        Volatile.Write(ref _metrics, metrics);
    }

    /// <summary>
    /// Validate <paramref name="message"/> and produce a <see cref="MintInstruction"/> ready
    /// for the L2 bridge contract to execute. Throws on replay or unknown asset.
    /// </summary>
    public MintInstruction Process(CrossChainMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        MintInstruction instruction;
        try
        {
            instruction = Prepare(message);
            lock (_gate)
            {
                if (!_consumed.Add(message.SourceChainId, message.Nonce))
                    throw new InvalidOperationException(
                        $"Deposit ({message.SourceChainId},{message.Nonce}) was already processed");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Volatile.Read(ref _metrics).SafeIncrementCounter(MetricNames.DepositsRejected);
            throw;
        }
        Volatile.Read(ref _metrics).SafeIncrementCounter(MetricNames.DepositsProcessed);
        return instruction;
    }

    /// <summary>
    /// Prepare up to <paramref name="maxMessages"/> previously unprocessed deposits in
    /// source order. A failed validation leaves the entire selection available for retry.
    /// This operation only peeks at the source. The batcher owns its reservations.
    /// </summary>
    public IReadOnlyList<MintInstruction> ProcessReady(ISharedBridgeDepositSource source, int maxMessages)
    {
        ValidateSource(source, maxMessages);
        if (maxMessages == 0) return [];

        var indexed = source as IIndexedDepositSource;
        var limit = maxMessages;
        while (true)
        {
            // Never hold the processor lock when visiting a queue. Custom sources
            // expose only a prefix, so expand that prefix if it contained claims.
            var ready = indexed?.PeekUnprocessed(this, maxMessages) ?? source.Peek(limit).ToArray();
            var issued = TryIssue(ready, maxMessages, indexed is null ? limit : null);
            if (issued is not null) return issued;
            if (indexed is null) limit = (int)Math.Min(int.MaxValue, 2L * limit);
        }
    }

    /// <summary>Discover finalized deposits and prepare local instructions without reserving a batch.</summary>
    public async ValueTask<IReadOnlyList<MintInstruction>> ScanAndProcessReadyAsync(
        ISharedBridgeDepositSource source, int maxMessages, CancellationToken cancellationToken = default)
    {
        ValidateSource(source, maxMessages);
        cancellationToken.ThrowIfCancellationRequested();
        if (maxMessages == 0) return [];
        if (source is not IIndexedDepositSource indexed)
        {
            await source.ScanAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return ProcessReady(source, maxMessages);
        }

        while (true)
        {
            var ready = await indexed.ScanAndPeekUnprocessedAsync(this, maxMessages, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var issued = TryIssue(ready, maxMessages, prefixLimit: null);
            if (issued is not null) return issued;
        }
    }

    private void ValidateSource(ISharedBridgeDepositSource source, int maxMessages)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(maxMessages);
        if (source.ChainId != LocalChainId)
            throw new ArgumentException("Deposit source belongs to another chain.", nameof(source));
    }

    // Null requests a new selection. An empty list means the source is exhausted.
    private IReadOnlyList<MintInstruction>? TryIssue(
        IReadOnlyList<CrossChainMessage> ready, int maxMessages, int? prefixLimit)
    {
        if (ready.Count == 0) return [];
        List<MintInstruction> result;
        try
        {
            lock (_gate)
            {
                // Built-in selections already have distinct nonces. Only custom
                // prefix sources need a second pass to remove old claims.
                var selected = ready;
                if (prefixLimit is int limit)
                {
                    var pending = new List<CrossChainMessage>(Math.Min(ready.Count, maxMessages));
                    var nonces = new HashSet<ulong>();
                    foreach (var message in ready)
                    {
                        ArgumentNullException.ThrowIfNull(message);
                        if (_consumed.Contains(message.SourceChainId, message.Nonce)) continue;
                        if (!nonces.Add(message.Nonce))
                            throw new InvalidDataException($"Duplicate ready deposit nonce {message.Nonce}");
                        pending.Add(message);
                        if (pending.Count == maxMessages) break;
                    }
                    if (pending.Count < maxMessages && ready.Count == limit && limit < int.MaxValue)
                        return null;
                    if (pending.Count == 0) return [];
                    selected = pending;
                }

                result = new List<MintInstruction>(selected.Count);
                foreach (var message in selected)
                {
                    // A concurrent claim invalidated the indexed selection.
                    if (_consumed.Contains(message.SourceChainId, message.Nonce)) return null;
                    result.Add(Prepare(message));
                }
                foreach (var instruction in result)
                    _consumed.Add(instruction.SourceChainId, instruction.SourceNonce);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Volatile.Read(ref _metrics).SafeIncrementCounter(MetricNames.DepositsRejected);
            throw;
        }
        Volatile.Read(ref _metrics).SafeIncrementCounter(MetricNames.DepositsProcessed, result.Count);
        return result;
    }

    private MintInstruction Prepare(CrossChainMessage message)
    {
        if (message.MessageType != MessageType.Deposit)
            throw new ArgumentException($"Expected MessageType.Deposit, got {message.MessageType}", nameof(message));
        if (message.TargetChainId != LocalChainId || LocalChainId == 0)
            throw new ArgumentException($"Message targets chain {message.TargetChainId}, but local is {LocalChainId}", nameof(message));
        if (message.SourceChainId != 0 || message.Nonce == 0)
            throw new ArgumentException("SharedBridge deposits require L1 source 0 and a positive nonce.", nameof(message));

        var payload = DepositPayload.Decode(message.Payload.Span);
        if (message.MessageHash is null || !MessageHasher.HashMessage(message).Equals(message.MessageHash))
            throw new InvalidDataException($"Deposit {message.Nonce} has a non-canonical message hash.");
        if (payload.L2Recipient.Equals(UInt160.Zero))
            throw new ArgumentException("Deposit L2Recipient must be non-zero.", nameof(message));
        if (payload.Amount <= 0)
            throw new ArgumentException("Deposit amount must be positive.", nameof(message));

        if (!_registry.TryGetByL1(payload.L1Asset, LocalChainId, out var mapping) || mapping is null)
            throw new InvalidOperationException($"No L2 asset mapping for L1 asset {payload.L1Asset}");
        if (!mapping.Active)
            throw new InvalidOperationException($"Asset mapping for {payload.L1Asset} is inactive");

        return new MintInstruction
        {
            L2Asset = mapping.L2Asset,
            Recipient = payload.L2Recipient,
            Amount = AssetAmount.ToL2BridgeAmount(payload.Amount, mapping.L1Decimals, mapping.L2Decimals),
            SourceChainId = message.SourceChainId,
            SourceNonce = message.Nonce,
        };
    }

    /// <summary>True when this processor issued an instruction for the given deposit.</summary>
    public bool HasConsumed(uint sourceChainId, ulong nonce)
    {
        lock (_gate)
            return _consumed.Contains(sourceChainId, nonce);
    }

    /// <summary>Number of distinct deposits processed locally, saturating at Int32.MaxValue.</summary>
    public int ConsumedCount
    {
        get { lock (_gate) return int.CreateSaturating(_consumed.Count); }
    }
}

/// <summary>
/// What the bridge contract should do as a result of a single deposit message.
/// </summary>
/// <remarks>See doc.md §9.1 and §15.2.</remarks>
public sealed record MintInstruction
{
    /// <summary>L2 asset to mint.</summary>
    public required UInt160 L2Asset { get; init; }

    /// <summary>L2 address that should hold the newly minted amount.</summary>
    public required UInt160 Recipient { get; init; }

    /// <summary>Smallest-unit amount to mint.</summary>
    public required System.Numerics.BigInteger Amount { get; init; }

    /// <summary>Source chain identifier (used for audit + replay protection on the contract side).</summary>
    public required uint SourceChainId { get; init; }

    /// <summary>Per-source nonce (used for audit + replay protection).</summary>
    public required ulong SourceNonce { get; init; }
}
