using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ParallelSystemsPlugin.Configs;
using ParallelSystemsPlugin.Models.Configs;

namespace ParallelSystemsPlugin.Helpers
{
    public static class EndPrepFilter
    {
        private static readonly RgbColor[] DefaultPalette =
        {
            new RgbColor(0, 128, 0),      // Green
            new RgbColor(220, 38, 38),    // Red
            new RgbColor(37, 99, 235),    // Blue
            new RgbColor(234, 88, 12),    // Orange
            new RgbColor(147, 51, 234),   // Purple
            new RgbColor(8, 145, 178),    // Cyan / Teal
            new RgbColor(202, 138, 4),    // Amber / Gold
            new RgbColor(219, 39, 119),   // Magenta / Pink
            new RgbColor(101, 163, 13),   // Lime
            new RgbColor(79, 70, 229),    // Indigo
            new RgbColor(13, 148, 136),   // Emerald Teal
            new RgbColor(180, 83, 9),     // Brown / Ochre
            new RgbColor(190, 18, 60),    // Crimson
            new RgbColor(2, 132, 199),    // Sky Blue
            new RgbColor(124, 58, 237),   // Violet
            new RgbColor(21, 128, 61)     // Forest Green
        };

        public static List<EndPrepFilterConfig> GetFilterConfigurations()
        {
            return AppConfig.CurrentConfig.ToolsConfig.EndPrepFilterConfigs;
        }

        public static List<EndPrepFilterConfig> GetFilterConfigurations(List<string> input)
        {
            var result = new List<EndPrepFilterConfig>();
            if (input == null)
                return result;

            var usedColors = new HashSet<RgbColor>();

            for (int i = 0; i < input.Count; i++)
            {
                for (int j = i; j < input.Count; j++)
                {
                    var values = new List<string>();

                    // Self pair (BE-BE)
                    if (i == j)
                    {
                        values.Add($"{input[i]}-{input[j]}");
                    }
                    else
                    {
                        // Add both directions (BE-PE and PE-BE)
                        values.Add($"{input[i]}-{input[j]}");
                        values.Add($"{input[j]}-{input[i]}");
                    }

                    result.Add(new EndPrepFilterConfig
                    {
                        Name = $"EP-{values.First()}", // disregarded
                        Values = values,
                        Color = GetNextUniqueColor(usedColors, result.Count)
                    });
                }
            }

            return result;
        }

        public static List<EndPrepFilterConfig> MatchMethod(List<EndPrepFilterConfig> newFilters, List<EndPrepFilterConfig> existingFilters)
        {
            var result = new List<EndPrepFilterConfig>();
            if (newFilters == null)
                return result;

            var existingDict = new Dictionary<string, EndPrepFilterConfig>(StringComparer.Ordinal);
            if (existingFilters != null)
            {
                foreach (var filter in existingFilters)
                {
                    if (filter != null && !string.IsNullOrEmpty(filter.Name) && !existingDict.ContainsKey(filter.Name))
                    {
                        existingDict[filter.Name] = filter;
                    }
                }
            }

            // Reserve all non-white colors already in use by retained filters so new or unassigned filters never collide.
            var usedColors = new HashSet<RgbColor>();
            foreach (var newFilter in newFilters)
            {
                if (newFilter != null && existingDict.TryGetValue(newFilter.Name, out var existing) && !IsUnassignedColor(existing.Color))
                {
                    usedColors.Add(existing.Color);
                }
            }

            foreach (var newFilter in newFilters)
            {
                if (newFilter == null)
                    continue;

                if (existingDict.TryGetValue(newFilter.Name, out var existing))
                {
                    if (IsUnassignedColor(existing.Color))
                    {
                        existing.Color = GetNextUniqueColor(usedColors, result.Count);
                    }

                    result.Add(existing);
                }
                else
                {
                    if (IsUnassignedColor(newFilter.Color) || usedColors.Contains(newFilter.Color))
                    {
                        newFilter.Color = GetNextUniqueColor(usedColors, result.Count);
                    }
                    else
                    {
                        usedColors.Add(newFilter.Color);
                    }

                    result.Add(newFilter);
                }
            }

            return result;
        }

        private static bool IsUnassignedColor(RgbColor color)
        {
            return color == null || (color.Red == 255 && color.Green == 255 && color.Blue == 255);
        }

        private static RgbColor GetNextUniqueColor(HashSet<RgbColor> usedColors, int startIndex)
        {
            foreach (var candidate in DefaultPalette)
            {
                if (!usedColors.Contains(candidate))
                {
                    var copy = new RgbColor(candidate.Red, candidate.Green, candidate.Blue);
                    usedColors.Add(copy);
                    return copy;
                }
            }

            // Fallback: step hue by golden angle to generate distinct, saturated non-white colors.
            const double goldenAngle = 137.50776405003785;
            for (int step = startIndex; step < startIndex + 512; step++)
            {
                double hue = (step * goldenAngle) % 360.0;
                double saturation = 0.78 - ((step / 12) % 3) * 0.14;
                double value = 0.85 - ((step / 36) % 3) * 0.12;
                var candidate = HsvToRgb(hue, saturation, value);

                if (!IsUnassignedColor(candidate) && !usedColors.Contains(candidate))
                {
                    usedColors.Add(candidate);
                    return candidate;
                }
            }

            var fallback = new RgbColor(128, 128, 128);
            usedColors.Add(fallback);
            return fallback;
        }

        private static RgbColor HsvToRgb(double hue, double saturation, double value)
        {
            double c = value * saturation;
            double x = c * (1.0 - Math.Abs((hue / 60.0) % 2.0 - 1.0));
            double m = value - c;

            double rPrime, gPrime, bPrime;
            if (hue < 60.0) { rPrime = c; gPrime = x; bPrime = 0; }
            else if (hue < 120.0) { rPrime = x; gPrime = c; bPrime = 0; }
            else if (hue < 180.0) { rPrime = 0; gPrime = c; bPrime = x; }
            else if (hue < 240.0) { rPrime = 0; gPrime = x; bPrime = c; }
            else if (hue < 300.0) { rPrime = x; gPrime = 0; bPrime = c; }
            else { rPrime = c; gPrime = 0; bPrime = x; }

            byte r = (byte)Math.Round((rPrime + m) * 255.0);
            byte g = (byte)Math.Round((gPrime + m) * 255.0);
            byte b = (byte)Math.Round((bPrime + m) * 255.0);
            return new RgbColor(r, g, b);
        }
    }
}
