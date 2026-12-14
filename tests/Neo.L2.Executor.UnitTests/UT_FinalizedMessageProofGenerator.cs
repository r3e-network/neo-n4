using System.Buffers.Binary;
using Neo.L2.Batch;
using Neo.L2.Executor.Effects;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Executor.Receipts;
using Neo.L2.Messaging;
using Neo.L2.State;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using Neo.VM.Types;
using Array = Neo.VM.Types.Array;

namespace Neo.L2.Executor.UnitTests;

[TestClass]
public sealed class UT_FinalizedMessageProofGenerator
{
    private const uint ChainId = 1099;

    [TestMethod]
    public void RustGolden_DecodeEncodePreservesEveryEffectsByte()
    {
        var hex = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "native_execution_output_v1.hex")).Trim();
        var output = Sp1NativeExecutionOutputSerializer.Decode(Convert.FromHexString(hex));

        var decoded = CanonicalBatchEffectsSerializer.Decode(output.Effects.Span);
        var encoded = CanonicalBatchEffectsSerializer.Encode(decoded);

        CollectionAssert.AreEqual(output.Effects.ToArray(), encoded);
        Assert.AreEqual(
            output.ExecutionResult.GasConsumed,
            decoded.Transactions.Sum(static transaction => transaction.Receipt.GasConsumed));
    }

    [TestMethod]
    public void Generate_MultiTransactionOddLeafTree_ReturnsOrderedVerifiableProofs()
    {
        var artifact = BuildArtifact(
        [
            [MessageEvent(0, 1, 0x51, "one"u8.ToArray()), MessageEvent(2200, 9, 0x61, "l2"u8.ToArray()), WithdrawalEvent()],
            [MessageEvent(0, 2, 0x52, "two"u8.ToArray())],
            [MessageEvent(0, 3, 0x53, "three"u8.ToArray())],
        ]);

        var proofs = FinalizedMessageProofGenerator.Generate(artifact);

        Assert.AreEqual(3, proofs.Count);
        CollectionAssert.AreEqual(new ulong[] { 1, 2, 3 }, proofs.Select(static proof => proof.Message.Nonce).ToArray());
        for (var index = 0; index < proofs.Count; index++)
        {
            proofs[index].Validate(ChainId);
            var proof = MerkleProofSerializer.Decode(proofs[index].Proof.Span);
            Assert.AreEqual(index, proof.LeafIndex);
            Assert.AreEqual(2, proof.Siblings.Count);
            Assert.AreEqual((ulong)index, proof.PathBitmap);
            Assert.AreEqual(proofs[index].Message.MessageHash, proof.Leaf);
            Assert.IsTrue(proof.Verify(artifact.ExecutionResult.L2ToL1MessageRoot));
        }
        Assert.IsFalse(proofs.Any(static proof => proof.Message.TargetChainId != 0));
    }

    [TestMethod]
    public void GenerateBatchProofs_RootEditsStayLocalToOneProof()
    {
        var artifact = BuildArtifact(
        [
            [MessageEvent(0, 1, 0x51, "one"u8.ToArray()), WithdrawalEvent()],
            [MessageEvent(0, 2, 0x52, "two"u8.ToArray())],
        ]);
        var bytes = ProofWitnessArtifactSerializer.Encode(artifact);
        var proofs = FinalizedMessageProofGenerator.GenerateBatchProofs(artifact);
        var messageReader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        proofs.Messages[0].MessageRoot.Deserialize(ref messageReader);
        var withdrawalReader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        proofs.Withdrawals.Single().WithdrawalRoot.Deserialize(ref withdrawalReader);

        proofs.Messages[1].Validate(ChainId);
        CollectionAssert.AreEqual(bytes, ProofWitnessArtifactSerializer.Encode(artifact));
        var regenerated = FinalizedMessageProofGenerator.GenerateBatchProofs(artifact);
        regenerated.Messages[0].Validate(ChainId);
        regenerated.Withdrawals.Single().Validate(ChainId);
    }

    [TestMethod]
    public void Generate_SingleLeaf_ReturnsEmptySiblingProof()
    {
        var artifact = BuildArtifact([[MessageEvent(0, 7, 0x71, "single"u8.ToArray())]]);

        var result = FinalizedMessageProofGenerator.Generate(artifact).Single();
        var proof = MerkleProofSerializer.Decode(result.Proof.Span);

        Assert.AreEqual(0, proof.LeafIndex);
        Assert.AreEqual(0UL, proof.PathBitmap);
        Assert.AreEqual(0, proof.Siblings.Count);
        Assert.AreEqual(result.Message.MessageHash, artifact.ExecutionResult.L2ToL1MessageRoot);
        Assert.IsTrue(proof.Verify(result.MessageRoot));
    }

    [TestMethod]
    public void Generate_ReboundTampering_FailsClosed()
    {
        var artifact = BuildArtifact(
        [
            [MessageEvent(0, 1, 0x51, "one"u8.ToArray())],
            [MessageEvent(0, 2, 0x52, "two"u8.ToArray())],
        ]);

        var trailing = Rebind(artifact, effects: artifact.Effects.ToArray().Concat(new byte[] { 0 }).ToArray());
        Assert.ThrowsExactly<InvalidDataException>(() => FinalizedMessageProofGenerator.Generate(trailing));

        var wrongRoot = Rebind(
            artifact,
            result: artifact.ExecutionResult with { L2ToL1MessageRoot = Hash(0xEE) });
        Assert.ThrowsExactly<InvalidDataException>(() => FinalizedMessageProofGenerator.Generate(wrongRoot));

        var wrongReceipts = Rebind(
            artifact,
            result: artifact.ExecutionResult with { ReceiptRoot = Hash(0xEF) });
        Assert.ThrowsExactly<InvalidDataException>(() => FinalizedMessageProofGenerator.Generate(wrongReceipts));

        var changedEvent = BuildArtifact(
            [[MessageEvent(0, 1, 0x51, "changed"u8.ToArray())], [MessageEvent(0, 2, 0x52, "two"u8.ToArray())]],
            result => result with { L2ToL1MessageRoot = artifact.ExecutionResult.L2ToL1MessageRoot });
        Assert.ThrowsExactly<InvalidDataException>(() => FinalizedMessageProofGenerator.Generate(changedEvent));

        var duplicateBase = BuildArtifact(
            [[MessageEvent(0, 1, 0x51, "same"u8.ToArray()), MessageEvent(0, 2, 0x52, "other"u8.ToArray())]]);
        var duplicateEffects = BuildEffects(
            [[MessageEvent(0, 1, 0x51, "same"u8.ToArray()), MessageEvent(0, 1, 0x51, "same"u8.ToArray())]]);
        var duplicate = Rebind(
            duplicateBase,
            result: duplicateBase.ExecutionResult with
            {
                ReceiptRoot = StateRootCalculator.ComputeReceiptRoot(
                    duplicateEffects.Transactions.Select(static transaction => transaction.Receipt.Hash()).ToArray()),
            },
            effects: CanonicalBatchEffectsSerializer.Encode(duplicateEffects));
        Assert.ThrowsExactly<InvalidDataException>(() => FinalizedMessageProofGenerator.Generate(duplicate));
    }

    [TestMethod]
    public void EffectsCodec_NonCanonicalStackAndTrailingBytesAreRejected()
    {
        var encoded = CanonicalBatchEffectsSerializer.Encode(BuildEffects(
            [[MessageEvent(0, 1, 0x51, "one"u8.ToArray())]]));
        Assert.ThrowsExactly<InvalidDataException>(
            () => CanonicalBatchEffectsSerializer.Decode(encoded.Concat(new byte[] { 0 }).ToArray()));

        foreach (var state in new[]
                 {
                     StackWithInteger([0]),
                     StackWithBoolean(2),
                     StackWithUnknownTag(),
                 })
        {
            var effects = BuildEffects([[MessageEvent(0, 1, 0x51, "one"u8.ToArray())]]);
            var transaction = effects.Transactions[0];
            var changedEvent = transaction.Events[0] with { State = state };
            var changed = new CanonicalBatchEffects
            {
                Transactions =
                [
                    transaction with { Events = [changedEvent] },
                ],
            };
            Assert.ThrowsExactly<InvalidDataException>(() => CanonicalBatchEffectsSerializer.Encode(changed));
        }
    }

    private static ProofWitnessArtifactV1 BuildArtifact(
        IReadOnlyList<IReadOnlyList<CanonicalExecutionEvent>> events,
        Func<BatchExecutionResult, BatchExecutionResult>? alterResult = null)
    {
        var effects = BuildEffects(events);
        var allEvents = effects.Transactions.SelectMany(static transaction => transaction.Events).ToArray();
        var derived = CanonicalNativeEffectsAdapter.Derive(ChainId, allEvents);
        var withdrawals = new WithdrawalTree();
        var outbox = new L2Outbox();
        foreach (var withdrawal in derived.Withdrawals) withdrawals.Add(withdrawal);
        foreach (var message in derived.Messages) outbox.Add(message);

        var payload = new ExecutionPayloadV1
        {
            ChainId = ChainId,
            BatchNumber = 1,
            FirstBlock = 10,
            LastBlock = 12,
            PreStateRoot = Hash(1),
            BlockContext = new BatchBlockContext
            {
                L1FinalizedHeight = 100,
                FirstBlockTimestamp = 1_700_000_000,
                LastBlockTimestamp = 1_700_000_003,
                SequencerCommitteeHash = Hash(2),
                Network = 860833102,
            },
            L1Messages = [],
            Transactions = effects.Transactions
                .Select((_, index) => SampleTransaction(checked((uint)(index + 1))))
                .ToArray(),
        };
        var receiptHashes = effects.Transactions.Select(static transaction => transaction.Receipt.Hash()).ToArray();
        var result = new BatchExecutionResult
        {
            PostStateRoot = Hash(3),
            TxRoot = StateRootCalculator.ComputeTxRoot(
                payload.Transactions.Select(TransactionHasher.Hash).ToArray()),
            ReceiptRoot = StateRootCalculator.ComputeReceiptRoot(receiptHashes),
            WithdrawalRoot = withdrawals.Root,
            L2ToL1MessageRoot = outbox.L2ToL1Root,
            L2ToL2MessageRoot = outbox.L2ToL2Root,
            GasConsumed = effects.Transactions.Sum(static transaction => transaction.Receipt.GasConsumed),
        };
        if (alterResult is not null) result = alterResult(result);
        var daReceipt = new DAReceipt
        {
            Layer = DAMode.External,
            Kind = DAReceiptKind.ExternalPublication,
            Commitment = ExecutionPayloadSerializer.ComputeCommitment(payload),
            Pointer = new byte[] { 0x70 },
            Evidence = new byte[] { 0x65 },
        };
        var publicInputs = new PublicInputs
        {
            ChainId = ChainId,
            BatchNumber = 1,
            FirstBlock = 10,
            LastBlock = 12,
            PreStateRoot = payload.PreStateRoot,
            PostStateRoot = result.PostStateRoot,
            TxRoot = result.TxRoot,
            ReceiptRoot = result.ReceiptRoot,
            WithdrawalRoot = result.WithdrawalRoot,
            L2ToL1MessageRoot = result.L2ToL1MessageRoot,
            L2ToL2MessageRoot = result.L2ToL2MessageRoot,
            L1MessageHash = StateRootCalculator.HashL1Messages(payload.L1Messages),
            DACommitment = daReceipt.Commitment,
            BlockContextHash = StateRootCalculator.HashBlockContext(payload.BlockContext),
            ForcedInclusionCount = 0,
            ForcedQueueBinding = ForcedQueueBinding.FromProofs(ChainId, payload.ForcedInclusions),
        };
        return ProofWitnessArtifactV1.Create(
            ProofType.Zk,
            WitnessProofSystem.Sp1,
            Hash(0x71),
            ExecutionSemanticIds.Sp1StatefulNeoVmV1,
            executionWitnessAuthenticated: true,
            ChainId,
            1,
            10,
            12,
            payload,
            new byte[] { 0x4e, 0x45, 0x4f, 0x34, 0x53, 0x54, 0x57, 0x31 },
            result,
            CanonicalBatchEffectsSerializer.Encode(effects),
            daReceipt,
            publicInputs);
    }

    private static CanonicalBatchEffects BuildEffects(
        IReadOnlyList<IReadOnlyList<CanonicalExecutionEvent>> events)
    {
        var transactions = new CanonicalTransactionEffects[events.Count];
        for (var index = 0; index < events.Count; index++)
        {
            var storage = index == 0
                ? new[]
                {
                    new CanonicalStorageChange
                    {
                        Key = new byte[] { 0x01, 0x02 },
                        Operation = CanonicalStorageOperation.Add,
                        NewValue = new byte[] { 0x42 },
                    },
                }
                : [];
            transactions[index] = new CanonicalTransactionEffects
            {
                Receipt = new Receipt
                {
                    TxHash = TransactionHasher.Hash(SampleTransaction(checked((uint)(index + 1)))),
                    Success = true,
                    GasConsumed = 17 + index,
                    StorageDeltaHash = CanonicalEffectsHasher.HashStorage(storage),
                    EventsHash = CanonicalEffectsHasher.HashEvents(events[index]),
                },
                StorageChanges = storage,
                Events = events[index],
            };
        }
        return new CanonicalBatchEffects { Transactions = transactions };
    }

    private static ProofWitnessArtifactV1 Rebind(
        ProofWitnessArtifactV1 artifact,
        BatchExecutionResult? result = null,
        ReadOnlyMemory<byte>? effects = null)
    {
        result ??= artifact.ExecutionResult;
        var changed = artifact with
        {
            Effects = effects ?? artifact.Effects,
            ExecutionResult = result,
            PublicInputs = artifact.PublicInputs with
            {
                PostStateRoot = result.PostStateRoot,
                TxRoot = result.TxRoot,
                ReceiptRoot = result.ReceiptRoot,
                WithdrawalRoot = result.WithdrawalRoot,
                L2ToL1MessageRoot = result.L2ToL1MessageRoot,
                L2ToL2MessageRoot = result.L2ToL2MessageRoot,
            },
        };
        return changed with { ContentHash = ProofWitnessArtifactSerializer.ComputeContentHash(changed) };
    }

    private static CanonicalExecutionEvent MessageEvent(
        uint targetChainId,
        ulong nonce,
        byte receiver,
        byte[] payload) => new()
        {
            ScriptHash = NativeContract.L2Message.Hash,
            EventName = "MessageEmitted",
            State = CanonicalStackStateSerializer.Serialize(new Array(null,
        [
            new Integer(ChainId),
            new Integer(targetChainId),
            new Integer(nonce),
            new ByteString(Repeat160(0x44)),
            new ByteString(Repeat160(receiver)),
            new Integer((byte)MessageType.Call),
            new ByteString(payload),
        ])),
        };

    private static CanonicalExecutionEvent WithdrawalEvent() => new()
    {
        ScriptHash = NativeContract.L2Bridge.Hash,
        EventName = "WithdrawalEmitted",
        State = CanonicalStackStateSerializer.Serialize(new Array(null,
        [
            new ByteString(Repeat160(0x44)),
            new ByteString(Repeat160(0x77)),
            new ByteString(Repeat160(0x88)),
            new ByteString(Repeat160(0x99)),
            new Integer(123),
            new Integer(1),
        ])),
    };

    private static byte[] StackWithInteger(byte[] integer)
    {
        var state = StackHeader(1);
        state.Add(0x21);
        state.AddRange(BitConverter.GetBytes((uint)integer.Length));
        state.AddRange(integer);
        return state.ToArray();
    }

    private static byte[] StackWithBoolean(byte value)
    {
        var state = StackHeader(1);
        state.Add(0x20);
        state.Add(value);
        return state.ToArray();
    }

    private static byte[] StackWithUnknownTag()
    {
        var state = StackHeader(0);
        state.Add(0xFF);
        return state.ToArray();
    }

    private static List<byte> StackHeader(uint itemCount)
    {
        var state = new List<byte>("NEO4STK1"u8.ToArray());
        state.AddRange([1, 0, 0, 0]);
        state.Add(0x40);
        state.AddRange(BitConverter.GetBytes(itemCount));
        return state;
    }

    private static ReadOnlyMemory<byte> SampleTransaction(uint nonce)
    {
        var transaction = new Transaction
        {
            Nonce = nonce,
            SystemFee = 1_000_000,
            NetworkFee = 1_000_000,
            ValidUntilBlock = 1_000,
            Signers = [new Signer { Account = new UInt160(Repeat160(0xAA)), Scopes = WitnessScope.CalledByEntry }],
            Attributes = [],
            Script = new byte[] { 0x01 },
            Witnesses = [new Witness { InvocationScript = System.Array.Empty<byte>(), VerificationScript = System.Array.Empty<byte>() }],
        };
        return Neo.Extensions.IO.ISerializableExtensions.ToArray(transaction);
    }

    private static byte[] Repeat160(byte value) => Enumerable.Repeat(value, 20).ToArray();

    private static UInt256 Hash(byte value)
    {
        var bytes = new byte[32];
        bytes[0] = value;
        return new UInt256(bytes);
    }
}
