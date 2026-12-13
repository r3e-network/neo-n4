using System;
using System.IO;
using System.Numerics;
using Neo;

namespace Neo.L2.Bridge.Cli.Commands;

/// <summary>
/// <c>neo-bridge deposit</c> — emits the canonical <c>SharedBridge.Deposit</c> invocation
/// script as hex for review in a wallet that supports invocation scripts.
/// </summary>
internal static class DepositCommand
{
    public static int Run(string[] args)
    {
        if (!Args.ValidateValueOptions(args, "--bridge", "--asset", "--amount", "--target-chain", "--recipient", "--mapping"))
            return 1;
        var bridge = Args.RequireUInt160(args, "--bridge");
        var asset = Args.RequireUInt160(args, "--asset");
        var amount = Args.RequireBigInteger(args, "--amount");
        var targetChain = Args.RequireUInt(args, "--target-chain");
        var recipient = Args.RequireUInt160(args, "--recipient");
        if (bridge is null || asset is null || amount is null || targetChain is null || recipient is null)
            return 1;

        var rawMapping = Args.Get(args, "--mapping");
        AssetMapping? mapping = null;
        BigInteger l2Amount = default;
        byte[] script;
        try
        {
            if (rawMapping is not null)
            {
                mapping = DecodeMapping(rawMapping);
                if (mapping.L1Asset != asset || mapping.L2ChainId != targetChain.Value)
                    throw new ArgumentException("--mapping must match --asset and --target-chain.");
                if (!mapping.Active)
                    throw new ArgumentException("The supplied asset mapping is inactive.");
                l2Amount = AssetAmount.ToL2BridgeAmount(amount.Value, mapping.L1Decimals, mapping.L2Decimals);
            }
            script = InvocationBuilder.BuildDeposit(bridge, asset, amount.Value, targetChain.Value, recipient);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or FormatException)
        {
            Console.Error.WriteLine($"❌ {ex.Message}");
            return 1;
        }

        Console.WriteLine($"# canonical SharedBridge.Deposit invocation");
        Console.WriteLine($"#   bridge      = {bridge}");
        Console.WriteLine($"#   asset       = {asset}");
        Console.WriteLine($"#   amount      = {amount}");
        Console.WriteLine($"#   targetChain = {targetChain}");
        Console.WriteLine($"#   l2Recipient = {recipient}");
        if (mapping is null)
            Console.WriteLine("# Supply --mapping to check precision and the L2 mint limit offline.");
        else
        {
            Console.WriteLine($"#   L2 asset    = {mapping.L2Asset}");
            Console.WriteLine($"#   L2 amount   = {l2Amount} smallest units ({mapping.L2Decimals} decimals)");
            Console.WriteLine("# Offline estimate from --mapping. Confirm the current mapping on both chains before signing.");
        }
        Console.WriteLine("# Review the decoded call in your L1 wallet. The transaction sender is the depositor.");
        Console.WriteLine($"# Check that the signer scope covers SharedBridge {bridge} and the asset {asset}.");
        Console.WriteLine("# After execution, use the deposit nonce with neo-bridge query-deposit.");
        Program.PrintScript(script);
        return 0;
    }

    private static AssetMapping DecodeMapping(string input)
    {
        var hex = input.AsSpan();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        if (hex.Length != AssetMappingSerializer.EncodedSize * 2)
            throw new FormatException("--mapping requires a 50-byte hexadecimal SharedBridge mapping.");
        return AssetMappingSerializer.Decode(Convert.FromHexString(hex));
    }
}
