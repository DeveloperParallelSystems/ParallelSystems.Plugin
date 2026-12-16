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
        VerifyAutoConnectSettingsAndMatching();
        VerifyBranchSurfaceMatching();
        VerifyEndPrepFilterColors(defaults);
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

    private static void VerifyAutoConnectSettingsAndMatching()
    {
        var config = JsonConvert.DeserializeObject<ApplicationConfig>("{}");
        Require(config.AutoConnectEndPrep.Enabled && config.AutoConnectEndPrep.ThresholdMillimetres == 3,
            "Configurations without Auto Connect settings must default to enabled at 3 mm.");
        config.AutoConnectEndPrep.Enabled = false;
        config.AutoConnectEndPrep.ThresholdMillimetres = 2.5;
        var reloaded = JsonConvert.DeserializeObject<ApplicationConfig>(JsonConvert.SerializeObject(config));
        Require(!reloaded.AutoConnectEndPrep.Enabled && reloaded.AutoConnectEndPrep.ThresholdMillimetres == 2.5,
            "A saved opt-out and custom connector gap must survive a configuration round trip.");
        Require(!AutoConnectEndPrepConfig.IsValidThreshold(0) &&
            !AutoConnectEndPrepConfig.IsValidThreshold(-1) &&
            !AutoConnectEndPrepConfig.IsValidThreshold(double.NaN) &&
            !AutoConnectEndPrepConfig.IsValidThreshold(double.PositiveInfinity),
            "Gap validation must reject non-positive and non-finite values.");

        Require(EndPrepGapMatcher.Match(new[]
            {
                (1L, -1.0, 0.0, 0.0), (2L, 2.0, 0.0, 0.0),
                (3L, 20.0, 0.0, 0.0), (4L, 20.0, 0.0, 3.01),
                (5L, 30.0, 0.0, 0.0), (5L, 31.0, 0.0, 0.0),
                (6L, 40.0, 0.0, 0.0), (7L, 42.0, 0.0, 0.0), (8L, 43.0, 0.0, 0.0)
            }, 3).SequenceEqual(new[] { 1, 0, -1, -1, -1, -1, -1, 8, 7 }),
            "Matching must honor the threshold in 3D and reserve each port for its reciprocal nearest port on another element.");
        Require(EndPrepGapMatcher.Match(new[]
            {
                (1L, 0.0, 0.0, 0.0), (2L, -2.0, 0.0, 0.0), (3L, 2.0, 0.0, 0.0)
            }, 3).All(match => match == -1),
            "Equidistant candidates must remain unmatched.");
    }

    private static void VerifyBranchSurfaceMatching()
    {
        // Live branch 2004503 relative to header 2004492, in millimetres.
        var start = (0.0, -46.0, 0.0);
        var end = (0.0, 55.0, 0.0);
        Require(EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 101.974146389), (0, 0, -1), start, end, 102, 3),
            "The live branch must match the header surface despite its connected pipe ends.");
        Require(EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 105), (0, 0, -1), start, end, 102, 3),
            "The configured surface tolerance must be inclusive.");
        Require(!EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 105.01), (0, 0, -1), start, end, 102, 3) &&
            !EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 98.99), (0, 0, -1), start, end, 102, 3),
            "Excessive clearance and excessive penetration must remain unmatched.");
        Require(!EndPrepPipeSurfaceMatcher.IsMatch((0, 56, 102), (0, 0, -1), start, end, 102, 3) &&
            !EndPrepPipeSurfaceMatcher.IsMatch((0, -46, 102), (0, 0, -1), start, end, 102, 3),
            "A branch beyond the pipe or at its end plane must not match the side surface.");
        Require(!EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 102), (0, 0, 1), start, end, 102, 3) &&
            !EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 102), (1, 0, 0), start, end, 102, 3) &&
            !EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 102), (0, 1, 0), start, end, 102, 3),
            "Outward, tangential, and pipe-parallel connectors must not match.");
        Require(EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 102), (0, 1, -1), start, end, 102, 3),
            "An inclined branch pointing into the header must match.");
        Require(!EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 102), (0, 0, 0), start, end, 102, 3) &&
            !EndPrepPipeSurfaceMatcher.IsMatch((0, 0, 102), (0, 0, -1), start, start, 102, 3),
            "Degenerate geometry must not match.");
    }

    private static void VerifyEndPrepFilterColors(ApplicationConfig defaults)
    {
        var white = new RgbColor(255, 255, 255);
        var defaultFilters = defaults.ToolsConfig.EndPrepFilterConfigs;
        Require(defaultFilters.Count == 10, "Default end prep filters must contain the 10 standard pairs.");
        Require(defaultFilters.All(f => f.Color != null && !f.Color.Equals(white)),
            "Default end prep filters must not use unassigned white.");
        Require(defaultFilters.Select(f => f.Color).Distinct().Count() == defaultFilters.Count,
            "Every default end prep filter must have a unique color.");

        // Legacy saved filters with white (255, 255, 255) must receive unique non-white colors.
        var generated = EndPrepFilter.GetFilterConfigurations(new List<string> { "BE", "PE", "RG", "SC" });
        var legacyAllWhite = generated.Select(f => new EndPrepFilterConfig
        {
            Name = f.Name,
            Values = new List<string>(f.Values),
            Color = new RgbColor(255, 255, 255)
        }).ToList();
        var upgraded = EndPrepFilter.MatchMethod(generated, legacyAllWhite);
        Require(upgraded.All(f => f.Color != null && !f.Color.Equals(white)),
            "Unassigned white filters must be given default non-white colors.");
        Require(upgraded.Select(f => f.Color).Distinct().Count() == upgraded.Count,
            "Upgraded white filters must each have a unique color.");

        // Existing custom colors must be preserved, and newly added filters must get non-colliding colors.
        var customColor = new RgbColor(17, 34, 51);
        upgraded[0].Color = customColor;
        var expanded = EndPrepFilter.GetFilterConfigurations(new List<string> { "BE", "PE", "RG", "SC", "TH" });
        var matchedExpanded = EndPrepFilter.MatchMethod(expanded, upgraded);
        Require(matchedExpanded.Count == 15, "Adding a 5th end prep code must produce 15 filter pairs.");
        Require(matchedExpanded.First(f => f.Name == upgraded[0].Name).Color.Equals(customColor),
            "Existing custom filter color must be preserved.");
        Require(matchedExpanded.All(f => f.Color != null && !f.Color.Equals(white)),
            "Newly created filters must receive non-white colors.");
        Require(matchedExpanded.Select(f => f.Color).Distinct().Count() == matchedExpanded.Count,
            "Newly created filters must not reuse any existing color in End Prep Check.");

        // Stress test beyond the 16-color palette (7 codes -> 28 filters).
        var manyFilters = EndPrepFilter.GetFilterConfigurations(new List<string> { "A", "B", "C", "D", "E", "F", "G" });
        Require(manyFilters.Count == 28 &&
            manyFilters.All(f => f.Color != null && !f.Color.Equals(white)) &&
            manyFilters.Select(f => f.Color).Distinct().Count() == 28,
            "Fallback color generation must produce unique non-white colors beyond the base palette.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
