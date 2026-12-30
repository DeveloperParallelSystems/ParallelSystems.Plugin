using System;
using System.Collections.Generic;
using System.Linq;

namespace ParallelSystemsPlugin.AutoSheet
{
    // All coordinates are sheet feet. Kept independent of Revit for regression tests.
    internal sealed class LayoutRect
    {
        internal readonly double X0, Y0, X1, Y1;
        internal LayoutRect(double x0, double y0, double x1, double y1)
        {
            X0 = Math.Min(x0, x1); X1 = Math.Max(x0, x1);
            Y0 = Math.Min(y0, y1); Y1 = Math.Max(y0, y1);
        }
        internal double Width => X1 - X0;
        internal double Height => Y1 - Y0;
        internal double X => (X0 + X1) / 2;
        internal double Y => (Y0 + Y1) / 2;
        internal LayoutRect Move(double x, double y) => new LayoutRect(X0 + x, Y0 + y, X1 + x, Y1 + y);
        internal LayoutRect Expand(double d) => new LayoutRect(X0 - d, Y0 - d, X1 + d, Y1 + d);
        internal bool Overlaps(LayoutRect b) => X0 < b.X1 && X1 > b.X0 && Y0 < b.Y1 && Y1 > b.Y0;
        internal bool Fits(LayoutRect b, double? bottom = null) =>
            X0 >= b.X0 - 1e-7 && X1 <= b.X1 + 1e-7 && (bottom ?? Y0) >= b.Y0 - 1e-7 && Y1 <= b.Y1 + 1e-7;
        internal static LayoutRect Union(IEnumerable<LayoutRect> rectangles)
        {
            var r = rectangles.ToList();
            if (r.Count == 0) throw new InvalidOperationException("No measurable drawing content.");
            return new LayoutRect(r.Min(b => b.X0), r.Min(b => b.Y0), r.Max(b => b.X1), r.Max(b => b.Y1));
        }
    }

    internal sealed class LayoutPart
    {
        internal readonly string Name;
        internal readonly LayoutRect Bounds;
        internal readonly double PrintableBottom;
        internal LayoutPart(string name, LayoutRect bounds, double? printableBottom = null)
        {
            Name = name;
            Bounds = bounds;
            PrintableBottom = printableBottom ?? bounds.Y0;
        }
        internal bool Fits(LayoutRect page) => Bounds.Fits(page, PrintableBottom);
    }

    internal sealed class LayoutDrawing
    {
        internal List<LayoutPart> Parts;
        internal double X, Y;
        internal LayoutRect Bounds => LayoutRect.Union(Parts.Select(p => p.Bounds));
        internal double PrintableBottom => Parts.Min(p => p.PrintableBottom);
    }

    internal static class LayoutGeometry
    {
        internal static readonly string[] Roles = { "front", "left", "plan", "iso" };
        internal static double Mm(double value) => value / 304.8;
        internal const double DimensioningAllowanceMm = 15.0;
        internal const double PlanMarkerGapMm = .9;
        internal const double PlanMarkerToleranceMm = .03;

        internal static IEnumerable<(int Scale, double Gap, double LoweredMillimetres)> RankScaleTrials(
            IEnumerable<(int Scale, double Gap, double LoweredMillimetres)> trials) =>
            trials.OrderByDescending(trial => trial.LoweredMillimetres >= DimensioningAllowanceMm)
                .ThenBy(trial => trial.Scale)
                .ThenByDescending(trial => trial.LoweredMillimetres)
                .ThenByDescending(trial => trial.Gap);

        internal static (bool? Strict, bool? WithOverhang) FrontCropOrientation(double minimum, double maximum)
        {
            double width = maximum - minimum;
            return (Mirrored(Math.Min(Mm(10), width / 10)), Mirrored(width * .15));

            bool? Mirrored(double tolerance)
            {
                if (maximum <= tolerance && minimum < -tolerance) return true;
                if (minimum >= -tolerance && maximum > tolerance) return false;
                return null;
            }
        }

        // Inputs are coordinates in Plan Detail model feet, not sheet feet.
        // Include the symbol's overhang toward the model as well as its cut line.
        internal static double PlanMarkerTargetCut(double obstacleEdge, double markerEdge, double cut,
            double clearance, double factor = 1) =>
            obstacleEdge - (clearance + Math.Max(0, markerEdge - cut)) * factor;

        internal static bool IsBetweenPlanMarkerSymbols(LayoutRect annotation, LayoutRect marker,
            double tail, double head, double clearance)
        {
            if (tail < marker.X0 || head > marker.X1) return false;
            double symbolAllowance = Math.Max(marker.Height, Math.Max(tail - marker.X0, marker.X1 - head));
            double inset = symbolAllowance + clearance;
            return annotation.X0 >= tail + inset && annotation.X1 <= head - inset;
        }

        internal static bool PlanMarkerEndOverlaps(LayoutRect obstacle, double tail, double head, double reach,
            double headInward)
        {
            const double tolerance = 1e-7;
            return (obstacle.Y1 > tail - reach + tolerance && obstacle.Y0 < tail + reach - tolerance) ||
                (obstacle.Y1 > head - headInward + tolerance && obstacle.Y0 < head + reach - tolerance);
        }

        internal static double PlanMarkerCutForGap(double edge, double referenceCut, double limit, double factor) =>
            Math.Min(edge - (edge - referenceCut) * factor, limit);

        internal static double PlanMarkerRightHeadGoal(double modelRight, double dimensionRight, double headWidth) =>
            Math.Max(modelRight, dimensionRight) + headWidth * .5;

        internal static double VerticalMarkerPrintableBottom(LayoutRect bounds, double headAnchor, double tailAnchor,
            double capDepth)
        {
            double headOverhang = bounds.Y1 - headAnchor;
            double tailOverhang = tailAnchor - bounds.Y0;
            if (headAnchor <= tailAnchor || Math.Abs(headOverhang - tailOverhang) > Mm(.1))
                return bounds.Y0;

            double padding = Math.Min(headOverhang, tailOverhang) - capDepth;
            return bounds.Y0 + Math.Max(0, padding);
        }

        internal static List<LayoutPart> Translate(IEnumerable<LayoutPart> parts, double x, double y) =>
            parts.Select(p => new LayoutPart(p.Name, p.Bounds.Move(x, y), p.PrintableBottom + y)).ToList();
        internal static bool Collides(IEnumerable<LayoutPart> a, IEnumerable<LayoutPart> b, double gap)
        {
            foreach (var part in a)
            {
                var bounds = part.Bounds.Expand(gap);
                foreach (var obstacle in b)
                    if (bounds.Overlaps(obstacle.Bounds)) return true;
            }
            return false;
        }
        internal static string Validate(IDictionary<string, List<LayoutPart>> drawings, LayoutRect page, List<LayoutPart> fixedParts)
        {
            foreach (var d in drawings)
                foreach (var p in d.Value)
                {
                    if (!p.Fits(page)) return d.Key + " " + p.Name + " is outside the printable sheet.";
                    var hit = fixedParts.FirstOrDefault(o => p.Bounds.Expand(Mm(2)).Overlaps(o.Bounds));
                    if (hit != null) return d.Key + " " + p.Name + " overlaps " + hit.Name + ".";
                }
            var keys = drawings.Keys.ToList();
            for (int i = 0; i < keys.Count; i++)
                for (int j = i + 1; j < keys.Count; j++)
                    if (Collides(drawings[keys[i]], drawings[keys[j]], Mm(2)))
                        return keys[i] + " overlaps " + keys[j] + ".";
            return null;
        }

        internal static double[] Samples(double lo, double hi, int n, double preferred)
        {
            if (hi < lo - 1e-8) return Array.Empty<double>();
            if (hi <= lo) return new[] { lo };
            return Enumerable.Range(0, n).Select(i => lo + (hi - lo) * i / (n - 1))
                .Concat(new[] { Math.Max(lo, Math.Min(hi, preferred)) }).Distinct()
                .OrderBy(v => Math.Abs(v - preferred)).ThenBy(v => v).ToArray();
        }

        internal static Dictionary<string, double[]> Goals(Dictionary<string, LayoutDrawing> drawings, LayoutRect page)
        {
            double common = Math.Min(page.X0 + .23 * page.Width, Math.Max(page.X0,
                page.X0 + Mm(12) + new[] { "front", "plan" }.Max(k => drawings[k].X - drawings[k].Bounds.X0)));
            return new Dictionary<string, double[]> {
                { "front", new[] { common, page.Y0 + .76 * page.Height } },
                { "left", new[] { page.X0 + .5 * page.Width, page.Y0 + .76 * page.Height } },
                { "plan", new[] { common, page.Y0 + .34 * page.Height - Mm(8) } },
                { "iso", new[] { page.X0 + .57 * page.Width, page.Y0 + .34 * page.Height } }
            };
        }

        internal static Dictionary<string, double[]> SolveWithDimensioningAllowance(
            Dictionary<string, LayoutDrawing> drawings, LayoutRect page, List<LayoutPart> fixedParts)
        {
            double shift = Mm(DimensioningAllowanceMm);
            if (page.Height <= shift) return null;

            // Both the starting and lowered positions must clear the sheet and its obstacles.
            var raisedBottom = new LayoutRect(page.X0, page.Y0 + shift, page.X1, page.Y1);
            var protectedParts = fixedParts.Concat(Translate(fixedParts, 0, shift)).ToList();
            return Solve(drawings, raisedBottom, protectedParts);
        }

        // Home.dyn sparse_search: shared Front/Plan X, shared elevation Y,
        // independently positioned 3D, and collisions on actual printed parts.
        internal static Dictionary<string, double[]> Solve(Dictionary<string, LayoutDrawing> drawings,
            LayoutRect page, List<LayoutPart> fixedParts)
        {
            var printable = page.Expand(-Mm(2));
            var goals = Goals(drawings, page);
            var limits = drawings.ToDictionary(p => p.Key, p => new[] {
                printable.X0 + p.Value.X - p.Value.Bounds.X0,
                printable.X1 + p.Value.X - p.Value.Bounds.X1,
                printable.Y0 + p.Value.Y - p.Value.PrintableBottom,
                printable.Y1 + p.Value.Y - p.Value.Bounds.Y1 });
            if (limits.Values.Any(l => l[0] > l[1] || l[2] > l[3])) return null;
            var xs = Samples(Math.Max(limits["front"][0], limits["plan"][0]), Math.Min(limits["front"][1], limits["plan"][1]), 9, goals["front"][0]);
            var ys = Samples(Math.Max(limits["front"][2], limits["left"][2]), Math.Min(limits["front"][3], limits["left"][3]), 9, goals["front"][1]);
            var bottoms = Samples(limits["plan"][2], limits["plan"][3], 9, goals["plan"][1]);
            var lefts = Samples(limits["left"][0], limits["left"][1], 11, goals["left"][0]);
            var isoXs = Samples(limits["iso"][0], limits["iso"][1], 11, goals["iso"][0]);
            var isoYs = Samples(limits["iso"][2], limits["iso"][3], 11, goals["iso"][1]);
            var cache = new Dictionary<Tuple<string, double, double>, List<LayoutPart>>();
            List<LayoutPart> At(string role, double x, double y)
            {
                var key = Tuple.Create(role, x, y);
                if (cache.TryGetValue(key, out var value)) return value;
                var d = drawings[role];
                var moved = Translate(d.Parts, x - d.X, y - d.Y);
                value = moved.All(p => p.Fits(printable)) && !Collides(moved, fixedParts, Mm(2)) ? moved : null;
                cache.Add(key, value); return value;
            }
            double PositionCost(string role, double x, double y, double weight)
            {
                var goal = goals[role];
                return weight * (Math.Pow(x - goal[0], 2) + Math.Pow(y - goal[1], 2));
            }

            Dictionary<string, double[]> best = null;
            double score = double.PositiveInfinity;
            int trials = 0;
            foreach (double x in xs)
            foreach (double top in ys)
            {
                var front = At("front", x, top);
                if (front == null) continue;
                double frontCost = PositionCost("front", x, top, 3);
                var validLefts = lefts.Where(l => l > x).Select(l => (x: l, parts: At("left", l, top)))
                    .Where(l => l.parts != null && !Collides(front, l.parts, Mm(2))).ToList();
                if (validLefts.Count == 0) continue;
                foreach (double bottom in bottoms)
                {
                    if (bottom >= top) continue;
                    var plan = At("plan", x, bottom);
                    if (plan == null || Collides(front, plan, Mm(2))) continue;
                    double planCost = PositionCost("plan", x, bottom, 3);
                    var validIsos = (from ix in isoXs where ix > x from iy in isoYs where iy < top
                        let parts = At("iso", ix, iy)
                        where parts != null && !Collides(parts, plan, Mm(2)) && !Collides(parts, front, Mm(2))
                        select (x: ix, y: iy, parts, cost: PositionCost("iso", ix, iy, 1.8))).ToList();
                    foreach (var left in validLefts)
                    {
                        if (Collides(left.parts, plan, Mm(2))) continue;
                        double partialCost = frontCost + PositionCost("left", left.x, top, 2) + planCost;
                        foreach (var iso in validIsos)
                        {
                            if (++trials > 65000) return best;
                            double next = partialCost + iso.cost;
                            if (!(next < score) || Collides(left.parts, iso.parts, Mm(2))) continue;
                            score = next;
                            best = new Dictionary<string, double[]> {
                                { "front", new[] { x, top } }, { "left", new[] { left.x, top } },
                                { "plan", new[] { x, bottom } }, { "iso", new[] { iso.x, iso.y } } };
                        }
                    }
                }
            }
            return best;
        }

        internal static List<LayoutRect> TableFrames(List<double[]> lines, LayoutRect page)
        {
            double t = Mm(.2);
            var vertical = lines.Where(l => Math.Abs(l[0] - l[2]) <= t && Math.Abs(l[3] - l[1]) >= Mm(20)
                && l[0] > page.X0 + page.Width * .55 && Math.Abs(l[3] - l[1]) < page.Height * .9)
                .Select(l => new[] { l[0], Math.Min(l[1], l[3]), Math.Max(l[1], l[3]) }).ToList();
            var horizontal = lines.Where(l => Math.Abs(l[1] - l[3]) <= t)
                .Select(l => new[] { l[1], Math.Min(l[0], l[2]), Math.Max(l[0], l[2]) }).ToList();
            bool Covered(double y, double left, double right)
            {
                double cursor = left;
                foreach (var h in horizontal.Where(l => Math.Abs(l[0] - y) <= t).OrderBy(l => l[1]))
                {
                    if (h[2] < cursor - t) continue;
                    if (h[1] > cursor + t) return false;
                    cursor = Math.Max(cursor, h[2]);
                    if (cursor >= right - t) return true;
                }
                return false;
            }
            var candidates = new List<LayoutRect>();
            for (int i = 0; i < vertical.Count; i++)
            for (int j = i + 1; j < vertical.Count; j++)
            {
                var a = vertical[i]; var b = vertical[j];
                double left = Math.Min(a[0], b[0]), right = Math.Max(a[0], b[0]);
                if (right - left < Mm(25) || Math.Abs(a[1] - b[1]) > t || Math.Abs(a[2] - b[2]) > t) continue;
                if (Covered(a[1], left, right) && Covered(a[2], left, right)) candidates.Add(new LayoutRect(left, a[1], right, a[2]));
            }
            return candidates.Where((r, i) => !candidates.Where((o, j) => i != j && r.Fits(o)
                && (o.Width * o.Height > r.Width * r.Height + t * t || j < i)).Any()).ToList();
        }
    }
}
