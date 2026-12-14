using System;
using System.Threading.Tasks;
using Neo.Stack.Cli.Commands;

namespace Neo.Stack.Cli;

internal static class Program
{
    /// <summary>
    /// Per-subcommand option listings. <c>neo-stack &lt;subcommand&gt; --help</c> prints the
    /// matching entry instead of the global manual, so an operator can see exactly which
    /// options a command accepts. Options are transcribed from each command's parser;
    /// <c>UT_Program_SubcommandHelp</c> asserts every listed option is actually parsed and
    /// that every subcommand has an entry.
    /// </summary>
    private static readonly Dictionary<string, string> SubcommandHelp = new(StringComparer.Ordinal)
    {
        ["create-chain"] = """
            neo-stack create-chain — generate chain.config.json from a template

            Usage:
              neo-stack create-chain [--template <name>] [--chain-id <id>] [--output <dir>] [--vm <profile>]

            Options:
              --template <name>   Chain template (default: rollup). Run 'neo-stack list-templates' for all 11.
              --chain-id <id>     Chain ID to write into the config.
              --output <dir>      Output directory (alias: --path).
              --vm <profile>      Execution profile recorded in the config.

            Notes:
              Preserves an existing chain.config.json rather than overwriting it.
              See doc.md §14.2.
            """,
        ["list-templates"] = """
            neo-stack list-templates — print the available chain-config templates

            Usage:
              neo-stack list-templates [--template <name>]

            Options:
              --template <name>   Show the full use-case description for one template.

            Notes:
              Four general-purpose templates (rollup, zk-rollup, validium, sidechain) plus
              seven Neo-official specialized chains (dex, gaming, defi, social, nft, payment,
              enterprise). See doc.md §6 and §16.2.
            """,
        ["init-l2"] = """
            neo-stack init-l2 — initialize an L2 node working directory

            Usage:
              neo-stack init-l2 --chain-id <id> --output <dir> [--da <mode>]
                                 [--node-config <path>] [--batcher-node-config <path>]
                                 [--from-deploy-report <path>]

            Options:
              --chain-id <id>                  Chain ID (must match the chain config).
              --output <dir>                   Working directory to initialize (alias: --path).
              --da <mode>                      Data-availability mode; must match daMode when supplied.
              --node-config <path>             Reviewed Neo.CLI config installed as config.json.
              --batcher-node-config <path>     Reviewed batcher config installed in its own root.
              --from-deploy-report <path>      Verify existing JSON and install only missing files.

            Notes:
              To initialize an existing chain, reuse the same chain ID and directory.
              See doc.md §14.2.
            """,
        ["bootstrap-genesis"] = """
            neo-stack bootstrap-genesis — bootstrap NeoVM + SP1 genesis state

            Usage:
              neo-stack bootstrap-genesis --chain-id <id> --output <dir> [--force] [--ephemeral]

            Options:
              --chain-id <id>   Chain ID.
              --output <dir>    Chain directory (alias: --path).
              --force           Verify a recorded genesis and replace state with it.
              --ephemeral       Preview without durable state.

            Notes:
              Without a manifest, --force checkpoints prior RocksDB data before replacing it.
              See doc.md §14.2.
            """,
        ["validate"] = """
            neo-stack validate — sanity-check a chain.config.json

            Usage:
              neo-stack validate <path-to-chain.config.json>

            Notes:
              Checks enum names and required fields. Takes a positional path, not --output.
              See doc.md §14.2.
            """,
        ["scaffold-executor"] = """
            neo-stack scaffold-executor — generate a starter custom-ITransactionExecutor project

            Usage:
              neo-stack scaffold-executor --name <name> --chain-id <id> --output <dir> [--with-tests]

            Options:
              --name <name>      Project name.
              --chain-id <id>    Chain ID the executor targets.
              --output <dir>     Output directory (alias: --path).
              --with-tests       Also generate a test project.

            See doc.md §3 / §7.1.
            """,
        ["new-l2"] = """
            neo-stack new-l2 — create-chain + init-l2 + scaffold-executor --with-tests

            Usage:
              neo-stack new-l2 --name <name> --chain-id <id> --output <dir>
                               [--template <name>] [--da <mode>] [--vm <profile>] [--with-tests]

            Options:
              --name <name>        Chain name.
              --chain-id <id>      Chain ID.
              --output <dir>       Output directory (alias: --path).
              --template <name>    Chain template (default: rollup).
              --da <mode>          Data-availability mode.
              --vm <profile>       Execution profile.
              --with-tests         Include the generated executor test project.

            See doc.md §14.2.
            """,
        ["register-chain"] = """
            neo-stack register-chain — validate or broadcast NeoHub.RollupHub registration

            Usage:
              neo-stack register-chain --chain-id <id> --output <dir> [--dry-run] [--broadcast]
                                       [--rpc <url>] [--expected-network <magic>]
                                       [--from-deploy-report <path>] [--genesis-manifest <path>]
                                       [--genesis-state-root <hex>] [--chain-registry <hash>]
                                       [--rollup-hub <hash>] [--settlement-manager <hash>]
                                       [--verifier <hash>] [--operator <hash>] [--message <text>]
                                       [--allow-insecure-http] [signer options]

            Options:
              --chain-id <id>              Chain ID to register.
              --output <dir>               Chain directory (alias: --path).
              --dry-run                    Preview the operator plan without touching the chain.
              --broadcast                  Sign and submit (requires RPC, network and a signer).
              --rpc <url>                  L1 RPC endpoint.
              --expected-network <magic>   Expected L1 network magic; a mismatch fails closed.
              --from-deploy-report <path>  Import a recorded deployment report.
              --genesis-manifest <path>    Genesis manifest to read (auto-detected when omitted).
              --genesis-state-root <hex>   Genesis state root override.
              --chain-registry <hash>      NeoHub.ChainRegistry contract hash.
              --rollup-hub <hash>          NeoHub.RollupHub contract hash.
              --settlement-manager <hash>  Settlement manager contract hash.
              --verifier <hash>            Proof verifier contract hash.
              --operator <hash>            Operator account hash.
              --message <text>             Signed message text.
              --allow-insecure-http        Permit a plain-HTTP RPC endpoint.

            Notes:
              Without --broadcast this prints a structured operator plan only; a dry-run report
              cannot be broadcast. See doc.md §3.2.
            """,
        ["deploy-bridge-adapter"] = """
            neo-stack deploy-bridge-adapter — configure canonical asset mappings

            Usage:
              neo-stack deploy-bridge-adapter --chain-id <id> [--side l1|l2|both]
                                              [--l1-asset <hash>] [--l2-asset <hash>]
                                              [--asset-type <name>] [--l1-decimals <n>]
                                              [--l2-decimals <n>] [--dry-run] [--broadcast]
                                              [--bridge <hash>] [--l1-rpc <url>]
                                              [--l1-expected-network <magic>] [--l2-rpc <url>]
                                              [--l2-expected-network <magic>] [signer options]

            Options:
              --chain-id <id>                Chain ID.
              --side l1|l2|both              Which side to configure (default: both).
              --l1-asset <hash>              L1 asset hash for a single mapping preview.
              --l2-asset <hash>              L2 asset hash for a single mapping preview.
              --asset-type <name>            Asset type name for the preview.
              --l1-decimals <n>              L1 decimals.
              --l2-decimals <n>              L2 decimals.
              --dry-run                      Preview without broadcasting.
              --broadcast                    Sign and submit.
              --bridge <hash>                NeoHub.SharedBridge contract hash (L1 broadcast).
              --l1-rpc <url>                 L1 RPC endpoint.
              --l1-expected-network <magic>  Expected L1 network magic.
              --l2-rpc <url>                 L2 RPC endpoint.
              --l2-expected-network <magic>  Expected L2 network magic.
              --l2-owner <hash>              L2 owner account (required for L2 configuration).
              --l2-system-account <hash>     L2 system account (required for L2 configuration).

            Notes:
              With only --chain-id and --side this lists platform asset IDs. Both sides preflight
              first, then confirm separately. See doc.md §11.
            """,
        ["start-sequencer"] = """
            neo-stack start-sequencer — start the L2 sequencer (dBFT committee)

            Usage:
              neo-stack start-sequencer --chain-id <id> --output <dir> --neo-cli <path>
                                         [--node-config <path>] [--data-dir <dir>] [--dry-run]
                                         [--sync-committee] [--sync-only] [--broadcast]
                                         [--expected-network <magic>]
                                         [--committee-activation-timeout-seconds <n>]
                                         [--shutdown-grace-seconds <n>] [signer options]
                                         [-- --verbose <level>]

            Options:
              --chain-id <id>                            Chain ID.
              --output <dir>                             Chain directory (alias: --path).
              --neo-cli <path>                           Reviewed Neo.CLI path (or NEO_N4_NEO_CLI).
              --node-config <path>                       Reviewed Neo.CLI config to install.
              --data-dir <dir>                           Node data directory.
              --dry-run                                  Validate and print the exact launch vector.
              --sync-committee                           Sync the committee before starting.
              --sync-only                                Sync the committee and exit.
              --broadcast                                Sign and submit the committee update.
              --expected-network <magic>                 Must equal node ProtocolConfiguration.Network.
              --committee-activation-timeout-seconds <n> Committee activation timeout.
              --shutdown-grace-seconds <n>               Grace period before a forced child stop.

            Notes:
              Verbose logging reaches Neo.CLI only through the forwarded tail, written as
              `-- --verbose <Verbose|Debug|Information|Warning|Error|Fatal>`. Every other
              Neo.CLI override (config, wallet, storage, plugin download, background,
              verification) is rejected. An unrecognised, duplicated or value-less option before
              the separator fails closed with exit 7 instead of being ignored, so a typo in the
              dry-run flag cannot start a node. Committee sync signs through the shared signer
              options documented by `neo-stack --help`.
              See doc.md §7.1.
            """,
        ["start-batcher"] = """
            neo-stack start-batcher — start the batcher

            Usage:
              neo-stack start-batcher --chain-id <id> --output <dir> --neo-cli <path>
                                      [--node-config <path>] [--data-dir <dir>] [--dry-run]
                                      [--expected-network <magic>]
                                      [--shutdown-grace-seconds <n>]
                                      [-- --verbose <level>]

            Options:
              --chain-id <id>                Chain ID.
              --output <dir>                 Chain directory (alias: --path).
              --neo-cli <path>               Reviewed Neo.CLI path (or NEO_N4_NEO_CLI).
              --node-config <path>           Reviewed Neo.CLI config to install.
              --data-dir <dir>               Node data directory.
              --dry-run                      Validate and print the exact launch vector.
              --expected-network <magic>     Must equal node ProtocolConfiguration.Network.
              --shutdown-grace-seconds <n>   Grace period before a forced child stop.

            Notes:
              Committee synchronization is a sequencer-only operation and is rejected here.
              Verbose logging reaches Neo.CLI only through the forwarded tail, written as
              `-- --verbose <Verbose|Debug|Information|Warning|Error|Fatal>`. Every other
              Neo.CLI override (config, wallet, storage, plugin download, background,
              verification) is rejected. An unrecognised, duplicated or value-less option before
              the separator fails closed with exit 7 instead of being ignored, so a typo in the
              dry-run flag cannot start a node.
              See doc.md §7.2.
            """,
        ["start-prover"] = """
            neo-stack start-prover — start the SP1 prover for proofType=Zk

            Usage:
              neo-stack start-prover --chain-id <id> --output <dir> --prover <path>
                                     [--watch <dir>] [--archive <dir>]
                                     [--poll-secs <1..3600>]
                                     [--prove-timeout-secs <0..86400>]
                                     [--dry-run] [--shutdown-grace-seconds <n>]
                                     [-- <forwarded prover options>]

            Options:
              --chain-id <id>                Chain ID.
              --output <dir>                 Chain directory (alias: --path).
              --prover <path>                prove-batch binary (or NEO_N4_PROVE_BATCH).
              --watch <dir>                  Queue directory the prover watches.
              --archive <dir>                Archive directory for processed batches.
              --poll-secs <n>                Queue poll interval (1..3600).
              --prove-timeout-secs <n>       Per-proof wall-clock deadline (0..86400);
                                             0 keeps in-process proving with no deadline.
              --dry-run                      Validate and print the exact launch vector.
              --shutdown-grace-seconds <n>   Grace period before a forced child stop.

            `--poll-secs` and `--prove-timeout-secs` are accepted either directly or after `--`;
            giving one in both places is an error. Nothing else may be forwarded: the daemon owns
            the queue and archive directories, so an unrecognised option before `--` and any other
            token after it are both rejected instead of silently ignored.

            See doc.md §7.5 and §8.
            """,
        ["submit-batch"] = """
            neo-stack submit-batch — inspect or broadcast a sealed batch to NeoHub

            Usage:
              neo-stack submit-batch --file <path> [--chain-id <id>] [--dry-run] [--broadcast]
                                     [--rpc <url>] [--expected-network <magic>]
                                     [--public-inputs <384-byte V2 file>]
                                     [--l1-message-hash <hex>] [--block-context-hash <hex>]
                                     [--forced-inclusion-count <n>] [--atomic-finalize]
                                     [--allow-insecure-http] [signer options]

            Options:
              --file <path>                   Sealed commitment file.
              --chain-id <id>                 Chain ID.
              --dry-run                       Inspect the commitment offline.
              --broadcast                     Sign and submit.
              --rpc <url>                     L1 RPC endpoint.
              --expected-network <magic>      Expected L1 network magic.
              --public-inputs <file>          Canonical 384-byte V2 public-inputs file.
              --l1-message-hash <hex>         L1 message hash (when not using --public-inputs).
              --block-context-hash <hex>      Block context hash (when not using --public-inputs).
              --forced-inclusion-count <n>    Forced-inclusion count (defaults to zero).
              --atomic-finalize               Multisig: submit and finalize together.
              --allow-insecure-http           Permit a plain-HTTP RPC endpoint.

            Notes:
              Zk submits and finalizes together. RollupHub rejects Optimistic proofs.
              See doc.md §8.
            """,
        ["rocksdb-backup"] = """
            neo-stack rocksdb-backup — create a compressed RocksDB snapshot backup

            Usage:
              neo-stack rocksdb-backup (--database-dir <dir> | --node-data-dir <node>)
                                        --backup-dir <dir> [--retention-days <n>]

            Options:
              --database-dir <dir>     RocksDB store directory to snapshot.
              --node-data-dir <node>   Node directory; backs up its 'rocksdb' store.
              --backup-dir <dir>       Directory that receives the archive.
              --retention-days <n>     Records retention metadata only; nothing is deleted.

            Notes:
              Stop every user of the database first. Each backup covers one RocksDB store.
              See doc.md §14.2.
            """,
        ["rocksdb-restore"] = """
            neo-stack rocksdb-restore — restore RocksDB data from a snapshot archive

            Usage:
              neo-stack rocksdb-restore --snapshot-file <archive.zip>
                                         (--database-dir <dir> | --target-dir <node>)
                                         [--expected-sha256 <hex>]

            Options:
              --snapshot-file <archive.zip>  Archive produced by rocksdb-backup.
              --database-dir <dir>           Destination RocksDB store directory.
              --target-dir <node>            Node directory; restores into its 'rocksdb' store.
              --expected-sha256 <hex>        Verify against a digest saved separately.

            Notes:
              Stop every user of the database first. The adjacent .sha256 file is checked when
              present. See doc.md §14.2.
            """,
    };

    public static async Task<int> Main(string[] args)
    {
        using var shutdown = OperatorShutdown.Create();
        if (args.Length == 0)
        {
            PrintHelp(null);
            return 1;
        }

        var subcommand = args[0];
        var rest = args[1..];
        if (HasHelpFlag(rest))
            return PrintHelp(subcommand);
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
                "--help" or "-h" or "help" => PrintHelp(rest.Length > 0 ? rest[0] : null),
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
        PrintHelp(null);
        return 1;
    }

    private static int PrintHelp(string? subcommand)
    {
        if (subcommand is not null && SubcommandHelp.TryGetValue(subcommand, out var detail))
        {
            Console.WriteLine(detail);
            return 0;
        }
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
