using System;
using System.IO;
using System.Numerics;

namespace Neo.L2.Bridge.Cli.UnitTests;

[TestClass]
[DoNotParallelize]
public class UT_DepositCommand
{
    private static readonly UInt160 Bridge = UInt160.Parse("0x" + new string('a', 40));
    private static readonly UInt160 Asset = UInt160.Parse("0x" + new string('b', 40));
    private static readonly UInt160 Recipient = UInt160.Parse("0x" + new string('c', 40));
    private static readonly AssetMapping Mapping = new()
    {
        L1Asset = Asset,
        L2ChainId = 1099,
        L2Asset = UInt160.Parse("0x" + new string('d', 40)),
        L1Decimals = 8,
        L2Decimals = 6,
        AssetType = AssetType.Nep17,
        MintBurn = true,
        LockMint = true,
        Active = true,
    };

    private static string Hex(AssetMapping mapping) => Convert.ToHexString(AssetMappingSerializer.Encode(mapping));

    private static (int Exit, string Output, string Error) Run(BigInteger amount, params string[] options)
    {
        var output = Console.Out;
        var error = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            var exit = DepositCommand.Run(["--asset", Asset.ToString(), "--bridge", Bridge.ToString(),
                "--target-chain=1099", "--recipient", Recipient.ToString(), "--amount", amount.ToString(), .. options]);
            return (exit, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
        }
    }

    [TestMethod]
    public void Deposit_PreviewsScaledAmountAndPreservesInvocation()
    {
        var script = Convert.ToHexStringLower(InvocationBuilder.BuildDeposit(Bridge, Asset, 12300, 1099, Recipient));
        var plain = Run(12300);
        Assert.AreEqual(0, plain.Exit);
        StringAssert.EndsWith(plain.Output, Environment.NewLine + script + Environment.NewLine);
        StringAssert.Contains(plain.Output, "Supply --mapping");
        foreach (var result in new[] { Run(12300, "--mapping", Hex(Mapping)), Run(12300, "--mapping=0x" + Hex(Mapping)) })
        {
            Assert.AreEqual(0, result.Exit, result.Error);
            StringAssert.Contains(result.Output, "123 smallest units (6 decimals)");
            StringAssert.Contains(result.Output, Mapping.L2Asset.ToString());
            StringAssert.EndsWith(result.Output, Environment.NewLine + script + Environment.NewLine);
        }
    }

    [TestMethod]
    public void Deposit_InvalidMappingOrAmountNeverEmitsScript()
    {
        var invalidFlag = AssetMappingSerializer.Encode(Mapping);
        invalidFlag[45] = 2;
        foreach (var result in new[]
        {
            Run(101, "--mapping", Hex(Mapping)),
            Run(100, "--mapping", Hex(Mapping with { L1Asset = Recipient })),
            Run(100, "--mapping", Hex(Mapping with { L2ChainId = 1 })),
            Run(100, "--mapping", Hex(Mapping with { Active = false })),
            Run(100, "--mapping", Convert.ToHexString(invalidFlag)),
            Run(100, "--mapping", new string('z', 100)),
            Run(100, "--mapping", "0xff"),
            Run(100, "--mapping"),
            Run(100, "--mapping="),
            Run(100, "--maping", Hex(Mapping)),
            Run(100, "--mapping", Hex(Mapping), "--mapping=" + Hex(Mapping)),
            Run(100, "--amount=200"),
            Run(100, "--mapping", "--amount"),
            Run(((BigInteger.One << 128) + 1) * 100, "--mapping", Hex(Mapping)),
            Run(AssetAmount.MaxL1Deposit + 1),
        })
        {
            Assert.AreEqual(1, result.Exit, result.Output);
            Assert.AreEqual(string.Empty, result.Output);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error));
        }
    }

    [TestMethod]
    public void Deposit_LargestPossibleL1AmountAcceptedWithMatchingPrecision()
    {
        var result = Run(AssetAmount.MaxL1Deposit, "--mapping", Hex(Mapping with { L1Decimals = 18, L2Decimals = 0 }));
        Assert.AreEqual(0, result.Exit, result.Error);
        StringAssert.Contains(result.Output, (BigInteger.One << 128).ToString());
    }
}
