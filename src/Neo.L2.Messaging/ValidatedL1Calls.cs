using System.Runtime.InteropServices;
using Neo.L2.Bridge;
using Neo.L2.State;

namespace Neo.L2.Messaging;

/// <summary>Built-in routers can reconcile an already validated set of calls by digest.</summary>
/// <remarks>See doc.md §10.1. External routers still receive complete message snapshots.</remarks>
internal interface IValidatedCallRouter
{
    uint? BoundChainId => null;
    void ConfirmValidatedCalls(ValidatedL1Calls calls);
}

/// <summary>Private canonical call identities captured before any source receives confirmation.</summary>
/// <remarks>See doc.md §10.1 and §15.2. Only the validation paths below can build this set.</remarks>
internal sealed class ValidatedL1Calls
{
    private readonly List<(ulong Nonce, UInt256 MessageHash)> _calls = [];
    private ValidatedL1Calls(uint chainId) => ChainId = chainId;

    internal uint ChainId { get; }
    internal ReadOnlySpan<(ulong Nonce, UInt256 MessageHash)> Items => CollectionsMarshal.AsSpan(_calls);

    // Source 0 is the L1 sentinel. Each message family owns its nonce space.
    internal sealed class Slots
    {
        private readonly NonceBitmap<MessageType> _seen = new();
        internal long Count => _seen.Count;

        internal void CheckAvailable(CrossChainMessage message)
        {
            if (message.SourceChainId != 0)
                throw new InvalidDataException("L1 message source must be chain 0");
            if (_seen.Contains(message.MessageType, message.Nonce))
                throw Duplicate(message);
        }

        internal void Add(CrossChainMessage message)
        {
            if (message.SourceChainId != 0)
                throw new InvalidDataException("L1 message source must be chain 0");
            if (!_seen.Add(message.MessageType, message.Nonce))
                throw Duplicate(message);
        }

        private static InvalidDataException Duplicate(CrossChainMessage message)
            => new($"Duplicate L1 {message.MessageType} nonce {message.Nonce}");
    }

    internal sealed class Recovery(uint chainId, ISharedBridgeDepositSource? deposits, IMessageRouter? router)
    {
        internal Slots CapturedSlots { get; private set; } = new();
        private readonly ValidatedL1Calls _validated = new(chainId);
        private readonly IValidatedCallRouter? _builtIn = router as IValidatedCallRouter;
        private List<ulong>? _depositNonces;
        private List<CrossChainMessage>? _externalCalls;

        internal bool HasMessages => CapturedSlots.Count != 0;

        // Discard every identity from an abandoned read before scanning the new branch.
        internal void RestartCapture()
        {
            CapturedSlots = new();
            _validated._calls.Clear();
            _depositNonces = null;
            _externalCalls = null;
        }

        internal void CaptureList(IReadOnlyList<CrossChainMessage> messages)
        {
            ArgumentNullException.ThrowIfNull(messages);
            var expected = messages.Count;
            foreach (var item in messages) Capture(item);
            if (CapturedSlots.Count != expected)
                throw new InvalidDataException("durable L1 history length changed during recovery");
        }

        internal void Capture(CrossChainMessage item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item.SourceChainId != 0 || item.TargetChainId != chainId)
                throw new InvalidDataException("durable L1 message has an invalid source or target chain");
            if (item.MessageHash is null || item.Sender is null || item.Receiver is null)
                throw new InvalidDataException("durable L1 message has an incomplete identity");

            var external = item.MessageType == MessageType.Call && router is not null && _builtIn is null;
            var message = external ? item.Snapshot() : item;
            // HashMessage returns a newly owned digest. Never keep a reference to
            // sink-owned bytes or hashes across the next iterator step.
            var hash = MessageHasher.HashMessage(message);
            if (!hash.Equals(message.MessageHash))
                throw new InvalidDataException("durable L1 message has a non-canonical message hash");
            CapturedSlots.Add(message);

            if (deposits is not null && message.MessageType == MessageType.Deposit)
                (_depositNonces ??= []).Add(message.Nonce);
            if (external) (_externalCalls ??= []).Add(message);
            else if (_builtIn is not null && message.MessageType == MessageType.Call)
                _validated._calls.Add((message.Nonce, hash));
        }

        internal void Confirm()
        {
            if (_depositNonces is not null)
                foreach (var nonce in _depositNonces) deposits!.ConfirmConsumed(nonce);
            if (_externalCalls is not null) router!.ConfirmL1MessagesConsumed(_externalCalls);
            else if (_validated._calls.Count > 0) _builtIn!.ConfirmValidatedCalls(_validated);
        }
    }

    internal static ValidatedL1Calls Validate(uint chainId, IReadOnlyList<CrossChainMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var expected = messages.Count;
        var result = new ValidatedL1Calls(chainId);
        var unique = new NonceBitmap<MessageType>();
        foreach (var message in messages)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (message.SourceChainId != 0 || message.TargetChainId != chainId
                || message.MessageType != MessageType.Call)
                throw new ArgumentException("message is not a SharedBridge L1→L2 call for this chain", nameof(messages));
            var hash = MessageHasher.HashMessage(message);
            if (!hash.Equals(message.MessageHash))
                throw new InvalidDataException($"L1→L2 nonce {message.Nonce} has a non-canonical message hash");
            if (!unique.Add(MessageType.Call, message.Nonce))
                throw new ArgumentException($"duplicate L1→L2 nonce {message.Nonce}", nameof(messages));
            result._calls.Add((message.Nonce, hash));
        }
        if (result._calls.Count != expected)
            throw new InvalidDataException("L1 call list length changed during validation");
        return result;
    }
}
