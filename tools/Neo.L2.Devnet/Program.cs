using System;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Extensions.IO;
using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Bridge;
using Neo.L2.Executor;
using Neo.L2.Executor.Receipts;
using Neo.L2.Executor.RiscV;
using Neo.L2.Executor.State;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.Proving;
using Neo.L2.Proving.Attestation;
using Neo.L2.Proving.Optimistic;
using Neo.L2.Proving.RiscVZk;
using Neo.L2.Sequencer;
using Neo.L2.State;
using Neo.L2.Audit;
using Neo.L2.Telemetry;
using Neo.Plugins.L2;
using Neo.Plugins.L2Rpc;
using Neo.Network.P2P.Payloads;
using Neo.Wallets;
using Sample.CounterChainExecutor;

namespace Neo.L2.Devnet;

/// <summary>
/// In-process devnet runner. Boots all the off-chain L2 pieces, walks through a few batches
/// (deposit → execute → prove → verify → withdraw), and prints the resulting state. Real
/// <see cref="KeyedStateStore"/> backs the post-state-root oracle, so each batch's
/// <c>preStateRoot</c> equals the previous batch's <c>postStateRoot</c>.
/// </summary>
internal static partial class Program
{
    private static readonly UInt160 NeoL1 = UInt160.Parse("0x" + new string('9', 40));
    private static readonly UInt160 NeoL2 = PlatformAssets.L2NeoAsset;
    private static readonly UInt160 GasL1 = UInt160.Parse("0x" + new string('1', 40));
    private static readonly UInt160 GasL2 = PlatformAssets.L2GasAsset;
    private static readonly UInt160 UsdtL1 = UInt160.Parse("0x" + new string('2', 40));
    private static readonly UInt160 UsdtL2 = PlatformAssets.L2UsdtAsset;
    private static readonly UInt160 UsdcL1 = UInt160.Parse("0x" + new string('3', 40));
    private static readonly UInt160 UsdcL2 = PlatformAssets.L2UsdcAsset;
    private static readonly UInt160 BtcL1 = UInt160.Parse("0x" + new string('4', 40));
    private static readonly UInt160 BtcL2 = PlatformAssets.L2BtcAsset;
    private static readonly UInt160 Alice = UInt160.Parse("0x" + new string('a', 40));
    private static readonly UInt160 Bob = UInt160.Parse("0x" + new string('b', 40));
    /// <summary>
    /// Stand-in for the native L2 bridge script hash used as CrossChainMessage.Receiver.
    /// Production wires <c>NativeContract.L2Bridge.Hash</c>; the in-process devnet only
    /// needs a stable non-zero routing identity for the SharedBridge deposit path.
    /// </summary>
    private static readonly UInt160 L2BridgeNative = UInt160.Parse("0x" + new string('e', 40));

    // Deterministic stand-ins for the claims the Optimistic route embeds in every proof
    // (a real deployment names the SequencerBond contract and its funding tx) and for the
    // verification-key id the Zk preview route pairs its prover and verifier with.
    private static readonly UInt160 SyntheticBondContract = UInt160.Parse("0x" + new string('b', 40));
    private static readonly UInt256 SyntheticBondTxHash = new(Enumerable.Repeat((byte)0xB7, 32).ToArray());
    private static readonly UInt256 SyntheticZkVkId = new(Enumerable.Repeat((byte)0x5A, 32).ToArray());

    public static async Task<int> Main(string[] args)
    {
        if (args.Any(arg => arg is "--help" or "-h"))
        {
            PrintUsage();
            return 0;
        }
        try
        {
            return await RunAsync(args).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"devnet error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        var batches = DevnetArgs.ParseBatchCount(args);
        var metricsPort = DevnetArgs.ParseMetricsPort(args);
        var dataDir = DevnetArgs.ParseDataDir(args);
        var configPath = DevnetArgs.ParseConfigPath(args);
        var executorMode = DevnetArgs.ParseExecutor(args);
        // Pull §16.2 security label from operator config so e.g. `neo-stack create-chain
        // --template validium` flows into the devnet preview without re-typing. Defaults
        // (Optimistic / NeoFS / DbftCommittee / Permissionless / gateway=off) match
        // the repository's canonical N4 DA policy when no --config is supplied. The
        // declared proofType (or the floor route the label accepts) selects the prover
        // below, so the commitment always matches the advertised label.
        var labelOverrides = DevnetLabelOverrides.ReadFromConfig(configPath, requireReadable: true);
        var chainId = labelOverrides.ChainId;
        var proofKind = labelOverrides.ProofKind;
        if (!ProofRouting.AcceptsProofType(labelOverrides.SecurityLevel, proofKind))
        {
            Console.Error.WriteLine(
                $"securityLevel={labelOverrides.SecurityLevel} does not accept proofType={proofKind}; " +
                "fix chain.config.json or run `neo-stack validate <config>` (see ProofRouting.AcceptedProofTypes)");
            return 2;
        }

        if (batches == 0 && dataDir is null)
            throw new ArgumentException("A zero batch count requires --data-dir with a saved devnet to verify.");
        if (batches > 0 && executorMode == "riscv" && !RiscVHost.IsAvailable)
        {
            Console.Error.WriteLine("[wire] NeoVM2/RISC-V executor requested but neo_riscv_host is unavailable.");
            Console.Error.WriteLine("       Build external/neo-riscv-vm and place neo_riscv_host.dll (Windows) or libneo_riscv_host.so (Linux/WSL)");
            Console.Error.WriteLine("       on PATH/LD_LIBRARY_PATH, or use --executor reference for a smoke test.");
            Console.Error.WriteLine("       On Windows, also put dependent runtime DLLs such as libunwind.dll on PATH.");
            if (!string.IsNullOrWhiteSpace(RiscVHost.LastAvailabilityError))
                Console.Error.WriteLine($"       Native load error: {RiscVHost.LastAvailabilityError}");
            return 1;
        }

        Console.WriteLine($"Neo Elastic Network — devnet runner (chainId={chainId}, batches={batches})");
        if (dataDir is not null)
        {
            ValidateStoreDirectories(dataDir, batches);
            if (batches > 0) Directory.CreateDirectory(dataDir);
            Console.WriteLine($"[persist] RocksDB-backed stores at {dataDir} (data survives restart)");
        }
        else
        {
            Console.WriteLine("[persist] in-memory stores (devnet default — data lost on restart)");
        }
        Console.WriteLine();

        // ---- Wire components ----
        var registry = new AssetRegistry();
        registry.Register(PlatformAssets.CreateGasMapping(GasL1, chainId) with { L2Asset = GasL2 });
        registry.Register(PlatformAssets.CreateNeoMapping(NeoL1, chainId) with { L2Asset = NeoL2 });
        registry.Register(PlatformAssets.CreateUsdtMapping(UsdtL1, chainId) with { L2Asset = UsdtL2 });
        registry.Register(PlatformAssets.CreateUsdcMapping(UsdcL1, chainId) with { L2Asset = UsdcL2 });
        registry.Register(PlatformAssets.CreateBtcMapping(BtcL1, chainId) with { L2Asset = BtcL2 });
        Console.WriteLine($"[wire] asset registry: 5 platform mappings (NEO 0→8, GAS/USDT/USDC/BTC fixed decimals; sample GAS L1={Truncate160(GasL1)} → L2={Truncate160(GasL2)})");

        var depositProcessor = new DepositProcessor(chainId, registry);
        var withdrawalProcessor = new WithdrawalProcessor(chainId, registry);

        var validators = Enumerable.Range(1, 4).Select(i => GenKey((byte)i)).ToList();

        // Route the proof through the one shared table: the config's securityLevel +
        // proofType pick which prover/verifier pair runs, mirroring what a deployed
        // chain of that label may settle with. The Zk route is a preview stand-in —
        // production Zk proofs are produced out-of-process by bridge/neo-zkvm-host.
        IL2Prover prover;
        IL2ProofVerifier verifier;
        switch (proofKind)
        {
            case ProofType.Optimistic:
                prover = new OptimisticProver(
                    new KeyPair(validators[0].priv),
                    SyntheticBondContract,
                    SyntheticBondTxHash);
                verifier = new OptimisticVerifier(validators[0].pub);
                Console.WriteLine("[wire] route = Optimistic (sequencer-signed attestation over the canonical public inputs)");
                break;
            case ProofType.Zk:
                prover = new MockRiscVProver(SyntheticZkVkId);
                verifier = new MockRiscVVerifier(SyntheticZkVkId);
                Console.WriteLine("[wire] route = Zk (MockRiscVProver preview; production proving runs via bridge/neo-zkvm-host)");
                break;
            default: // ProofType.Multisig
                var signers = new InMemorySignerSet(validators);
                prover = new AttestationProver(signers);
                verifier = new AttestationVerifier(validators.Select(v => v.pub), threshold: 3);
                Console.WriteLine($"[wire] {validators.Count} validators, attestation threshold = 3, route = Multisig");
                break;
        }

        var verifierRegistry = new VerifierRegistry();
        verifierRegistry.Register(verifier);
        verifierRegistry.SealAfterInit();

        var verifyOnly = batches == 0;
        using var stateBacking = MaybeRocks(dataDir, "state", verifyOnly) ?? new InMemoryKeyValueStore();
        using var stateStore = new KeyedStateStore(stateBacking);
        var initialEntryCount = stateStore.Count;
        Console.WriteLine($"[wire] keyed state store + oracle ({initialEntryCount} initial entries)");

        using var rpcProofStore = MaybeRocks(dataDir, "rpc-proofs", verifyOnly) ?? new InMemoryKeyValueStore();
        var savedProfile = ReadProfile(rpcProofStore, labelOverrides, executorMode, verifyOnly);
        if (savedProfile is not null) executorMode = savedProfile.Executor;
        using var rpcStore = new InMemoryL2RpcStore(chainId, labelOverrides.SecurityLevel, rpcProofStore)
        {
            DAMode = labelOverrides.DAMode,
            GatewayEnabled = labelOverrides.GatewayEnabled,
            Sequencer = labelOverrides.Sequencer,
            Exit = labelOverrides.Exit,
            ExecutionProfile = executorMode,
        };

        // Sequencer committee — 3 sequencers, all bonded. Optionally RocksDB-backed
        // when --data-dir was supplied so state survives a restart.
        using var committeeStore = MaybeRocks(dataDir, "sequencer", verifyOnly);
        // `using` for proper disposal on shutdown — RocksDB's WAL guarantees durability,
        // but a clean dispose flushes the memtable + closes file handles deterministically
        // so a restart re-opens against a tidy DB rather than the WAL replay path.
        using var committeeProvider = committeeStore is null
            ? new InMemorySequencerCommitteeProvider(chainId, maxCommitteeSize: 7)
            : new InMemorySequencerCommitteeProvider(chainId, committeeStore, ownsStore: false, maxCommitteeSize: 7);
        var savedNumber = rpcStore.GetLatestBatchNumber();
        var hasHead = savedNumber.HasValue;
        if (!hasHead && verifyOnly)
            throw new InvalidDataException("No saved devnet batch to verify. Check --data-dir or run with a positive count.");
        if (!hasHead && (initialEntryCount != 0 || rpcStore.DepositCount != 0 || rpcStore.CountWithdrawalProofs() != 0))
            throw new InvalidDataException("Devnet state, deposits or withdrawal proofs exist without a batch record. Restore matching state and rpc-proofs directories.");

        if (dataDir is not null && savedProfile is null && savedNumber is { } number)
        {
            var head = rpcStore.GetBatch(number)!;
            executorMode = ResolveLegacyExecutor(head, dataDir, executorMode, verifyOnly);
            Console.WriteLine($"[persist] legacy directory without a saved profile. Inferred executor {executorMode}.");
        }
        using var neovmStore = executorMode == "neovm"
            ? OpenNativeState(dataDir, hasHead || savedProfile is not null, verifyOnly)
            : null;

        if ((await committeeProvider.GetActiveCommitteeAsync()).Count == 0)
        {
            if (hasHead)
                throw new InvalidDataException("Missing devnet committee. Restore the matching sequencer directory.");
            for (var i = 0; i < 3; i++)
            {
                var (pub, _) = GenKey((byte)(100 + i));
                var addr = new byte[20];
                for (var j = 0; j < 20; j++) addr[j] = (byte)(0x10 * (i + 1));
                committeeProvider.Register(pub, new UInt160(addr));
            }
        }
        var initialCommittee = await committeeProvider.GetActiveCommitteeAsync();
        Console.WriteLine($"[wire] sequencer committee: {initialCommittee.Count} active members");

        // Validate persisted mappings before any recovery can finalize a pending batch.
        foreach (var (l1, l2) in new[] { (GasL1, GasL2), (NeoL1, NeoL2), (UsdtL1, UsdtL2), (UsdcL1, UsdcL2), (BtcL1, BtcL2) })
        {
            if (!hasHead)
                rpcStore.RegisterAsset(l1, l2);
            else if (!l2.Equals(rpcStore.GetBridgedAsset(l1)))
                throw new InvalidDataException($"Missing or inconsistent devnet asset mapping for {l1}.");
        }
        var rpc = new L2RpcMethods(rpcStore);

        // DA writer. With --data-dir, payloads are content-addressed in RocksDB so a
        // restart can resurrect any commitment. Without it, in-memory only — the
        // devnet's executor is deterministic so re-running re-derives every payload.
        // BuildDefaultWriter returns IDAWriter; concrete impls are IDisposable. The cast
        // path here is safe — InMemoryDAWriter, NeoFsLikeDAWriter, and PersistentDAWriter
        // all implement IDisposable. If a future writer doesn't, IDisposable becomes
        // optional and `daWriter as IDisposable` returns null which `using` tolerates.
        var writerMode = dataDir is not null
            ? DAMode.Local
            : labelOverrides.DAMode is DAMode.Local or DAMode.NeoFS
                ? labelOverrides.DAMode
                : DAMode.NeoFS;
        IDAWriter daWriter = dataDir is null
            ? L2DAPlugin.BuildDefaultWriter(writerMode, dataDir: null)
            : verifyOnly
                ? new PersistentDAWriter(RocksDbKeyValueStore.OpenReadOnly(Path.Combine(dataDir, "da")), ownsStore: true)
                : L2DAPlugin.BuildDefaultWriter(DAMode.Local, Path.Combine(dataDir, "da"));
        using var daWriterDispose = daWriter as IDisposable;
        var storage = dataDir is null ? "memory" : "RocksDB";
        var runtimeDa = $"devnet DA: mode={daWriter.Mode} receiptKind={daWriter.ReceiptKind} storage={storage}";
        Console.WriteLine($"[wire] DA writer = {daWriter.GetType().Name} (mode={daWriter.Mode})");

        var committeeHash = SequencerCommitteeHasher.Compute(initialCommittee);
        var previous = await RestoreHeadAsync(rpcStore, stateStore, daWriter, verifierRegistry, committeeHash, batches, executorMode);
        var priorNumber = previous?.BatchNumber ?? 0UL;
        var priorBlock = previous?.LastBlock ?? 0UL;
        if (priorNumber > uint.MaxValue - 1000UL - (ulong)batches ||
            priorBlock > uint.MaxValue - (ulong)batches)
            throw new InvalidOperationException("Requested batches exceed the devnet block height range");

        if (batches == 0)
        {
            Console.WriteLine($"  {runtimeDa}");
            Console.WriteLine("Devnet history and head verified.");
            return 0;
        }

        // Pick the per-tx executor based on --executor flag. Default `reference` keeps
        // the deterministic smoke-test path (no-op tx executor + 8-byte dummy tx).
        // `riscv` is the Neo N4 / NeoVM2 path through the PolkaVM-backed RISC-V host.
        // `counter` remains the sample custom-executor demo.
        ITransactionExecutor? txExec;
        switch (executorMode)
        {
            case "counter":
                // Each batch gets its own transaction overlay for the counter and bridge writes.
                txExec = null;
                Console.WriteLine($"[wire] tx executor = CounterChainExecutor (chainId={chainId}, --executor counter)");
                break;
            case "neovm":
                // Legacy NeoVM compatibility: useful for N3-era script checks, but not
                // the canonical Neo N4 L2 execution target.
                txExec = new ApplicationEngineTransactionExecutor(
                    neovmStore!, settings: NeoVMGenesisBootstrap.DefaultBootstrapSettings);
                Console.WriteLine($"[wire] tx executor = ApplicationEngineTransactionExecutor (legacy NeoVM compatibility, --executor neovm; {neovmStore!.Count} native-contract keys)");
                break;
            case "riscv":
                txExec = new RiscVTransactionExecutor();
                Console.WriteLine("[wire] tx executor = RiscVTransactionExecutor (NeoVM2/RISC-V via PolkaVM, --executor riscv)");
                break;
            default:
                txExec = new ReferenceTransactionExecutor();
                Console.WriteLine("[wire] tx executor = ReferenceTransactionExecutor (no-op smoke-test default — pass --executor riscv for NeoVM2/RISC-V, --executor counter for the sample custom-executor demo, or --executor neovm for legacy NeoVM compatibility)");
                break;
        }
        if (dataDir is not null && savedProfile is null)
            SaveProfile(rpcProofStore, new DevnetProfile(executorMode, labelOverrides));
        var metrics = new InMemoryMetrics();
        Console.WriteLine($"[wire] in-memory metrics ({MetricNames.BatchesSealed.Substring(0, 3)} canonical naming)");
        Console.WriteLine();

        // ---- Walk through N batches ----
        var preStateRoot = previous?.PostStateRoot ?? UInt256.Zero;
        var allCommitments = new List<L2BatchCommitment>();
        var publicInputsByBatch = new Dictionary<ulong, PublicInputs>();
        var daReceiptsByBatch = new Dictionary<ulong, DAReceipt>();
        for (int offset = 0; offset < batches; offset++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            ulong batchNum = priorNumber + (ulong)offset + 1;
            ulong blockIndex = priorBlock + (ulong)offset + 1;
            using var transaction = new ExecutionStateTransaction(stateBacking);
            using var stagedState = new KeyedStateStore(transaction);
            var batchExecutor = txExec ?? new CounterChainExecutor(
                chainId, new KeyedStateStoreAdapter(stagedState), GasL2);
            Console.WriteLine($"────── batch #{batchNum} ──────");

            // 1. Deposit via the same SharedBridge record → CrossChainMessage path production
            //    uses (RpcSharedBridgeDepositSource). Locally we inject the record into an
            //    in-memory source, drain it, process, then confirm consumption.
            var depositRecord = CreateDeposit(batchNum);
            var localDepositSource = new InMemorySharedBridgeDepositSource(chainId, L2BridgeNative);
            localDepositSource.Enqueue(depositRecord);
            // Production: L2BatchPlugin.WireL1MessageInbox drains + confirms after durable seal.
            // Devnet mirrors reserve → process → confirm without a Neo node.
            var drained = localDepositSource.Drain(1);
            if (drained.Count != 1)
                throw new InvalidOperationException("local deposit drain did not yield the enqueued deposit");

            // 2. Stage a withdrawal — Alice → Bob on L1.
            var withdrawal = CreateWithdrawal(chainId, batchNum);
            var executor = new ReferenceBatchExecutor(new DemoTransactionExecutor(batchExecutor),
                new KeyedStateRootOracle(stagedState),
                new DemoBridge(stagedState, depositProcessor, withdrawalProcessor, withdrawal));

            // 3. The counter demo increments two accounts and emits a cross-chain message.
            // The VM paths use a serialized RET transaction, the reference path a dummy payload.
            var (txList, daPayload) = BuildDemoTransactions(executorMode, chainId, batchNum, (uint)blockIndex);
            var ctx = CreateContext(batchNum, committeeHash);
            var execReq = CreateDemoRequest(chainId, batchNum, blockIndex, preStateRoot, ctx, txList, drained);
            BlockTimelineValidator.Validate(execReq.BlockTimeline, txList.Length, blockIndex, blockIndex, ctx);
            var execResult = await executor.ApplyBatchAsync(execReq);
            if (executorMode == "counter")
            {
                Console.WriteLine($"  [exec] {txList.Length} Counter txs → gas={execResult.GasConsumed}, txRoot={Truncate(execResult.TxRoot.ToString())}, l2L2Root={Truncate(execResult.L2ToL2MessageRoot.ToString())}");
            }

            var payout = SealDemoWithdrawal(withdrawalProcessor, batchNum, execResult.WithdrawalRoot);
            if (rpcStore.GetWithdrawalProof(payout.LeafHash).HasValue)
                throw new InvalidDataException($"Devnet batch {batchNum} already has a withdrawal proof before finalization.");

            // 4. Publish the ordered transaction bytes before recording a pending batch.
            var daReceipt = await daWriter.PublishAsync(new DAPublishRequest
            {
                ChainId = chainId,
                BatchNumber = batchNum,
                Payload = daPayload,
            });
            Console.WriteLine($"  [DA]   layer={daReceipt.Layer} commitment={Truncate(daReceipt.Commitment)}");

            // 5. Sign + verify.
            var candidate = new L2BatchCommitment
            {
                ChainId = chainId,
                BatchNumber = batchNum,
                FirstBlock = blockIndex,
                LastBlock = blockIndex,
                PreStateRoot = preStateRoot,
                PostStateRoot = execResult.PostStateRoot,
                TxRoot = execResult.TxRoot,
                ReceiptRoot = execResult.ReceiptRoot,
                WithdrawalRoot = payout.WithdrawalRoot,
                L2ToL1MessageRoot = execResult.L2ToL1MessageRoot,
                L2ToL2MessageRoot = execResult.L2ToL2MessageRoot,
                DACommitment = daReceipt.Commitment,
                PublicInputHash = UInt256.Zero,
                ProofType = proofKind,
                Proof = ReadOnlyMemory<byte>.Empty,
            };
            var publicInputs = CreatePublicInputs(candidate, ctx, execReq.L1MessagesConsumed);
            var proofResult = await prover.ProveAsync(new ProofRequest
            {
                PublicInputs = publicInputs,
                Witness = ReadOnlyMemory<byte>.Empty,
                Kind = proofKind,
            });

            var commitment = candidate with
            {
                PublicInputHash = proofResult.PublicInputHash,
                Proof = proofResult.Proof,
            };

            var verify = await verifierRegistry.VerifyAsync(commitment, publicInputs);
            Console.WriteLine($"  [seal] preRoot={Truncate(preStateRoot)} postRoot={Truncate(commitment.PostStateRoot)} verify={verify.Valid}");
            if (!verify.Valid)
            {
                Console.Error.WriteLine($"  ❌ verification failed: {verify.FailureReason}");
                return 1;
            }

            // 6. The pending commitment identifies both sides of the atomic state change.
            // A restart can retry the transition or complete finalization without minting twice.
            if (rpcStore.GetBatch(batchNum) is { } pending)
            {
                if (!pending.Equals(commitment with { Proof = pending.Proof }))
                    throw new InvalidDataException($"Re-execution differs from pending batch {batchNum}. Check --executor and --config.");
                commitment = pending;
            }
            else
            {
                rpcStore.AddBatch(commitment, BatchStatus.Pending);
            }
            transaction.Commit();
            FinalizeDeposit(rpcStore, batchNum);
            await PublishWithdrawalAsync(rpcStore, payout);
            Console.WriteLine($"  [withdraw] finalized batch={batchNum} leaf={payout.LeafHash}");
            localDepositSource.ConfirmConsumed(depositRecord.Nonce);

            sw.Stop();

            // Emit metrics for this batch.
            metrics.IncrementCounter(MetricNames.BatchesSealed);
            metrics.RecordHistogram(MetricNames.BatchSealLatencyMs, sw.Elapsed.TotalMilliseconds);
            metrics.SetGauge(MetricNames.BatchTxCount, execReq.Transactions.Count);
            metrics.IncrementCounter(MetricNames.ProofsGenerated, 1, ("kind", commitment.ProofType.ToString()));
            metrics.IncrementCounter(MetricNames.DepositsProcessed);
            metrics.IncrementCounter(MetricNames.WithdrawalsStaged);

            allCommitments.Add(commitment);
            publicInputsByBatch[batchNum] = publicInputs;
            daReceiptsByBatch[batchNum] = daReceipt;

            // Continuity: next batch's pre = this batch's post.
            preStateRoot = commitment.PostStateRoot;
        }

        // ---- Audit pass over the produced sequence ----
        Console.WriteLine();
        Console.WriteLine("───── audit pass ─────");
        var auditor = new ChainAuditor(metrics)
            .Register(new ContinuityCheck())
            .Register(new NoZeroProofCheck())
            .Register(new ProofValidityCheck(verifierRegistry, c => publicInputsByBatch[c.BatchNumber]))
            // Catches intra-batch range inversions + zero batch numbers; cheap and
            // catches a class of buggy-sequencer bugs not covered by ContinuityCheck.
            .Register(new BatchRangeCheck())
            // Catches "DA layer dropped the payload" — relevant only when --data-dir is
            // set, but cheap enough to always run (in-memory writer never drops).
            .Register(new DAAvailabilityCheck(
                daWriter,
                batch => daReceiptsByBatch.TryGetValue(batch.BatchNumber, out var receipt)
                    ? receipt
                    : null));
        var report = await auditor.AuditAsync(allCommitments);
        Console.WriteLine(report.Summarize());
        if (!report.Passed)
        {
            Console.Error.WriteLine("❌ audit failed");
            return 1;
        }

        // ---- Metrics summary ----
        Console.WriteLine();
        Console.WriteLine("───── metrics ─────");
        Console.WriteLine($"  {MetricNames.BatchesSealed,-32} {metrics.GetCounter(MetricNames.BatchesSealed)}");
        Console.WriteLine($"  {MetricNames.DepositsProcessed,-32} {metrics.GetCounter(MetricNames.DepositsProcessed)}");
        Console.WriteLine($"  {MetricNames.WithdrawalsStaged,-32} {metrics.GetCounter(MetricNames.WithdrawalsStaged)}");
        Console.WriteLine($"  {MetricNames.ProofsGenerated,-32} {metrics.GetCounter(MetricNames.ProofsGenerated, ("kind", proofKind.ToString()))} (kind={proofKind})");
        Console.WriteLine($"  {MetricNames.AuditsRun,-32} {metrics.GetCounter(MetricNames.AuditsRun)}");
        var latencies = metrics.GetHistogram(MetricNames.BatchSealLatencyMs);
        if (latencies.Count > 0)
        {
            Console.WriteLine($"  {MetricNames.BatchSealLatencyMs,-32} count={latencies.Count} avg={latencies.Average():F2}ms max={latencies.Max():F2}ms");
        }

        // Same data, rendered in Prometheus exposition format. In production, the L2 node
        // exposes this via an HTTP /metrics endpoint and Prometheus scrapes it directly.
        Console.WriteLine();
        Console.WriteLine("───── /metrics (Prometheus text format) ─────");
        var promText = PrometheusExporter.Format(metrics.Snapshot());
        foreach (var line in promText.Split('\n'))
        {
            if (line.Length > 0) Console.WriteLine("  " + line);
        }

        Console.WriteLine();
        Console.WriteLine("───── post-run RPC snapshot ─────");
        var lastLeaf = allCommitments[^1].WithdrawalRoot;
        var withdrawalHex = rpc.GetL2WithdrawalProof(new Json.JArray { chainId, lastLeaf.ToString() })?.AsString()
            ?? throw new InvalidDataException("Missing finalized devnet withdrawal proof.");
        if (!MerkleProofSerializer.Decode(Convert.FromHexString(withdrawalHex)).Verify(lastLeaf))
            throw new InvalidDataException("The last devnet withdrawal proof did not verify.");
        Console.WriteLine($"  getl2withdrawalproof: batch={allCommitments[^1].BatchNumber} leaf={lastLeaf} verified");
        var latest = rpc.GetL2StateRoot(new Json.JArray { chainId });
        Console.WriteLine($"  getl2stateroot:   {latest!.AsString()}");
        Console.WriteLine($"  state entries:    {stateStore.Count}");
        Console.WriteLine($"  committee active: {(await committeeProvider.GetActiveCommitteeAsync()).Count}");

        // The configured security label can name a DA network that the
        // in-process runner only simulates or replaces with a local store.
        var label = (Json.JObject)rpc.GetSecurityLabel(new Json.JArray { chainId })!;
        Console.WriteLine($"  [configured preview] getsecuritylabel: securityLevel={label["securityLevelName"]!.AsString()} " +
            $"daMode={label["daModeName"]!.AsString()} sequencer={label["sequencerName"]!.AsString()} " +
            $"exit={label["exitName"]!.AsString()} gateway={label["gatewayEnabled"]!.AsBoolean()}");

        Console.WriteLine($"  {runtimeDa}");
        VerifyBalance(stateStore, priorNumber + (ulong)batches);

        // ---- Live HTTP /metrics demonstration ----
        if (metricsPort.HasValue)
        {
            Console.WriteLine();
            Console.WriteLine("───── live HTTP /metrics ─────");
            var head = allCommitments[^1];
            var handler = new MetricsRequestHandler(metrics, readinessCheck: () =>
                report.Passed && rpcStore.GetLatestBatchNumber() == head.BatchNumber &&
                rpcStore.GetBatchStatus(head.BatchNumber) == BatchStatus.Finalized &&
                rpcStore.GetLatestStateRoot().Equals(head.PostStateRoot));
            using var server = new MetricsHttpServer(System.Net.IPAddress.Loopback, metricsPort.Value, handler);
            server.Start();
            using var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
            var url = $"http://127.0.0.1:{server.Endpoint.Port}/metrics";
            Console.WriteLine($"  scraping: {url}");
            using var resp = await http.GetAsync(url);
            Console.WriteLine($"  status:   {(int)resp.StatusCode} {resp.ReasonPhrase}");
            Console.WriteLine($"  type:     {resp.Content.Headers.ContentType}");
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync();
            if (!string.Equals(body, promText, StringComparison.Ordinal))
                throw new InvalidDataException("HTTP /metrics response differs from the audited devnet metrics snapshot.");
            var lines = body.Split('\n');
            Console.WriteLine($"  body:     {lines.Length} lines, {System.Text.Encoding.UTF8.GetByteCount(body)} bytes (first 3 below)");
            for (var i = 0; i < Math.Min(3, lines.Length); i++)
                Console.WriteLine($"    | {lines[i]}");
            using var health = await http.GetAsync($"http://127.0.0.1:{server.Endpoint.Port}/healthz");
            using var ready = await http.GetAsync($"http://127.0.0.1:{server.Endpoint.Port}/readyz");
            Console.WriteLine($"  health:   {(int)health.StatusCode}");
            Console.WriteLine($"  ready:    {(int)ready.StatusCode}");
            if (!health.IsSuccessStatusCode || !ready.IsSuccessStatusCode)
                throw new InvalidOperationException($"Devnet probe failed for batch {head.BatchNumber}: " +
                    $"/healthz={(int)health.StatusCode}, /readyz={(int)ready.StatusCode}.");
        }

        Console.WriteLine();
        Console.WriteLine("✅ devnet run complete.");
        return 0;
    }

    // Apply the exact inbox committed by the proof. Both bridge operations share
    // the outer transaction with the sample executor and roll back on failure.
    private sealed class DemoBridge(
        KeyedStateStore state, DepositProcessor deposits, WithdrawalProcessor withdrawals,
        WithdrawalRequest withdrawal) : IL1MessageProcessor
    {
        public ValueTask ApplyBatchAsync(uint chainId, IReadOnlyList<CrossChainMessage> messages,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (chainId != withdrawal.ChainId || messages.Count != 1)
                throw new InvalidDataException("Expected one devnet deposit on the configured chain.");
            var mint = deposits.Process(messages[0]);
            ApplyMint(state, mint.L2Asset, mint.Recipient, mint.Amount);
            Console.WriteLine($"  [deposit] minted {mint.Amount} → Alice (nonce={mint.SourceNonce}) via SharedBridgeDepositRecord");
            withdrawals.Stage(withdrawal);
            ApplyBurn(state, withdrawal.L2Asset, withdrawal.L2Sender, withdrawal.Amount);
            Console.WriteLine($"  [withdraw] staged {withdrawal.Amount} from Alice → Bob (nonce={withdrawal.Nonce})");
            return ValueTask.CompletedTask;
        }
    }

    // Failed receipts are valid in general, but every built-in smoke transaction must succeed.
    private sealed class DemoTransactionExecutor(ITransactionExecutor inner) : ITransactionExecutor
    {
        public TransactionEffectsProfile EffectsProfile => inner.EffectsProfile;

        public async ValueTask<TransactionExecutionResult> ExecuteAsync(
            ReadOnlyMemory<byte> serializedTx, BatchBlockContext batchContext, L2BlockContext blockContext,
            CancellationToken cancellationToken = default)
        {
            var result = await inner.ExecuteAsync(serializedTx, batchContext, blockContext, cancellationToken);
            if (!result.Receipt.Success)
                throw new InvalidDataException($"Demo transaction failed in block {blockContext.BlockIndex}: " +
                    (result.FailureReason ?? result.TxHash.ToString()));
            return result;
        }
    }

    private static IL2KeyValueStore? MaybeRocks(string? baseDir, string subDir, bool readOnly)
    {
        if (baseDir is null) return null;
        var path = Path.Combine(baseDir, subDir);
        if (readOnly) return RocksDbKeyValueStore.OpenReadOnly(path);
        Directory.CreateDirectory(path);
        return new RocksDbKeyValueStore(path);
    }

    private static void PrintUsage()
    {
        Console.WriteLine("neo-l2-devnet — in-process Neo Elastic Network devnet runner");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  neo-l2-devnet [<batches>] [--metrics-port <port>] [--data-dir <path>] [--config <path>] [--executor <kind>]");
        Console.WriteLine("  neo-l2-devnet --help");
        Console.WriteLine();
        Console.WriteLine("Arguments:");
        Console.WriteLine("  <batches>            Additional batches to seal (default: 3, 0 = read-only history check with --data-dir).");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --metrics-port <p>   Stand up a Prometheus /metrics + /healthz + /readyz HTTP server.");
        Console.WriteLine("  --data-dir <path>    Wire RocksDB-backed stores under <path>/{state,rpc-proofs,sequencer,da}.");
        Console.WriteLine("                       NeoVM also requires neovm-state. Stop writers before offline verification.");
        Console.WriteLine("                       Append with the original executor and effective config. A zero count");
        Console.WriteLine("                       checks saved execution roots, proofs, deposits and local DA without writes.");
        Console.WriteLine("                       Append to restore missing finalized withdrawal proofs after verification.");
        Console.WriteLine("                       Without this, every store is in-memory and data is lost on restart.");
        Console.WriteLine("  --config <path>      Read §16.2 security-label dimensions (securityLevel / daMode /");
        Console.WriteLine("                       sequencerModel / exitModel / gatewayEnabled) from a chain.config.json");
        Console.WriteLine("                       (typically produced by `neo-stack create-chain --template <X>`) so the");
        Console.WriteLine("                       getsecuritylabel previews the configured chain. Devnet DA stays");
        Console.WriteLine("                       in memory or local RocksDB (--data-dir). No external DA is contacted.");
        Console.WriteLine("  --executor <kind>    Pick the per-tx executor. Default 'reference' is the no-op");
        Console.WriteLine("                       ReferenceTransactionExecutor. 'counter' wires the");
        Console.WriteLine("                       Sample.CounterChainExecutor end-to-end (state mutation via");
        Console.WriteLine("                       KeyedStateStoreAdapter, real receipts/withdrawals/messages");
        Console.WriteLine("                       from CounterTxBuilder-built transactions). 'riscv' /");
        Console.WriteLine("                       'neovm2-riscv' wires the canonical Neo N4 L2 execution");
        Console.WriteLine("                       target through RiscVTransactionExecutor and neo_riscv_host.");
        Console.WriteLine("                       'neovm' wires the legacy compatibility path via");
        Console.WriteLine("                       ApplicationEngineTransactionExecutor against native state");
        Console.WriteLine("                       initialized on first use via NeoVMGenesisBootstrap.");
        Console.WriteLine();
        Console.WriteLine("Examples:");
        Console.WriteLine("  neo-l2-devnet 5                         # 5 batches, in-memory, default Optimistic label");
        Console.WriteLine("  neo-l2-devnet 5 --metrics-port 9090     # 5 batches + live HTTP scrape");
        Console.WriteLine("  neo-l2-devnet 5 --data-dir /tmp/dn1     # 5 batches, persisted to disk");
        Console.WriteLine("  neo-l2-devnet 0 --data-dir /tmp/dn1     # verify saved state without sealing");
        Console.WriteLine("  neo-l2-devnet 2 --data-dir /tmp/dn1     # append batches 6 and 7");
        Console.WriteLine("  neo-l2-devnet 5 --config ./my-l2/chain.config.json");
        Console.WriteLine("                                          # preview an operator-template config end-to-end");
        Console.WriteLine("  neo-l2-devnet 5 --executor counter      # run with the Sample.CounterChainExecutor demo");
        Console.WriteLine();
        Console.WriteLine("See docs/getting-started.md and docs/persistence.md for more.");
    }

    // ---- Helpers ----

    private static (ECPoint pub, byte[] priv) GenKey(byte seed)
    {
        var priv = new byte[32];
        for (var i = 0; i < 32; i++) priv[i] = (byte)(seed + i);
        return (ECCurve.Secp256r1.G * priv, priv);
    }

    private static string Truncate(UInt256 root)
    {
        var s = root.ToString();
        return s.Length <= 18 ? s : s[..10] + "…" + s[^6..];
    }

    private static (ReadOnlyMemory<byte>[] Transactions, byte[] Payload) BuildDemoTransactions(
        string executorMode, uint chainId, ulong batchNum, uint blockIndex)
    {
        ReadOnlyMemory<byte>[] txList;
        byte[] daPayload;
        if (executorMode == "counter")
        {
            txList = new ReadOnlyMemory<byte>[]
            {
                CounterTxBuilder.IncrementCounter(Alice, 100 * batchNum),
                CounterTxBuilder.IncrementCounter(Bob, 50 * batchNum),
                CounterTxBuilder.EmitMessage(destChainId: chainId == 1002 ? 1001u : 1002u, body: new byte[] { (byte)batchNum }),
            };
            // Concatenate tx bytes for the DA payload so an off-chain consumer can
            // re-derive the batch contents from DA without needing the L2 itself.
            var totalLen = 0;
            foreach (var t in txList) totalLen += t.Length;
            daPayload = new byte[totalLen];
            var dst = 0;
            foreach (var t in txList)
            {
                t.Span.CopyTo(daPayload.AsSpan(dst));
                dst += t.Length;
            }
        }
        else if (executorMode is "riscv" or "neovm")
        {
            var serializedTransaction = BuildDevnetTransaction(
                new byte[] { 0x40 },
                (uint)batchNum, blockIndex);
            txList = new ReadOnlyMemory<byte>[] { serializedTransaction };
            daPayload = serializedTransaction;
        }
        else
        {
            var legacyTx = new byte[sizeof(ulong)];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(legacyTx, batchNum * 17);
            txList = new ReadOnlyMemory<byte>[] { legacyTx };
            daPayload = legacyTx;
        }
        return (txList, daPayload);
    }

    private static byte[] BuildDevnetTransaction(byte[] script, uint nonce, uint blockIndex)
    {
        return new Transaction
        {
            Version = 0,
            Nonce = nonce,
            SystemFee = 0,
            NetworkFee = 0,
            ValidUntilBlock = Math.Max(100_000u, blockIndex),
            Script = script,
            Signers = new[]
            {
                new Signer { Account = Alice, Scopes = WitnessScope.None },
            },
            Attributes = Array.Empty<TransactionAttribute>(),
            Witnesses = new[]
            {
                new Witness
                {
                    InvocationScript = ReadOnlyMemory<byte>.Empty,
                    VerificationScript = ReadOnlyMemory<byte>.Empty,
                },
            },
        }.ToArray();
    }

    private static string Truncate160(UInt160 h)
    {
        var s = h.ToString();
        return s.Length <= 14 ? s : s[..10] + "…" + s[^4..];
    }

    private static byte[] BalanceKey(UInt160 asset, UInt160 holder)
    {
        var k = new byte[1 + 20 + 20];
        k[0] = 0x01; // domain prefix for "balance"
        asset.GetSpan().CopyTo(k.AsSpan(1, 20));
        holder.GetSpan().CopyTo(k.AsSpan(21, 20));
        return k;
    }

    private static void ApplyMint(KeyedStateStore store, UInt160 asset, UInt160 holder, BigInteger amount)
    {
        var key = BalanceKey(asset, holder);
        var current = ReadBalance(store, asset, holder);
        store.Put(key, (current + amount).ToByteArray(isUnsigned: true, isBigEndian: false));
    }

    private static void ApplyBurn(KeyedStateStore store, UInt160 asset, UInt160 holder, BigInteger amount)
    {
        var key = BalanceKey(asset, holder);
        var current = ReadBalance(store, asset, holder);
        var next = current - amount;
        if (next < 0) throw new InvalidOperationException("insufficient balance");
        store.Put(key, next.ToByteArray(isUnsigned: true, isBigEndian: false));
    }

    private static BigInteger ReadBalance(KeyedStateStore store, UInt160 asset, UInt160 holder)
    {
        var bytes = store.Get(BalanceKey(asset, holder));
        if (bytes.Length == 0) return BigInteger.Zero;
        return new BigInteger(bytes.Span, isUnsigned: true, isBigEndian: false);
    }
}
