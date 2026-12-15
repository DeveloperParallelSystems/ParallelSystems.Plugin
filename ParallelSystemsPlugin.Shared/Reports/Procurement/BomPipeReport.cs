using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using ParallelSystemsPlugin.Classes;
using ParallelSystemsPlugin.Configs;
using ParallelSystemsPlugin.Helpers;
using ParallelSystemsPlugin.Models.Configs;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ParallelSystemPlugin.UI;
// ===== Aliases to remove ambiguity =====
using RvtDoc = Autodesk.Revit.DB.Document;

namespace ParallelSystemsPlugin.Reports.Procurement
{
    public static class BomPipeReport
    {
        private const double FT_TO_MM = 304.8;

        private const string PARAM_MATERIAL = "Segment Description";
        private const string PARAM_ASSEMBLY_NAME = "Assembly Name";
        private const string PARAM_DESCRIPTION = "End Prep";

        private enum OptimizationMode
        {
            BestFitDecreasing
        }

        public static void Generate(RvtDoc doc, ProcurementConfig cfg)
        {
            ParallelSystemsPlugin.Classes.PdfRuntime.EnsureInitialized();

            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));

            if (string.IsNullOrWhiteSpace(cfg.TargetFolder) || !Directory.Exists(cfg.TargetFolder))
                throw new InvalidOperationException("TargetFolder is empty or does not exist.");

            string reportName = $"BOM-PIPE REPORT ({AppConfig.CurrentConfig.Procurement.CutListMaximumLength/1000}m)";
            string outPath = Path.Combine(cfg.TargetFolder, reportName + ".pdf");

            // ---------------- DATE ----------------
            var culture = new CultureInfo("en-US");
            DateTime dt = (cfg.Date == default) ? DateTime.Today : cfg.Date;
            string dateText = dt.ToString("dddd, dd MMMM yyyy", culture);

            // ---------------- CUT LIST CONFIG ----------------
            // This is important.
            // Pipe report quantity should match Cut List stock pipe quantity.
            double maxLen = (cfg.CutListMaximumLength <= 0) ? 6000 : cfg.CutListMaximumLength;
            double blade = (cfg.CutListBladeThickness < 0) ? 0 : cfg.CutListBladeThickness;
            double negAllow = (cfg.CutListNegativeAllowance < 0) ? 0 : cfg.CutListNegativeAllowance;

            // ---------------- COLLECT PIPE PIECES ----------------
            List<PipePiece> pieces = CollectPipePiecesFromActiveView(doc, negAllow, cfg.IncludeSiteMeasure);

            List<string> unnamedPipeIds = pieces
                .Where(x => string.IsNullOrWhiteSpace(x.Material))
                .Select(x => x.ElementId == null ? "unknown" : x.ElementId.ToString())
                .Distinct()
                .ToList();

            if (unnamedPipeIds.Count > 0)
            {
                throw new InvalidOperationException(
                    "BOM-PIPE REPORT cannot export unnamed pipes. " +
                    "Assign Segment Description, Description, or a pipe type name " +
                    "to these element IDs: " + string.Join(", ", unnamedPipeIds));
            }

            if (pieces.Count == 0)
                throw new InvalidOperationException("No valid pipes found in the active view for BOM-PIPE REPORT.");

            // ---------------- SUMMARY ----------------
            // This is the critical fix.
            // Do NOT use g.Count().
            // Start from the packed stock-pipe count. When a stock pipe leaves
            // a reusable remainder, report its consumed length in REQUIRED OFFCUT and
            // remove that partial pipe from the full-pipe quantity.
            var pipeSummaries = BuildPipeSummaries(
                pieces,
                maxLen,
                blade,
                cfg.OffcutThreshold,
                cfg.GroupByPackage);

            /*
            AppDialog.Info(
                "Pipe Debug",
                "Raw pipe pieces: " + pieces.Count + Environment.NewLine +
                "Grouped rows: " + pipeSummaries.Count + Environment.NewLine +
                "Stock pipe quantity: " + pipeSummaries.Sum(x => x.Count)
            );
            */

            string stockLengthLabel = FormatStockLength(maxLen);
            string note = BuildReportNote(cfg, pipeSummaries.Any(s => s.HasOffcutBelowThreshold));

            if (!cfg.ExportReportsToExcel)
            {
            // ==============================
            // PDF BUILDER
            // ==============================
            var builder = new PdfReportBuilder();
            var pdf = builder.Document;
            var section = builder.Section;

            PdfLayoutHelpers.DefineStyles(pdf);

            section.PageSetup.Orientation = Orientation.Landscape;
            section.PageSetup.PageFormat = PageFormat.A4;
            section.PageSetup.TopMargin = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.0);
            section.PageSetup.BottomMargin = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.5);
            section.PageSetup.LeftMargin = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.0);
            section.PageSetup.RightMargin = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.0);
            section.PageSetup.FooterDistance = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.0);

            PdfLayoutHelpers.DrawHeader(section, cfg, "PIPE REPORT", dateText);

            PdfLayoutHelpers.AddFooter(section, note, !string.IsNullOrWhiteSpace(note));

            // ==============================
            // TABLE
            // ==============================
            var table = BuildMainTable(section);
            AddMainHeaderRow(table, stockLengthLabel);

            bool shade = false;
            string previousPackage = null;

            foreach (var r in pipeSummaries)
            {
                if (cfg.GroupByPackage && !string.Equals(previousPackage, r.Package, StringComparison.OrdinalIgnoreCase))
                {
                    var header = table.AddRow();
                    header.Cells[0].MergeRight = table.Columns.Count - 1;
                    header.Cells[0].AddParagraph(ExcelReportExporter.GetPackageWorksheetName(r.Package));
                    header.Format.Font.Bold = true;
                    previousPackage = r.Package;
                }

                var tr = table.AddRow();
                tr.VerticalAlignment = VerticalAlignment.Center;

                if (shade)
                    tr.Shading.Color = Colors.WhiteSmoke;

                shade = !shade;

                tr.Cells[0].AddParagraph(r.Size ?? "");
                tr.Cells[1].AddParagraph(r.Name ?? "");
                tr.Cells[2].AddParagraph(r.Length ?? "");
                tr.Cells[2].Format.Alignment = ParagraphAlignment.Center;

                tr.Cells[3].AddParagraph(r.Count.ToString(CultureInfo.InvariantCulture));
                tr.Cells[3].Format.Alignment = ParagraphAlignment.Center;

                tr.Cells[4].AddParagraph(r.Offcuts ?? "");
                tr.Cells[5].AddParagraph(r.Note ?? "");
            }

            section.AddParagraph().Format.SpaceBefore = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(0.6);

            // ==============================
            // SAVE PDF
            // ==============================
            builder.Save(outPath);
            }

            // ==============================
            // EXPORT EXCEL
            // ==============================
            if (cfg.ExportReportsToExcel)
                ExportExcel(cfg, pieces, pipeSummaries, maxLen, blade, note, reportName, stockLengthLabel);
        }

        private static List<PipeSummary> BuildPipeSummaries(
            IEnumerable<PipePiece> pieces,
            double maxLen,
            double blade,
            double offcutThreshold,
            bool groupByPackage)
        {
            return (pieces ?? Enumerable.Empty<PipePiece>())
                .GroupBy(piece => groupByPackage ? piece.Package ?? "" : "", StringComparer.OrdinalIgnoreCase)
                .OrderBy(package => string.IsNullOrWhiteSpace(package.Key) ? 1 : 0)
                .ThenBy(package => package.Key, StringComparer.OrdinalIgnoreCase)
                .SelectMany(package => package
                    .GroupBy(piece => new { piece.Material, piece.SizeText, piece.SizeSort })
                    .OrderBy(group => group.Key.Material)
                    .ThenByDescending(group => group.Key.SizeSort)
                    .Select(g =>
                    {
                        var bins = PackPieces(
                            g.ToList(),
                            maxLen,
                            blade,
                            OptimizationMode.BestFitDecreasing);

                        var reusableOffcuts = bins
                            .Select(bin => new
                            {
                                RemainingMm = Math.Max(0, maxLen - bin.UsedMm),
                                UsedMm = Math.Min(maxLen, bin.UsedMm)
                            })
                            .Where(x =>
                                x.RemainingMm > 0 &&
                                x.RemainingMm >= Math.Max(0, offcutThreshold))
                            .ToList();

                        return new PipeSummary
                        {
                            Package = package.Key,
                            Size = g.Key.SizeText,
                            Name = g.Key.Material,
                            Length = Math.Round(maxLen).ToString(CultureInfo.InvariantCulture),
                            Count = Math.Max(0, bins.Count - reusableOffcuts.Count),
                            Offcuts = string.Join(", ", reusableOffcuts
                                .Select(x => Math.Round(x.UsedMm).ToString(CultureInfo.InvariantCulture) + " mm")),
                            HasOffcutBelowThreshold = reusableOffcuts.Any(x => x.UsedMm < offcutThreshold),
                            Note = ""
                        };
                    }))
                .ToList();
        }

        // =========================
        // TABLE
        // =========================
        private static Table BuildMainTable(Section section)
        {
            var table = section.AddTable();
            table.Borders.Width = 0.25;
            table.Borders.Color = Colors.LightGray;

            table.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(2.5));   // Size
            table.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(14.0));  // Description
            table.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(3.0));   // Length
            table.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(3.0));   // Quantity
            table.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(3.5));   // Offcut
            table.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.5));   // Note

            return table;
        }

        private static void AddMainHeaderRow(Table table, string stockLengthLabel)
        {
            var hr = table.AddRow();
            hr.Shading.Color = Colors.WhiteSmoke;
            hr.Format.Font.Bold = true;
            hr.VerticalAlignment = VerticalAlignment.Center;

            hr.Cells[0].AddParagraph("Size");
            hr.Cells[1].AddParagraph("Description");
            hr.Cells[2].AddParagraph("Length");
            hr.Cells[2].Format.Alignment = ParagraphAlignment.Center;
            hr.Cells[3].AddParagraph("Pipe Required (" + stockLengthLabel + ")");
            hr.Cells[3].Format.Alignment = ParagraphAlignment.Center;
            hr.Cells[4].AddParagraph("REQUIRED OFFCUT");
            hr.Cells[5].AddParagraph("Note");
        }

        // =========================
        // EXCEL EXPORT
        // =========================
        private static void ExportExcel(
            ProcurementConfig cfg,
            List<PipePiece> pieces,
            List<PipeSummary> pipeSummaries,
            double maxLen,
            double blade,
            string note,
            string reportName,
            string stockLengthLabel)
        {
            var packageGroups = pieces
                .GroupBy(piece => piece.Package ?? "", StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => string.IsNullOrWhiteSpace(group.Key) ? 1 : 0)
                .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var worksheets = new List<ExcelReportExporter.ExcelWorksheet>
            {
                BuildPipeExcelSheet(
                    cfg,
                    pipeSummaries,
                    note,
                    stockLengthLabel,
                    null,
                    cfg.GroupByPackage)
            };

            if (cfg.CreatePackageWorksheets && packageGroups.Count > 1)
            {
                foreach (var packageGroup in packageGroups)
                {
                    var packageSummaries = BuildPipeSummaries(
                        packageGroup,
                        maxLen,
                        blade,
                        cfg.OffcutThreshold,
                        false);

                    worksheets.Add(BuildPipeExcelSheet(
                        cfg,
                        packageSummaries,
                        BuildReportNote(cfg, packageSummaries.Any(s => s.HasOffcutBelowThreshold)),
                        stockLengthLabel,
                        ExcelReportExporter.GetPackageWorksheetName(packageGroup.Key),
                        false));
                }
            }

            ExcelReportExporter.SaveWorkbook(
                ExcelReportExporter.BuildOutputPath(cfg, reportName),
                worksheets);
        }

        private static ExcelReportExporter.ExcelWorksheet BuildPipeExcelSheet(
            ProcurementConfig cfg,
            IEnumerable<PipeSummary> pipeSummaries,
            string note,
            string stockLengthLabel,
            string worksheetName,
            bool includePackageColumn)
        {
            var sheet = ExcelReportExporter.CreateReportSheet(
                cfg,
                "BOM-PIPE REPORT",
                includePackageColumn
                    ? new[] { "Package", "Size", "Description", "Length", "Pipe Required (" + stockLengthLabel + ")", "REQUIRED OFFCUT", "Note" }
                    : new[] { "Size", "Description", "Length", "Pipe Required (" + stockLengthLabel + ")", "REQUIRED OFFCUT", "Note" },
                note);
            if (!string.IsNullOrWhiteSpace(worksheetName))
                sheet.Name = worksheetName;

            bool alt = false;

            foreach (var r in pipeSummaries)
            {
                ExcelReportExporter.RowKind rowKind = alt
                    ? ExcelReportExporter.RowKind.AlternateData
                    : ExcelReportExporter.RowKind.Data;

                if (includePackageColumn)
                {
                    sheet.Add(
                        rowKind,
                        ExcelReportExporter.GetPackageWorksheetName(r.Package),
                        r.Size ?? "",
                        r.Name ?? "",
                        r.Length ?? "",
                        r.Count,
                        r.Offcuts ?? "",
                        r.Note ?? "");
                }
                else
                {
                    sheet.Add(
                        rowKind,
                        r.Size ?? "",
                        r.Name ?? "",
                        r.Length ?? "",
                        r.Count,
                        r.Offcuts ?? "",
                        r.Note ?? "");
                }

                alt = !alt;
            }

            if (!string.IsNullOrWhiteSpace(note))
            {
                sheet.Add(ParallelSystemsPlugin.Helpers.ExcelReportExporter.RowKind.Blank);
                foreach (string line in note.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!string.IsNullOrWhiteSpace(line))
                        sheet.Add(ParallelSystemsPlugin.Helpers.ExcelReportExporter.RowKind.RedNote, line.Trim());
                }
            }

            return sheet;
        }

        internal static string BuildReportNote(ProcurementConfig cfg, bool hasOffcutBelowThreshold = false)
        {
            var lines = new List<string>();

            if (cfg != null && !cfg.IncludeSiteMeasure)
                lines.Add("NOTE: This report does not include site-measured spools and branches");

            if (hasOffcutBelowThreshold)
                lines.Add("Please include additional lengths for offcuts when procuring pipe material.");

            return string.Join(Environment.NewLine, lines);
        }

        // =========================
        // COLLECTORS
        // =========================
        private static List<PipePiece> CollectPipePiecesFromActiveView(RvtDoc doc, double negativeAllowance, bool includeSiteMeasure)
        {
            var includeElement = Helpers.Elements.ProcurementSiteMeasureFilter(doc, includeSiteMeasure);
            var result = new List<PipePiece>();

            if (doc.ActiveView == null)
                return result;

            var collector = new FilteredElementCollector(doc, doc.ActiveView.Id)
                .OfCategory(BuiltInCategory.OST_PipeCurves)
                .WhereElementIsNotElementType();

            IList<Element> elements = collector.ToElements();

            foreach (var e in elements)
            {
                if (!includeElement(e) || Helpers.Elements.IsDoNotSchedule(doc, e))
                    continue;

                double lenFt = GetDoubleParam(e, BuiltInParameter.CURVE_ELEM_LENGTH);
                double lenMm = lenFt * FT_TO_MM;

                if (lenMm <= 0.01)
                    continue;

                string package = Helpers.Elements
                    .GetStandardProcurementPackageName(doc, e);
                string material = GetPipeDescription(doc, e);
                string assemblyName = GetStringParam(e, PARAM_ASSEMBLY_NAME);
                string pipeEndPrep = GetStringParam(e, AppConfig.CurrentConfig.PipeMapParameters.EndPrep);

                string desc = GetStringParam(e, "Description");

                if (string.IsNullOrWhiteSpace(desc))
                    desc = GetStringParam(e, "Description");

                string sizeText = GetPipeSizeText(e, out double sizeSort);

                double adjusted = Math.Max(0, lenMm - negativeAllowance);

                result.Add(new PipePiece
                {
                    ElementId = e.Id,
                    Package = package ?? "",
                    Material = material ?? "",
                    AssemblyName = assemblyName ?? "",
                    Description = desc ?? "",
                    SizeText = sizeText ?? "",
                    SizeSort = sizeSort,
                    RawLengthMm = lenMm,
                    AdjustedLengthMm = adjusted,
                    PipeEndPrep = pipeEndPrep ?? ""
                });
            }

            return result;
        }

        internal static string GetPipeDescription(RvtDoc doc, Element pipe)
        {
            Element pipeType = doc?.GetElement(pipe?.GetTypeId());
            string[] parameterNames =
            {
                "BOM Description",
                "Description BOM",
                "Procurement Description",
                PARAM_MATERIAL,
                "Description"
            };

            foreach (string name in parameterNames)
            {
                string value = GetStringParam(pipe, name);
                if (string.IsNullOrWhiteSpace(value))
                    value = GetStringParam(pipeType, name);

                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }

            string fallback = !string.IsNullOrWhiteSpace(pipeType?.Name)
                ? pipeType.Name
                : pipe?.Name;

            return fallback?.Trim() ?? "";
        }

        // =========================
        // PARAMETER HELPERS
        // =========================
        private static string GetPipeSizeText(Element e, out double sizeSort)
        {
            sizeSort = 0;

            string s = GetStringParam(e, "Size");

            if (!string.IsNullOrWhiteSpace(s))
            {
                TryExtractNumber(s, out sizeSort);
                return s;
            }

            s = GetStringParam(e, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);

            if (!string.IsNullOrWhiteSpace(s))
            {
                TryExtractNumber(s, out sizeSort);
                return s;
            }

            return "";
        }

        private static bool TryExtractNumber(string text, out double number)
        {
            number = 0;

            if (string.IsNullOrWhiteSpace(text))
                return false;

            var digits = new string(
                text.Where(ch => char.IsDigit(ch) || ch == '.').ToArray());

            return double.TryParse(
                digits,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out number);
        }

        private static string GetStringParam(Element e, string name)
        {
            if (e == null || string.IsNullOrWhiteSpace(name))
                return "";

            var p = e.LookupParameter(name);

            return p?.AsString() ?? p?.AsValueString() ?? "";
        }

        private static string GetStringParam(Element e, BuiltInParameter bip)
        {
            var p = e?.get_Parameter(bip);

            return p?.AsValueString() ?? p?.AsString() ?? "";
        }

        private static double GetDoubleParam(Element e, BuiltInParameter bip)
        {
            var p = e?.get_Parameter(bip);

            return p != null && p.StorageType == StorageType.Double
                ? p.AsDouble()
                : 0.0;
        }

        // =========================
        // OPTIMIZATION
        // Same logic as Cut List.
        // =========================
        private static List<PackedBin> PackPieces(
            List<PipePiece> pieces,
            double maxLen,
            double bladeThickness,
            OptimizationMode mode)
        {
            var items = pieces
                .OrderByDescending(x => x.AdjustedLengthMm)
                .ToList();

            var bins = new List<PackedBin>();

            foreach (var piece in items)
            {
                if (piece.AdjustedLengthMm <= 0.01)
                    continue;

                if (piece.AdjustedLengthMm > maxLen)
                {
                    var over = new PackedBin();
                    over.Items.Add(piece);
                    over.UsedMm = piece.AdjustedLengthMm;
                    bins.Add(over);
                    continue;
                }

                int bestIndex = -1;
                double bestRemaining = double.MaxValue;

                for (int i = 0; i < bins.Count; i++)
                {
                    if (!CanAdd(bins[i], piece, maxLen, bladeThickness))
                        continue;

                    double newUsed = ComputeUsedIfAdded(bins[i], piece, bladeThickness);
                    double remaining = maxLen - newUsed;

                    if (remaining < bestRemaining)
                    {
                        bestRemaining = remaining;
                        bestIndex = i;
                    }
                }

                if (bestIndex < 0)
                {
                    var nb = new PackedBin();
                    nb.Items.Add(piece);
                    nb.UsedMm = piece.AdjustedLengthMm;
                    bins.Add(nb);
                }
                else
                {
                    var bin = bins[bestIndex];
                    bin.UsedMm = ComputeUsedIfAdded(bin, piece, bladeThickness);
                    bin.Items.Add(piece);
                }
            }

            return bins;
        }

        private static bool CanAdd(
            PackedBin bin,
            PipePiece piece,
            double maxLen,
            double bladeThickness)
        {
            double newUsed = ComputeUsedIfAdded(bin, piece, bladeThickness);

            return newUsed <= maxLen + 0.0001;
        }

        private static double ComputeUsedIfAdded(
            PackedBin bin,
            PipePiece piece,
            double bladeThickness)
        {
            if (bin.Items.Count == 0)
                return piece.AdjustedLengthMm;

            return bin.UsedMm + bladeThickness + piece.AdjustedLengthMm;
        }

        // =========================
        // MODELS
        // =========================
        private sealed class PipePiece
        {
            public ElementId ElementId { get; set; }

            public string AssemblyName { get; set; } = "";
            public string Package { get; set; } = "";
            public string Material { get; set; } = "";
            public string Description { get; set; } = "";
            public string SizeText { get; set; } = "";
            public double SizeSort { get; set; }
            public string PipeEndPrep { get; set; } = "";

            public double RawLengthMm { get; set; }
            public double AdjustedLengthMm { get; set; }
        }

        private sealed class PackedBin
        {
            public List<PipePiece> Items { get; } = new List<PipePiece>();

            public double UsedMm { get; set; }
        }

        private sealed class PipeSummary
        {
            public string Package { get; set; } = "";
            public string Size { get; set; } = "";
            public string Name { get; set; } = "";
            public string Length { get; set; } = "";
            public int Count { get; set; }
            public string Offcuts { get; set; } = "";
            public bool HasOffcutBelowThreshold { get; set; }
            public string Note { get; set; } = "";
        }

        private static string FormatStockLength(double lengthMm)
        {
            double metres = lengthMm / 1000.0;
            return metres.ToString(metres % 1 == 0 ? "0" : "0.###", CultureInfo.InvariantCulture) + "m";
        }
    }
}
