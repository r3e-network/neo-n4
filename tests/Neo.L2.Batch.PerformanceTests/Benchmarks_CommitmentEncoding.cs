using System;
using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.L2.Batch;

namespace Neo.L2.Batch.PerformanceTests;

/// <summary>
/// Repeatable allocation benchmarks for the canonical commitment encoder.
/// </summary>
/// <remarks>
/// See doc.md §7.2. The project is a member of <c>Neo.L2.sln</c> so that
/// <c>dotnet test Neo.L2.sln</c> keeps the zero-allocation invariant under CI
/// observation; an unobserved benchmark regresses silently. It asserts only
/// allocation invariants — never a wall-clock threshold — so a shared, loaded
/// test runner cannot make it flaky. For clean absolute numbers run it on an
/// idle host with <c>dotnet run -c Release --project tests/Neo.L2.Batch.PerformanceTests</c>.
/// <para>
/// The former <c>PooledBatchSerializer</c> benchmarks compared a pooled encoder
/// against <see cref="BatchSerializer.Encode"/> and asserted a Gen0 reduction.
/// That pooled encoder was removed after it re-implemented the layout and dropped
/// every validation guard; <c>PooledBatchSerializer</c> is now a pass-through shim.
/// The meaningful comparison is <see cref="BatchSerializer.Encode"/>, which
/// allocates a fresh array per call, against <see cref="BatchSerializer.WriteTo"/>,
/// which reuses a caller-owned buffer.
/// </para>
/// </remarks>
[TestClass]
public sealed class Benchmarks_CommitmentEncoding
{
    private const int Iterations = 200_000;

    private L2BatchCommitment _commitment = null!;
    private byte[] _buffer = null!;

    [TestInitialize]
    public void Setup()
    {
        // A proof-sized payload so the per-call array allocation is the
        // dominant cost rather than the fixed 321-byte header.
        var proof = new byte[64 * 1024];
        new Random(42).NextBytes(proof);
        _commitment = new L2BatchCommitment
        {
            ChainId = 1,
            BatchNumber = 100,
            FirstBlock = 1000,
            LastBlock = 1099,
            PreStateRoot = UInt256.Zero,
            PostStateRoot = UInt256.Zero,
            TxRoot = UInt256.Zero,
            ReceiptRoot = UInt256.Zero,
            WithdrawalRoot = UInt256.Zero,
            L2ToL1MessageRoot = UInt256.Zero,
            L2ToL2MessageRoot = UInt256.Zero,
            DACommitment = UInt256.Zero,
            PublicInputHash = UInt256.Zero,
            ProofType = ProofType.Zk,
            Proof = proof,
        };
        _buffer = new byte[BatchSerializer.CommitmentFixedSize + proof.Length];
    }

    [TestMethod]
    public void Encode_AllocatesPerCall_WhileWriteTo_ReusesTheCallerBuffer()
    {
        // Both paths must produce identical bytes, or the comparison is moot.
        var expected = BatchSerializer.Encode(_commitment);
        var written = BatchSerializer.WriteTo(_commitment, _buffer);
        CollectionAssert.AreEqual(expected, _buffer.AsSpan(0, written).ToArray());

        var allocating = Measure(() =>
        {
            for (var i = 0; i < Iterations; i++)
                GC.KeepAlive(BatchSerializer.Encode(_commitment));
        });
        var reusing = Measure(() =>
        {
            for (var i = 0; i < Iterations; i++)
                GC.KeepAlive(BatchSerializer.WriteTo(_commitment, _buffer));
        });

        Console.WriteLine($"Encode   (allocating): {allocating.Elapsed.TotalMilliseconds,10:F1} ms, " +
                          $"{allocating.AllocatedBytes / 1024.0 / 1024.0,9:F1} MiB allocated, " +
                          $"{allocating.Gen0} Gen0");
        Console.WriteLine($"WriteTo  (reuse)     : {reusing.Elapsed.TotalMilliseconds,10:F1} ms, " +
                          $"{reusing.AllocatedBytes / 1024.0 / 1024.0,9:F1} MiB allocated, " +
                          $"{reusing.Gen0} Gen0");

        // The reuse path must not allocate per call. Allow a small slack for
        // one-off JIT and measurement overhead so the assertion is not flaky.
        var perCall = reusing.AllocatedBytes / (double)Iterations;
        Assert.IsTrue(perCall < 256,
            $"WriteTo must not allocate per call, measured {perCall:F1} bytes/call");

        Assert.IsTrue(reusing.AllocatedBytes < allocating.AllocatedBytes,
            "reusing a caller buffer must allocate strictly less than encoding to a new array");
    }

    private static (TimeSpan Elapsed, long AllocatedBytes, int Gen0) Measure(Action operation)
    {
        // Warm up so JIT cost is not attributed to the measured path.
        operation();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var gen0Before = GC.CollectionCount(0);
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();
        operation();
        stopwatch.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        return (stopwatch.Elapsed, allocated, GC.CollectionCount(0) - gen0Before);
    }
}
