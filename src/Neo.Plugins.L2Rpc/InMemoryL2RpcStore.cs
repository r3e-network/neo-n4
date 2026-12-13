using System.Buffers.Binary;
using System.Text.Json;
using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Messaging;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2Rpc;

/// <summary>
/// <see cref="IL2RpcStore"/> with in-memory dictionaries for batch / asset / deposit
/// lookups and a pluggable <see cref="IL2KeyValueStore"/> for the durability-critical
/// withdrawal-proof and message-proof maps. Production wires
/// <see cref="RocksDbKeyValueStore"/> so finalized inclusion proofs survive node
/// restarts and remain queryable until governance reverts their source batches.
/// </summary>
/// <remarks>See doc.md §10, §11 and §14.1.</remarks>
public sealed partial class InMemoryL2RpcStore : IL2RpcStore, IAtomicFinalizedOutputSink, ISettlementProjection, IDisposable
{
    // Pending writes use the exact bytes read or published as the compare-exchange
    // baseline. The proof is a slice of that same buffer, including after a restart.
    private sealed record BatchEntry(L2BatchCommitment Batch, BatchStatus Status, byte[] Record)
    {
        private UInt256? _digest;

        public UInt256 CopyDigest()
        {
            var digest = Volatile.Read(ref _digest);
            if (digest is null)
            {
                // The leading lifecycle byte is local metadata, outside BatchSerializer's encoding.
                digest = new UInt256(Neo.Cryptography.Crypto.Hash256(Record.AsSpan(1)));
                Interlocked.CompareExchange(ref _digest, digest, null);
            }
            return new UInt256(digest.GetSpan());
        }
    }
    private readonly Dictionary<ulong, BatchEntry> _batches = new();
    // Withdrawal + message proofs — durability-critical. Stored under prefixed keys in
    // the same KV backing so production deployments can persist both with one RocksDB
    // database. Prefix bytes: 0x01 = withdrawal, 0x02 = message.
    private readonly IL2KeyValueStore _proofs;
    private readonly bool _ownsProofs;
    private readonly Dictionary<(uint, ulong), DepositStatus> _deposits = new();
    private readonly Dictionary<UInt160, UInt160> _l1ByL2 = new();
    private readonly Dictionary<UInt160, UInt160> _l2ByL1 = new();
    private readonly ReaderWriterLockSlim _latestGate = new(LockRecursionPolicy.NoRecursion);
    private readonly ReaderWriterLockSlim _proofGate = new(LockRecursionPolicy.NoRecursion);
    private readonly ReaderWriterLockSlim _assetGate = new(LockRecursionPolicy.NoRecursion);
    private readonly Lock _depositGate = new();
    private UInt256 _latestStateRoot = new();
    private readonly Dictionary<ulong, byte[]> _reverted = new();
    private ulong? _latestFinalizedBatch;
    private ulong? _latestBatchNumber;
    private int _disposedInt;
    private bool _disposed => Volatile.Read(ref _disposedInt) != 0;

    private const byte WithdrawalProofPrefix = 0x01;
    private const byte MessageProofPrefix = 0x02;
    private const byte BatchRecordPrefix = 0x03;
    private const byte DepositRecordPrefix = 0x04;
    private const byte AssetMappingPrefix = 0x05;
    private const byte RevertedBatchPrefix = 0x06;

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

    /// <inheritdoc />
    public string? ExecutionProfile { get; init; }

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
        RehydrateFromProofStore();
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
        if (exit == ExitModel.OperatorAssisted && permissionlessExit)
            throw new InvalidDataException(
                $"chain.config.json exitModel '{exit}' conflicts with permissionlessExit={permissionlessExit}");
        if (exit == ExitModel.Permissionless && !permissionlessExit)
            throw new InvalidDataException(
                $"chain.config.json exitModel '{exit}' conflicts with permissionlessExit={permissionlessExit}");
        string? executionProfile = cfg.TryGetProperty("vm", out var vmEl)
            && vmEl.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(vmEl.GetString())
            ? vmEl.GetString()
            : null;

        NeoHubDeployReport.EnsureSettlementStoreDirectories(root);
        var proofsPath = Path.Combine(root, NeoHubDeployReport.RelativeRpcProofStoreDir);
        Directory.CreateDirectory(proofsPath);
        var proofs = new RocksDbKeyValueStore(proofsPath);
        try
        {
            return new InMemoryL2RpcStore(chainId, securityLevel, proofs, ownsProofs: true)
            {
                DAMode = daMode,
                GatewayEnabled = gateway,
                Sequencer = sequencer,
                Exit = exit,
                ExecutionProfile = executionProfile,
            };
        }
        catch
        {
            proofs.Dispose();
            throw;
        }
    }

    private static T ParseEnumRequired<T>(JsonElement root, string field) where T : struct, Enum
    {
        if (!root.TryGetProperty(field, out var prop)
            || prop.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(prop.GetString()))
            throw new InvalidDataException($"chain.config.json missing '{field}'");
        var name = prop.GetString()!;
        if (!L2ChainConfigJsonReader.TryParseLabel<T>(name, out var value, ignoreCase: true))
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

    private static byte[] BuildBatchKey(ulong batchNumber, byte prefix = BatchRecordPrefix)
    {
        var key = new byte[1 + sizeof(ulong)];
        key[0] = prefix;
        BinaryPrimitives.WriteUInt64BigEndian(key.AsSpan(1), batchNumber);
        return key;
    }

    private static byte[] BuildDepositKey(uint sourceChainId, ulong nonce)
    {
        var key = new byte[1 + sizeof(uint) + sizeof(ulong)];
        key[0] = DepositRecordPrefix;
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(1, sizeof(uint)), sourceChainId);
        BinaryPrimitives.WriteUInt64BigEndian(key.AsSpan(1 + sizeof(uint), sizeof(ulong)), nonce);
        return key;
    }

    private static byte[] BuildAssetKey(UInt160 l1Asset)
    {
        var key = new byte[1 + UInt160.Length];
        key[0] = AssetMappingPrefix;
        l1Asset.GetSpan().CopyTo(key.AsSpan(1));
        return key;
    }

    private static byte[] EncodeBatchRecord(L2BatchCommitment commitment, BatchStatus status)
    {
        BatchSerializer.Validate(commitment);
        var encoded = new byte[checked(1 + BatchSerializer.CommitmentFixedSize + commitment.Proof.Length)];
        encoded[0] = (byte)status;
        BatchSerializer.WriteTo(commitment, encoded.AsSpan(1));
        return encoded;
    }

    private static byte[] EncodeDepositRecord(DepositStatus status)
    {
        var size = status.IncludedInBatch.HasValue ? 2 + sizeof(ulong) : 2;
        var encoded = new byte[size];
        encoded[0] = status.ConsumedOnL2 ? (byte)1 : (byte)0;
        encoded[1] = status.IncludedInBatch.HasValue ? (byte)1 : (byte)0;
        if (status.IncludedInBatch.HasValue)
            BinaryPrimitives.WriteUInt64LittleEndian(encoded.AsSpan(2), status.IncludedInBatch.Value);
        return encoded;
    }

    // The marker binds the chain and the exact removed revision. A stale writer cannot
    // use a previous rollback to replace a different batch that was later reverted.
    private byte[] CreateReversionMarker(byte[] record)
    {
        var marker = new byte[sizeof(uint) + UInt256.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(marker, ChainId);
        Neo.Cryptography.Crypto.Hash256(record).CopyTo(marker.AsSpan(sizeof(uint)));
        return marker;
    }

    private void RestoreReversions()
    {
        foreach (var (key, value) in _proofs.EnumeratePrefix([RevertedBatchPrefix]))
        {
            if (key.Length != 1 + sizeof(ulong) || value.Length != sizeof(uint) + UInt256.Length
                || BinaryPrimitives.ReadUInt32LittleEndian(value) != ChainId)
                throw new InvalidDataException("Malformed or foreign L2 RPC batch reversion marker");
            var number = BinaryPrimitives.ReadUInt64BigEndian(key.AsSpan(1));
            if (number == 0 || _batches.ContainsKey(number) || !_reverted.TryAdd(number, value))
                throw new InvalidDataException($"Conflicting L2 RPC batch reversion marker for batch {number}");
        }
    }

    private bool TryInsertBatch(ulong number, byte[] key, byte[] encoded)
    {
        var markerKey = BuildBatchKey(number, RevertedBatchPrefix);
        if (_proofs is not IAtomicL2KeyValueStore atomic)
        {
            if (_reverted.ContainsKey(number) || _proofs.Get(markerKey) is not null)
                throw new NotSupportedException("Replacing a reverted batch requires atomic multi-key storage");
            return _proofs.TryPut(key, encoded);
        }
        // Checking both keys also protects writers opened before the first publication.
        return _reverted.TryGetValue(number, out var marker)
            ? atomic.CompareExchangeBatch([(key, null), (markerKey, marker)], [(key, encoded), (markerKey, null)])
            : atomic.CompareExchangeBatch([(key, null), (markerKey, null)], [(key, encoded)]);
    }

    private void RebuildLatest()
    {
        _latestBatchNumber = null;
        _latestFinalizedBatch = null;
        _latestStateRoot = new UInt256();
        foreach (var entry in _batches.Values) UpdateLatest(entry.Batch, entry.Status);
    }

    private void RehydrateFromProofStore()
    {
        foreach (var (key, value) in _proofs.EnumeratePrefix(new[] { BatchRecordPrefix }))
        {
            if (key.Length != 1 + sizeof(ulong) || value.Length < 1 + BatchSerializer.CommitmentFixedSize)
                throw new InvalidDataException("Malformed persisted L2 RPC batch record");
            var status = (BatchStatus)value[0];
            var batch = BatchSerializer.DecodeView(value.AsMemory(1));
            if (batch.ChainId != ChainId)
                throw new InvalidDataException(
                    $"Persisted batch {batch.BatchNumber} chainId {batch.ChainId} differs from store chainId {ChainId}");
            if (BinaryPrimitives.ReadUInt64BigEndian(key.AsSpan(1)) != batch.BatchNumber || !Enum.IsDefined(status))
                throw new InvalidDataException($"Invalid persisted batch key or status for batch {batch.BatchNumber}");
            IndexBatch(batch, status, value);
        }

        RestoreReversions();

        foreach (var (key, value) in _proofs.EnumeratePrefix(new[] { DepositRecordPrefix }))
        {
            if (key.Length != 1 + sizeof(uint) + sizeof(ulong) || (value.Length != 2 && value.Length != 2 + sizeof(ulong)))
                throw new InvalidDataException("Malformed persisted L2 RPC deposit record");
            var sourceChainId = BinaryPrimitives.ReadUInt32BigEndian(key.AsSpan(1, sizeof(uint)));
            var nonce = BinaryPrimitives.ReadUInt64BigEndian(key.AsSpan(1 + sizeof(uint), sizeof(ulong)));
            if (value[0] > 1 || value[1] > 1 || (value[1] == 1) != (value.Length == 2 + sizeof(ulong)))
                throw new InvalidDataException("Malformed persisted L2 RPC deposit flags or included batch");
            var consumed = value[0] != 0;
            ulong? includedInBatch = value[1] != 0
                ? BinaryPrimitives.ReadUInt64LittleEndian(value.AsSpan(2, sizeof(ulong)))
                : null;
            _deposits[(sourceChainId, nonce)] = new DepositStatus(sourceChainId, nonce, consumed, includedInBatch);
        }

        foreach (var (key, value) in _proofs.EnumeratePrefix(new[] { AssetMappingPrefix }))
        {
            if (key.Length != 1 + UInt160.Length || value.Length != UInt160.Length)
                throw new InvalidDataException("Malformed persisted L2 RPC asset mapping record");
            var l1Asset = new UInt160(key.AsSpan(1, UInt160.Length));
            var l2Asset = new UInt160(value);
            if (l1Asset.Equals(UInt160.Zero) || l2Asset.Equals(UInt160.Zero))
                throw new InvalidDataException("Persisted L2 RPC asset mapping contains a zero address");
            if (_l1ByL2.ContainsKey(l2Asset))
                throw new InvalidDataException($"Multiple L1 assets map to L2 asset {l2Asset}");
            _l2ByL1[l1Asset] = l2Asset;
            _l1ByL2[l2Asset] = l1Asset;
        }
    }

    // Used during construction or under the write lock, after persistence succeeds.
    private void IndexBatch(L2BatchCommitment batch, BatchStatus status, byte[] record)
    {
        _batches[batch.BatchNumber] = new BatchEntry(batch, status, record);
        if (_latestBatchNumber == batch.BatchNumber && status is BatchStatus.Unknown or BatchStatus.Reverted)
            RebuildLatest();
        else
            UpdateLatest(batch, status);
    }

    private void UpdateLatest(L2BatchCommitment batch, BatchStatus status)
    {
        if (status is BatchStatus.Unknown or BatchStatus.Reverted) return;
        if (_latestBatchNumber is null || batch.BatchNumber > _latestBatchNumber)
            _latestBatchNumber = batch.BatchNumber;
        if (status == BatchStatus.Finalized &&
            (_latestFinalizedBatch is null || batch.BatchNumber > _latestFinalizedBatch))
        {
            _latestFinalizedBatch = batch.BatchNumber;
            _latestStateRoot = batch.PostStateRoot;
        }
    }

    /// <summary>Record a sealed batch + its initial status (typically Pending).</summary>
    public void AddBatch(L2BatchCommitment commitment, BatchStatus status)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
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
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status));
        var encoded = EncodeBatchRecord(commitment, status);
        // Decode the exact bytes used for persistence. UInt256 remains mutable even on records.
        var snapshot = BatchSerializer.DecodeView(encoded.AsMemory(1));
        _latestGate.EnterWriteLock();
        try
        {
            _batches.TryGetValue(commitment.BatchNumber, out var existing);
            if (existing?.Status == BatchStatus.Finalized)
            {
                if (status != BatchStatus.Finalized || !existing.Record.AsSpan().SequenceEqual(encoded))
                    throw new InvalidOperationException(
                        $"finalized batch {commitment.BatchNumber} is immutable and cannot be modified or downgraded");
                return;
            }
            var key = BuildBatchKey(commitment.BatchNumber);
            // A newly sealed record is a recovery point before the execution store advances.
            var persisted = existing is not null
                ? _proofs.CompareExchange(key, existing.Record, encoded)
                : TryInsertBatch(snapshot.BatchNumber, key, encoded);
            if (!persisted)
                throw new InvalidOperationException($"Stored batch {commitment.BatchNumber} changed during publication");
            _reverted.Remove(snapshot.BatchNumber);
            IndexBatch(snapshot, status, encoded);
        }
        finally { _latestGate.ExitWriteLock(); }
    }

    /// <summary>Mark a batch finalized; bump latest state root only if this is the newest one finalized.</summary>
    /// <remarks>
    /// Without the monotonicity check, finalizing batch 5 then batch 3 would revert
    /// <c>_latestStateRoot</c> to batch 3's post-state — RPC <c>getl2stateroot</c> (no batch arg)
    /// would then return a stale older root, which a downstream relayer treats as a regression.
    /// </remarks>
    public void Finalize(ulong batchNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _latestGate.EnterWriteLock();
        try
        {
            if (!_batches.TryGetValue(batchNumber, out var entry)
                || entry.Status is not (BatchStatus.Pending or BatchStatus.Challengeable))
                return;
            var finalized = entry.Record.AsSpan().ToArray();
            finalized[0] = (byte)BatchStatus.Finalized;
            if (!_proofs.CompareExchange(BuildBatchKey(batchNumber), entry.Record, finalized))
                throw new InvalidOperationException($"Stored batch {batchNumber} changed during finalization");
            var batch = entry.Batch with { Proof = finalized.AsMemory(1 + BatchSerializer.CommitmentFixedSize) };
            IndexBatch(batch, BatchStatus.Finalized, finalized);
        }
        finally { _latestGate.ExitWriteLock(); }
    }

    /// <summary>Register an asset mapping (bidirectional).</summary>
    /// <remarks>
    /// When the L2 token changes owners, removing the previous L1 key and setting
    /// the new mapping requires an <see cref="IAtomicL2KeyValueStore"/>. Publish
    /// both in-memory directions only after the backing store commits.
    /// </remarks>
    public void RegisterAsset(UInt160 l1Asset, UInt160 l2Asset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(l1Asset);
        ArgumentNullException.ThrowIfNull(l2Asset);
        l1Asset = new UInt160(l1Asset.GetSpan());
        l2Asset = new UInt160(l2Asset.GetSpan());
        if (l1Asset.Equals(UInt160.Zero))
            throw new ArgumentException("L1 asset must be non-zero", nameof(l1Asset));
        if (l2Asset.Equals(UInt160.Zero))
            throw new ArgumentException("L2 asset must be non-zero", nameof(l2Asset));
        _assetGate.EnterWriteLock();
        try
        {
            _l2ByL1.TryGetValue(l1Asset, out var oldL2);
            if (l2Asset.Equals(oldL2)) return;
            _l1ByL2.TryGetValue(l2Asset, out var oldL1);
            var key = BuildAssetKey(l1Asset);
            if (oldL1 is not null)
            {
                if (_proofs is not IAtomicL2KeyValueStore atomic)
                    throw new NotSupportedException("Reassigning an L2 asset requires atomic multi-key storage");
                var oldKey = BuildAssetKey(oldL1);
                var token = l2Asset.GetSpan().ToArray();
                ReadOnlyMemory<byte>? previous = oldL2 is null ? (ReadOnlyMemory<byte>?)null : oldL2.GetSpan().ToArray();
                if (!atomic.CompareExchangeBatch(
                    [(oldKey, token), (key, previous)],
                    [(oldKey, null), (key, token)]))
                    throw new InvalidOperationException("Stored asset mappings changed during reassignment");
            }
            else
            {
                var saved = oldL2 is null
                    ? _proofs.TryPut(key, l2Asset.GetSpan())
                    : _proofs.CompareExchange(key, oldL2.GetSpan(), l2Asset.GetSpan());
                if (!saved)
                    throw new InvalidOperationException("Stored asset mapping changed during registration");
            }

            if (oldL2 is not null) _l1ByL2.Remove(oldL2);
            if (oldL1 is not null) _l2ByL1.Remove(oldL1);
            _l2ByL1[l1Asset] = l2Asset;
            _l1ByL2[l2Asset] = l1Asset;
        }
        finally { _assetGate.ExitWriteLock(); }
    }

    /// <summary>Record an L1 deposit's status.</summary>
    public void RecordDeposit(DepositStatus status)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_depositGate)
        {
            var found = _deposits.TryGetValue((status.SourceChainId, status.Nonce), out var current);
            if (found && current == status) return;
            if (found) ValidateDepositTransition(current, status);
            var key = BuildDepositKey(status.SourceChainId, status.Nonce);
            var encoded = EncodeDepositRecord(status);
            if (!(found ? _proofs.CompareExchange(key, EncodeDepositRecord(current), encoded) : _proofs.TryPut(key, encoded)))
                throw new InvalidOperationException($"Stored deposit {status.Nonce} changed during publication");
            _deposits[(status.SourceChainId, status.Nonce)] = status;
        }
    }

    /// <summary>Import trusted withdrawal proof bytes, rejecting conflicting replacements.</summary>
    /// <remarks>Use <see cref="PublishWithdrawalProofAsync"/> for inclusion validation.</remarks>
    public void RecordWithdrawalProof(UInt256 leafHash, byte[] proofBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(leafHash);
        ArgumentNullException.ThrowIfNull(proofBytes);
        StoreProof(WithdrawalProofPrefix, leafHash, proofBytes);
    }

    private void StoreProof(byte prefix, UInt256 leaf, ReadOnlySpan<byte> bytes, CancellationToken cancellationToken = default)
    {
        var key = BuildKey(prefix, leaf);
        _proofGate.EnterWriteLock();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_proofs.TryPut(key, bytes)
                && (_proofs.Get(key) is not { } existing || !bytes.SequenceEqual(existing)))
            {
                var kind = prefix == WithdrawalProofPrefix ? "withdrawal" : "message";
                throw new InvalidDataException($"Finalized {kind} proof conflicts with the immutable stored proof");
            }
        }
        finally { _proofGate.ExitWriteLock(); }
    }

    /// <inheritdoc />
    public ValueTask PublishWithdrawalProofAsync(
        FinalizedWithdrawalProof proof,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(proof.WithdrawalRoot);
        var root = new UInt256(proof.WithdrawalRoot.GetSpan());
        var (leaf, bytes) = proof.ValidateAndEncode(ChainId, root, null);
        StoreVerifiedProof(WithdrawalProofPrefix, proof.BatchNumber, root, leaf, bytes, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask PublishAsync(
        FinalizedMessageProof proof,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(proof.MessageRoot);
        var root = new UInt256(proof.MessageRoot.GetSpan());
        var (leaf, bytes) = proof.ValidateAndEncode(ChainId, root, null);
        StoreVerifiedProof(MessageProofPrefix, proof.BatchNumber, root, leaf, bytes, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask PublishFinalizedBatchAsync(
        L2BatchCommitment commitment,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(commitment);
        AddBatch(commitment, BatchStatus.Finalized);
        return ValueTask.CompletedTask;
    }

    /// <summary>Import trusted message proof bytes, rejecting conflicting replacements.</summary>
    /// <remarks>Use <see cref="PublishAsync"/> for inclusion validation.</remarks>
    public void RecordMessageProof(UInt256 messageHash, byte[] proofBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(messageHash);
        ArgumentNullException.ThrowIfNull(proofBytes);
        StoreProof(MessageProofPrefix, messageHash, proofBytes);
    }

    private bool TryGetBatchEntry(ulong batchNumber,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out BatchEntry? entry)
    {
        _latestGate.EnterReadLock();
        try
        {
            return _batches.TryGetValue(batchNumber, out entry)
                && entry.Status is not (BatchStatus.Unknown or BatchStatus.Reverted);
        }
        finally { _latestGate.ExitReadLock(); }
    }

    // Only the RPC formatter may borrow the private record. Render after releasing the
    // index lock, keeping the header and proof from the same immutable version.
    internal TResult? RenderBatch<TResult>(ulong batchNumber,
        Func<L2BatchCommitment, ReadOnlySpan<byte>, TResult?> render) where TResult : class =>
        TryGetBatchEntry(batchNumber, out var entry) ? render(entry.Batch, entry.Record.AsSpan(1)) : null;

    /// <inheritdoc />
    public L2BatchCommitment? GetBatch(ulong batchNumber) =>
        TryGetBatchEntry(batchNumber, out var entry) ? BatchSerializer.Decode(entry.Record.AsSpan(1)) : null;

    /// <inheritdoc />
    public BatchStatus GetBatchStatus(ulong batchNumber)
    {
        _latestGate.EnterReadLock();
        try
        {
            if (_batches.TryGetValue(batchNumber, out var entry)) return entry.Status;
            return _reverted.ContainsKey(batchNumber) ? BatchStatus.Reverted : BatchStatus.Unknown;
        }
        finally { _latestGate.ExitReadLock(); }
    }

    /// <inheritdoc />
    public (BatchStatus Status, UInt256? CommitmentHash) GetBatchStatusWithCommitmentHash(ulong batchNumber)
    {
        BatchEntry? entry;
        _latestGate.EnterReadLock();
        try
        {
            if (!_batches.TryGetValue(batchNumber, out entry))
                return (_reverted.ContainsKey(batchNumber) ? BatchStatus.Reverted : BatchStatus.Unknown, null);
        }
        finally { _latestGate.ExitReadLock(); }

        // Writers replace the entire entry. Hashing its private bytes does not hold up publication.
        return (entry.Status, entry.Status is BatchStatus.Unknown or BatchStatus.Reverted ? null : entry.CopyDigest());
    }

    /// <inheritdoc />
    public ulong? GetLatestBatchNumber()
    {
        _latestGate.EnterReadLock();
        try { return _latestBatchNumber; }
        finally { _latestGate.ExitReadLock(); }
    }

    /// <inheritdoc />
    public UInt256 GetLatestStateRoot()
    {
        // Held under read lock so concurrent readers do not block each other while
        // preventing observation of a torn UInt256 write.
        _latestGate.EnterReadLock();
        try { return new UInt256(_latestStateRoot.GetSpan()); }
        finally { _latestGate.ExitReadLock(); }
    }

    /// <inheritdoc />
    public UInt256 GetStateRootAtBatch(ulong batchNumber) =>
        TryGetBatchEntry(batchNumber, out var entry) ? new UInt256(entry.Batch.PostStateRoot.GetSpan()) : new UInt256();

    /// <inheritdoc />
    public bool TryGetStateRootAtBatch(ulong batchNumber, out UInt256 stateRoot)
    {
        if (TryGetBatchEntry(batchNumber, out var entry))
        {
            stateRoot = new UInt256(entry.Batch.PostStateRoot.GetSpan());
            return true;
        }
        stateRoot = new UInt256();
        return false;
    }

    /// <summary>Scan the withdrawal proof keys to check an entire persisted index without loading proof values.</summary>
    public long CountWithdrawalProofs()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _proofGate.EnterReadLock();
        try { return _proofs.EnumeratePrefixKeys([WithdrawalProofPrefix]).LongCount(); }
        finally { _proofGate.ExitReadLock(); }
    }

    /// <inheritdoc />
    public ReadOnlyMemory<byte>? GetWithdrawalProof(UInt256 leafHash)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(leafHash);
        byte[]? bytes;
        _proofGate.EnterReadLock();
        try { bytes = _proofs.Get(BuildKey(WithdrawalProofPrefix, leafHash)); }
        finally { _proofGate.ExitReadLock(); }
        // Explicit null-check: byte[] → ReadOnlyMemory<byte>? coerces null into a
        // non-null empty memory through the implicit conversion. We need
        // Nullable<ReadOnlyMemory<byte>> with HasValue=false on miss.
        return bytes is null ? null : (ReadOnlyMemory<byte>?)new ReadOnlyMemory<byte>(bytes);
    }

    /// <inheritdoc />
    public ReadOnlyMemory<byte>? GetMessageProof(UInt256 messageHash)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(messageHash);
        byte[]? bytes;
        _proofGate.EnterReadLock();
        try { bytes = _proofs.Get(BuildKey(MessageProofPrefix, messageHash)); }
        finally { _proofGate.ExitReadLock(); }
        return bytes is null ? null : (ReadOnlyMemory<byte>?)new ReadOnlyMemory<byte>(bytes);
    }

    /// <summary>Number of distinct source chain and nonce pairs in the deposit index.</summary>
    /// <remarks>See doc.md §11 and §14.1. This count includes deposits awaiting consumption.</remarks>
    public int DepositCount { get { lock (_depositGate) return _deposits.Count; } }

    /// <inheritdoc />
    public DepositStatus? GetL1DepositStatus(uint sourceChainId, ulong nonce)
    {
        lock (_depositGate)
            return _deposits.TryGetValue((sourceChainId, nonce), out var s) ? s : null;
    }

    /// <inheritdoc />
    public UInt160? GetCanonicalAsset(UInt160 l2Asset)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        _assetGate.EnterReadLock();
        try { return _l1ByL2.TryGetValue(l2Asset, out var l1) ? new UInt160(l1.GetSpan()) : null; }
        finally { _assetGate.ExitReadLock(); }
    }

    /// <inheritdoc />
    public UInt160? GetBridgedAsset(UInt160 l1Asset)
    {
        ArgumentNullException.ThrowIfNull(l1Asset);
        _assetGate.EnterReadLock();
        try { return _l2ByL1.TryGetValue(l1Asset, out var l2) ? new UInt160(l2.GetSpan()) : null; }
        finally { _assetGate.ExitReadLock(); }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposedInt, 1) != 0) return;
        _latestGate.EnterWriteLock();
        try
        {
            _proofGate.EnterWriteLock();
            try
            {
                _assetGate.EnterWriteLock();
                try
                {
                    lock (_depositGate)
                    {
                        if (_ownsProofs) _proofs.Dispose();
                    }
                }
                finally { _assetGate.ExitWriteLock(); }
            }
            finally { _proofGate.ExitWriteLock(); }
        }
        finally
        {
            _latestGate.ExitWriteLock();
            _latestGate.Dispose();
            _proofGate.Dispose();
            _assetGate.Dispose();
        }
    }
}
