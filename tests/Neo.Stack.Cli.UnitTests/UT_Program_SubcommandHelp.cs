using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Stack.Cli.Commands;

namespace Neo.Stack.Cli.UnitTests;

/// <summary>
/// Pins the per-subcommand help in <c>Program.SubcommandHelp</c>.
/// </summary>
/// <remarks>
/// See doc.md §14.2. The help text is hand-transcribed from each command's parser, so it
/// can drift: a listed option that no parser recognizes misleads the operator, and a
/// subcommand with no entry silently falls back to the global manual. These tests read the
/// command sources and assert the two stay in step.
/// </remarks>
[TestClass]
public class UT_Program_SubcommandHelp
{
    private static readonly string[] DispatchedSubcommands =
    [
        "create-chain", "init-l2", "bootstrap-genesis", "register-chain",
        "deploy-bridge-adapter", "start-sequencer", "start-batcher", "start-prover",
        "submit-batch", "validate", "scaffold-executor", "new-l2", "list-templates",
        "rocksdb-backup", "rocksdb-restore",
    ];

    private static readonly string RepoRoot = LocateRepoRoot();

    [TestMethod]
    public void EveryDispatchedSubcommandHasAHelpEntry()
    {
        var entries = GetHelpEntries();
        foreach (var subcommand in DispatchedSubcommands)
            Assert.IsTrue(
                entries.ContainsKey(subcommand),
                $"'{subcommand}' is dispatched by Program.Main but has no per-subcommand help entry");
    }

    [TestMethod]
    public void NoHelpEntryExistsForAnUndispatchedSubcommand()
    {
        var entries = GetHelpEntries();
        foreach (var key in entries.Keys)
            Assert.IsTrue(
                DispatchedSubcommands.Contains(key, StringComparer.Ordinal),
                $"help entry '{key}' has no matching dispatch case in Program.Main");
    }

    [TestMethod]
    public void EveryListedOptionIsRecognizedByItsCommandParser()
    {
        var entries = GetHelpEntries();
        foreach (var (subcommand, help) in entries)
        {
            var listed = ExtractOptions(help);
            if (listed.Count == 0) continue;

            var sources = CommandSourcesFor(subcommand);
            Assert.IsTrue(
                sources.Count > 0,
                $"no command source found for '{subcommand}' — the help cannot be verified");

            var parsed = sources.SelectMany(RecognizedOptions).ToHashSet(StringComparer.Ordinal);
            foreach (var option in listed)
            {
                // Signing and RPC options are built by Option(prefix, name) as
                // "--{prefix}-{name}" (e.g. --l1-rpc from Option("l1", "rpc")), while
                // the source scan only sees the bare "--rpc". Accept the option itself,
                // its bare tail, or any scanned option that extends it.
                var recognized = parsed.Contains(option)
                    || parsed.Any(p => p.EndsWith(option, StringComparison.Ordinal))
                    || PrefixedTails(option).Any(tail => parsed.Contains(tail));
                Assert.IsTrue(
                    recognized,
                    $"'{subcommand} --help' lists {option} but no parser for '{subcommand}' reads it");
            }
        }
    }

    [TestMethod]
    public void EveryHelpEntryNamesItsSubcommandAndUsage()
    {
        var entries = GetHelpEntries();
        foreach (var (subcommand, help) in entries)
        {
            StringAssert.Contains(help, $"neo-stack {subcommand}");
            StringAssert.Contains(help, "Usage:");
        }
    }

    [TestMethod]
    public void StartProverHelpOnlyAdvertisesOptionsTheCommandReads()
    {
        // EveryListedOptionIsRecognizedByItsCommandParser scans the whole Commands directory, so
        // an option recognized by any command passes it. That is too weak to catch a help entry
        // advertising an option its own command ignores — which `start-prover` actually shipped:
        // `--poll-secs` was listed as a direct option while nothing read it, so the setting was
        // silently dropped. Pin the set the command declares and keep the help inside it.
        var help = GetHelpEntries()["start-prover"];
        var declared = StartProverCommand.DirectProverValueOptions
            .Concat(StartProverCommand.DirectProverSwitchOptions)
            .ToHashSet(StringComparer.Ordinal);

        var listed = ExtractOptions(help);
        Assert.IsTrue(listed.Count > 0, "start-prover help lists no options at all");
        foreach (var option in listed)
            Assert.IsTrue(
                declared.Contains(option),
                $"start-prover --help lists {option}, which the command neither reads nor rejects");
    }

    [TestMethod]
    [DataRow("start-sequencer")]
    [DataRow("start-batcher")]
    public void StartNodeHelpOnlyAdvertisesOptionsTheCommandAccepts(string subcommand)
    {
        // Same defect class as start-prover, and the reason this cannot be left to the
        // directory-wide scan: start-sequencer and start-batcher share StartOperatorCommands.cs,
        // so an option one of them reads satisfies the weak check for the other. Before the
        // commands declared their own option set, `--verbose` was listed as a direct option for
        // both while nothing read it before the separator, and an unrecognised option such as a
        // typo'd `--dry-run` was swallowed — which started a real Neo.CLI child process.
        var help = GetHelpEntries()[subcommand];
        var declared = NodeOperatorCommand.DirectValueOptions
            .Concat(NodeOperatorCommand.DirectSwitchOptions)
            .ToHashSet(StringComparer.Ordinal);

        var listed = ExtractOptions(help);
        Assert.IsTrue(listed.Count > 0, $"{subcommand} help lists no options at all");
        foreach (var option in listed)
            Assert.IsTrue(
                declared.Contains(option),
                $"{subcommand} --help lists {option}, which the command neither reads nor rejects");
    }

    [TestMethod]
    [DataRow("start-sequencer")]
    [DataRow("start-batcher")]
    public void StartNodeHelpDoesNotPresentForwardedOnlyOptionsAsDirect(string subcommand)
    {
        // `--verbose` is forwarded-only: it is rejected before the separator and accepted after
        // it. Listing it among the direct options is what made an operator pass it directly and
        // silently get a node at the default log level.
        var help = GetHelpEntries()[subcommand];
        var declared = NodeOperatorCommand.DirectValueOptions
            .Concat(NodeOperatorCommand.DirectSwitchOptions)
            .ToHashSet(StringComparer.Ordinal);

        Assert.IsFalse(declared.Contains("--verbose"), "--verbose must stay forwarded-only");
        Assert.IsFalse(
            ExtractOptions(help).Contains("--verbose"),
            $"{subcommand} --help must not list --verbose as a direct option");
        StringAssert.Contains(help, "-- --verbose");
    }

    private static Dictionary<string, string> GetHelpEntries()
    {
        var field = typeof(Program).GetField(
            "SubcommandHelp", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.IsNotNull(field, "Program.SubcommandHelp is missing");
        return (Dictionary<string, string>)field.GetValue(null)!;
    }

    private static List<string> ExtractOptions(string help)
    {
        var options = new List<string>();
        foreach (var line in help.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("--", StringComparison.Ordinal)) continue;
            var token = trimmed.Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries)[0];
            options.Add(token);
        }
        return options;
    }

    /// <summary>
    /// Every tail a prefixed option could reduce to: "--l1-rpc" yields "--rpc".
    /// </summary>
    private static IEnumerable<string> PrefixedTails(string option)
    {
        for (var index = option.IndexOf('-', 2); index > 0; index = option.IndexOf('-', index + 1))
            yield return "--" + option[(index + 1)..];
    }

    private static List<string> CommandSourcesFor(string subcommand)
    {
        // Program dispatches into command classes whose files do not always share the
        // subcommand's name (e.g. register-chain lives in OperatorPlanCommands.cs), so
        // scan the whole Commands directory.
        var directory = System.IO.Path.Combine(RepoRoot, "tools", "Neo.Stack.Cli", "Commands");
        if (!System.IO.Directory.Exists(directory)) return [];
        return System.IO.Directory.GetFiles(directory, "*.cs").ToList();
    }

    private static IEnumerable<string> RecognizedOptions(string path)
    {
        var text = System.IO.File.ReadAllText(path);
        // Parsers read options three ways: as a literal ("--l2-owner"), via
        // Option(prefix, "name") which builds "--{prefix}-{name}", and via a declared
        // name array (["rpc", "expected-network", ...]) fed into that same helper.
        foreach (System.Text.RegularExpressions.Match match in
                 System.Text.RegularExpressions.Regex.Matches(text, "\"(--[a-z0-9-]+)\""))
            yield return match.Groups[1].Value;
        foreach (System.Text.RegularExpressions.Match match in
                 System.Text.RegularExpressions.Regex.Matches(
                     text, "Option\\((?:[A-Za-z0-9_.]+)?,?\\s*\"([a-z0-9-]+)\"\\)"))
            yield return "--" + match.Groups[1].Value;
        foreach (System.Text.RegularExpressions.Match match in
                 System.Text.RegularExpressions.Regex.Matches(text, "\"([a-z0-9-]+)\""))
            yield return "--" + match.Groups[1].Value;
    }

    private static string LocateRepoRoot()
    {
        var directory = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, "Neo.L2.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("could not locate the repository root");
    }
}
