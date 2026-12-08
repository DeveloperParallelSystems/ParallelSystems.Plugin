using System;

namespace ParallelSystemsPlugin.Models.Configs
{
    public class AutoConnectEndPrepConfig
    {
        public const double DefaultThresholdMillimetres = 3;

        public bool Enabled { get; set; } = true;
        public double ThresholdMillimetres { get; set; } = DefaultThresholdMillimetres;

        public static bool IsValidThreshold(double millimetres)
        {
            return millimetres > 0 && !double.IsInfinity(millimetres);
        }
    }
}
