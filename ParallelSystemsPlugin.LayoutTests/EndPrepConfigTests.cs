using Newtonsoft.Json;
using ParallelSystemsPlugin.Helpers;
using ParallelSystemsPlugin.Models.Configs;

internal static class EndPrepConfigTests
{
    public static void Run()
    {
        var defaults = Config.GetDefaultConfig();
        Require(!defaults.EnableLegacyFittingsEndPrep, "The legacy fittings workflow must be opt-in.");
        Require(HasRule(defaults.PipeEndPreps, "branch", "SC"), "The shared rules must map branch connections by default.");
        Require(defaults.PipeMapParameters.HeaderND == "Header ND", "Header ND must have a default destination.");
        Require(new[] { "SCH5", "SCH10", "SCH40" }.All(keyword =>
            !defaults.FittingsEndPreps.Any(rule => rule.NameContains == keyword)), "Schedule defaults must be removed.");
        Require(HasRule(defaults.PipeEndPreps, "ferrule", "BE") &&
            HasRule(defaults.FittingsEndPreps, "ferrule", "BE"), "Both defaults must map ferrules.");
        Require(Config.GetEndPrepCode(defaults.PipeEndPreps, "TUBE DN50") == null &&
            Config.GetEndPrepCode(defaults.FittingsEndPreps, "TUBE DN50") == null,
            "A component name containing TUBE must no longer imply SC.");

        var saved = JsonConvert.DeserializeObject<ApplicationConfig>("""
            {
              "PipeMapParameters": { "EndPrep": "Custom End Prep" },
              "PipeEndPreps": [{ "NameContains": "FERRULE", "Value": "PE" }],
              "FittingsMapParameters": { "HeaderND": "Custom Header" },
              "FittingsEndPreps": [
                { "NameContains": "SCH5", "Value": "SC" },
                { "NameContains": " sch10 ", "Value": "SC" },
                { "NameContains": "SCH40", "Value": "SC" },
                { "NameContains": "SCH40", "Value": "RG" },
                { "NameContains": "SCH10 stainless", "Value": "SC" }
              ]
            }
            """);
        Config.ApplyDefaults(saved, Config.GetDefaultConfig());
        Config.UpgradeEndPrepDefaults(saved);
        Require(saved.PipeMapParameters.EndPrep == "Custom End Prep" && saved.PipeMapParameters.HeaderND == "Custom Header",
            "Upgrade must carry over the Header ND destination and preserve pipe output names.");
        Require(!saved.EnableLegacyFittingsEndPrep,
            "An older configuration must opt in to the legacy fittings workflow.");
        Require(saved.PipeEndPreps.Count == 1 && HasRule(saved.PipeEndPreps, "FERRULE", "PE") &&
            Config.GetEndPrepCode(saved.PipeEndPreps, "shaped branch") == null,
            "Upgrade must preserve an existing ferrule rule and leave other custom rules as saved.");
        Require(saved.FittingsEndPreps.Count == 3 &&
            HasRule(saved.FittingsEndPreps, "ferrule", "BE") &&
            HasRule(saved.FittingsEndPreps, "SCH40", "RG") &&
            HasRule(saved.FittingsEndPreps, "SCH10 stainless", "SC"),
            "Upgrade must remove only shipped schedule mappings.");

        saved.EnableLegacyFittingsEndPrep = true;
        saved.PipeMapParameters.HeaderND = "";
        saved.FittingsEndPreps.RemoveAll(rule => rule.NameContains == "ferrule");
        var reloaded = JsonConvert.DeserializeObject<ApplicationConfig>(JsonConvert.SerializeObject(saved));
        Config.ApplyDefaults(reloaded, Config.GetDefaultConfig());
        Config.UpgradeEndPrepDefaults(reloaded);
        Require(reloaded.EnableLegacyFittingsEndPrep && HasRule(reloaded.PipeEndPreps, "FERRULE", "PE") &&
            reloaded.PipeMapParameters.HeaderND == "" && reloaded.FittingsEndPreps.Count == 2,
            "Reopening saved settings must preserve the toggle, blank destinations and deleted rules.");

        VerifySharedRulesMigration();
        VerifyTubeRuleMigration();
        Console.WriteLine("PASS: End-prep defaults, legacy settings upgrade, and configuration round trip.");
    }

    private static void VerifySharedRulesMigration()
    {
        var config = JsonConvert.DeserializeObject<ApplicationConfig>("""
            {
              "EndPrepDefaultsVersion": 2,
              "PipeBranchFilter": "shaped branch",
              "PipeEndPreps": [
                { "NameContains": "branch", "Value": "SC", "MapFitting": false },
                { "NameContains": "shaped branch", "MapFitting": true },
                { "NameContains": "custom elbow", "Value": "BE", "MapFitting": true },
                { "NameContains": "ferrule", "Value": "BE" },
                { "NameContains": "swept branch", "Value": "RG" }
              ]
            }
            """);
        Config.ApplyDefaults(config, Config.GetDefaultConfig());
        Config.UpgradeEndPrepDefaults(config);

        Require(config.PipeEndPreps.Count == 4 &&
            Config.GetEndPrepCode(config.PipeEndPreps, "Shaped Branch DN50") == "SC" &&
            Config.GetEndPrepCode(config.PipeEndPreps, "Custom Elbow DN50") == "BE" &&
            Config.GetEndPrepCode(config.PipeEndPreps, "Swept Branch DN50") == "RG" &&
            Config.GetEndPrepCode(config.PipeEndPreps, "Stainless Ferrules") == "BE",
            "Every saved code rule must still apply, with the longest keyword taking precedence.");

        string upgradedJson = JsonConvert.SerializeObject(config);
        Require(!upgradedJson.Contains("\"PipeBranchFilter\"") && !upgradedJson.Contains("\"MapFitting\""),
            "Saved configuration must use only the shared code rules.");
    }

    private static bool HasRule(IEnumerable<EndPrep> rules, string name, string value)
    {
        return rules.Any(rule => rule.NameContains == name && rule.Value == value);
    }

    private static void VerifyTubeRuleMigration()
    {
        var config = JsonConvert.DeserializeObject<ApplicationConfig>("""
            {
              "EndPrepDefaultsVersion": 3,
              "PipeEndPreps": [
                { "NameContains": " tube ", "Value": "sc" },
                { "NameContains": "tube cap", "Value": "SC" }
              ],
              "FittingsEndPreps": [
                { "NameContains": "TUBE", "Value": "SC" },
                { "NameContains": "TUBE", "Value": "PE" }
              ]
            }
            """);
        Config.ApplyDefaults(config, Config.GetDefaultConfig());
        Config.UpgradeEndPrepDefaults(config);

        Require(config.PipeEndPreps.Count == 1 && HasRule(config.PipeEndPreps, "tube cap", "SC") &&
            config.FittingsEndPreps.Count == 1 && HasRule(config.FittingsEndPreps, "TUBE", "PE"),
            "Upgrade must remove the exact TUBE-to-SC rule from both tables and preserve custom rules.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
