using System;
using System.Threading.Tasks;
using Neo.Stack.Cli.Commands;

namespace Neo.Stack.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var shutdown = OperatorShutdown.Create();
        if (args.Length == 0)
        {
            PrintHelp();
            return 1;
        }

        var subcommand = args[0];
        var rest = args[1..];
        if (HasHelpFlag(rest))
            return PrintHelp();
        // Top-level try/catch matches neo-hub-deploy's pattern. Without it, a
        // FormatException from int.Parse, an IOException from Directory.CreateDirectory,
        // or any subcommand-thrown InvalidDataException leaks as a raw stack trace —
        // unhelpful for an operator running from a terminal.
        try
        {
            return subcommand switch
            {
                "create-chain" => CreateChainCommand.Run(rest),
                "init-l2" => InitL2Command.Run(rest),
                "bootstrap-genesis" => BootstrapGenesisCommand.Run(rest),
                "register-chain" => await RegisterChainCommand.RunAsync(rest, cancellationToken: shutdown.Token),
                "deploy-bridge-adapter" => await DeployBridgeAdapterCommand.RunAsync(rest, cancellationToken: shutdown.Token),
                "start-sequencer" => await StartSequencerCommand.RunAsync(rest, cancellationToken: shutdown.Token),
                "start-batcher" => await StartBatcherCommand.RunAsync(rest, cancellationToken: shutdown.Token),
                "start-prover" => await StartProverCommand.RunAsync(rest, cancellationToken: shutdown.Token),
                "submit-batch" => await SubmitBatchCommand.RunAsync(rest, cancellationToken: shutdown.Token),
                "validate" => ValidateChainConfigCommand.Run(rest),
                "scaffold-executor" => ScaffoldExecutorCommand.Run(rest),
                "new-l2" => NewL2Command.Run(rest),
                "list-templates" => ListTemplatesCommand.Run(rest),
                "rocksdb-backup" => RocksdbBackupCommand.Run(rest),
                "rocksdb-restore" => RocksdbRestoreCommand.Run(rest),
                "--help" or "-h" or "help" => PrintHelp(),
                _ => Unknown(subcommand),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static bool HasHelpFlag(string[] args)
    {
        foreach (var a in args)
        {
            if (a == "--") break;
            if (a is "--help" or "-h") return true;
        }
        return false;
    }

    private static int Unknown(string subcommand)
    {
        Console.Error.WriteLine($"Unknown subcommand: {subcommand}");
        PrintHelp();
        return 1;
    }

    private static int PrintHelp()
    {
        Console.WriteLine("""
            neo-stack — launch framework CLI for Neo Elastic Network L2 chains

            Usage:
              neo-stack <subcommand> [options]

            Subcommands:
              create-chain          Generate chain.config.json from a template (11 templates; default: rollup)
              init-l2               Initialize an L2 node working directory
                                    (optional --from-deploy-report installs L1 plugin configs)
              bootstrap-genesis     Bootstrap NeoVM + SP1 genesis state and write genesis-manifest.json
              register-chain        Validate or sign+broadcast NeoHub.RollupHub registration
                                    (supports --from-deploy-report; auto-uses genesis-manifest.json)
              deploy-bridge-adapter Configure canonical asset mappings on L1 and L2
              start-sequencer       Start the L2 sequencer (dBFT committee)
              start-batcher         Start the batcher
              start-prover          Start the SP1 prover for proofType=Zk
              submit-batch          Inspect or sign+broadcast a sealed batch to NeoHub
              validate              Sanity-check a chain.config.json (enum names, required fields)
              scaffold-executor     Generate a starter custom-ITransactionExecutor project
              new-l2                Composite: create-chain + init-l2 + scaffold-executor --with-tests
              list-templates        Print the available chain-config templates + use-case descriptions
              rocksdb-backup        Create compressed snapshot backup of RocksDB data directory
              rocksdb-restore       Restore RocksDB data from a compressed snapshot archive
              help                  Show this message

            Chain setup:
              neo-stack new-l2 --name MyChain --chain-id 1099 --template rollup --output ./my-l2
              neo-stack validate ./my-l2/chain.config.json
              neo-stack bootstrap-genesis --chain-id 1099 --output ./my-l2
              create-chain preserves existing configurations. To initialize an existing chain,
              use init-l2 with the same chain ID and directory. If supplied, --da must match daMode.
              bootstrap-genesis --force verifies a recorded genesis. Without a manifest it
              checkpoints any prior RocksDB data before replacing it with genesis.
              Use --ephemeral only for a preview without durable state.
              --from-deploy-report verifies existing JSON and installs only missing files.
              If settings differ, import in a fresh directory to compare them.
              register-chain --dry-run previews a report without installing files.
              Dry-run reports are for register-chain previews only. They cannot be broadcast.

            Offline RocksDB maintenance (stop all users of the database first):
              neo-stack rocksdb-backup --database-dir ./my-l2/data/state --backup-dir ./backups
              neo-stack rocksdb-restore --snapshot-file <archive.zip> --database-dir ./recovered/data/state
              For <node>/rocksdb, use --node-data-dir <node> on backup or --target-dir <node> on restore.
              --retention-days only records metadata. Each backup covers one RocksDB store.
              Restore checks the adjacent .sha256 file when present. Use --expected-sha256 <hex>
              to verify against a digest saved separately.

            Signed L1 execution:
              Add --broadcast --rpc <url> --expected-network <magic> and set
              NEO_N4_OPERATOR_WIF (or select another variable with --wif-env).
              Optional --witness-scope CalledByEntry|Global (default CalledByEntry).
              Use Global for SharedBridge.Deposit and ForcedInclusion fee transfers
              (nested NEP-17). Production adapters use --signer-command with
              --signer-account, --signer-verification-script, and
              --signer-placeholder-invocation-script.
              deploy-bridge-adapter --chain-id <id> [--side l1|l2|both] lists platform IDs.
              Preview one mapping with --l1-asset <hash> --l2-asset <hash> --asset-type <name>
              --l1-decimals <n> --l2-decimals <n> [--dry-run]. Broadcast requires
              --bridge <SharedBridge> --l1-rpc <url> --l1-expected-network <magic> for L1,
              --l2-rpc <url> --l2-expected-network <magic> for L2, and corresponding
              --l1-* or --l2-* signer options. L2 configuration requires both --l2-owner
              and --l2-system-account. Both sides preflight first, then confirm separately.
              submit-batch --file <path> [--dry-run] inspects a commitment offline.
              Use --public-inputs <384-byte V2 file> to check all inputs, or supply
              --l1-message-hash and --block-context-hash with an optional
              --forced-inclusion-count (defaults to zero). Zk submits
              and finalizes together. Multisig requires --atomic-finalize for the
              same behavior. RollupHub rejects Optimistic proofs.

            Operator processes:
              init-l2 accepts --node-config and --batcher-node-config and installs
              each reviewed config as config.json in its isolated deployment root.
              start-sequencer/start-batcher require --neo-cli <reviewed Neo.CLI path>
              (or NEO_N4_NEO_CLI); start-prover requires --prover <prove-batch path>
              (or NEO_N4_PROVE_BATCH). Add --dry-run to validate and print the exact
              argument-vector launch without starting a child process. Neo.CLI config
              and storage overrides are rejected; only --verbose may follow `--`.

            See doc.md §14.2 for the full design.
            """);
        return 0;
    }
}
