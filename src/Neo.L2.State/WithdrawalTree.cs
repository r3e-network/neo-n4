namespace Neo.L2.State;

/// <summary>
/// Merkle tree of withdrawals collected during one batch. Each sender can use a nonce once.
/// </summary>
/// <remarks>
/// See doc.md §11.1 and §15.3. A standalone tree binds its source L2 on the first
/// successful write. Executors bind it to their batch before processing transactions.
/// </remarks>
public sealed class WithdrawalTree
{
    private readonly Lock _gate = new();
    private readonly List<WithdrawalRequest> _withdrawals = new();
    private readonly List<UInt256> _leaves = new();
    private HashSet<(UInt160 Sender, ulong Nonce)>? _slots = new();
    private MerkleTree? _tree;
    private uint? _chainId;

    /// <summary>Bind to the first accepted withdrawal's chain.</summary>
    public WithdrawalTree() { }

    /// <summary>Only accept withdrawals originating on the specified L2.</summary>
    public WithdrawalTree(uint chainId) => _chainId = ChainIdValidator.ValidateL2(chainId, nameof(chainId));

    internal static WithdrawalRequest Snapshot(WithdrawalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.EmittingContract);
        ArgumentNullException.ThrowIfNull(request.L2Sender);
        ArgumentNullException.ThrowIfNull(request.L1Recipient);
        ArgumentNullException.ThrowIfNull(request.L2Asset);
        ArgumentNullException.ThrowIfNull(request.L1Asset);
        return request with
        {
            EmittingContract = new UInt160(request.EmittingContract.GetSpan()),
            L2Sender = new UInt160(request.L2Sender.GetSpan()),
            L1Recipient = new UInt160(request.L1Recipient.GetSpan()),
            L2Asset = new UInt160(request.L2Asset.GetSpan()),
            L1Asset = new UInt160(request.L1Asset.GetSpan()),
        };
    }

    internal static void ValidatePayout(WithdrawalRequest request, uint? expectedChainId)
    {
        ChainIdValidator.ValidateL2(request.ChainId, "Withdrawal source");
        if (expectedChainId is uint expected && request.ChainId != expected)
            throw new InvalidDataException($"Withdrawal source {request.ChainId} does not match batch chain {expected}.");
        if (request.EmittingContract.Equals(UInt160.Zero) || request.L2Sender.Equals(UInt160.Zero)
            || request.L1Recipient.Equals(UInt160.Zero))
            throw new InvalidDataException("Withdrawal emitter, sender and recipient must be non-zero.");
        if (request.L2Asset.Equals(UInt160.Zero) || request.L1Asset.Equals(UInt160.Zero))
            throw new InvalidDataException("Withdrawal L1 and L2 assets must be non-zero.");
        if (request.Amount.Sign <= 0 || request.Amount.GetByteCount(isUnsigned: true) > MessageHasher.MaxWithdrawalAmountBytes)
            throw new InvalidDataException($"Withdrawal amount must be positive and fit in {MessageHasher.MaxWithdrawalAmountBytes} bytes.");
    }

    /// <summary>Number of withdrawals in the tree.</summary>
    public int Count { get { lock (_gate) return _withdrawals.Count; } }

    /// <summary>Append a withdrawal and return its index.</summary>
    public int Add(WithdrawalRequest withdrawal) => Append(Snapshot(withdrawal), out _);

    /// <summary>Append a withdrawal and return its index and an independent copy of its leaf.</summary>
    public int Add(WithdrawalRequest withdrawal, out UInt256 leaf)
    {
        var index = Append(Snapshot(withdrawal), out var stored);
        leaf = new UInt256(stored.GetSpan());
        return index;
    }

    private int Append(WithdrawalRequest snapshot, out UInt256 leaf)
    {
        var index = TryAppendSnapshot(snapshot, out leaf);
        if (index < 0)
            throw new InvalidDataException($"Duplicate withdrawal nonce {snapshot.Nonce} for sender {snapshot.L2Sender} in batch.");
        return index;
    }

    // The bridge transfers its isolated snapshot and gets a copy of the committed leaf.
    internal UInt256? AddSnapshotIfAbsent(WithdrawalRequest snapshot) =>
        TryAppendSnapshot(snapshot, out var stored) < 0 ? null : new UInt256(stored.GetSpan());

    private int TryAppendSnapshot(WithdrawalRequest snapshot, out UInt256 leaf)
    {
        lock (_gate)
        {
            if (_slots is null) throw new InvalidOperationException("The withdrawal batch is already sealed.");
            ValidatePayout(snapshot, _chainId);
            leaf = MessageHasher.HashWithdrawal(snapshot);
            if (!_slots.Add((snapshot.L2Sender, snapshot.Nonce))) return -1;
            _chainId ??= snapshot.ChainId;
            var index = _withdrawals.Count;
            _withdrawals.Add(snapshot);
            _leaves.Add(leaf);
            _tree = null;
            return index;
        }
    }

    // The bridge keeps only sender/nonce pairs for cross-batch replay checks.
    internal (UInt160 Sender, ulong Nonce) GetReplayKey(int index)
    {
        lock (_gate)
        {
            var request = _withdrawals[index];
            return (new UInt160(request.L2Sender.GetSpan()), request.Nonce);
        }
    }

    /// <summary>Prevent further additions and return the final batch root.</summary>
    public UInt256 Seal()
    {
        lock (_gate)
        {
            _slots = null;
            return Tree.Root;
        }
    }

    private MerkleTree Tree => _tree ??= MerkleTree.FromOwnedLeaves(_leaves);

    /// <summary>Return an independent snapshot of the cached root.</summary>
    public UInt256 Root { get { lock (_gate) return Tree.Root; } }

    /// <summary>Generate an independent inclusion proof for the withdrawal at the given index.</summary>
    public MerkleProof GetProof(int index)
    {
        lock (_gate) return Tree.GetProof(index);
    }

    /// <summary>Look up a withdrawal by index.</summary>
    public WithdrawalRequest GetWithdrawal(int index)
    {
        lock (_gate)
        {
            if ((uint)index >= (uint)_withdrawals.Count)
                throw new ArgumentOutOfRangeException(nameof(index),
                    $"index {index} not in [0, {_withdrawals.Count})");
            return Snapshot(_withdrawals[index]);
        }
    }
}
