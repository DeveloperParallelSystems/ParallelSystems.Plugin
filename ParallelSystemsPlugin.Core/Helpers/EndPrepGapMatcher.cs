using System;
using System.Collections.Generic;
using ParallelSystemsPlugin.Models.Configs;

namespace ParallelSystemsPlugin.Helpers
{
    public static class EndPrepGapMatcher
    {
        private const double DistanceTieMillimetres = 1e-6;

        // A match is reciprocal and unique. Unmatched positions contain -1.
        public static int[] Match(
            IReadOnlyList<(long OwnerId, double X, double Y, double Z)> ports, double toleranceMillimetres)
        {
            int[] best = new int[ports.Count];
            for (int i = 0; i < best.Length; i++)
                best[i] = -1;
            if (ports.Count < 2 || !AutoConnectEndPrepConfig.IsValidThreshold(toleranceMillimetres))
                return best;

            // A minimum cell size keeps the grid stable for very small user tolerances.
            double cellSize = Math.Max(toleranceMillimetres, 0.001);
            var grid = new Dictionary<(long X, long Y, long Z), List<int>>();
            var cells = new (long X, long Y, long Z)[ports.Count];
            for (int i = 0; i < ports.Count; i++)
            {
                var port = ports[i];
                var cell = ((long)Math.Floor(port.X / cellSize), (long)Math.Floor(port.Y / cellSize),
                    (long)Math.Floor(port.Z / cellSize));
                cells[i] = cell;
                if (!grid.TryGetValue(cell, out var bucket))
                    grid.Add(cell, bucket = new List<int>());
                bucket.Add(i);
            }

            for (int i = 0; i < ports.Count; i++)
            {
                var port = ports[i];
                var cell = cells[i];
                double closest = double.PositiveInfinity;
                double runnerUp = double.PositiveInfinity;
                for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                {
                    if (!grid.TryGetValue((cell.X + x, cell.Y + y, cell.Z + z), out var bucket))
                        continue;

                    foreach (int j in bucket)
                    {
                        var candidate = ports[j];
                        if (port.OwnerId == candidate.OwnerId)
                            continue;

                        double dx = port.X - candidate.X;
                        double dy = port.Y - candidate.Y;
                        double dz = port.Z - candidate.Z;
                        double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (distance > toleranceMillimetres)
                            continue;

                        if (distance < closest)
                        {
                            runnerUp = closest;
                            best[i] = j;
                            closest = distance;
                        }
                        else if (distance < runnerUp)
                        {
                            runnerUp = distance;
                        }
                    }
                }
                if (runnerUp - closest <= DistanceTieMillimetres)
                    best[i] = -1;
            }

            for (int i = 0; i < best.Length; i++)
            {
                if (best[i] >= 0 && best[best[i]] != i)
                    best[i] = -1;
            }
            return best;
        }
    }
}
