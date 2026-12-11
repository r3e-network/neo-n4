using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.L2;
using Neo.Plugins.L2;

namespace Neo.L2.IntegrationTests;

[TestClass]
public class UT_PluginConfigSchemaConformance
{
    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Neo.L2.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Neo.L2.sln from test base directory.");
    }

    private static JsonElement LoadPluginProps(string pluginDirName, out JsonElement pluginObj)
    {
        var path = Path.Combine(LocateRepoRoot(), "src", pluginDirName, "config.schema.json");
        Assert.IsTrue(File.Exists(path), $"Schema missing: {path}");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        pluginObj = doc.RootElement
            .GetProperty("properties")
            .GetProperty("PluginConfiguration")
            .Clone();
        return pluginObj.GetProperty("properties").Clone();
    }

    private static void AssertSettingsPropertiesDeclared(Type settingsType, string pluginDirName)
    {
        var props = LoadPluginProps(pluginDirName, out _);
        var declared = props.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var modelProps = settingsType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToArray();
        Assert.IsTrue(modelProps.Length > 0, $"{settingsType.Name} must expose properties");
        foreach (var name in modelProps)
        {
            Assert.IsTrue(
                declared.Contains(name),
                $"{pluginDirName}/config.schema.json is missing property '{name}' from {settingsType.Name}");
        }
    }

    [TestMethod]
    public void L2SettlementSchema_DeclaresAllSettingsAndCorrectExpectedNetworkType()
    {
        AssertSettingsPropertiesDeclared(typeof(L2SettlementSettings), "Neo.Plugins.L2Settlement");
        var props = LoadPluginProps("Neo.Plugins.L2Settlement", out _);
        var expectedNetType = props.GetProperty("ExpectedNetwork").GetProperty("type")
            .EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.Contains(expectedNetType, "integer");
        CollectionAssert.Contains(expectedNetType, "null");
    }

    [TestMethod]
    public void L2BatchSchema_DeclaresAllSettings()
    {
        AssertSettingsPropertiesDeclared(typeof(L2BatchSettings), "Neo.Plugins.L2Batch");
    }

    [TestMethod]
    public void L2MetricsSchema_DeclaresAllSettingsAndAllowsPortZero()
    {
        AssertSettingsPropertiesDeclared(typeof(L2MetricsSettings), "Neo.Plugins.L2Metrics");
        var props = LoadPluginProps("Neo.Plugins.L2Metrics", out _);
        Assert.AreEqual(0, props.GetProperty("Port").GetProperty("minimum").GetInt32());
    }

    [TestMethod]
    public void L2DASchema_CoversAllDAModeValuesAndLocalDefault()
    {
        var props = LoadPluginProps("Neo.Plugins.L2DA", out _);
        var daMode = props.GetProperty("DAMode");
        var allowed = daMode.GetProperty("enum").EnumerateArray().Select(e => (byte)e.GetInt32()).ToHashSet();
        foreach (DAMode mode in Enum.GetValues<DAMode>())
        {
            Assert.IsTrue(
                allowed.Contains((byte)mode),
                $"L2DA/config.schema.json DAMode enum missing {mode} ({(byte)mode})");
        }
        Assert.AreEqual((byte)DAMode.Local, (byte)daMode.GetProperty("default").GetInt32());
        Assert.IsTrue(props.TryGetProperty("DataDirectory", out _));
    }
}
