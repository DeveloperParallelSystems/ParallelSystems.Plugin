using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using ParallelSystemsPlugin.Compatibility;
using ParallelSystemsPlugin.Helpers;
using ParallelSystemsPlugin.Models.Configs;
using ParallelSystemsPlugin.Configs;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using static ParallelSystemsPlugin.Helpers.Elements;
using MigraColor = MigraDoc.DocumentObjectModel.Color;
using PdfDoc = MigraDoc.DocumentObjectModel.Document;
// ===== Aliases to remove ambiguity =====
using RvtDoc = Autodesk.Revit.DB.Document;
using MigraUnit = MigraDoc.DocumentObjectModel.Unit;

namespace ParallelSystemsPlugin.Reports.Procurement
{
    public static class BomBranchReport
    {
        private const string NO_PACKAGE_ASSIGNED = "NO PACKAGE ASSIGNED";
        private const string SITE_MEASURE_EXCLUDED_NOTE =
            "NOTE: This report does not include site-measured spools and branches";

        public static void Generate(RvtDoc doc, ProcurementConfig cfg)
        {
            ParallelSystemsPlugin.Classes.PdfRuntime.EnsureInitialized();
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));

            if (string.IsNullOrWhiteSpace(cfg.TargetFolder) || !Directory.Exists(cfg.TargetFolder))
                throw new InvalidOperationException("TargetFolder is empty or does not exist.");

            string outPath = Path.Combine(cfg.TargetFolder, "BOM-BRANCH REPORT.pdf");

            var culture = new CultureInfo("en-US");
            DateTime dt = (cfg.Date == default(DateTime)) ? DateTime.Today : cfg.Date;
            string dateText = dt.ToString("dddd, dd MMMM yyyy", culture);

            // Red note shown only when "Include Site Measure Items" is unchecked
            string note = cfg.IncludeSiteMeasure ? "" : SITE_MEASURE_EXCLUDED_NOTE;

            // Collect branches in active view
            List<BranchRow> rows = CollectBranchesFromActiveView(doc, cfg.IncludeSiteMeasure);

            if (rows.Count == 0)
                throw new InvalidOperationException("No branches found in the active view.");

            var byPackage = rows
                .GroupBy(r => ParallelSystemsPlugin.Helpers.ExcelReportExporter.GetPackageWorksheetName(r.PackageName),
                    StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => string.Equals(
                    g.Key,
                    NO_PACKAGE_ASSIGNED,
                    StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var master = PrepareSections(byPackage, cfg.GroupByPackage);

            if (cfg.ExportReportsToExcel)
            {
                ExportExcel(cfg, byPackage, master, note);
                return;
            }

            ExportPdf(cfg, master, dateText, note, outPath);
        }

        // -----------------------------
        // Data Models
        // -----------------------------
        private sealed class BranchRow
        {
            public ElementId ElementId { get; set; }
            public string SizeText { get; set; } = "";
            public double HeaderSort { get; set; }
            public double BranchSort { get; set; }
            public string Description { get; set; } = "";
            public string CentreToFaceText { get; set; } = "";
            public string EndPrep { get; set; } = "";
            public string PackageName { get; set; } = "";
        }

        private sealed class BranchTotal
        {
            public string Package { get; set; }
            public string SizeText { get; set; }
            public string Desc { get; set; }
            public string CentreToFaceText { get; set; }
            public string EndPrep { get; set; }
            public double HeaderSort { get; set; }
            public double BranchSort { get; set; }
            public int Qty { get; set; }
        }

        private sealed class BranchSection
        {
            public string Package { get; set; }
            public List<BranchTotal> Items { get; set; }
        }

        // -----------------------------
        // Grouping & Aggregation
        // -----------------------------
        private static List<BranchSection> PrepareSections(
            IEnumerable<IGrouping<string, BranchRow>> packages,
            bool groupByPackage)
        {
            return packages
                .SelectMany(package => package.Select(row => new
                {
                    Package = groupByPackage ? package.Key : "",
                    Row = row
                }))
                .GroupBy(x => new
                {
                    x.Package,
                    x.Row.SizeText,
                    x.Row.Description,
                    x.Row.CentreToFaceText,
                    x.Row.EndPrep
                })
                .Select(g => new BranchTotal
                {
                    Package = g.Key.Package,
                    SizeText = g.Key.SizeText ?? "",
                    Desc = g.Key.Description ?? "",
                    CentreToFaceText = g.Key.CentreToFaceText ?? "",
                    EndPrep = g.Key.EndPrep ?? "",
                    HeaderSort = g.Max(x => x.Row.HeaderSort),
                    BranchSort = g.Max(x => x.Row.BranchSort),
                    Qty = g.Count()
                })
                .OrderBy(item => item.HeaderSort)
                .ThenBy(item => item.BranchSort)
                .ThenBy(item => item.Desc)
                .ThenBy(item => item.CentreToFaceText)
                .ThenBy(item => item.EndPrep)
                .GroupBy(item => item.Package, StringComparer.OrdinalIgnoreCase)
                .OrderBy(package => string.Equals(package.Key, NO_PACKAGE_ASSIGNED, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(package => package.Key, StringComparer.OrdinalIgnoreCase)
                .Select(package => new BranchSection
                {
                    Package = package.Key,
                    Items = package.ToList()
                })
                .ToList();
        }

        // -----------------------------
        // Excel Export
        // -----------------------------
        private static void ExportExcel(
            ProcurementConfig cfg,
            List<IGrouping<string, BranchRow>> byPackage,
            List<BranchSection> master,
            string note)
        {
            var worksheets = new List<ParallelSystemsPlugin.Helpers.ExcelReportExporter.ExcelWorksheet>
            {
                BuildExcelSheet(cfg, master, note, null)
            };

            if (cfg.CreatePackageWorksheets && byPackage.Count > 1)
            {
                foreach (var packageGroup in byPackage)
                {
                    worksheets.Add(BuildExcelSheet(
                        cfg,
                        PrepareSections(new[] { packageGroup }, true),
                        note,
                        packageGroup.Key));
                }
            }

            ParallelSystemsPlugin.Helpers.ExcelReportExporter.SaveWorkbook(
                ParallelSystemsPlugin.Helpers.ExcelReportExporter.BuildOutputPath(cfg, "BOM-BRANCH REPORT"),
                worksheets);
        }

        private static ParallelSystemsPlugin.Helpers.ExcelReportExporter.ExcelWorksheet BuildExcelSheet(
            ProcurementConfig cfg,
            IEnumerable<BranchSection> sections,
            string note,
            string worksheetName)
        {
            var sheet = ParallelSystemsPlugin.Helpers.ExcelReportExporter.CreateReportSheet(
                cfg,
                "BOM-BRANCH REPORT",
                new[]
                {
                    "Qty",
                    "Size (HEADER X BRANCH)",
                    "Description",
                    "CENTRE OF HEADER TO FACE OF FLANGE(mm)",
                    "End Prep"
                },
                note);

            sheet.SetColumnWidth(1, 14);
            sheet.SetColumnWidth(2, 28);
            sheet.SetColumnWidth(3, 36);
            sheet.SetColumnWidth(4, 38);
            sheet.SetColumnWidth(5, 16);
            sheet.CenterColumns(1, 2);

            if (!string.IsNullOrWhiteSpace(worksheetName))
                sheet.Name = worksheetName;

            bool alt = false;
            bool showPackages = cfg.GroupByPackage || worksheetName != null;

            foreach (var packageGroup in sections)
            {
                if (packageGroup.Items == null || packageGroup.Items.Count == 0)
                    continue;

                if (showPackages)
                {
                    sheet.Add(
                        ParallelSystemsPlugin.Helpers.ExcelReportExporter.RowKind.Group,
                        packageGroup.Package);
                }

                foreach (var item in packageGroup.Items)
                {
                    sheet.Add(
                        alt
                            ? ParallelSystemsPlugin.Helpers.ExcelReportExporter.RowKind.AlternateData
                            : ParallelSystemsPlugin.Helpers.ExcelReportExporter.RowKind.Data,
                        item.Qty,
                        item.SizeText,
                        item.Desc,
                        item.CentreToFaceText,
                        item.EndPrep);
                    alt = !alt;
                }
            }

            if (!string.IsNullOrWhiteSpace(note))
            {
                sheet.Add(ParallelSystemsPlugin.Helpers.ExcelReportExporter.RowKind.Blank);
                sheet.Add(ParallelSystemsPlugin.Helpers.ExcelReportExporter.RowKind.RedNote, note);
            }

            return sheet;
        }

        // -----------------------------
        // PDF Export
        // -----------------------------
        private static void ExportPdf(
            ProcurementConfig cfg,
            List<BranchSection> master,
            string dateText,
            string note,
            string outPath)
        {
            PdfDoc pdf = new PdfDoc();
            DefineStyles(pdf);

            Section section = pdf.AddSection();
            section.PageSetup.Orientation = Orientation.Landscape;
            section.PageSetup.PageFormat = PageFormat.A4;
            section.PageSetup.TopMargin = MigraUnit.FromCentimeter(1.0);
            section.PageSetup.BottomMargin = MigraUnit.FromCentimeter(1.5);
            section.PageSetup.LeftMargin = MigraUnit.FromCentimeter(1.0);
            section.PageSetup.RightMargin = MigraUnit.FromCentimeter(1.0);

            ParallelSystemsPlugin.Helpers.PdfLayoutHelpers.AddFooter(section, "");

            DrawHeader(section, cfg, "BOM-BRANCH REPORT", dateText);

            foreach (var packageGroup in master)
            {
                if (packageGroup.Items == null || packageGroup.Items.Count == 0)
                    continue;

                if (cfg.GroupByPackage)
                    AddPackageHeader(section, packageGroup.Package);

                // Table: Qty | Size (HEADER X BRANCH) | Description | CENTRE OF HEADER TO FACE OF FLANGE(mm) | End Prep
                var table = section.AddTable();
                table.Borders.Width = 0.25;
                table.Borders.Color = Colors.LightGray;

                table.AddColumn(MigraUnit.FromCentimeter(2.2));  // Qty
                table.AddColumn(MigraUnit.FromCentimeter(5.5));  // Size (HEADER X BRANCH)
                table.AddColumn(MigraUnit.FromCentimeter(9.5));  // Description
                table.AddColumn(MigraUnit.FromCentimeter(6.8));  // CENTRE OF HEADER TO FACE OF FLANGE(mm)
                table.AddColumn(MigraUnit.FromCentimeter(3.7));  // End Prep

                var hr = table.AddRow();
                hr.HeadingFormat = true;
                hr.Shading.Color = Colors.WhiteSmoke;
                hr.Format.Font.Bold = true;
                hr.VerticalAlignment = VerticalAlignment.Center;

                hr.Cells[0].AddParagraph("Qty").Format.Alignment = ParagraphAlignment.Center;
                hr.Cells[1].AddParagraph("Size (HEADER X BRANCH)").Format.Alignment = ParagraphAlignment.Center;
                hr.Cells[2].AddParagraph("Description").Format.Alignment = ParagraphAlignment.Left;
                hr.Cells[3].AddParagraph("CENTRE OF HEADER TO\nFACE OF FLANGE(mm)").Format.Alignment = ParagraphAlignment.Center;
                hr.Cells[4].AddParagraph("End Prep").Format.Alignment = ParagraphAlignment.Left;

                bool alt = false;
                foreach (var item in packageGroup.Items)
                {
                    var r = table.AddRow();
                    r.VerticalAlignment = VerticalAlignment.Center;
                    if (alt)
                        r.Shading.Color = MigraColor.FromRgb(247, 247, 247);

                    r.Cells[0].AddParagraph(item.Qty.ToString(CultureInfo.InvariantCulture))
                        .Format.Alignment = ParagraphAlignment.Right;
                    r.Cells[1].AddParagraph(item.SizeText)
                        .Format.Alignment = ParagraphAlignment.Center;
                    r.Cells[2].AddParagraph(item.Desc)
                        .Format.Alignment = ParagraphAlignment.Left;
                    r.Cells[3].AddParagraph(item.CentreToFaceText)
                        .Format.Alignment = ParagraphAlignment.Left;
                    r.Cells[4].AddParagraph(item.EndPrep)
                        .Format.Alignment = ParagraphAlignment.Left;

                    alt = !alt;
                }

                section.AddParagraph().Format.SpaceAfter = MigraUnit.FromCentimeter(0.30);
            }

            if (!string.IsNullOrWhiteSpace(note))
            {
                var noteP = section.AddParagraph(note);
                noteP.Format.Font.Name = "Arial";
                noteP.Format.Font.Size = 10;
                noteP.Format.Font.Bold = true;
                noteP.Format.Font.Color = Colors.Red;
                noteP.Format.SpaceBefore = MigraUnit.FromCentimeter(0.25);
            }

            var renderer = new PdfDocumentRenderer() { Document = pdf };
            renderer.RenderDocument();
            renderer.PdfDocument.Save(outPath);
        }

        // -----------------------------
        // Collect Branches from Active View
        // -----------------------------
        private static List<BranchRow> CollectBranchesFromActiveView(RvtDoc doc, bool includeSiteMeasure)
        {
            var includeElement = Helpers.Elements.ProcurementSiteMeasureFilter(doc, includeSiteMeasure);
            if (doc.ActiveView == null) return new List<BranchRow>();

            var results = new List<BranchRow>();

            var fittings = new FilteredElementCollector(doc, doc.ActiveView.Id)
                .OfCategory(BuiltInCategory.OST_PipeFitting)
                .WhereElementIsNotElementType()
                .ToElements();

            foreach (var e in fittings)
            {
                if (!includeElement(e) || Helpers.Elements.IsDoNotSchedule(doc, e))
                    continue;

                string typeIdentity = GetElementTypeIdentity(e);
                string rawDesc = GetBestDescription(e);
                string classificationDescription = FirstNonEmptyParam(e, "Type", "Description", "Family and Type", "Type Name");

                if (!IsBranchFitting(typeIdentity, rawDesc, classificationDescription))
                    continue;

                // Size (HEADER X BRANCH), e.g., 250x200
                string rawSize = GetStringParam(e, BuiltInParameter.RBS_CALCULATED_SIZE);
                if (string.IsNullOrWhiteSpace(rawSize))
                    rawSize = FirstNonEmptyParamInstanceOrType(e, "Size", "Nominal Diameter", "Diameter", "DN");

                string sizeText = FormatHeaderXBranchSize(rawSize, e);
                var sortSizes = ExtractSizes(sizeText);
                double headerSort = sortSizes.Count > 0 ? sortSizes[0] : 0;
                double branchSort = sortSizes.Count > 1 ? sortSizes[1] : headerSort;

                string description = (string.IsNullOrWhiteSpace(rawDesc) ? typeIdentity : rawDesc).Trim();

                // Centre of Header to Face of Flange (mm)
                string centreToFace = GetCentreToFaceMm(e);

                // End Prep (matches BomCutListReport's mapped parameter first, with fallbacks)
                string mappedEndPrepParam = AppConfig.CurrentConfig?.PipeMapParameters?.EndPrep;
                string endPrep = !string.IsNullOrWhiteSpace(mappedEndPrepParam)
                    ? GetStringParamInstanceOrType(e, mappedEndPrepParam)
                    : "";

                if (string.IsNullOrWhiteSpace(endPrep))
                {
                    endPrep = FirstNonEmptyParamInstanceOrType(
                        e,
                        "End Prep",
                        "End Preparation",
                        "EndPrep",
                        "Connection Type");
                }

                // Package resolution
                string packageName = Helpers.Elements.GetStandardProcurementPackageName(doc, e);
                if (!includeSiteMeasure &&
                    e.AssemblyInstanceId == ElementId.InvalidElementId &&
                    e is FamilyInstance looseFitting &&
                    !BomFieldMaterialReport.GetLooseItemConnections(looseFitting).All(includeElement))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(packageName))
                    packageName = ResolvePackageFromConnectedPipe(doc, e);

                results.Add(new BranchRow
                {
                    ElementId = e.Id,
                    SizeText = sizeText,
                    HeaderSort = headerSort,
                    BranchSort = branchSort,
                    Description = description,
                    CentreToFaceText = centreToFace,
                    EndPrep = endPrep.Trim(),
                    PackageName = packageName ?? ""
                });
            }

            return results;
        }

        private static bool IsBranchFitting(string typeIdentity, string rawDesc, string classificationDesc)
        {
            string combined = $"{typeIdentity} {rawDesc} {classificationDesc}".ToUpperInvariant();
            return combined.Contains("BRANCH") ||
                   combined.Contains("WELDOLET") ||
                   combined.Contains("SOCKOLET") ||
                   combined.Contains("THREADOLET") ||
                   combined.Contains("OLET");
        }

        private static string FormatHeaderXBranchSize(string rawSize, Element e)
        {
            // Check explicit Header / Branch size parameters first if available
            string headerParam = FirstNonEmptyParamInstanceOrType(e, "Header Size", "Main Size", "Run Size", "Nominal Diameter 1");
            string branchParam = FirstNonEmptyParamInstanceOrType(e, "Branch Size", "Takeoff Size", "Nominal Diameter 2");

            var headerNums = ExtractSizes(headerParam);
            var branchNums = ExtractSizes(branchParam);
            if (headerNums.Count > 0 && branchNums.Count > 0)
            {
                return $"{FormatNumber(headerNums[0])}x{FormatNumber(branchNums[0])}";
            }

            var sizes = ExtractSizes(rawSize);
            if (sizes.Count >= 2)
            {
                // Header is typically the larger pipe, branch is the smaller pipe
                double header = sizes[0];
                double branch = sizes[sizes.Count - 1];
                if (branch > header)
                {
                    double tmp = header;
                    header = branch;
                    branch = tmp;
                }
                return $"{FormatNumber(header)}x{FormatNumber(branch)}";
            }

            if (sizes.Count == 1)
                return FormatNumber(sizes[0]);

            return (rawSize ?? "").Trim();
        }

        private static string GetCentreToFaceMm(Element e)
        {
            // Adjust parameter names here if your Revit family uses a specific shared parameter name
            string raw = FirstNonEmptyParamInstanceOrType(
                e,
                "CENTRE OF HEADER TO FACE OF FLANGE(mm)",
                "CENTRE OF HEADER TO FACE OF FLANGE",
                "Centre of Header to Face of Flange",
                "Center of Header to Face of Flange",
                "Centre to Face",
                "Center to Face",
                "Branch Length",
                "Takeoff Length",
                "Length");

            if (string.IsNullOrWhiteSpace(raw))
                return "";

            string trimmed = raw.Trim();
            if (trimmed.EndsWith("mm", StringComparison.OrdinalIgnoreCase))
                return trimmed;

            var nums = ExtractSizes(trimmed);
            if (nums.Count > 0)
                return $"{FormatNumber(nums[0])}mm";

            return trimmed;
        }

        private static List<double> ExtractSizes(string text)
        {
            var list = new List<double>();
            if (string.IsNullOrWhiteSpace(text)) return list;

            foreach (Match m in Regex.Matches(text, @"\d+(?:\.\d+)?"))
            {
                if (double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                    list.Add(val);
            }
            return list;
        }

        private static string FormatNumber(double val)
        {
            return val.ToString("0.###", CultureInfo.InvariantCulture);
        }

        // -----------------------------
        // Connected Pipe Package Lookup
        // -----------------------------
        private static string ResolvePackageFromConnectedPipe(RvtDoc doc, Element fitting)
        {
            foreach (Pipe pipe in GetConnectedPipesThroughVictaulicCouplings(fitting)
                .OrderBy(x => RevitApiCompatibility.GetElementIdValue(x.Id)))
            {
                string packageName = Helpers.Elements.GetStandardProcurementPackageName(doc, pipe);
                if (!string.IsNullOrWhiteSpace(packageName))
                    return packageName;
            }

            return "";
        }

        private static List<Pipe> GetConnectedPipesThroughVictaulicCouplings(Element fitting)
        {
            const int maximumCouplingHops = 8;
            var pipes = new List<Pipe>();
            var pipeIds = new HashSet<long>();
            var visited = new HashSet<long>();
            var queue = new Queue<ConnectionTraversalItem>();

            if (fitting == null)
                return pipes;

            visited.Add(RevitApiCompatibility.GetElementIdValue(fitting.Id));

            foreach (Element connected in GetDirectlyConnectedElements(fitting))
            {
                if (connected is Pipe pipe)
                {
                    AddConnectedPipe(pipes, pipeIds, pipe);
                }
                else if (IsTransparentVictaulicCoupling(connected))
                {
                    queue.Enqueue(new ConnectionTraversalItem { Element = connected, CouplingHops = 1 });
                }
            }

            while (queue.Count > 0)
            {
                ConnectionTraversalItem item = queue.Dequeue();
                Element current = item.Element;
                if (current == null || item.CouplingHops > maximumCouplingHops)
                    continue;

                long currentId = RevitApiCompatibility.GetElementIdValue(current.Id);
                if (!visited.Add(currentId))
                    continue;

                foreach (Element connected in GetDirectlyConnectedElements(current))
                {
                    long connectedId = RevitApiCompatibility.GetElementIdValue(connected.Id);
                    if (visited.Contains(connectedId))
                        continue;

                    if (connected is Pipe pipe)
                    {
                        AddConnectedPipe(pipes, pipeIds, pipe);
                    }
                    else if (item.CouplingHops < maximumCouplingHops && IsTransparentVictaulicCoupling(connected))
                    {
                        queue.Enqueue(new ConnectionTraversalItem
                        {
                            Element = connected,
                            CouplingHops = item.CouplingHops + 1
                        });
                    }
                }
            }

            return pipes;
        }

        private static void AddConnectedPipe(List<Pipe> pipes, HashSet<long> pipeIds, Pipe pipe)
        {
            if (pipe == null) return;
            long pipeId = RevitApiCompatibility.GetElementIdValue(pipe.Id);
            if (pipeIds.Add(pipeId))
                pipes.Add(pipe);
        }

        private static bool IsTransparentVictaulicCoupling(Element element)
        {
            if (!(element is FamilyInstance familyInstance) ||
                familyInstance.Category?.Id == null ||
                familyInstance.Category.Id != new ElementId(BuiltInCategory.OST_PipeFitting))
            {
                return false;
            }

            string identity = string.Join(
                    " ",
                    familyInstance.Name ?? "",
                    familyInstance.Symbol?.Name ?? "",
                    familyInstance.Symbol?.Family?.Name ?? "")
                .ToUpperInvariant();

            bool isVictaulic = identity.Contains("VICTAULIC") || identity.Contains("VIC-");
            bool isCoupling = identity.Contains("COUPLING");
            bool isRigidOrFlex =
                identity.Contains("RIGID") ||
                identity.Contains("FLEX") ||
                identity.Contains("07-W07") ||
                identity.Contains("77-W77");

            return isVictaulic && isCoupling && isRigidOrFlex;
        }

        private static List<Element> GetDirectlyConnectedElements(Element source)
        {
            var connected = new List<Element>();
            var seen = new HashSet<long>();
            FamilyInstance familyInstance = source as FamilyInstance;
            MEPCurve mepCurve = source as MEPCurve;
            ConnectorManager manager =
                familyInstance?.MEPModel?.ConnectorManager ??
                mepCurve?.ConnectorManager;

            if (manager == null)
                return connected;

            try
            {
                foreach (Connector connector in manager.Connectors)
                {
                    if (connector == null) continue;
                    foreach (Connector reference in connector.AllRefs)
                    {
                        Element owner = reference?.Owner;
                        if (owner == null || owner.Id == source.Id)
                            continue;

                        long ownerId = RevitApiCompatibility.GetElementIdValue(owner.Id);
                        if (seen.Add(ownerId))
                            connected.Add(owner);
                    }
                }
            }
            catch
            {
                // Keep unassigned if connector graph cannot be read
            }

            return connected;
        }

        private sealed class ConnectionTraversalItem
        {
            public Element Element { get; set; }
            public int CouplingHops { get; set; }
        }

        // -----------------------------
        // PDF Header & Styling Helpers
        // -----------------------------
        private static void DrawHeader(Section section, ProcurementConfig cfg, string title, string dateText)
        {
            var themeGreen = MigraColor.FromRgb(60, 130, 60);
            var themeGreenLight = MigraColor.FromRgb(232, 243, 232);
            var themeText = MigraColor.FromRgb(20, 60, 85);
            var themeLine = MigraColor.FromRgb(120, 170, 120);

            const double USABLE_WIDTH_CM = 27.7;

            var bandOuter = section.AddTable();
            bandOuter.Borders.Visible = false;
            bandOuter.AddColumn(MigraUnit.FromCentimeter(USABLE_WIDTH_CM));

            var bandRow = bandOuter.AddRow();
            bandRow.Height = MigraUnit.FromCentimeter(4.3);
            bandRow.VerticalAlignment = VerticalAlignment.Top;

            var bandCell = bandRow.Cells[0];
            bandCell.Shading.Color = themeGreenLight;

            bandCell.Borders.Top.Visible = true;
            bandCell.Borders.Top.Width = 2.0;
            bandCell.Borders.Top.Color = themeGreen;

            bandCell.Borders.Bottom.Visible = true;
            bandCell.Borders.Bottom.Width = 2.0;
            bandCell.Borders.Bottom.Color = themeGreen;

            var band = bandCell.Elements.AddTable();
            band.Borders.Visible = false;

            band.AddColumn(MigraUnit.FromCentimeter(0.8));
            band.AddColumn(MigraUnit.FromCentimeter(5.2));
            band.AddColumn(MigraUnit.FromCentimeter(13.5));
            band.AddColumn(MigraUnit.FromCentimeter(0.25));
            band.AddColumn(MigraUnit.FromCentimeter(7.2));
            band.AddColumn(MigraUnit.FromCentimeter(0.75));

            var row = band.AddRow();
            row.Height = MigraUnit.FromCentimeter(4.3);
            row.TopPadding = MigraUnit.FromCentimeter(0.20);
            row.BottomPadding = MigraUnit.FromCentimeter(0.15);

            // Logos
            var logoCell = row.Cells[1];
            logoCell.VerticalAlignment = VerticalAlignment.Top;

            var logos = logoCell.Elements.AddTable();
            logos.Borders.Visible = false;
            logos.AddColumn(MigraUnit.FromCentimeter(5.2));

            var lr1 = logos.AddRow();
            lr1.BottomPadding = MigraUnit.FromCentimeter(0.20);
            var lr2 = logos.AddRow();

            AddLogoFixedBox(lr1.Cells[0], cfg.CompanyLogoPath, MigraUnit.FromCentimeter(3.0), MigraUnit.FromCentimeter(1.25));
            AddLogoFixedBox(lr2.Cells[0], cfg.ClientLogoPath, MigraUnit.FromCentimeter(3.0), MigraUnit.FromCentimeter(1.25));

            // Title
            var titleCell = row.Cells[2];
            titleCell.VerticalAlignment = VerticalAlignment.Top;

            string titleText = string.IsNullOrWhiteSpace(title) ? "BOM-BRANCH REPORT" : title;
            double titleFont = FitFontSizeToWidth(titleText, 13.5, 30, 18);

            var titleP = titleCell.AddParagraph(titleText);
            titleP.Format.Font.Name = "Arial";
            titleP.Format.Font.Size = titleFont;
            titleP.Format.Font.Bold = true;
            titleP.Format.Font.Color = themeText;
            titleP.Format.SpaceBefore = 0;
            titleP.Format.SpaceAfter = MigraUnit.FromCentimeter(0.15);
            titleP.Format.Alignment = ParagraphAlignment.Left;
            titleP.Format.KeepTogether = true;

            var underline = titleCell.AddParagraph("\u00A0");
            underline.Format.Font.Size = 1;
            underline.Format.SpaceBefore = 0;
            underline.Format.SpaceAfter = MigraUnit.FromCentimeter(0.25);
            underline.Format.Borders.Bottom.Visible = true;
            underline.Format.Borders.Bottom.Width = 1.5;
            underline.Format.Borders.Bottom.Color = themeGreen;

            // Divider
            var dividerCell = row.Cells[3];
            dividerCell.VerticalAlignment = VerticalAlignment.Top;
            dividerCell.Borders.Left.Visible = true;
            dividerCell.Borders.Left.Width = 1.0;
            dividerCell.Borders.Left.Color = themeLine;

            // Right info
            var infoCell = row.Cells[4];
            infoCell.VerticalAlignment = VerticalAlignment.Top;

            const double INFO_WIDTH_CM = 7.2;
            var infoT = infoCell.Elements.AddTable();
            infoT.Borders.Visible = false;
            infoT.AddColumn(MigraUnit.FromCentimeter(INFO_WIDTH_CM));

            var hText = MigraUnit.FromCentimeter(1.05);
            var hLine = MigraUnit.FromCentimeter(0.20);

            var rDate = infoT.AddRow();
            rDate.Height = hText;
            rDate.VerticalAlignment = VerticalAlignment.Center;

            double dateFont = FitFontSizeToWidth(dateText, INFO_WIDTH_CM, 11, 8);
            var dateP = rDate.Cells[0].AddParagraph(dateText);
            dateP.Format.Alignment = ParagraphAlignment.Left;
            dateP.Format.Font.Name = "Arial";
            dateP.Format.Font.Size = dateFont;
            dateP.Format.Font.Color = Colors.DimGray;
            dateP.Format.SpaceBefore = 0;
            dateP.Format.SpaceAfter = 0;
            dateP.Format.KeepTogether = true;

            var rL1 = infoT.AddRow();
            rL1.Height = hLine;
            var l1 = rL1.Cells[0].AddParagraph("\u00A0");
            l1.Format.Font.Size = 1;
            l1.Format.SpaceBefore = 0;
            l1.Format.SpaceAfter = 0;
            l1.Format.Borders.Bottom.Visible = true;
            l1.Format.Borders.Bottom.Width = 0.75;
            l1.Format.Borders.Bottom.Color = themeLine;

            var rJN = infoT.AddRow();
            rJN.Height = hText;
            AddSingleLineKeyValue(
                rJN.Cells[0],
                "Job Number",
                cfg.JobNumber ?? "",
                INFO_WIDTH_CM,
                baseSizePt: 12,
                minSizePt: 8,
                keyColor: Colors.DimGray,
                valColor: Colors.DimGray,
                valBold: true);

            var rL2 = infoT.AddRow();
            rL2.Height = hLine;
            var l2 = rL2.Cells[0].AddParagraph("\u00A0");
            l2.Format.Font.Size = 1;
            l2.Format.SpaceBefore = 0;
            l2.Format.SpaceAfter = 0;
            l2.Format.Borders.Bottom.Visible = true;
            l2.Format.Borders.Bottom.Width = 0.75;
            l2.Format.Borders.Bottom.Color = themeLine;

            var rName = infoT.AddRow();
            rName.Height = hText;
            AddSingleLineKeyValue(
                rName.Cells[0],
                "Job Name",
                cfg.JobName ?? "",
                INFO_WIDTH_CM,
                baseSizePt: 12,
                minSizePt: 8,
                keyColor: Colors.DimGray,
                valColor: Colors.DimGray,
                valBold: true);

            section.AddParagraph().Format.SpaceAfter = MigraUnit.FromCentimeter(0.35);
        }

        private static void AddPackageHeader(Section section, string packageName)
        {
            string value = string.IsNullOrWhiteSpace(packageName) ? NO_PACKAGE_ASSIGNED : packageName.Trim();
            var p = section.AddParagraph("Package: " + value);
            p.Style = "H2";
            p.Format.SpaceBefore = MigraUnit.FromCentimeter(0.2);
            p.Format.SpaceAfter = MigraUnit.FromCentimeter(0.15);
        }

        private static void AddLogoFixedBox(Cell cell, string path, MigraUnit boxWidth, MigraUnit boxHeight)
        {
            cell.VerticalAlignment = VerticalAlignment.Top;
            var p = cell.AddParagraph();
            p.Format.Alignment = ParagraphAlignment.Left;
            p.Format.SpaceBefore = 0;
            p.Format.SpaceAfter = 0;

            if (!ParallelSystemsPlugin.Classes.PdfRuntime.IsSupportedImagePath(path))
                return;

            var img = p.AddImage(path);
            img.LockAspectRatio = true;
            img.Width = boxWidth;
            img.Height = boxHeight;
        }

        private static double CmToPoints(double cm) => (cm / 2.54) * 72.0;

        private static double FitFontSizeToWidth(string text, double maxWidthCm, double baseSizePt, double minSizePt)
        {
            if (string.IsNullOrWhiteSpace(text)) return baseSizePt;
            const double avgCharWidthFactor = 0.62;
            double safeWidthCm = Math.Max(0.0, maxWidthCm - 0.25);
            double maxWidthPt = CmToPoints(safeWidthCm);
            int charCount = text.Length;
            if (charCount <= 0) return baseSizePt;

            double required = maxWidthPt / (charCount * avgCharWidthFactor);
            if (required > baseSizePt) return baseSizePt;
            if (required < minSizePt) return minSizePt;
            return required;
        }

        private static void AddSingleLineKeyValue(
            Cell cell,
            string key,
            string value,
            double maxWidthCm,
            double baseSizePt,
            double minSizePt,
            MigraColor keyColor,
            MigraColor valColor,
            bool valBold = true)
        {
            key = key ?? "";
            value = value ?? "";
            const string NNBSP = "\u202F";

            string full = $"{key}:{NNBSP}{value}";
            double size = FitFontSizeToWidth(full, maxWidthCm, baseSizePt, minSizePt);

            var p = cell.AddParagraph();
            p.Format.SpaceBefore = 0;
            p.Format.SpaceAfter = 0;
            p.Format.Alignment = ParagraphAlignment.Left;
            p.Format.Font.Name = "Arial";
            p.Format.Font.Size = size;
            p.Format.KeepTogether = true;

            var k = p.AddFormattedText($"{key}:{NNBSP}");
            k.Font.Color = keyColor;
            k.Font.Bold = false;

            var v = p.AddFormattedText(value);
            v.Font.Color = valColor;
            v.Font.Bold = valBold;
        }

        private static void DefineStyles(PdfDoc doc)
        {
            var normal = doc.Styles["Normal"];
            normal.Font.Name = "Arial";
            normal.Font.Size = 10;

            var h2 = doc.Styles.AddStyle("H2", "Normal");
            h2.Font.Size = 12;
            h2.Font.Bold = true;
            h2.Font.Color = Colors.Black;
        }

        // -----------------------------
        // Revit Parameter Helpers
        // -----------------------------
        private static string GetBestDescription(Element e)
        {
            Helpers.Elements.AddToDebugLog(e);

            string description = FirstNonEmptyParamInstanceOrType(
                e, "BOM Description", "Description BOM", "Procurement Description", "Description");
            if (!string.IsNullOrWhiteSpace(description))
                return description;

            return FirstNonEmptyParam(e, "Type", "Family and Type", "Type Name") ?? "";
        }

        private static string GetElementTypeIdentity(Element e)
        {
            if (e is FamilyInstance fi && fi.Symbol != null)
            {
                string fam = fi.Symbol.FamilyName ?? "";
                string typ = fi.Symbol.Name ?? "";
                string combo = $"{fam} {typ}".Trim();
                if (!string.IsNullOrWhiteSpace(combo)) return combo;
            }

            string typeName = GetStringParam(e, BuiltInParameter.ALL_MODEL_TYPE_NAME);
            if (!string.IsNullOrWhiteSpace(typeName)) return typeName;

            return e.Name ?? "";
        }

        private static string FirstNonEmptyParamInstanceOrType(Element e, params string[] names)
        {
            foreach (string name in names)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                string value = GetStringParamInstanceOrType(e, name);
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
            return "";
        }

        private static string GetStringParamInstanceOrType(Element e, string paramName)
        {
            if (e == null || string.IsNullOrWhiteSpace(paramName)) return "";

            var pInst = e.LookupParameter(paramName);
            string vInst = pInst?.AsString() ?? pInst?.AsValueString();
            if (!string.IsNullOrWhiteSpace(vInst)) return vInst;

            var typeId = e.GetTypeId();
            if (typeId != ElementId.InvalidElementId)
            {
                var typeElem = e.Document.GetElement(typeId);
                var pType = typeElem?.LookupParameter(paramName);
                string vType = pType?.AsString() ?? pType?.AsValueString();
                if (!string.IsNullOrWhiteSpace(vType)) return vType;
            }

            return "";
        }

        private static string FirstNonEmptyParam(Element e, params string[] names)
        {
            foreach (var n in names)
            {
                if (string.IsNullOrWhiteSpace(n)) continue;
                string v = GetStringParam(e, n);
                if (!string.IsNullOrWhiteSpace(v)) return v;
            }
            return "";
        }

        private static string GetStringParam(Element e, string name)
        {
            if (e == null || string.IsNullOrWhiteSpace(name)) return "";
            var p = e.LookupParameter(name);
            return p?.AsString() ?? p?.AsValueString() ?? "";
        }

        private static string GetStringParam(Element e, BuiltInParameter bip)
        {
            var p = e?.get_Parameter(bip);
            return p?.AsValueString() ?? p?.AsString() ?? "";
        }
    }
}