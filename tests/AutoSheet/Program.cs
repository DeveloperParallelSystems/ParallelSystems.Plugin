using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ParallelSystemsPlugin.AutoSheet;
using static ParallelSystemsPlugin.AutoSheet.LayoutGeometry;

internal static class Program
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }
    private static LayoutRect Rect(JsonElement data)
    {
        var v = data.EnumerateArray().Select(x => x.GetDouble()).ToArray();
        return new LayoutRect(v[0], v[1], v[2], v[3]);
    }
    private static void Main()
    {
        var trials = new (int Scale, double Gap, double LoweredMillimetres)[]
        {
            (20, 5, 15), (25, 5, 15), (10, 5, 15), (50, 5, 15), (100, 5, 15), (5, 3, 0)
        };
        Check(RankScaleTrials(trials).First().Scale == 10,
            "Auto Layout prefers the largest scale with the full dimensioning allowance regardless of trial order");
        Check(RankScaleTrials(trials.Append((5, 2, 15))).First() == (5, 2, 15),
            "Auto Layout selects 1:5 when a tighter title gap gives it the full allowance");
        var partialTrials = new (int Scale, double Gap, double LoweredMillimetres)[]
        {
            (10, 5, 14.5), (5, 5, 0), (5, 3, 3), (5, 2, 3)
        };
        Check(RankScaleTrials(partialTrials).First() == (5, 3, 3),
            "With no full allowance Auto Layout prefers larger drawings and breaks ties on shift and title gap");

        var allowancePage = new LayoutRect(0, 0, Mm(200), Mm(100));
        var allowanceDrawings = Roles.ToDictionary(role => role, role => new LayoutDrawing
        {
            Parts = new List<LayoutPart> { new LayoutPart(role, new LayoutRect(-Mm(10), -Mm(15), Mm(10), Mm(15))) }
        });
        var allowanceObstacles = new List<LayoutPart>
        {
            new LayoutPart("bottom note", new LayoutRect(Mm(30), Mm(2), Mm(60), Mm(10)))
        };
        string CheckAllowancePlacement(Dictionary<string, double[]> centers, double lowered) =>
            Validate(allowanceDrawings.ToDictionary(p => p.Key,
                p => Translate(p.Value.Parts, centers[p.Key][0], centers[p.Key][1] - Mm(lowered))),
                allowancePage.Expand(-Mm(2)), allowanceObstacles);
        var standardPlacement = Solve(allowanceDrawings, allowancePage, allowanceObstacles);
        Check(standardPlacement != null && CheckAllowancePlacement(standardPlacement, DimensioningAllowanceMm) != null,
            "Preferred drawing positions can fit while leaving less than the full dimensioning allowance");
        var reservedPlacement = SolveWithDimensioningAllowance(allowanceDrawings, allowancePage, allowanceObstacles);
        Check(reservedPlacement != null && CheckAllowancePlacement(reservedPlacement, 0) == null &&
            CheckAllowancePlacement(reservedPlacement, DimensioningAllowanceMm) == null,
            "Alternate positions clear the printable margins and fixed parts before and after the full shift");

        var markerBounds = new LayoutRect(Mm(8), Mm(2.46), Mm(32), Mm(121.13));
        double markerBottom = VerticalMarkerPrintableBottom(markerBounds, Mm(100), Mm(23.59), Mm(2));
        Check(Math.Abs(markerBottom - Mm(21.59)) < 1e-8,
            "Symmetric marker overhang and the cap depth give the printed tail edge");
        Check(VerticalMarkerPrintableBottom(markerBounds, Mm(100), Mm(25), Mm(2)) == markerBounds.Y0,
            "An asymmetric marker uses its full bounds for the bottom margin");
        var markerPage = new LayoutRect(0, Mm(2), Mm(100), Mm(200));
        var fullMarker = new[] { new LayoutPart("vertical marker", markerBounds) };
        var printedMarker = new[] { new LayoutPart("vertical marker", markerBounds, markerBottom) };
        var afterShift = new Dictionary<string, List<LayoutPart>>
        {
            { "plan", Translate(printedMarker, 0, -Mm(6)) }
        };
        Check(!Translate(fullMarker, 0, -Mm(6)).Single().Fits(markerPage) &&
            Validate(afterShift, markerPage, new List<LayoutPart>()) == null,
            "The printed tail clears the bottom margin after lowering the view");
        var markerObstacle = new LayoutPart("note near the marker", new LayoutRect(Mm(9), Mm(4), Mm(11), Mm(7)));
        Check(Validate(afterShift, markerPage, new List<LayoutPart> { markerObstacle }) == "plan vertical marker overlaps note near the marker.",
            "The full marker bounds still protect nearby sheet annotations");

        var input = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sheet292.json"))).RootElement;
        var drawings = new Dictionary<string, LayoutDrawing>();
        foreach (var property in input.GetProperty("sparse").EnumerateObject())
        {
            var data = property.Value;
            drawings.Add(property.Name, new LayoutDrawing {
                X = data.GetProperty("center")[0].GetDouble(), Y = data.GetProperty("center")[1].GetDouble(),
                Parts = data.GetProperty("parts").EnumerateArray().Select(p => new LayoutPart(p[0].GetString(), Rect(p[1]))).ToList()
            });
        }
        var occupied = input.GetProperty("occupied").EnumerateArray().Select(p => new LayoutPart(p[0].GetString(), Rect(p[1]))).ToList();
        var page = Rect(input.GetProperty("printable")).Expand(Mm(2));
        var solution = Solve(drawings, page, occupied);
        Check(solution != null, "Captured sheet 292 fits at 1:20 with the finer secondary search");
        var placed = drawings.ToDictionary(p => p.Key, p => Translate(p.Value.Parts, solution[p.Key][0] - p.Value.X, solution[p.Key][1] - p.Value.Y));
        Check(Validate(placed, page.Expand(-Mm(2)), occupied) == null, "All printed content clears tables, notes, other views and page edges");
        Check(Math.Abs(solution["front"][0] - solution["plan"][0]) < 1e-8, "Front and Plan share a model center X");
        Check(Math.Abs(solution["iso"][1] - solution["plan"][1]) > Mm(1), "3D can move independently of the Plan row");
        // Golden centers from Home.dyn v6.18.15 on this exact captured input.
        foreach (var expected in new Dictionary<string, double[]> {
            { "front", new[] { 122.35, 226.43 } }, { "left", new[] { 253.69, 226.43 } },
            { "plan", new[] { 122.35, 75.75 } }, { "iso", new[] { 243.70, 148.63 } } })
            Check(Math.Abs(solution[expected.Key][0] * 304.8 - expected.Value[0]) < .02 &&
                Math.Abs(solution[expected.Key][1] * 304.8 - expected.Value[1]) < .02, "Matches Dynamo center for " + expected.Key);
        var blocked = new List<LayoutPart> { new LayoutPart("blocked page", page) };
        Check(Solve(drawings, page, blocked) == null, "Fully blocked sheet returns no fit");
        var oversized = drawings.ToDictionary(p => p.Key, p => p.Value);
        oversized["iso"] = new LayoutDrawing { X = 0, Y = 0, Parts = new List<LayoutPart> { new LayoutPart("huge", page.Expand(1)) } };
        Check(Solve(oversized, page, occupied) == null, "Oversized content cannot produce a false fit");
        var lines = new List<double[]>();
        void Frame(double x0, double y0, double x1, double y1) {
            lines.Add(new[] { Mm(x0), Mm(y0), Mm(x0), Mm(y1) }); lines.Add(new[] { Mm(x1), Mm(y0), Mm(x1), Mm(y1) });
            lines.Add(new[] { Mm(x0), Mm(y0), Mm(x1), Mm(y0) }); lines.Add(new[] { Mm(x0), Mm(y1), Mm(x1), Mm(y1) });
        }
        Frame(0, 0, 427, 298); Frame(331, 54, 421, 179); Frame(350, 54, 421, 179); Frame(287, 0, 421, 46);
        var frames = TableFrames(lines, new LayoutRect(0, 0, Mm(427), Mm(298)));
        Check(frames.Count == 2 && frames.Any(r => Math.Abs(r.Width - Mm(90)) < 1e-8), "Checklist and title table detected; border and nested columns excluded");
        var a = new List<LayoutPart> { new LayoutPart("left arm", new LayoutRect(0, 0, 1, 4)), new LayoutPart("bottom arm", new LayoutRect(0, 0, 4, 1)) };
        var b = new List<LayoutPart> { new LayoutPart("inside empty area", new LayoutRect(2, 2, 3, 3)) };
        Check(!Collides(a, b, Mm(2)), "Empty space inside L-shaped marker envelopes remains usable");
        Check(Collides(a, Translate(b, -1.5, 0), Mm(2)), "Actual marker tail collisions are rejected");
        foreach (int scale in new[] { 5, 10, 20, 25, 50, 100 })
        foreach (double overhangMm in new[] { -2.0, 0.0, 3.0 })
        {
            double modelEdge = 12, cut = 10;
            double symbolEdge = cut + Mm(overhangMm * scale);
            double clearance = Mm((PlanMarkerGapMm + PlanMarkerToleranceMm) * scale);
            double target = PlanMarkerTargetCut(modelEdge, symbolEdge, cut, clearance);
            double movedSymbol = symbolEdge + target - cut;
            double gapMm = (modelEdge - Math.Max(target, movedSymbol)) * 304.8 / scale;
            Check(Math.Abs(gapMm - .93) < 1e-8,
                $"Plan marker graphics and cut target 0.93 paper mm at 1:{scale}, overhang {overhangMm} mm");
            Check(Math.Abs(PlanMarkerTargetCut(modelEdge, movedSymbol, target, clearance) - target) < 1e-8,
                "Repeating Plan marker clearance does not move the marker again");
        }
        var horizontalMarker = new LayoutRect(-2, -.9, 12, .75);
        var centerTag = new LayoutRect(5, 2, 6, 3);
        var tagNearHead = new LayoutRect(8, 2, 9, 3);
        double tagClearance = Mm(.93 * 25);
        Check(IsBetweenPlanMarkerSymbols(centerTag, horizontalMarker, 0, 10, tagClearance) &&
            !IsBetweenPlanMarkerSymbols(tagNearHead, horizontalMarker, 0, 10, tagClearance),
            "The reduced horizontal line clearance is available between the end symbols");
        double standardCut = PlanMarkerTargetCut(centerTag.Y0, horizontalMarker.Y1, 0, tagClearance);
        double closerCut = PlanMarkerTargetCut(centerTag.Y0, horizontalMarker.Y1, 0, tagClearance, .8);
        Check(Math.Abs((centerTag.Y0 - closerCut) - (centerTag.Y0 - standardCut) * .8) < 1e-8,
            "The center tag clearance scales the visible gap to the section line");
        var centerDimension = new LayoutRect(2, 5, 3, 6);
        var dimensionNearHead = new LayoutRect(2, 8, 3, 9);
        Check(!PlanMarkerEndOverlaps(centerDimension, 0, 10, 2, 2) &&
            PlanMarkerEndOverlaps(dimensionNearHead, 0, 10, 2, 2) &&
            !PlanMarkerEndOverlaps(dimensionNearHead, 0, 10, 2, .5),
            "The vertical head's inward reach determines clearance above a dimension");
        Check(!PlanMarkerEndOverlaps(new LayoutRect(2, 7, 3, 8 + 1e-9), 0, 10, 2, 2),
            "A dimension ending where the vertical line meets the head counts as clear");
        double previousBodyGap = 3 - PlanMarkerCutForGap(3, 1, 3, .5);
        double reducedBodyGap = 3 - PlanMarkerCutForGap(3, 1, 3, .25);
        Check(reducedBodyGap == previousBodyGap * .5 &&
            PlanMarkerCutForGap(3, 1, 1.5, .25) == 1.5,
            "The vertical cut halves the previous body gap within the obstacle clearance limit");
        Check(PlanMarkerRightHeadGoal(3, 1, .5) == 3.25 &&
            PlanMarkerRightHeadGoal(1, 3, .5) == 3.25,
            "The horizontal head extends half a head width past the model or rightmost dimension");
        Check(FrontCropOrientation(0, 12) == (false, false) &&
            FrontCropOrientation(-12, 0) == (true, true), "Front crops on one side have a definite orientation");
        Check(FrontCropOrientation(-.247169, 11.752831) == (null, false) &&
            FrontCropOrientation(-1.476378, 10.523622) == (null, false) &&
            FrontCropOrientation(-10.523622, 1.476378) == (null, true),
            "Front crops on sheets 394 and 395 allow a limited overhang on either side of the origin");
        Check(FrontCropOrientation(-3, 9) == (null, null), "A substantial Front crop overlap remains ambiguous");
        Console.WriteLine("AutoSheet geometry regression tests passed.");
    }
}
