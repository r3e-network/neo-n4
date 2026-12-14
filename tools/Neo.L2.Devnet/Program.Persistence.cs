using System.Numerics;
using System.Text.Json;
using Neo.Cryptography;
using Neo.L2.Executor;
using Neo.L2.Persistence;
using Neo.L2.Bridge;
using Neo.L2.Executor.State;
using Neo.L2.Proving;
using Neo.L2.State;
using Neo.Plugins.L2;
using Neo.Plugins.L2Rpc;

namespace Neo.L2.Devnet;

internal static partial class Program
{
    private static void ValidateStoreDirectories(string path, int batches)
    {
        string[] stores = ["state", "rpc-proofs", "sequencer", "da"];
        var missing = stores.Where(name => !File.Exists(Path.Combine(path, name, "CURRENT"))).ToArray();
        if (missing.Length == 0) return;
        if (batches > 0 && stores.Append("neovm-state").All(name =>
            !Directory.Exists(Path.Combine(path, name)) ||
            !Directory.EnumerateFileSystemEntries(Path.Combine(path, name)).Any()))
            return;

        throw new InvalidDataException($"Missing devnet stores in '{path}': {string.Join(", ", missing)}. " +
            "Restore a consistent backup or start with a positive count in a new --data-dir.");
    }

    // Devnet-only metadata lives outside the RPC record prefixes (0x01..0x05).
    // Keeping it with the batch index also preserves it in existing backup workflows.
    internal static ReadOnlySpan<byte> ProfileKey => "neo-l2-devnet/profile/v1"u8;

    private sealed record DevnetProfile(string Executor, DevnetLabelOverrides Labels);

    private static DevnetProfile? ReadProfile(
        IL2KeyValueStore store, DevnetLabelOverrides labels, string requestedMode, bool verifyOnly)
    {
        var bytes = store.Get(ProfileKey);
        if (bytes is null) return null;
        DevnetProfile profile;
        try
        {
            var saved = JsonElement.Parse(bytes);
            profile = saved.Deserialize<DevnetProfile>(new JsonSerializerOptions
            {
                AllowDuplicateProperties = false,
                RespectRequiredConstructorParameters = true,
                UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
            }) ?? throw new JsonException("Expected a saved devnet profile");
            // Struct properties omitted from the stored labels can otherwise default to valid values.
            if (!JsonElement.DeepEquals(saved, JsonSerializer.SerializeToElement(profile)))
                throw new JsonException("Incomplete saved devnet profile");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Invalid devnet profile. Restore the matching rpc-proofs directory.", ex);
        }
        if (profile.Executor is not ("reference" or "counter" or "neovm" or "riscv"))
            throw new InvalidDataException("Invalid saved devnet executor. Restore the matching rpc-proofs directory.");
        if (profile.Labels != labels)
            throw new InvalidDataException($"Devnet configuration differs from the saved profile for chain {profile.Labels.ChainId}. " +
                "Use the original --config or a new --data-dir.");
        if (!verifyOnly && profile.Executor != requestedMode)
            throw new InvalidDataException($"This devnet uses --executor {profile.Executor}. " +
                $"Cannot append with --executor {requestedMode}. Use a new --data-dir to change executors.");
        Console.WriteLine($"[persist] saved executor: {profile.Executor}");
        return profile;
    }

    private static void SaveProfile(IL2KeyValueStore store, DevnetProfile profile)
    {
        if (!store.TryPut(ProfileKey, JsonSerializer.SerializeToUtf8Bytes(profile)))
            throw new InvalidDataException("The devnet profile changed while opening the stores. Restart the runner.");
    }

    private static bool IsLegacyBatch(L2BatchCommitment batch) =>
        batch.FirstBlock == 100 * batch.BatchNumber && batch.LastBlock == batch.FirstBlock + 50;

    private static (ReadOnlyMemory<byte>[] Transactions, byte[] Payload) ExpectedWorkload(
        L2BatchCommitment batch, string mode)
    {
        // Historical previews used a fixed message destination and transaction expiry.
        var legacy = IsLegacyBatch(batch);
        return BuildDemoTransactions(mode, legacy ? 1001u : batch.ChainId, batch.BatchNumber,
            legacy ? 0u : checked((uint)batch.FirstBlock));
    }

    private static string ResolveLegacyExecutor(
        L2BatchCommitment head, string path, string requestedMode, bool verifyOnly)
    {
        // RISC-V and NeoVM use identical RET bytes. Only NeoVM maintains a native store.
        var vm = Directory.Exists(Path.Combine(path, "neovm-state")) ? "neovm" : "riscv";
        foreach (var mode in new[] { "reference", "counter", vm })
        {
            var digest = Crypto.Hash256(ExpectedWorkload(head, mode).Payload);
            if (!head.DACommitment.GetSpan().SequenceEqual(digest)) continue;
            if (mode == "riscv" && requestedMode != "riscv")
                throw new InvalidDataException("Legacy VM transactions have no matching neovm-state directory. " +
                    "Restore neovm-state for NeoVM or specify --executor riscv for a legacy RISC-V run.");
            if (!verifyOnly && mode != requestedMode)
                throw new InvalidDataException($"Saved transactions require --executor {mode}. Use a new --data-dir to change executors.");
            return mode;
        }
        throw new InvalidDataException("Cannot identify the legacy devnet executor from the saved batch.");
    }

    private static IL2KeyValueStore OpenNativeState(string? directory, bool existing, bool verifyOnly)
    {
        if (existing && !File.Exists(Path.Combine(directory!, "neovm-state", "CURRENT")))
            throw new InvalidDataException("Missing NeoVM store. Restore the matching neovm-state directory.");

        // The built-in RET transaction has no native writes. Its native state must
        // therefore match the complete deterministic bootstrap, including every key.
        using var genesis = new InMemoryKeyValueStore();
        NeoVMGenesisBootstrap.Run(genesis, NeoVMGenesisBootstrap.DefaultBootstrapSettings);
        var store = MaybeRocks(directory, "neovm-state", verifyOnly) ?? new InMemoryKeyValueStore();
        try
        {
            if (!existing && store.Count == 0)
            {
                ((IAtomicL2KeyValueStore)store).ReplaceAll(genesis.EnumeratePrefix([])
                    .Select(static pair => ((ReadOnlyMemory<byte>)pair.Key, (ReadOnlyMemory<byte>)pair.Value)));
            }
            else if (!KeyedStateMerkleTree.ComputeRoot(store.EnumeratePrefix([]))
                .Equals(KeyedStateMerkleTree.ComputeRoot(genesis.EnumeratePrefix([]))))
            {
                throw new InvalidDataException("NeoVM state differs from the expected genesis. Restore the matching neovm-state directory.");
            }
            return store;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    internal static SharedBridgeDepositRecord CreateDeposit(ulong number) => new()
    {
        Asset = GasL1,
        Recipient = Alice,
        Sender = Alice,
        Nonce = number,
        Amount = 1_000_000 * (BigInteger)number,
    };

    internal static BatchBlockContext CreateContext(ulong number, UInt256 committeeHash, bool legacy = false)
    {
        var timestamp = checked(1_700_000_000_000UL + number * 10_000);
        return new BatchBlockContext
        {
            L1FinalizedHeight = checked((uint)(1000 + number)),
            FirstBlockTimestamp = timestamp,
            LastBlockTimestamp = legacy ? timestamp + 5_000 : timestamp,
            SequencerCommitteeHash = committeeHash,
            Network = 0x4F454E,
        };
    }

    internal static PublicInputs CreatePublicInputs(
        L2BatchCommitment batch, BatchBlockContext context, IReadOnlyList<CrossChainMessage> inbox) => new()
        {
            ChainId = batch.ChainId,
            ForcedQueueBinding = ForcedQueueBinding.Compute(batch.ChainId, 0, []),
            BatchNumber = batch.BatchNumber,
            FirstBlock = batch.FirstBlock,
            LastBlock = batch.LastBlock,
            PreStateRoot = batch.PreStateRoot,
            PostStateRoot = batch.PostStateRoot,
            TxRoot = batch.TxRoot,
            ReceiptRoot = batch.ReceiptRoot,
            WithdrawalRoot = batch.WithdrawalRoot,
            L2ToL1MessageRoot = batch.L2ToL1MessageRoot,
            L2ToL2MessageRoot = batch.L2ToL2MessageRoot,
            L1MessageHash = StateRootCalculator.HashL1Messages(inbox),
            DACommitment = batch.DACommitment,
            BlockContextHash = StateRootCalculator.HashBlockContext(context),
        };

    private static void VerifyBalance(KeyedStateStore state, ulong number)
    {
        var balance = ReadBalance(state, GasL2, Alice);
        var n = (BigInteger)number;
        var expected = 990_000 * n * (n + 1) / 2;
        Console.WriteLine($"  alice balance:    {balance} (expected {expected})");
        if (balance != expected)
            throw new InvalidDataException($"Alice's balance disagrees with batch {number}. Check the devnet data directory.");
    }

    private static void FinalizeDeposit(InMemoryL2RpcStore rpc, ulong number)
    {
        rpc.RecordDeposit(new DepositStatus(0, number, ConsumedOnL2: true, IncludedInBatch: number));
        rpc.Finalize(number);
    }

    // Return the predecessor so an interrupted head can restart at its original height.
    private static async Task<L2BatchCommitment?> ValidateHistoryAsync(
        InMemoryL2RpcStore rpc, PersistentDAWriter local, VerifierRegistry verifiers,
        UInt256 committeeHash, ulong number, string executorMode, WithdrawalHistory withdrawals)
    {
        // Each finalized demo batch consumes one deposit. Only the pending head
        // can be missing its index entry between the two durable writes.
        var expectedCount = rpc.GetL1DepositStatus(0, number) is null ? number - 1 : number;
        if ((ulong)rpc.DepositCount > expectedCount)
            throw new InvalidDataException("The devnet deposit index contains records outside the saved batch history.");
        var reader = local.CreateReader();
        using var replay = new KeyedStateStore();
        L2BatchCommitment? previous = null;
        for (ulong index = 1; index <= number; index++)
        {
            var batch = rpc.GetBatch(index) ?? throw new InvalidDataException($"Missing devnet batch {index}.");
            var batchStatus = rpc.GetBatchStatus(index);
            if (batchStatus != BatchStatus.Finalized && !(index == number && batchStatus == BatchStatus.Pending))
                throw new InvalidDataException($"Cannot resume devnet batch {index} with status {batchStatus}.");
            if (!batch.PreStateRoot.Equals(previous?.PostStateRoot ?? UInt256.Zero))
                throw new InvalidDataException($"Devnet batch {index} does not follow the preceding state root.");

            var legacyBatch = IsLegacyBatch(batch);
            if (legacyBatch ? previous is not null && !IsLegacyBatch(previous)
                : batch.FirstBlock != checked((previous?.LastBlock ?? 0UL) + 1) || batch.LastBlock != batch.FirstBlock)
                throw new InvalidDataException($"Unexpected block range for devnet batch {index}.");
            if (!verifiers.IsRegistered(batch.ProofType))
                throw new InvalidDataException($"Devnet batch {index} uses {batch.ProofType}. Supply the original --config or a new --data-dir.");

            var deposit = rpc.GetL1DepositStatus(0, index);
            if ((batchStatus == BatchStatus.Finalized || deposit is not null) &&
                deposit != new DepositStatus(0, index, true, index))
                throw new InvalidDataException($"Missing or inconsistent deposit for batch {index}.");

            var actual = await reader.ReadAsync(local.CreateReceipt(batch.DACommitment));
            var (transactions, payload) = ExpectedWorkload(batch, executorMode);
            if (!actual.HasValue || !actual.Value.Span.SequenceEqual(payload))
                throw new InvalidDataException($"Missing or inconsistent DA payload for batch {index}. " +
                    "Check --executor and restore the matching da directory.");

            var context = CreateContext(index, committeeHash, legacyBatch);
            withdrawals.Check(rpc, batch, batchStatus);
            await CheckDemoExecutionAsync(replay, executorMode, batch, context, transactions);
            var inputs = CreatePublicInputs(batch, context,
                legacyBatch ? [] : [CreateDeposit(index).ToCrossChainMessage(rpc.ChainId, L2BridgeNative)]);
            var verification = await verifiers.VerifyAsync(batch, inputs);
            if (!verification.Valid)
                throw new InvalidDataException($"Invalid proof for saved devnet batch {index}: {verification.FailureReason}");
            if (index != number) previous = batch;
        }
        withdrawals.CheckIndex(rpc);
        return previous;
    }

    // The devnet keeps state and RPC data in separate RocksDB directories. A pending
    // commitment is persisted before the atomic state write. Its two roots tell us
    // which side of the write survived an interrupted run.
    private static async Task<L2BatchCommitment?> RestoreHeadAsync(
        InMemoryL2RpcStore rpc, KeyedStateStore state, IDAWriter writer, VerifierRegistry verifiers,
        UInt256 committeeHash, int requested, string executorMode)
    {
        if (rpc.GetLatestBatchNumber() is not { } number) return null;
        if (rpc.GetBatch(0) is not null)
            throw new InvalidDataException("Devnet history must start at batch 1.");
        if (number == 0 || number > uint.MaxValue - 1000UL)
            throw new InvalidDataException($"Invalid devnet batch number {number}");
        if (writer is not PersistentDAWriter local)
            throw new InvalidDataException("Cannot verify a persisted batch without local DA.");
        var withdrawals = new WithdrawalHistory();
        var previous = await ValidateHistoryAsync(rpc, local, verifiers, committeeHash, number, executorMode, withdrawals);
        var root = state.ComputeRoot();
        var head = rpc.GetBatch(number)!;
        var status = rpc.GetBatchStatus(number);
        var legacy = IsLegacyBatch(head);
        Console.WriteLine($"[persist] verified execution roots, proofs, local DA and continuity for batches 1..{number}");
        if (status == BatchStatus.Pending)
        {
            if (requested == 0)
                throw new InvalidDataException($"Devnet batch {number} is pending. Run with a positive batch count to resume.");
            if (root.Equals(head.PreStateRoot) && !legacy)
            {
                if (rpc.GetL1DepositStatus(0, number) is not null)
                    throw new InvalidDataException($"Pending devnet batch {number} records a deposit before its state commit.");
                VerifyBalance(state, number - 1);
                await withdrawals.RestoreAsync(rpc, verifyOnly: false);
                Console.WriteLine($"[persist] retrying pending batch {number} from its pre-state");
                return previous;
            }
        }
        if (!root.Equals(head.PostStateRoot))
            throw new InvalidDataException($"Stored state root does not match batch {number}. Restore matching state and rpc-proofs directories.");
        VerifyBalance(state, number);
        if (status == BatchStatus.Pending)
        {
            FinalizeDeposit(rpc, number);
            withdrawals.Recovered(number);
            Console.WriteLine($"[persist] finalized recovered batch {number} without reapplying its deposit");
        }
        if (rpc.GetL1DepositStatus(0, number) != new DepositStatus(0, number, true, number))
            throw new InvalidDataException($"Missing or inconsistent deposit for finalized batch {number}");
        await withdrawals.RestoreAsync(rpc, verifyOnly: requested == 0);
        Console.WriteLine($"[persist] verified batch {number}, last block {head.LastBlock}, root {root}");
        return head;
    }
}
