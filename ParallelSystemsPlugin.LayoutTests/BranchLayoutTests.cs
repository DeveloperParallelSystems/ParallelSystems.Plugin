using System.Reflection;
using Autodesk.Revit.DB;
using ParallelSystemsPlugin.Reports.Procurement;

internal static class BranchLayoutTests
{
    public static void Run()
    {
        var service = typeof(LabelReport).Assembly.GetType(
            "ParallelSystemsPlugin.Fabrication.FabricationStepService", true);
        var resolve = service.GetMethod("TryResolveToleranceSafeBRepPatchLayouts",
            BindingFlags.Static | BindingFlags.NonPublic);
        const int count = 256;
        // Intersection of a perpendicular round branch and cylindrical header.
        IList<XYZ> saddle = Enumerable.Range(0, count).Select(i =>
        {
            double angle = 2 * Math.PI * i / count;
            double y = 42 * Math.Sin(angle);
            return new XYZ(42 * Math.Cos(angle), y, Math.Sqrt(44.625 * 44.625 - y * y)) / 304.8;
        }).ToList();
        IList<XYZ> outlet = saddle.Select(p => new XYZ(p.X, p.Y, 60 / 304.8)).ToList();
        object[] args = { new[] { new[] { outlet, saddle } }, new[] { 1 },
            new[] { outlet, saddle }, count, 0.8 / 304.8, 2, 16, 8, "test saddle", null, null };
        if (!(bool)resolve.Invoke(null, args))
            throw new InvalidOperationException("Saddle fit failed. " + args[10]);
        var layout = ((System.Collections.IList)args[9])[0];
        double error = (double)layout.GetType().GetProperty("MaximumDeviation").GetValue(layout) * 304.8;
        if (!(error <= 0.01)) throw new InvalidOperationException("Saddle exceeds 0.01 mm.");
        Console.WriteLine($"PASS: Two-patch saddle deviation {error:F5} mm.");

        IList<XYZ> shortLand = saddle.Select(p => p + XYZ.BasisZ * (0.5 / 304.8)).ToList();
        args[0] = new[] { new[] { shortLand, saddle } };
        args[2] = new[] { shortLand, saddle };
        if ((bool)resolve.Invoke(null, args))
            throw new InvalidOperationException("Refinement accepted a sub-tolerance weld land.");
        Console.WriteLine("PASS: Short weld land remains blocked.");
    }
}
