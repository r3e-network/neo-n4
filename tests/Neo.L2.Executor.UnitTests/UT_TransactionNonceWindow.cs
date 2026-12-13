using System;

namespace Neo.L2.Executor.UnitTests;

/// <summary>Local nonce reservation and receipt retention tests.</summary>
/// <remarks>See <c>doc.md</c> §7.2 and §8.1.</remarks>
[TestClass]
public class UT_TransactionNonceWindow
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Reservation_PinsSenderAcrossAdapterCalls(bool consume)
    {
        var window = new TransactionNonceWindow(capacity: 1);
        var sender = new UInt160();
        using (var pending = window.TryReserve(sender, 7))
        {
            Assert.IsNotNull(pending);
            var bytes = new byte[UInt160.Length];
            bytes[0] = 9;
            var reader = new Neo.IO.MemoryReader(bytes);
            sender.Deserialize(ref reader);
            Assert.IsNull(window.TryReserve(UInt160.Zero, 7));
            using var independent = window.TryReserve(sender, 7);
            Assert.IsNotNull(independent);
            if (consume) pending.Consume();
        }
        if (consume)
        {
            Assert.IsNull(window.TryReserve(UInt160.Zero, 7));
            Complete(window, 8);
        }
        using var retry = Reserve(window, 7);
    }

    [TestMethod]
    public void Cancellation_DoesNotEvictPreviousReceiptsOrACompletedRetry()
    {
        var window = new TransactionNonceWindow(capacity: 2);
        Complete(window, 1);
        var cancelled = Reserve(window, 2);
        cancelled.Dispose();
        Complete(window, 2);
        cancelled.Dispose();

        Assert.IsNull(window.TryReserve(UInt160.Zero, 1));
        Assert.IsNull(window.TryReserve(UInt160.Zero, 2));
        Complete(window, 3);
        Assert.IsNull(window.TryReserve(UInt160.Zero, 2));
        Assert.IsNull(window.TryReserve(UInt160.Zero, 3));
        using var expired = Reserve(window, 1);
    }

    [TestMethod]
    public void InFlight_StaysReservedWhenCompletedReceiptsRotate()
    {
        var window = new TransactionNonceWindow(capacity: 1);
        using (var pending = Reserve(window, 1))
        {
            Complete(window, 2);
            Complete(window, 3);
            Assert.IsNull(window.TryReserve(UInt160.Zero, 1));
            pending.Consume();
        }
        Assert.IsNull(window.TryReserve(UInt160.Zero, 1));
        using var expired = Reserve(window, 3);
    }

    [TestMethod]
    public void SenderScope_AllowsSameNonceOnDifferentAccounts()
    {
        var window = new TransactionNonceWindow();
        using var pending = Reserve(window, 1);
        var other = new byte[UInt160.Length];
        other[0] = 1;
        using var independent = window.TryReserve(new UInt160(other), 1);
        Assert.IsNotNull(independent);
        Assert.IsNull(window.TryReserve(new UInt160(other), 1));
        Assert.IsNull(window.TryReserve(UInt160.Zero, 1));
    }

    private static TransactionNonceWindow.Reservation Reserve(TransactionNonceWindow window, uint nonce)
    {
        var reservation = window.TryReserve(UInt160.Zero, nonce);
        Assert.IsNotNull(reservation);
        return reservation;
    }

    private static void Complete(TransactionNonceWindow window, uint nonce)
    {
        using var reservation = Reserve(window, nonce);
        reservation.Consume();
    }
}
