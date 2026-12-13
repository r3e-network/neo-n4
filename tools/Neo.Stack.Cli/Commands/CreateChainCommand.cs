using System;
using System.IO;
using System.Text.Json;
using Neo.L2;

namespace Neo.Stack.Cli.Commands;

/// <summary>
/// <c>create-chain</c> — generate a working directory with config files for a new L2 chain.
/// The <c>--template</c> flag picks a starting point (rollup / zk-rollup / validium /
/// sidechain) that drives chainMode + daMode + proofType + security label defaults
/// (doc.md §6 + §16.2). Operators can edit <c>chain.config.json</c> after creation to
/// tweak any field.
/// </summary>
internal static class CreateChainCommand
{
    public static int Run(string[] args)
    {
        if (!ArgUtil.ValidateOptions(args, ["--chain-id", "--template", "--vm", "--output", "--path"]))
            return 1;
        var templateName = ArgUtil.Get(args, "--template", "rollup");
        if (!TemplateCatalog.IsKnown(templateName))
        {
            Console.Error.WriteLine($"Unknown --template '{templateName}'. Valid templates: {TemplateCatalog.ValidNames}");
            return 1;
        }
        var vm = ArgUtil.Get(args, "--vm", L2ExecutionVms.NeoVm2RiscV);
        if (!L2ExecutionVms.IsKnown(vm))
        {
            Console.Error.WriteLine(
                $"Unknown --vm '{vm}'. Valid VMs: {L2ExecutionVms.NeoVm2RiscV}, {L2ExecutionVms.RiscV2}, {L2ExecutionVms.LegacyNeoVm}");
            return 1;
        }
        var rawChainId = ArgUtil.Get(args, "--chain-id", "1001");
        if (!uint.TryParse(rawChainId, out var parsedChainId))
        {
            Console.Error.WriteLine($"--chain-id must be a non-negative integer, got '{rawChainId}'");
            return 1;
        }
        // Reuse the shared validator so a typo like --chain-id 0 is rejected at CLI
        // entry instead of becoming a working chain that misroutes L2→L2 messages as
        // L2→L1 (ChainId 0 is the L1 sentinel — see L2Outbox.L1ChainId).
        var chainId = Neo.L2.ChainIdValidator.ValidateL2(parsedChainId, "--chain-id");
        // Accept either --output or --path; init-l2 / register-chain / start-* use
        // --path, so a script that strings the subcommands together can reuse one flag.
        var pathFlag = ArgUtil.Get(args, "--path", "");
        var output = pathFlag.Length > 0
            ? pathFlag
            : ArgUtil.Get(args, "--output", $"./chain-{chainId}");

        var t = TemplateCatalog.Resolve(templateName);
        Directory.CreateDirectory(output);
        var configPath = Path.Combine(output, "chain.config.json");
        var payload = new
        {
            chainId,
            template = templateName,
            vm,
            chainMode = t.ChainMode,
            daMode = t.DaMode,
            proofType = t.ProofType,
            securityLevel = t.SecurityLevel,
            sequencerModel = t.SequencerModel,
            exitModel = t.ExitModel,
            gatewayEnabled = t.GatewayEnabled,
            permissionlessExit = t.PermissionlessExit,
            milestonePerBlockMs = 5000,
            validators = Array.Empty<string>(),
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true })
            + Environment.NewLine;
        if (File.Exists(configPath))
        {
            if (File.ReadAllText(configPath).ReplaceLineEndings() != json.ReplaceLineEndings())
            {
                Console.Error.WriteLine($"Existing configuration differs at '{configPath}'. " +
                    "Use init-l2 for an existing chain or choose a new --output directory.");
                return 1;
            }
            Console.WriteLine($"Configuration already matches: {configPath}");
            PrintNextStep(chainId, output);
            return 0;
        }
        var tmpConfigPath = configPath + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(tmpConfigPath, json);
            File.Move(tmpConfigPath, configPath, overwrite: false);
        }
        finally
        {
            try { if (File.Exists(tmpConfigPath)) File.Delete(tmpConfigPath); } catch { }
        }

        Console.WriteLine($"Created {output}");
        Console.WriteLine($"  template       = {templateName}");
        Console.WriteLine($"  vm             = {vm}");
        Console.WriteLine($"  chainId        = {chainId}");
        Console.WriteLine($"  chainMode      = {t.ChainMode}");
        Console.WriteLine($"  daMode         = {t.DaMode}");
        Console.WriteLine($"  proofType      = {t.ProofType}");
        Console.WriteLine($"  securityLevel  = {t.SecurityLevel}");
        Console.WriteLine($"  sequencerModel = {t.SequencerModel}");
        Console.WriteLine($"  exitModel      = {t.ExitModel}");
        Console.WriteLine($"  gateway        = {(t.GatewayEnabled ? "enabled" : "disabled")}");
        Console.WriteLine($"  exit policy    = {TemplateCatalog.DescribeExitPolicy(t.ExitModel, t.PermissionlessExit)}");
        Console.WriteLine($"  config file    = {configPath}");
        Console.WriteLine();
        Console.WriteLine($"Templates: {TemplateCatalog.ValidNames} (default: {TemplateCatalog.All[0].Name}). Run `neo-stack list-templates` for use-case descriptions.");
        PrintNextStep(chainId, output);
        return 0;
    }

    private static void PrintNextStep(uint chainId, string output) =>
        Console.WriteLine($"Next: `neo-stack init-l2 --chain-id {chainId} --output {ArgUtil.QuotePath(output)}`");
}
