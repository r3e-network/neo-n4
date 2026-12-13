namespace Neo.L2.State;

/// <summary>Ordered cross-chain messages and their inclusion proofs for one batch.</summary>
/// <remarks>
/// See doc.md §10 and §15. Standalone trees accept canonical messages through <see cref="Add"/>.
/// Trees owned by an outbox share its lock and expose read-only proof views.
/// </remarks>
public sealed class MessageTree
{
    private readonly List<CrossChainMessage> _messages = new();
    private readonly List<UInt256> _leaves = new();
    private readonly Dictionary<UInt256, int> _byHash = new();
    private readonly Lock _gate;
    private readonly bool _owned;
    private MerkleTree? _tree;

    /// <summary>Construct a standalone tree.</summary>
    public MessageTree() => _gate = new();

    internal MessageTree(Lock ownerGate)
    {
        _gate = ownerGate;
        _owned = true;
    }

    /// <summary>Number of messages in the tree.</summary>
    public int Count { get { lock (_gate) return _messages.Count; } }

    /// <summary>Append a message to a standalone tree and return its index.</summary>
    public int Add(CrossChainMessage message)
    {
        if (_owned) throw new InvalidOperationException("Append messages through the owning outbox.");
        var snapshot = Prepare(message);
        lock (_gate) return AppendPrepared(snapshot);
    }

    internal static CrossChainMessage Prepare(CrossChainMessage message)
    {
        MessageHasher.ValidateMessage(message);
        var snapshot = message.Snapshot();
        if (!MessageHasher.HashMessage(snapshot).Equals(snapshot.MessageHash))
            throw new InvalidDataException($"Message {snapshot.Nonce} has a non-canonical hash.");
        return snapshot;
    }

    // The owner holds the shared lock for the entire cross-tree commit.
    internal int AppendPrepared(CrossChainMessage snapshot)
    {
        System.Diagnostics.Debug.Assert(_gate.IsHeldByCurrentThread);
        var index = _messages.Count;
        if (!_byHash.TryAdd(snapshot.MessageHash, index))
            throw new InvalidDataException($"Duplicate message hash {snapshot.MessageHash}.");
        _messages.Add(snapshot);
        _leaves.Add(snapshot.MessageHash);
        _tree = null;
        return index;
    }

    private MerkleTree Tree => _tree ??= MerkleTree.FromOwnedLeaves(_leaves);

    /// <summary>Return an independent snapshot of the cached root.</summary>
    public UInt256 Root { get { lock (_gate) return Tree.Root; } }

    /// <summary>Look up a message index by its canonical hash.</summary>
    public bool TryGetIndex(UInt256 messageHash, out int index)
    {
        ArgumentNullException.ThrowIfNull(messageHash);
        lock (_gate) return _byHash.TryGetValue(messageHash, out index);
    }

    /// <summary>Generate an independent inclusion proof for the message at <paramref name="index"/>.</summary>
    public MerkleProof GetProof(int index)
    {
        lock (_gate) return Tree.GetProof(index);
    }

    /// <summary>Look up a message by index.</summary>
    public CrossChainMessage GetMessage(int index)
    {
        lock (_gate)
        {
            if ((uint)index >= (uint)_messages.Count)
                throw new ArgumentOutOfRangeException(nameof(index),
                    $"index {index} not in [0, {_messages.Count})");
            return _messages[index].Snapshot();
        }
    }
}
