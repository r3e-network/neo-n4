using System.Buffers.Binary;
using System.Numerics;
using Neo.Cryptography;

namespace Neo.L2.State.UnitTests;

/// <summary>
/// Direct unit tests for <see cref="MessageHasher"/>. Existing coverage exercises the
/// upstream MessageBuilder.Build / WithdrawalProcessor.Stage boundary (UT_Messaging,
/// UT_Bridge), which catches null fields before they ever reach the hasher. But
/// MessageHasher.HashMessage / HashWithdrawal are static utilities that any caller can
/// invoke directly — the per-field null-guards at MessageHasher.cs:27-28 and 58-61 are
/// documented as defense-in-depth for that case and need direct pins so a refactor
/// can't silently drop them.
/// </summary>
[TestClass]
public class UT_MessageHasher
{
    private static UInt160 A() => UInt160.Parse("0x" + new string('a', 40));
    private static UInt160 B() => UInt160.Parse("0x" + new string('b', 40));
    private static UInt160 C() => UInt160.Parse("0x" + new string('c', 40));
    private static UInt160 D() => UInt160.Parse("0x" + new string('d', 40));
    private static UInt160 E() => UInt160.Parse("0x" + new string('e', 40));
    private static UInt160 F() => UInt160.Parse("0x" + new string('f', 40));

    private static CrossChainMessage Msg(UInt160? sender = null, UInt160? receiver = null) => new()
    {
        SourceChainId = 1001,
        TargetChainId = 0,
        Nonce = 1,
        Sender = sender!,
        Receiver = receiver!,
        MessageType = MessageType.Call,
        Payload = new byte[] { 0x01, 0x02 },
        MessageHash = UInt256.Zero,
    };

    private static WithdrawalRequest Wd(
        UInt160? emitting = null, UInt160? l2sender = null,
        UInt160? l1recipient = null, UInt160? l2asset = null,
        UInt160? l1asset = null) => new()
        {
            ChainId = 1U,
            EmittingContract = emitting!,
            L2Sender = l2sender!,
            L1Recipient = l1recipient!,
            L2Asset = l2asset!,
            L1Asset = l1asset!,
            Amount = 1000,
            Nonce = 1,
        };

    [TestMethod]
    public void WithdrawalCodec_AllocationGrowthIsLimitedToTheOutputBuffer()
    {
        const int iterations = 256;
        static long Measure(WithdrawalRequest request)
        {
            _ = MessageHasher.HashWithdrawal(request);
            _ = MessageHasher.EncodeWithdrawal(request);
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < iterations; i++)
            {
                _ = MessageHasher.HashWithdrawal(request);
                _ = MessageHasher.EncodeWithdrawal(request);
            }
            return GC.GetAllocatedBytesForCurrentThread() - start;
        }
        var small = Wd(A(), B(), C(), D(), E()) with { Amount = 1 };
        var large = small with { Amount = (BigInteger.One << 512) - 1 };
        var smallBytes = Measure(small);
        var largeBytes = Measure(large);
        // The returned preimage grows by 63 bytes, rounded up for array alignment.
        Assert.IsTrue(largeBytes - smallBytes <= 72 * iterations,
            $"Unexpected allocation growth between 1-byte and 64-byte payouts: {smallBytes} to {largeBytes}.");
    }

    [TestMethod]
    public void HashMessage_RejectsNullMessage()
        => Assert.ThrowsExactly<ArgumentNullException>(() => MessageHasher.HashMessage(null!));

    [TestMethod]
    public void HashMessage_RejectsNullSender()
    {
        // Pinning the in-method null-guard at MessageHasher.cs:27. MessageBuilder.Build
        // already catches this upstream, but a direct caller of HashMessage must hit the
        // guard here — without it, message.Sender.GetSpan() NREs with no link to which
        // field was null.
        var bad = Msg(sender: null, receiver: B());
        Assert.ThrowsExactly<ArgumentNullException>(() => MessageHasher.HashMessage(bad));
    }

    [TestMethod]
    public void HashMessage_RejectsNullReceiver()
    {
        var bad = Msg(sender: A(), receiver: null);
        Assert.ThrowsExactly<ArgumentNullException>(() => MessageHasher.HashMessage(bad));
    }

    [TestMethod]
    public void HashMessage_DeterministicForSameInput()
    {
        // Sanity for the happy path — same input → same hash, different input → different.
        var h1 = MessageHasher.HashMessage(Msg(sender: A(), receiver: B()));
        var h2 = MessageHasher.HashMessage(Msg(sender: A(), receiver: B()));
        Assert.AreEqual(h1, h2);
    }

    [TestMethod]
    public void HashWithdrawal_RejectsNullWithdrawal()
        => Assert.ThrowsExactly<ArgumentNullException>(() => MessageHasher.HashWithdrawal(null!));

    [TestMethod]
    public void HashWithdrawal_RejectsNullEmittingContract()
    {
        var bad = Wd(emitting: null, l2sender: B(), l1recipient: C(), l2asset: D());
        Assert.ThrowsExactly<ArgumentNullException>(() => MessageHasher.HashWithdrawal(bad));
    }

    [TestMethod]
    public void HashWithdrawal_RejectsNullL2Sender()
    {
        var bad = Wd(emitting: A(), l2sender: null, l1recipient: C(), l2asset: D());
        Assert.ThrowsExactly<ArgumentNullException>(() => MessageHasher.HashWithdrawal(bad));
    }

    [TestMethod]
    public void HashWithdrawal_RejectsNullL1Recipient()
    {
        var bad = Wd(emitting: A(), l2sender: B(), l1recipient: null, l2asset: D());
        Assert.ThrowsExactly<ArgumentNullException>(() => MessageHasher.HashWithdrawal(bad));
    }

    [TestMethod]
    public void HashWithdrawal_RejectsNullL2Asset()
    {
        var bad = Wd(emitting: A(), l2sender: B(), l1recipient: C(), l2asset: null);
        Assert.ThrowsExactly<ArgumentNullException>(() => MessageHasher.HashWithdrawal(bad));
    }

    [TestMethod]
    public void HashMessage_CanonicalBufferLayout_MatchesDocumented()
    {
        // Pins the canonical hash-input layout claimed in MessageHasher.cs:30-43:
        //   [4B sourceChainId][4B targetChainId][8B nonce][20B sender][20B receiver]
        //   [1B messageType][4B payloadLen][payloadLen B payload]
        //   → Hash256
        // If any L1 contract reads message bytes off the wire with a different field
        // order or endianness, the hashes desync. Independently assembles the buffer
        // here and asserts Hash256 of it equals MessageHasher.HashMessage's output.
        var msg = new CrossChainMessage
        {
            SourceChainId = 1001,
            TargetChainId = 2002,
            Nonce = 0xDEADBEEFCAFEBABE,
            Sender = A(),
            Receiver = B(),
            MessageType = MessageType.Call,
            Payload = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 },
            MessageHash = UInt256.Zero,
        };

        var size = 4 + 4 + 8 + 20 + 20 + 1 + 4 + msg.Payload.Length;
        var buf = new byte[size];
        var span = buf.AsSpan();
        var pos = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(pos, 4), msg.SourceChainId); pos += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(pos, 4), msg.TargetChainId); pos += 4;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(pos, 8), msg.Nonce); pos += 8;
        msg.Sender.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        msg.Receiver.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        span[pos++] = (byte)msg.MessageType;
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(pos, 4), msg.Payload.Length); pos += 4;
        msg.Payload.Span.CopyTo(span.Slice(pos));

        var expected = new UInt256(Crypto.Hash256(buf));
        Assert.AreEqual(expected, MessageHasher.HashMessage(msg));
    }

    [TestMethod]
    public void HashWithdrawal_CanonicalBufferLayout_MatchesDocumented()
    {
        // Pins the canonical hash-input layout claimed in MessageHasher.cs — which MUST
        // match the on-chain NeoHub.SharedBridge.ComputeWithdrawalLeafHash:
        //   [4B chainId LE]
        //   [20B emittingContract][20B l2Sender][20B l2Asset]
        //   [8B withdrawalNonce LE]
        //   [20B l1Asset][20B l1Recipient]
        //   [4B amountLen][amountLen B unsigned-LE-amount]
        //   → Hash256
        // The L1 SharedBridge verifies withdrawal-leaf inclusion against this hash, so a
        // divergence here makes every L2→L1 withdrawal fail on-chain.
        // The leading chainId is a domain-separator so an inclusion proof from one
        // L2's withdrawal root can't replay against another L2.
        var amount = new BigInteger(0x1122334455667788UL);
        var amountBytes = amount.ToByteArray(isUnsigned: true, isBigEndian: false);
        var wd = new WithdrawalRequest
        {
            ChainId = 1U,
            EmittingContract = A(),
            L2Sender = B(),
            L1Recipient = C(),
            L2Asset = D(),
            L1Asset = UInt160.Parse("0x" + new string('e', 40)),
            Amount = amount,
            Nonce = 0xCAFEBABEDEADBEEFUL,
        };

        var size = 4 + 20 + 20 + 20 + 8 + 20 + 20 + 4 + amountBytes.Length;
        var buf = new byte[size];
        var span = buf.AsSpan();
        var pos = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(pos, 4), wd.ChainId); pos += 4;
        wd.EmittingContract.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        wd.L2Sender.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        wd.L2Asset.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(pos, 8), wd.Nonce); pos += 8;
        wd.L1Asset.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        wd.L1Recipient.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(pos, 4), amountBytes.Length); pos += 4;
        amountBytes.AsSpan().CopyTo(span.Slice(pos, amountBytes.Length)); pos += amountBytes.Length;

        var expected = new UInt256(Crypto.Hash256(buf));
        Assert.AreEqual(expected, MessageHasher.HashWithdrawal(wd));
    }

    [TestMethod]
    public void HashMessage_FieldOrderChange_ProducesDifferentHash()
    {
        // Sentinel: swapping source/target chainId must produce a different hash. If
        // the encoder ever degrades to a commutative concat (or hashes a Set instead
        // of an ordered tuple), this fails.
        var sender = A();
        var receiver = B();
        var h1 = MessageHasher.HashMessage(new CrossChainMessage
        {
            SourceChainId = 1001,
            TargetChainId = 2002,
            Nonce = 1,
            Sender = sender,
            Receiver = receiver,
            MessageType = MessageType.Call,
            Payload = new byte[0],
            MessageHash = UInt256.Zero,
        });
        var h2 = MessageHasher.HashMessage(new CrossChainMessage
        {
            SourceChainId = 2002,
            TargetChainId = 1001,
            Nonce = 1,
            Sender = sender,
            Receiver = receiver,
            MessageType = MessageType.Call,
            Payload = new byte[0],
            MessageHash = UInt256.Zero,
        });
        Assert.AreNotEqual(h1, h2);
    }

    [TestMethod]
    public void HashWithdrawal_DifferentChainId_ProducesDifferentHash()
    {
        // Regression for the H1 fix: chainId is part of the leaf-hash preimage as
        // a 4-byte LE domain-separator. Two withdrawals with IDENTICAL emittingContract,
        // l2Sender, l1Recipient, l2Asset, amount, and nonce MUST hash to different
        // leaves when their chainId differs — otherwise an inclusion proof from one
        // L2's withdrawal root could be replayed against another L2 with a coincidentally
        // matching tuple. Operational defense (per-chain Merkle root + chainId-scoped
        // consumed key) remains as defense-in-depth, but the hash domain itself is now
        // chain-separated so this scenario can never reach those gates.
        var wd1099 = new WithdrawalRequest
        {
            ChainId = 1099U,
            EmittingContract = A(),
            L2Sender = B(),
            L1Recipient = C(),
            L2Asset = D(),
            L1Asset = UInt160.Parse("0x" + new string('e', 40)),
            Amount = 1_000_000UL,
            Nonce = 7,
        };
        var wd2099 = wd1099 with { ChainId = 2099U };
        Assert.AreNotEqual(MessageHasher.HashWithdrawal(wd1099), MessageHasher.HashWithdrawal(wd2099),
            "chainId must domain-separate the withdrawal-leaf hash (H1)");
        // Sanity: chainId is the ONLY change between the two; everything else equal.
        Assert.AreEqual(wd1099.EmittingContract, wd2099.EmittingContract);
        Assert.AreEqual(wd1099.Nonce, wd2099.Nonce);
        Assert.AreEqual(wd1099.Amount, wd2099.Amount);
    }

    [TestMethod]
    public void HashWithdrawal_SameInputs_Deterministic()
    {
        // Companion to the chainId-separation test: same WithdrawalRequest hashed
        // twice must produce the same leaf. Without this, the H1 fix's chainId-LE
        // encoding (or any future preimage refactor) could non-deterministically
        // permute fields and silently break inclusion proofs for *all* withdrawals.
        var wd = new WithdrawalRequest
        {
            ChainId = 1099U,
            EmittingContract = A(),
            L2Sender = B(),
            L1Recipient = C(),
            L2Asset = D(),
            L1Asset = UInt160.Parse("0x" + new string('e', 40)),
            Amount = 1_000_000UL,
            Nonce = 42,
        };
        Assert.AreEqual(MessageHasher.HashWithdrawal(wd), MessageHasher.HashWithdrawal(wd));
    }

    [TestMethod]
    public void HashWithdrawal_RejectsOversizedAmount()
    {
        // Pinning MessageHasher.cs:63-64 — amount serialization caps at 64 bytes
        // (already a > 256-bit number, well past any plausible token). Without this
        // cap the buffer alloc size becomes attacker-influenced.
        var huge = BigInteger.One << 600; // ~75 bytes when serialized
        var bad = new WithdrawalRequest
        {
            ChainId = 1U,
            EmittingContract = A(),
            L2Sender = B(),
            L1Recipient = C(),
            L2Asset = D(),
            L1Asset = UInt160.Parse("0x" + new string('e', 40)),
            Amount = huge,
            Nonce = 1,
        };
        Assert.ThrowsExactly<ArgumentException>(() => MessageHasher.HashWithdrawal(bad));
    }

    [TestMethod]
    public void HashWithdrawal_AcceptsExactly64ByteAmount()
    {
        // Boundary partner of RejectsOversizedAmount: cap is `> 64`, so exactly 64
        // bytes must hash without error. 2^504 serializes to exactly 64 unsigned-LE
        // bytes (bit 504 = byte 63 bit 0).
        var atMax = BigInteger.One << 504;
        var w = new WithdrawalRequest
        {
            ChainId = 1U,
            EmittingContract = A(),
            L2Sender = B(),
            L1Recipient = C(),
            L2Asset = D(),
            L1Asset = UInt160.Parse("0x" + new string('e', 40)),
            Amount = atMax,
            Nonce = 1,
        };
        var hash = MessageHasher.HashWithdrawal(w);
        Assert.AreNotEqual(UInt256.Zero, hash);
    }

    [TestMethod]
    public void HashWithdrawal_GoldenVector_CrossImplementationParity()
    {
        // Frozen cross-implementation reference. The off-chain MessageHasher.HashWithdrawal
        // must produce the same leaf hash as the on-chain
        // NeoHub.SharedBridge.ComputeWithdrawalLeafHash, which a unit test cannot invoke
        // (it is private NeoVM contract code). The vector below was computed OUT OF BAND from
        // the on-chain byte layout — it breaks on any drift in either implementation, and it
        // is the value a contract reviewer re-derives against ComputeWithdrawalLeafHash.
        //
        // Canonical input — symmetric UInt160 bytes so GetSpan() byte-order is irrelevant:
        //   chainId=1, emitting=0xAA*20, l2Sender=0xBB*20, l2Asset=0xDD*20,
        //   nonce=1, l1Asset=0xEE*20, l1Recipient=0xCC*20, amount=1000 (0xE803 unsigned-LE)
        //   buf = 01000000 | AA*20 | BB*20 | DD*20 | 0100000000000000 | EE*20 | CC*20
        //         | 02000000 | E803                                  (118 bytes)
        //   leaf = Sha256(Sha256(buf))
        var wd = Wd(emitting: A(), l2sender: B(), l1recipient: C(), l2asset: D(), l1asset: E());
        var golden = UInt256.Parse("0x2b7f067192cf69c875ba3f0be1e1997d747347331a3da6065bc7544d32e1ef1e");
        Assert.AreEqual(golden, MessageHasher.HashWithdrawal(wd),
            "withdrawal-leaf hash drifted from the frozen on-chain parity vector");
    }

    [TestMethod]
    public void HashWithdrawal_MatchesOnChainLayout_ByteForByte()
    {
        // The strongest form of the cross-implementation check: assemble the preimage by
        // hand using the ON-CHAIN byte order (NeoHub.SharedBridge.ComputeWithdrawalLeafHash)
        // and assert the off-chain encoder produces exactly those bytes.
        //
        // This replaces the previous "mirror buffer inside the test file" approach. A mirror
        // that lives next to the encoder can be edited in lockstep with it and stay green —
        // that is exactly how the chain-side / chain-offside layout divergence survived.
        // Here the expected bytes are written out field by field from the documented
        // on-chain layout, so any reordering or omission on either side fails.
        var wd = Wd(emitting: A(), l2sender: B(), l1recipient: C(), l2asset: D(), l1asset: E());

        var expected = new List<byte>();
        expected.AddRange(new byte[] { 0x01, 0x00, 0x00, 0x00 });            // chainId LE
        expected.AddRange(A().GetSpan());                                   // emittingContract
        expected.AddRange(B().GetSpan());                                   // l2Sender
        expected.AddRange(D().GetSpan());                                   // l2Asset
        expected.AddRange(new byte[] { 0x01, 0, 0, 0, 0, 0, 0, 0 });        // nonce LE
        expected.AddRange(E().GetSpan());                                   // l1Asset
        expected.AddRange(C().GetSpan());                                   // l1Recipient
        expected.AddRange(new byte[] { 0x02, 0x00, 0x00, 0x00 });          // amountLen LE
        expected.AddRange(new byte[] { 0xE8, 0x03 });                       // amount 1000 LE

        var actual = MessageHasher.EncodeWithdrawal(wd);
        CollectionAssert.AreEqual(expected.ToArray(), actual,
            "off-chain withdrawal preimage no longer matches the on-chain layout");

        // And the hash of those bytes must equal the frozen parity vector.
        Assert.AreEqual(
            UInt256.Parse("0x2b7f067192cf69c875ba3f0be1e1997d747347331a3da6065bc7544d32e1ef1e"),
            MessageHasher.HashWithdrawal(wd));
    }

    [TestMethod]
    public void HashWithdrawal_BindsL1Asset_IntoTheLeafHash()
    {
        // The l1Asset binding is a security property, not cosmetics: without it the same
        // withdrawal expressed in two different L1 payout assets would produce an identical
        // leaf hash, so an inclusion proof could be replayed against a different asset.
        var baseWd = Wd(emitting: A(), l2sender: B(), l1recipient: C(), l2asset: D(), l1asset: E());
        var otherL1Asset = baseWd with { L1Asset = F() };
        Assert.AreNotEqual(
            MessageHasher.HashWithdrawal(baseWd),
            MessageHasher.HashWithdrawal(otherL1Asset),
            "the L1 payout asset must be bound into the withdrawal leaf hash");
    }

    [TestMethod]
    public void DecodeMessage_RoundTripsCanonicalPreimage()
    {
        var original = Msg(sender: A(), receiver: B()) with
        {
            SourceChainId = 1001,
            TargetChainId = 2002,
            Nonce = ulong.MaxValue,
            MessageType = MessageType.Call,
            Payload = new byte[] { 0xAA, 0xBB, 0xCC },
        };

        var decoded = MessageHasher.DecodeMessage(MessageHasher.EncodeMessage(original));

        Assert.AreEqual(original.SourceChainId, decoded.SourceChainId);
        Assert.AreEqual(original.TargetChainId, decoded.TargetChainId);
        Assert.AreEqual(original.Nonce, decoded.Nonce);
        Assert.AreEqual(original.Sender, decoded.Sender);
        Assert.AreEqual(original.Receiver, decoded.Receiver);
        Assert.AreEqual(original.MessageType, decoded.MessageType);
        CollectionAssert.AreEqual(original.Payload.ToArray(), decoded.Payload.ToArray());
        Assert.AreEqual(MessageHasher.HashMessage(original), decoded.MessageHash);
    }

    [TestMethod]
    public void DecodeMessage_RejectsTruncatedUnknownTypeAndInvalidLengths()
    {
        Assert.ThrowsExactly<InvalidDataException>(
            () => MessageHasher.DecodeMessage(new byte[60]));

        var encoded = MessageHasher.EncodeMessage(Msg(sender: A(), receiver: B()));
        encoded[56] = byte.MaxValue;
        Assert.ThrowsExactly<InvalidDataException>(() => MessageHasher.DecodeMessage(encoded));

        encoded = MessageHasher.EncodeMessage(Msg(sender: A(), receiver: B()));
        BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(57, 4), -1);
        Assert.ThrowsExactly<InvalidDataException>(() => MessageHasher.DecodeMessage(encoded));

        encoded = MessageHasher.EncodeMessage(Msg(sender: A(), receiver: B()));
        BinaryPrimitives.WriteInt32LittleEndian(
            encoded.AsSpan(57, 4),
            MessageHasher.MaxMessagePayloadBytes + 1);
        Assert.ThrowsExactly<InvalidDataException>(() => MessageHasher.DecodeMessage(encoded));

        encoded = MessageHasher.EncodeMessage(Msg(sender: A(), receiver: B()));
        BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(57, 4), 1);
        Assert.ThrowsExactly<InvalidDataException>(() => MessageHasher.DecodeMessage(encoded));
    }

    [TestMethod]
    public void DecodeWithdrawal_RoundTripsCanonicalPreimage()
    {
        var original = Wd(emitting: A(), l2sender: B(), l1recipient: C(), l2asset: D(), l1asset: E()) with
        {
            ChainId = uint.MaxValue,
            Amount = BigInteger.One << 504,
            Nonce = ulong.MaxValue,
        };

        var decoded = MessageHasher.DecodeWithdrawal(MessageHasher.EncodeWithdrawal(original));

        Assert.AreEqual(original, decoded);
        Assert.AreEqual(MessageHasher.HashWithdrawal(original), MessageHasher.HashWithdrawal(decoded));
    }

    [TestMethod]
    public void DecodeWithdrawal_RejectsTruncatedAndInvalidLengths()
    {
        // The canonical preimage has 116 fixed bytes before the amount:
        //   4 (chainId) + 20 + 20 + 20 (emitting/l2Sender/l2Asset) + 8 (nonce)
        //   + 20 + 20 (l1Asset/l1Recipient) + 4 (amountLen) = 116
        // A buffer shorter than that must be rejected before any field is read.
        const int fixedSize = 4 + 20 + 20 + 20 + 8 + 20 + 20 + 4;
        const int amountLenOffset = 4 + 20 + 20 + 20 + 8 + 20 + 20;
        Assert.ThrowsExactly<InvalidDataException>(
            () => MessageHasher.DecodeWithdrawal(new byte[fixedSize - 1]));

        var encoded = MessageHasher.EncodeWithdrawal(
            Wd(emitting: A(), l2sender: B(), l1recipient: C(), l2asset: D(), l1asset: E()));
        BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(amountLenOffset, 4), -1);
        Assert.ThrowsExactly<InvalidDataException>(() => MessageHasher.DecodeWithdrawal(encoded));

        encoded = MessageHasher.EncodeWithdrawal(
            Wd(emitting: A(), l2sender: B(), l1recipient: C(), l2asset: D(), l1asset: E()));
        BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(amountLenOffset, 4), 65);
        Assert.ThrowsExactly<InvalidDataException>(() => MessageHasher.DecodeWithdrawal(encoded));

        encoded = MessageHasher.EncodeWithdrawal(
            Wd(emitting: A(), l2sender: B(), l1recipient: C(), l2asset: D(), l1asset: E()));
        BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(amountLenOffset, 4), 1);
        Assert.ThrowsExactly<InvalidDataException>(() => MessageHasher.DecodeWithdrawal(encoded));
    }

    // === PROPERTY-BASED FUZZ TESTS FOR WITHDRAWAL RECORDS ===

    [TestMethod]
    public void HashWithdrawal_RandomInputs_ProducesConsistentHash()
    {
        var rng = new Random(unchecked((int)0xDEADBEEF));

        for (int i = 0; i < 100; i++)
        {
            var withdrawal = GenerateRandomWithdrawal(rng);
            var hash1 = MessageHasher.HashWithdrawal(withdrawal);
            var hash2 = MessageHasher.HashWithdrawal(withdrawal);

            Assert.AreEqual(hash1, hash2, $"Non-deterministic hash at iteration {i}");
        }
    }

    [TestMethod]
    public void HashWithdrawal_VaryingAmountSizes_AllValid()
    {
        var rng = new Random(unchecked((int)0xCAFEBABE));

        // Test various amount sizes: 1 byte up to 64 bytes
        for (int byteLen = 1; byteLen <= 64; byteLen += Math.Max(1, byteLen / 4))
        {
            for (int i = 0; i < 20; i++)
            {
                var amountBytes = new byte[byteLen];
                rng.NextBytes(amountBytes);
                if (amountBytes.All(b => b == 0)) amountBytes[0] = 1;

                var amount = new BigInteger(amountBytes, isUnsigned: true, isBigEndian: false);

                var wd = new WithdrawalRequest
                {
                    ChainId = (uint)rng.Next(1, int.MaxValue),
                    EmittingContract = RandomUInt160(rng),
                    L2Sender = RandomUInt160(rng),
                    L1Recipient = RandomUInt160(rng),
                    L2Asset = RandomUInt160(rng),
                    L1Asset = UInt160.Parse("0x" + new string('e', 40)),
                    Amount = amount,
                    Nonce = (ulong)rng.Next(0, int.MaxValue)
                };

                var hash = MessageHasher.HashWithdrawal(wd);
                Assert.AreNotEqual(UInt256.Zero, hash,
                    $"Hash should not be zero for {byteLen}-byte amount at iteration {i}");
            }
        }
    }

    [TestMethod]
    public void EncodeMessage_RandomMessages_ProducesValidWireFormat()
    {
        var rng = new Random(unchecked((int)0x98765432));

        for (int i = 0; i < 100; i++)
        {
            var message = GenerateRandomCrossChainMessage(rng);
            var encoded = MessageHasher.EncodeMessage(message);

            // Verify encoded size matches expected layout
            var expectedSize = 4 + 4 + 8 + 20 + 20 + 1 + 4 + message.Payload.Length;
            Assert.AreEqual(expectedSize, encoded.Length,
                $"Encoded size mismatch at iteration {i}");

            var decoded = MessageHasher.DecodeMessage(encoded);

            Assert.AreEqual(message.SourceChainId, decoded.SourceChainId, $"Iteration {i}");
            Assert.AreEqual(message.TargetChainId, decoded.TargetChainId, $"Iteration {i}");
            Assert.AreEqual(message.Nonce, decoded.Nonce, $"Iteration {i}");
            Assert.AreEqual(message.Sender, decoded.Sender, $"Iteration {i}");
            Assert.AreEqual(message.Receiver, decoded.Receiver, $"Iteration {i}");
            Assert.AreEqual(message.MessageType, decoded.MessageType, $"Iteration {i}");
            CollectionAssert.AreEqual(message.Payload.ToArray(), decoded.Payload.ToArray(),
                $"Payload mismatch at iteration {i}");
        }
    }

    [TestMethod]
    public void DecodeMessage_RandomEncodings_RejectsInvalidInputs()
    {
        var rng = new Random(unchecked((int)0xAABBCCDD));

        for (int i = 0; i < 100; i++)
        {
            var badInput = CreateMalformedMessage(rng);
            Assert.ThrowsExactly<InvalidDataException>(() => MessageHasher.DecodeMessage(badInput));
        }
    }

    [TestMethod]
    public void DecodeWithdrawal_RejectsNonMinimalAmountEncoding()
    {
        var req = new WithdrawalRequest
        {
            ChainId = 1001U,
            EmittingContract = UInt160.Zero,
            L2Sender = new UInt160(Enumerable.Repeat((byte)0x11, 20).ToArray()),
            L1Recipient = new UInt160(Enumerable.Repeat((byte)0x22, 20).ToArray()),
            L2Asset = new UInt160(Enumerable.Repeat((byte)0x33, 20).ToArray()),
            L1Asset = UInt160.Parse("0x" + new string('e', 40)),
            Amount = new BigInteger(1),
            Nonce = 1,
        };
        var canonical = MessageHasher.EncodeWithdrawal(req);
        // Replace 1-byte amount [0x01] + nonce with 2-byte non-minimal [0x01, 0x00].
        var prefix = canonical[..^10]; // up to amountLength byte (10 = 1 len + 1 val + 8 nonce)
        var nonMinimal = new byte[canonical.Length + 1];
        prefix.CopyTo(nonMinimal, 0);
        nonMinimal[prefix.Length] = 2; // amountLength = 2
        nonMinimal[prefix.Length + 1] = 0x01;
        nonMinimal[prefix.Length + 2] = 0x00;
        canonical[^8..].CopyTo(nonMinimal, prefix.Length + 3);
        Assert.ThrowsExactly<InvalidDataException>(() => MessageHasher.DecodeWithdrawal(nonMinimal));
    }

    private static CrossChainMessage GenerateRandomCrossChainMessage(Random rng)
    {
        var payloadSize = rng.Next(0, 257); // 0 to 256 bytes payload
        var payload = new byte[payloadSize];
        if (payloadSize > 0)
            rng.NextBytes(payload);

        return new CrossChainMessage
        {
            SourceChainId = (uint)rng.Next(1, int.MaxValue),
            TargetChainId = (uint)rng.Next(0, int.MaxValue),
            Nonce = (ulong)rng.Next(0, int.MaxValue),
            Sender = RandomUInt160(rng),
            Receiver = RandomUInt160(rng),
            MessageType = (MessageType)rng.Next(0, 3),
            Payload = payload,
            MessageHash = UInt256.Zero
        };
    }

    private static WithdrawalRequest GenerateRandomWithdrawal(Random rng)
    {
        var amountBytes = new byte[rng.Next(1, 65)]; // 1 to 64 bytes
        rng.NextBytes(amountBytes);
        var amount = new BigInteger(amountBytes, isUnsigned: true, isBigEndian: false);

        return new WithdrawalRequest
        {
            ChainId = (uint)rng.Next(1, int.MaxValue),
            EmittingContract = RandomUInt160(rng),
            L2Sender = RandomUInt160(rng),
            L1Recipient = RandomUInt160(rng),
            L2Asset = RandomUInt160(rng),
            L1Asset = UInt160.Parse("0x" + new string('e', 40)),
            Amount = amount,
            Nonce = (ulong)rng.Next(1, int.MaxValue)
        };
    }

    private static byte[] CreateMalformedMessage(Random rng)
    {
        // Create various types of malformed messages
        var variant = rng.Next(0, 5);

        switch (variant)
        {
            case 0:
                // Too short (less than header)
                return new byte[rng.Next(0, 43)];
            case 1:
                // Valid header but wrong type
                var validHeader = MessageHasher.EncodeMessage(new CrossChainMessage
                {
                    SourceChainId = 1,
                    TargetChainId = 2,
                    Nonce = 1,
                    Sender = RandomUInt160(rng),
                    Receiver = RandomUInt160(rng),
                    MessageType = MessageType.Call,
                    Payload = Array.Empty<byte>(),
                    MessageHash = UInt256.Zero
                });
                validHeader[56] = byte.MaxValue; // Invalid type (MessageType is at offset 56)
                return validHeader;
            case 2:
                // Negative payload length
                var header = MessageHasher.EncodeMessage(new CrossChainMessage
                {
                    SourceChainId = 1,
                    TargetChainId = 2,
                    Nonce = 1,
                    Sender = RandomUInt160(rng),
                    Receiver = RandomUInt160(rng),
                    MessageType = MessageType.Call,
                    Payload = Array.Empty<byte>(),
                    MessageHash = UInt256.Zero
                });
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(57, 4), -1);
                return header;
            case 3:
                // Oversized payload length
                var header2 = MessageHasher.EncodeMessage(new CrossChainMessage
                {
                    SourceChainId = 1,
                    TargetChainId = 2,
                    Nonce = 1,
                    Sender = RandomUInt160(rng),
                    Receiver = RandomUInt160(rng),
                    MessageType = MessageType.Call,
                    Payload = Array.Empty<byte>(),
                    MessageHash = UInt256.Zero
                });
                BinaryPrimitives.WriteInt32LittleEndian(header2.AsSpan(57, 4),
                    MessageHasher.MaxMessagePayloadBytes + 1);
                return header2;
            case 4:
                // Truncated payload
                var full = MessageHasher.EncodeMessage(new CrossChainMessage
                {
                    SourceChainId = 1,
                    TargetChainId = 2,
                    Nonce = 1,
                    Sender = RandomUInt160(rng),
                    Receiver = RandomUInt160(rng),
                    MessageType = MessageType.Call,
                    Payload = new byte[32],
                    MessageHash = UInt256.Zero
                });
                return full[..^16]; // Remove last 16 bytes
            default:
                throw new InvalidOperationException();
        }
    }

    private static UInt160 RandomUInt160(Random rng)
    {
        var bytes = new byte[20];
        rng.NextBytes(bytes);
        return new UInt160(bytes);
    }
}
