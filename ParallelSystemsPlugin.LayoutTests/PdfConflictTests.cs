using System.Reflection;
using System.Reflection.Emit;
using ParallelSystemsPlugin.Classes;
using ParallelSystemsPlugin.Models.Configs;
using ParallelSystemsPlugin.Reports.Procurement;

internal static class PdfConflictTests
{
    public static void ExcelCutListEntryDoesNotInitializePdf()
    {
        // Reproduce the unsigned assembly identity reported for ProSheets without
        // loading, changing or redistributing any files belonging to that add-in.
        AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("PdfSharp"), AssemblyBuilderAccess.Run);
        string revitInstallDir = typeof(PdfConflictTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "RevitInstallDir").Value;
        Assembly.LoadFrom(Path.Combine(revitInstallDir, "RevitAPI.dll"));

        MethodInfo generate = typeof(BomCutListReport).GetMethod("Generate");
        try
        {
            generate.Invoke(null, new object[] { null, new ProcurementConfig { ExportReportsToExcel = true } });
            throw new InvalidOperationException("Cut list must reject a missing document.");
        }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentNullException argument && argument.ParamName == "doc")
        {
            // The entry point must reach document validation without touching PDF.
        }
        catch (TargetInvocationException ex)
        {
            throw new InvalidOperationException("Excel cut list was blocked before document validation: " + ex.InnerException?.Message, ex);
        }

        AssertPdfUntouched();
        Console.WriteLine("PASS: Excel cut-list entry bypasses PDF initialization with an unsigned PdfSharp assembly loaded.");
    }

    public static void AssertPdfUntouched()
    {
        foreach (string fieldName in new[] { "_initialized", "_resolverRegistered" })
        {
            var field = typeof(PdfRuntime).GetField(fieldName, BindingFlags.Static | BindingFlags.NonPublic);
            if ((bool)field.GetValue(null))
                throw new InvalidOperationException("Excel export touched the PDF runtime: " + fieldName);
        }

        if (AppDomain.CurrentDomain.GetAssemblies().Any(a => !a.IsDynamic
            && (a.GetName().Name.StartsWith("PdfSharp", StringComparison.OrdinalIgnoreCase)
                || a.GetName().Name.StartsWith("MigraDoc", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("Excel export loaded PDF rendering assemblies.");
    }

    public static void PdfExportIgnoresUnrelatedAssemblies()
    {
        // The Excel test already loaded unsigned PdfSharp in the default context.
        var isolated = new System.Runtime.Loader.AssemblyLoadContext("OtherAddin", isCollectible: true);
        using (isolated.EnterContextualReflection())
            AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("PdfSharp-gdi"), AssemblyBuilderAccess.Run);

        PdfRuntime.EnsureInitialized();
        if (!System.Runtime.Loader.AssemblyLoadContext.Default.Assemblies.Any(a =>
            a.GetName().Name == "PdfSharp-gdi" && !a.IsDynamic))
            throw new InvalidOperationException("Our PDFsharp library was not loaded.");
        RenderPdf();
        isolated.Unload();
        Console.WriteLine("PASS: PDF initialization ignores unrelated and isolated PDFsharp libraries.");
    }

    private static void RenderPdf()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pdf");
        try
        {
            var report = new PdfReportBuilder();
            report.Section.AddParagraph("PDF compatibility test");
            report.Save(path);
            using var file = File.OpenRead(path);
            using var reader = new BinaryReader(file);
            if (!reader.ReadBytes(5).SequenceEqual("%PDF-"u8.ToArray()))
                throw new InvalidOperationException("Expected a rendered PDF.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    public static void PdfExportStillChecksConflicts()
    {
        AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("PdfSharp-gdi"), AssemblyBuilderAccess.Run);
        try
        {
            PdfRuntime.EnsureInitialized();
            throw new InvalidOperationException("PDF export bypassed its dependency validation.");
        }
        catch (FileLoadException ex) when (ex.Message.Contains("conflicting unsigned or incorrectly signed"))
        {
            Console.WriteLine("PASS: PDF export rejects unsigned PdfSharp-gdi in the default context.");
        }
    }
}
