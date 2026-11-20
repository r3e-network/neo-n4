using System.Collections.Concurrent;
using System.Text.Json;
using Neo.L2;
using Neo.L2.Messaging;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2Rpc;

/// <summary>
/// <see cref="IL2RpcStore"/> with in-memory dictionaries for batch / asset / deposit
/// lookups and a pluggable <see cref="IL2KeyValueStore"/> for the durability-critical
/// withdrawal-proof and message-proof maps. Production wires
/// <see cref="RocksDbKeyValueStore"/> so finalized inclusion proofs survive node
/// restarts and remain queryable indefinitely.
/// </summary>
public sealed class InMemoryL2RpcStore : IL2RpcStore, IFinalizedMessageProofSink, IDisposable
{
    private readonly ConcurrentDictionary<ulong, L2BatchCommitment> _batches = new();
    private readonly ConcurrentDictionary<ulong, BatchStatus> _statuses = new();
    private readonly ConcurrentDictionary<ulong, UInt256> _stateRoots = new();
    // Withdrawal + message proofs — durability-critical. Stored under prefixed keys in
    // the same KV backing so production deployments can persist both with one RocksDB
    // database. Prefix bytes: 0x01 = withdrawal, 0x02 = message.
    private readonly IL2KeyValueStore _proofs;
    private readonly bool _ownsProofs;
    private readonly ConcurrentDictionary<(uint, ulong), DepositStatus> _deposits = new();
    private readonly ConcurrentDictionary<UInt160, UInt160> _l1ByL2 = new();
    private readonly ConcurrentDictionary<UInt160, UInt160> _l2ByL1 = new();
    private readonly Lock _latestGate = new();
    private readonly Lock _proofGate = new();
    private UInt256 _latestStateRoot = UInt256.Zero;
    private long _latestFinalizedBatch = -1;
    private bool _disposed;

    private const byte WithdrawalProofPrefix = 0x01;
    private const byte MessageProofPrefix = 0x02;

    /// <inheritdoc />
    public uint ChainId { get; }

    /// <inheritdoc />
    public SecurityLevel SecurityLevel { get; }

    /// <inheritdoc />
    public DAMode DAMode { get; init; } = DAMode.NeoFS;

    /// <inheritdoc />
    public bool GatewayEnabled { get; init; }

    /// <inheritdoc />
    public SequencerModel Sequencer { get; init; } = SequencerModel.DbftCommittee;

    /// <inheritdoc />
    public ExitModel Exit { get; init; } = ExitModel.Permissionless;

    /// <summary>Construct with the chain id, security label, and a default in-memory proof store.</summary>
    public InMemoryL2RpcStore(uint chainId, SecurityLevel level)
        : this(chainId, level, new InMemoryKeyValueStore(), ownsProofs: true) { }

    /// <summary>
    /// Construct with the chain id, security label, and a caller-supplied proof store —
    /// production wires <see cref="RocksDbKeyValueStore"/> so finalized inclusion proofs
    /// survive node restarts.
    /// </summary>
    public InMemoryL2RpcStore(uint chainId, SecurityLevel level, IL2KeyValueStore proofs, bool ownsProofs = false)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        // Reject the L1-sentinel chain id (0) — every RPC call would later fail
        // AssertOurChain with a misleading "differs from local 0" comparison.
        ChainId = Neo.L2.ChainIdValidator.ValidateL2(chainId);
        // Range-check the SecurityLevel byte enum so a `(SecurityLevel)99` cast
        // doesn't silently propagate as `levelName = "99"` in RPC responses.
        // Includes Validium (=4 — added later when §16.2 split out off-chain DA from
        // pure Validity rollups).
        if (level is not (SecurityLevel.Sidechain or SecurityLevel.Settled or SecurityLevel.Optimistic
            or SecurityLevel.Validity or SecurityLevel.Validium))
            throw new ArgumentOutOfRangeException(nameof(level),
                $"SecurityLevel {(byte)level} not in [0..4]");
        SecurityLevel = level;
        _proofs = proofs;
        _ownsProofs = ownsProofs;
    }

    /// <summary>
    /// Open a host-composition RPC store from a chain working directory after
    /// <c>create-chain</c> / <c>init-l2</c>: reads security labels from
    /// <c>chain.config.json</c> and durable proof maps from RocksDB at
    /// <see cref="NeoHubDeployReport.RelativeRpcProofStoreDir"/>.
    /// </summary>
    /// <remarks>
    /// Caller owns disposal (disposes the owned RocksDB proof backend). Register the
    /// returned store with <c>NeoSystem.AddService</c> before L2RpcPlugin registers methods.
    /// </remarks>
    public static InMemoryL2RpcStore OpenFromChainDirectory(string chainDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chainDirectory);
        var root = Path.GetFullPath(chainDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException(
                $"Chain directory not found: {root}. Run neo-stack init-l2 first.");

        var configPath = Path.Combine(root, "chain.config.json");
        if (!File.Exists(configPath))
            throw new FileNotFoundException(
                "chain.config.json not found — run neo-stack create-chain first", configPath);

        using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
        var cfg = doc.RootElement;
        if (!cfg.TryGetProperty("chainId", out var chainIdEl)
            || !chainIdEl.TryGetUInt32(out var chainId))
            throw new InvalidDataException("chain.config.json missing chainId");
        var securityLevel = ParseEnumRequired<SecurityLevel>(cfg, "securityLevel");
        // Host composition allows Local DA for Multisig durability; ChainRegistry still
        // rejects Local on register-chain (public labels only).
        var daMode = ParseEnumRequired<DAMode>(cfg, "daMode");
        var sequencer = ParseEnumRequired<SequencerModel>(cfg, "sequencerModel");
        var exit = ParseEnumRequired<ExitModel>(cfg, "exitModel");
        var gateway = ParseBoolRequired(cfg, "gatewayEnabled");
        var permissionlessExit = ParseBoolRequired(cfg, "permissionlessExit");
        // ExitModel + permissionlessExit should stay coherent; store Exit from enum.
        _ = permissionlessExit;

        NeoHubDeployReport.EnsureSettlementStoreDirectories(root);
        var proofsPath = Path.Combine(root, NeoHubDeployReport.RelativeRpcProofStoreDir);
        Directory.CreateDirectory(proofsPath);
        var proofs = new RocksDbKeyValueStore(proofsPath);
        return new InMemoryL2RpcStore(chainId, securityLevel, proofs, ownsProofs: true)
        {
            DAMode = daMode,
            GatewayEnabled = gateway,
            Sequencer = sequencer,
            Exit = exit,
        };
    }

    private static T ParseEnumRequired<T>(JsonElement root, string field) where T : struct, Enum
    {
        if (!root.TryGetProperty(field, out var prop)
            || prop.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(prop.GetString()))
            throw new InvalidDataException($"chain.config.json missing '{field}'");
        var name = prop.GetString()!;
        if (!Enum.TryParse<T>(name, ignoreCase: true, out var value))
            throw new InvalidDataException(
                $"chain.config.json '{field}'='{name}' is not a valid {typeof(T).Name}");
        return value;
    }

    private static bool ParseBoolRequired(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var prop)
            || prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException($"chain.config.json missing boolean '{field}'");
        return prop.GetBoolean();
    }

    private static byte[] BuildKey(byte prefix, UInt256 hash)
    {
        var key = new byte[33];
        key[0] = prefix;
        hash.GetSpan().CopyTo(key.AsSpan(1));
        return key;
    }

    /// <summary>Record a sealed batch + its initial status (typically Pending).</summary>
    public void AddBatch(L2BatchCommitment commitment, BatchStatus status)
    {
        ArgumentNullException.ThrowIfNull(commitment);
        // Reject a batch that belongs to a different chain.
        //
        // `getl2batch` echoes the STORED batch's chainId, while `getl2batchstatus` echoes the
        // REQUEST's chainId. If a batch from another chain could be stored, the two methods
        // would disagree about this node's identity, and the SDK's chainId cross-check
        // would fire with a confusing "server returned chainId X, expected Y" — making the
        // operator believe they pointed at the wrong endpoint when the real fault is a
        // cross-chain write.
        if (commitment.ChainId != ChainId)
            throw new ArgumentException(
                $"batch chainId {commitment.ChainId} does not match this node's chainId {ChainId}",
                nameof(commitment));
        _batches[commitment.BatchNumber] = commitment;
        _statuses[commitment.BatchNumber] = status;
        _stateRoots[commitment.BatchNumber] = commitment.PostStateRoot;
    }

    /// <summary>Mark a batch finalized; bump latest state root only if this is the newest one finalized.</summary>
    /// <remarks>
    /// Without the monotonicity check, finalizing batch 5 then batch 3 would revert
    /// <c>_latestStateRoot</c> to batch 3's post-state — RPC <c>getl2stateroot</c> (no batch arg)
    /// would then return a stale older root, which a downstream relayer treats as a regression.
    /// </remarks>
    public void Finalize(ulong batchNumber)
    {
        if (!_batches.TryGetValue(batchNumber, out var b)) return;
        _statuses[batchNumber] = BatchStatus.Finalized;
        lock (_latestGate)
        {
            if ((long)batchNumber > _latestFinalizedBatch)
            {
                _latestFinalizedBatch = (long)batchNumber;
                _latestStateRoot = b.PostStateRoot;
            }
        }
    }

    /// <summary>Register an asset mapping (bidirectional).</summary>
    /// <remarks>
    /// Same orphan-cleanup pattern as <c>AssetRegistry.Register</c> (iter 100): when
    /// re-pointing an L1 asset to a new L2 token (or vice versa), remove the stale entry
    /// from the opposite index. Without this, a re-registration leaves a silent
    /// inconsistency where one direction returns the new mapping and the other still
    /// returns the orphaned old one.
    /// </remarks>
    public void RegisterAsset(UInt160 l1Asset, UInt160 l2Asset)
    {
        ArgumentNullException.ThrowIfNull(l1Asset);
        ArgumentNullException.ThrowIfNull(l2Asset);
        if (_l2ByL1.TryGetValue(l1Asset, out var oldL2) && !oldL2.Equals(l2Asset))
            _l1ByL2.TryRemove(oldL2, out _);
        if (_l1ByL2.TryGetValue(l2Asset, out var oldL1) && !oldL1.Equals(l1Asset))
            _l2ByL1.TryRemove(oldL1, out _);
        _l2ByL1[l1Asset] = l2Asset;
        _l1ByL2[l2Asset] = l1Asset;
    }

    /// <summary>Record an L1 deposit's status.</summary>
    public void RecordDeposit(DepositStatus status)
    {
        _deposits[(status.SourceChainId, status.Nonce)] = status;
    }

    /// <summary>Record an inclusion proof for a withdrawal leaf.</summary>
    /// <remarks>
    /// Defensive copy: the store retains the bytes for later RPC reads. Without the clone,
    /// a caller who mutates their copy after passing it in (or who reuses a single
    /// scratch buffer across many calls) would silently corrupt the stored proof.
    /// </remarks>
    public void RecordWithdrawalProof(UInt256 leafHash, byte[] proofBytes)
    {
        // Same iter-148/183 pattern: surface null UInt256 / UInt160 keys at the API
        // boundary instead of as a generic Dictionary "key" message.
        ArgumentNullException.ThrowIfNull(leafHash);
        ArgumentNullException.ThrowIfNull(proofBytes);
        // IL2KeyValueStore.Put copies internally — the iter-167 defensive-copy
        // contract is now enforced uniformly across InMemory + RocksDB backends.
        _proofs.Put(BuildKey(WithdrawalProofPrefix, leafHash), proofBytes);
    }

    /// <inheritdoc />
    public ValueTask PublishAsync(
        FinalizedMessageProof proof,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(proof);
        proof.Validate(ChainId);
        lock (_proofGate)
        {
            var key = BuildKey(MessageProofPrefix, proof.Message.MessageHash);
            var existing = _proofs.Get(key);
            if (existing is null)
            {
                _proofs.Put(key, proof.Proof.Span);
            }
            else if (!existing.AsSpan().SequenceEqual(proof.Proof.Span))
            {
                throw new InvalidDataException(
                    "Finalized message proof conflicts with the immutable stored proof");
            }
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Record an inclusion proof for a message hash.</summary>
    /// <remarks>
    /// See <see cref="RecordWithdrawalProof"/> for the defensive-copy rationale.
    /// </remarks>
    public void RecordMessageProof(UInt256 messageHash, byte[] proofBytes)
    {
        ArgumentNullException.ThrowIfNull(messageHash);
        ArgumentNullException.ThrowIfNull(proofBytes);
        _proofs.Put(BuildKey(MessageProofPrefix, messageHash), proofBytes);
    }

    /// <inheritdoc />
    public L2BatchCommitment? GetBatch(ulong batchNumber) =>
        _batches.TryGetValue(batchNumber, out var b) ? b : null;

    /// <inheritdoc />
    public BatchStatus GetBatchStatus(ulong batchNumber) =>
        _statuses.TryGetValue(batchNumber, out var s) ? s : BatchStatus.Unknown;

    /// <inheritdoc />
    public UInt256 GetLatestStateRoot()
    {
        // Held under the same gate as Finalize so a concurrent caller doesn't observe a torn
        // UInt256 (32 bytes — not naturally atomic on most ABIs).
        lock (_latestGate) return _latestStateRoot;
    }

    /// <inheritdoc />
    public UInt256 GetStateRootAtBatch(ulong batchNumber) =>
        _stateRoots.TryGetValue(batchNumber, out var r) ? r : UInt256.Zero;

    /// <inheritdoc />
    public bool TryGetStateRootAtBatch(ulong batchNumber, out UInt256 stateRoot)
    {
        if (_stateRoots.TryGetValue(batchNumber, out var root))
        {
            stateRoot = root;
            return true;
        }
        stateRoot = UInt256.Zero;
        return false;
    }

    /// <inheritdoc />
    public ReadOnlyMemory<byte>? GetWithdrawalProof(UInt256 leafHash)
    {
        ArgumentNullException.ThrowIfNull(leafHash);
        var bytes = _proofs.Get(BuildKey(WithdrawalProofPrefix, leafHash));
        // Explicit null-check: byte[] → ReadOnlyMemory<byte>? coerces null into a
        // non-null empty memory through the implicit conversion. We need
        // Nullable<ReadOnlyMemory<byte>> with HasValue=false on miss.
        return bytes is null ? null : (ReadOnlyMemory<byte>?)new ReadOnlyMemory<byte>(bytes);
    }

    /// <inheritdoc />
    public ReadOnlyMemory<byte>? GetMessageProof(UInt256 messageHash)
    {
        ArgumentNullException.ThrowIfNull(messageHash);
        var bytes = _proofs.Get(BuildKey(MessageProofPrefix, messageHash));
        return bytes is null ? null : (ReadOnlyMemory<byte>?)new ReadOnlyMemory<byte>(bytes);
    }

    /// <inheritdoc />
    public DepositStatus? GetL1DepositStatus(uint sourceChainId, ulong nonce) =>
        _deposits.TryGetValue((sourceChainId, nonce), out var s) ? s : null;

    /// <inheritdoc />
    public UInt160? GetCanonicalAsset(UInt160 l2Asset)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        return _l1ByL2.TryGetValue(l2Asset, out var l1) ? l1 : null;
    }

    /// <inheritdoc />
    public UInt160? GetBridgedAsset(UInt160 l1Asset)
    {
        ArgumentNullException.ThrowIfNull(l1Asset);
        return _l2ByL1.TryGetValue(l1Asset, out var l2) ? l2 : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsProofs) _proofs.Dispose();
    }
}
