using System;
using System.Threading.Tasks;
using Neo.L2.Bridge.Cli.Commands;

namespace Neo.L2.Bridge.Cli;

/// <summary>
/// <c>neo-bridge</c> — production bridge tool for Neo Elastic Network operators.
/// </summary>
/// <remarks>
/// See doc.md §11, §14.1 and §15.3.
/// <list type="bullet">
///   <item><c>deposit</c> — emit canonical <c>SharedBridge.Deposit</c> invocation script (hex).</item>
///   <item><c>withdraw</c> — emit canonical <c>SharedBridge.FinalizeWithdrawalWithProof</c>
///         invocation script, fetching the per-leaf Merkle proof from the L2 RPC endpoint.</item>
///   <item><c>query-deposit</c> — query L2-side deposit consumption status via the SDK.</item>
///   <item><c>audit-withdrawal</c> — fetch + off-chain-verify a withdrawal Merkle proof
///         against a batch's withdrawal root.</item>
/// </list>
/// <para>
/// The operator reviews the invocation in a wallet. This CLI never signs or broadcasts.
/// </para>
/// </remarks>
public static class Program
{
    /// <summary>Process-entry. Returns a process exit code: 0 on success, non-zero
    /// on usage error / failure. See class remarks for subcommand listing.</summary>
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args is ["--help" or "-h" or "help"])
        {
            PrintUsage();
            return 0;
        }
        if (args is [_, "--help" or "-h"] or ["help", _])
        {
            var command = args[0] == "help" ? args[1] : args[0];
            if (command is not ("deposit" or "withdraw" or "query-deposit" or "audit-withdrawal"))
                return UsageError($"unknown subcommand '{command}'");
            PrintUsage(command);
            return 0;
        }

        var sub = args[0];
        var rest = args[1..];
        try
        {
            return sub switch
            {
                "deposit" => DepositCommand.Run(rest),
                "withdraw" => await WithdrawCommand.RunAsync(rest),
                "query-deposit" => await QueryDepositCommand.RunAsync(rest),
                "audit-withdrawal" => await AuditWithdrawalCommand.RunAsync(rest),
                _ => UsageError($"unknown subcommand '{sub}'"),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"❌ {ex.GetType().Name}: {ex.Message}");
            return 3;
        }
    }

    internal static void PrintScript(ReadOnlySpan<byte> script)
    {
        Console.WriteLine($"# script bytes  = {script.Length}");
        Console.WriteLine();
        Console.WriteLine("script (hex, copy-paste into wallet):");
        Console.WriteLine(Convert.ToHexStringLower(script));
    }

    internal static int UsageError(string message)
    {
        Console.Error.WriteLine($"❌ {message}");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage(string? command = null)
    {
        Console.WriteLine($"Usage: neo-bridge {command ?? "<subcommand>"} [options]");
        if (command is null)
        {
            Console.WriteLine("  deposit               Build an unsigned SharedBridge deposit script.");
            Console.WriteLine("  withdraw              Verify a finalized withdrawal and build its L1 claim script.");
            Console.WriteLine("  query-deposit         Check whether an L2 consumed a deposit.");
            Console.WriteLine("  audit-withdrawal      Inspect a proof and optionally verify inclusion.");
            Console.WriteLine("Use neo-bridge <subcommand> --help for a single command.");
        }

        if (command is null or "deposit")
        {
            Console.WriteLine();
            Console.WriteLine("Deposit options");
            Console.WriteLine("  --bridge <hash>           L1 SharedBridge contract hash (UInt160).");
            Console.WriteLine("  --asset <hash>            L1 NEP-17 asset (UInt160).");
            Console.WriteLine("  --amount <N>              Amount in L1 smallest units.");
            Console.WriteLine("  --target-chain <id>       Destination L2 chain ID.");
            Console.WriteLine("  --recipient <hash>        L2 recipient (UInt160).");
            Console.WriteLine("  --mapping <hex>           Optional 50-byte SharedBridge mapping for offline checks.");
            Console.WriteLine("                            Use getMapping or the neo-stack deploy-bridge-adapter preview.");
        }

        if (command is null or "withdraw")
        {
            Console.WriteLine();
            Console.WriteLine("Withdrawal options");
            Console.WriteLine("  --bridge <hash>           L1 SharedBridge contract hash (UInt160).");
            Console.WriteLine("  --chain-id <id>           Source L2 chain ID.");
            Console.WriteLine("  --batch <N>               Finalized batch containing the withdrawal.");
            Console.WriteLine("  --emitting-contract <h>   L2 contract that emitted the withdrawal (UInt160).");
            Console.WriteLine("  --l2-sender <hash>        L2 address that initiated the withdrawal (UInt160).");
            Console.WriteLine("  --l2-asset <hash>         L2 asset being withdrawn (UInt160).");
            Console.WriteLine("  --withdrawal-nonce <N>    Per-sender L2 withdrawal nonce.");
            Console.WriteLine("  --asset <hash>            L1 payout asset (UInt160).");
            Console.WriteLine("  --recipient <hash>        L1 recipient (UInt160).");
            Console.WriteLine("  --amount <N>              Payout in L1 smallest units from the withdrawal record.");
            Console.WriteLine("  --proof-endpoint <url>    L2 RPC endpoint for batch status, commitment and proof.");
            Console.WriteLine("  --leaf <hash>             Optional expected withdrawal leaf hash (UInt256).");
            Console.WriteLine("  --leaf-index <N>          Optional expected index. Defaults to the verified proof index.");
            Console.WriteLine("  --withdrawal-root <hash>  Optional expected root from the finalized L1 commitment.");
            Console.WriteLine("  --l1-rpc <url>            Optional N3 endpoint for unsigned withdrawal simulation.");
            Console.WriteLine("  --l1-expected-network <N> Required network magic when using --l1-rpc.");
        }

        if (command is null or "query-deposit")
        {
            Console.WriteLine();
            Console.WriteLine("Deposit status options");
            Console.WriteLine("  --endpoint <url>          Destination L2 RPC endpoint.");
            Console.WriteLine("  --chain-id <id>           Destination L2 chain ID.");
            Console.WriteLine("  --source-chain <id>       Source chain ID (0 for L1).");
            Console.WriteLine("  --nonce <N>               Deposit nonce returned by SharedBridge.");
        }

        if (command is null or "audit-withdrawal")
        {
            Console.WriteLine();
            Console.WriteLine("Withdrawal audit options");
            Console.WriteLine("  --endpoint <url>          Source L2 RPC endpoint.");
            Console.WriteLine("  --chain-id <id>           Source L2 chain ID.");
            Console.WriteLine("  --leaf <hash>             Withdrawal leaf hash (UInt256).");
            Console.WriteLine("  --batch <N>               Optional batch for inclusion and status checks.");
            Console.WriteLine("  --withdrawal-root <hash>  Optional independent root for inclusion checks.");
            Console.WriteLine("  Without a batch or root, audit checks only the proof structure.");
        }

        Console.WriteLine();
        Console.WriteLine("No signing or broadcasting. Exit codes are 0 for success, 1 for invalid arguments,");
        Console.WriteLine("2 for unavailable or inconsistent evidence and 3 for RPC or simulation failure.");
    }
}
