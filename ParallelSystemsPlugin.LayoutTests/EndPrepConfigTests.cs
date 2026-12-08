using Newtonsoft.Json;
using ParallelSystemsPlugin.Helpers;
using ParallelSystemsPlugin.Models.Configs;

internal static class EndPrepConfigTests
{
    public static void Run()
    {
        var defaults = Config.GetDefaultConfig();
        Require(!defaults.EnableLegacyFittingsEndPrep, "The legacy fittings workflow must be opt-in.");
        Require(defaults.PipeEndPreps.Where(rule => rule.MapFitting).Select(rule => rule.NameContains)
            .SequenceEqual(new[] { "branch" }) && HasRule(defaults.PipeEndPreps, "branch", "SC"),
            "The branch rule must map matching fittings by default.");
        Require(defaults.PipeMapParameters.HeaderND == "Header ND", "Header ND must have a default destination.");
        Require(new[] { "SCH5", "SCH10", "SCH40" }.All(keyword =>
            !defaults.FittingsEndPreps.Any(rule => rule.NameContains == keyword)), "Schedule defaults must be removed.");
        Require(HasRule(defaults.PipeEndPreps, "ferrule", "BE") &&
            HasRule(defaults.FittingsEndPreps, "ferrule", "BE"), "Both defaults must map ferrules.");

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
        Require(saved.PipeEndPreps.Single(rule => rule.MapFitting).NameContains == "branch" &&
            !saved.EnableLegacyFittingsEndPrep,
            "An older configuration must opt in to the legacy fittings workflow.");
        Require(saved.PipeEndPreps.Count == 2 && HasRule(saved.PipeEndPreps, "FERRULE", "PE") &&
            Config.GetEndPrepCode(saved.PipeEndPreps, "shaped branch") == null,
            "Upgrade must preserve an existing ferrule rule.");
        Require(saved.FittingsEndPreps.Count == 3 &&
            HasRule(saved.FittingsEndPreps, "ferrule", "BE") &&
            HasRule(saved.FittingsEndPreps, "SCH40", "RG") &&
            HasRule(saved.FittingsEndPreps, "SCH10 stainless", "SC"),
            "Upgrade must remove only shipped schedule mappings.");

        saved.EnableLegacyFittingsEndPrep = true;
        saved.PipeMapParameters.HeaderND = "";
        saved.PipeEndPreps.Single(rule => rule.MapFitting).MapFitting = false;
        saved.FittingsEndPreps.RemoveAll(rule => rule.NameContains == "ferrule");
        var reloaded = JsonConvert.DeserializeObject<ApplicationConfig>(JsonConvert.SerializeObject(saved));
        Config.ApplyDefaults(reloaded, Config.GetDefaultConfig());
        Config.UpgradeEndPrepDefaults(reloaded);
        Require(reloaded.EnableLegacyFittingsEndPrep && !reloaded.PipeEndPreps.Any(rule => rule.MapFitting) &&
            reloaded.PipeMapParameters.HeaderND == "" && reloaded.FittingsEndPreps.Count == 2,
            "Reopening saved settings must preserve the toggle, blank destinations and deleted rules.");

        VerifyBranchFilterMigration(" BRANCH ", "branch", "SC", 1);
        VerifyBranchFilterMigration("Shaped Branch", "Shaped Branch", null, 2);
        VerifyBranchFilterMigration("", null, null, 1);
        Console.WriteLine("PASS: End-prep defaults, legacy settings upgrade, and configuration round trip.");
    }

    private static void VerifyBranchFilterMigration(string savedFilter, string expectedKeyword, string expectedValue, int ruleCount)
    {
        var config = JsonConvert.DeserializeObject<ApplicationConfig>(JsonConvert.SerializeObject(new
        {
            EndPrepDefaultsVersion = 1,
            PipeBranchFilter = savedFilter,
            PipeEndPreps = new[] { new EndPrep { NameContains = "branch", Value = "SC" } }
        }));
        Config.ApplyDefaults(config, Config.GetDefaultConfig());
        Config.UpgradeEndPrepDefaults(config);

        EndPrep target = config.PipeEndPreps.SingleOrDefault(rule => rule.MapFitting);
        Require(target?.NameContains == expectedKeyword && target?.Value == expectedValue &&
            config.PipeEndPreps.Count == ruleCount, "The old filter must move into the rules table without changing codes.");
        Require(Config.GetEndPrepCode(config.PipeEndPreps, "Shaped Branch DN50") == "SC",
            "A fitting-only row must allow a shorter code rule to match.");

        string upgradedJson = JsonConvert.SerializeObject(config);
        Require(!upgradedJson.Contains("\"PipeBranchFilter\""), "The old filter must be removed when the configuration is saved.");
        var reloaded = JsonConvert.DeserializeObject<ApplicationConfig>(upgradedJson);
        Config.UpgradeEndPrepDefaults(reloaded);
        Require(reloaded.PipeEndPreps.SingleOrDefault(rule => rule.MapFitting)?.NameContains == expectedKeyword,
            "Fitting targets must survive a configuration round trip.");
    }

    private static bool HasRule(IEnumerable<EndPrep> rules, string name, string value)
    {
        return rules.Any(rule => rule.NameContains == name && rule.Value == value);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
