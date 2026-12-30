#if REVIT2024_OR_GREATER
using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Linq;
using static ParallelSystemsPlugin.AutoSheet.LayoutGeometry;
using RegenerationFailedException = Autodesk.Revit.Exceptions.RegenerationFailedException;

namespace ParallelSystemsPlugin.AutoSheet
{
    public sealed class SheetLayoutResult
    {
        public string SheetNumber { get; internal set; }
        public int Scale { get; internal set; }
        public double LoweredMillimetres { get; internal set; }
        public bool PreparedFreshSheet { get; internal set; }
        public bool Committed { get; internal set; }
        public bool RepairedAtCurrentScales { get; internal set; }
        public List<string> Attempts { get; } = new List<string>();
    }

    internal sealed class AutoSheetRollbackException : InvalidOperationException
    {
        internal AutoSheetRollbackException(string message, Exception innerException)
            : base(message, innerException) { }
    }

    internal sealed class AutoSheetCentralModelUnavailableException : InvalidOperationException
    {
        internal AutoSheetCentralModelUnavailableException(string transactionName)
            : base($"{transactionName} failed because Revit could not obtain edit permission. "
                + "The central model is inaccessible. Restore access to the central model before retrying.") { }
    }

    /// <summary>Native port of Home.dyn's accepted original-marker layout workflow.</summary>
    public sealed partial class SheetLayoutService
    {
        private const double DefaultLabelGap = 5.0;
        private static readonly int[] AutomaticScales = { 5, 10, 20, 25, 50, 100 };
        private static readonly double[] LabelGaps = { DefaultLabelGap, 3.0, 2.0 };
        private static readonly IReadOnlyDictionary<string, string> TargetNames = new Dictionary<string, string>
        {
            { "plan", "Plan Detail" }, { "front", "Elevation Front" },
            { "left", "Elevation Left" }, { "iso", "3D Ortho" }
        };
        private static readonly string[] PlanMarkerRoles = { "left", "front" };
        private static readonly BuiltInCategory[] SectionMarkerCategories =
            { BuiltInCategory.OST_Viewers, BuiltInCategory.OST_Sections, BuiltInCategory.OST_ReferenceViewer };
        internal static IReadOnlyList<int> SupportedScales { get; } =
            Array.AsReadOnly(new[] { 10, 20, 25, 50, 100 });

        private readonly Document doc;
        private ViewSheet sheet;
        private Dictionary<string, Target> targets;
        private List<Marker> markers;
        private Dictionary<Target, LayoutRect> layoutGeometry;
        private LayoutRect page;
        private List<LayoutPart> obstacles;
        private double labelGap;
        private sealed class Target
        {
            internal View View;
            internal Viewport Port;
        }
        private sealed class Marker
        {
            internal View Source;
            internal Element Element;
            internal bool Vertical;
        }
        public SheetLayoutService(Document document) { doc = document ?? throw new ArgumentNullException(nameof(document)); }

        // preview performs the same committed transactions inside an outer rollback group.
        // It is used by integration QA; the ribbon calls the same method with preview=false.
        public SheetLayoutResult Run(ViewSheet activeSheet, int? requestedScale = null, bool preview = false)
        {
            if (doc.IsReadOnly || doc.IsModifiable) throw new InvalidOperationException("The project must be editable with no active transaction.");
            if (activeSheet == null || !activeSheet.Document.Equals(doc) || activeSheet.IsPlaceholder)
                throw new InvalidOperationException("Open an assembly sheet before running Layout.");
            if (requestedScale.HasValue && !SupportedScales.Contains(requestedScale.Value))
                throw new ArgumentOutOfRangeException(nameof(requestedScale), "Choose 1:10, 1:20, 1:25, 1:50, or 1:100.");
            sheet = activeSheet;
            targets = DiscoverTargets();
            var hiddenMarkers = FindHiddenPlanMarkers();
            if (!NeedsViewNameAndMarkerRepair(hiddenMarkers))
                return RunLayout(requestedScale, preview);

            const string operation = "AutoSheet Layout";
            using (var group = new TransactionGroup(doc, operation))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start the layout transaction group.");
                try
                {
                    RepairViewNamesAndMarkerVisibility(hiddenMarkers, preview: false, recoverEmptyPlan: true);
                    var result = RunLayout(requestedScale, preview);
                    if (preview)
                        RollBackGroup(group, "Layout preview");
                    else if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not commit the layout group.");
                    result.Committed = !preview;
                    return result;
                }
                catch (Exception error)
                {
                    if (!(error is AutoSheetRollbackException)) RollBackGroup(group, operation, error);
                    throw;
                }
            }
        }

        private SheetLayoutResult RunLayout(int? requestedScale, bool preview)
        {
            page = new LayoutRect(sheet.Outline.Min.U, sheet.Outline.Min.V, sheet.Outline.Max.U, sheet.Outline.Max.V);
            var result = new SheetLayoutResult { SheetNumber = sheet.SheetNumber };
            try
            {
                // EditFamily must happen before starting a document transaction.
                obstacles = ReadObstacles();
            }
            catch (InvalidOperationException error)
            {
                result.Attempts.Add(error.Message);
                return RepairAfterFailedLayout(result, preview);
            }
            if (requestedScale.HasValue)
            {
                double? lowered = TryLayoutAtScale(requestedScale.Value, LabelGaps, preview, result.Attempts);
                return lowered.HasValue ? CompleteLayout(requestedScale.Value, lowered.Value) : RepairAfterFailedLayout(result, preview);
            }

            var partialTrials = new List<(int Scale, double Gap, double LoweredMillimetres)>();
            // Scales run from largest drawing to smallest, with wider title gaps first.
            // A validated full allowance wins immediately in that order.
            foreach (int scale in AutomaticScales)
            {
                double? lowered = TryLayoutAtScale(scale, LabelGaps, preview, result.Attempts,
                    seekFullAllowance: true, partialTrials: partialTrials);
                if (lowered.HasValue) return CompleteLayout(scale, lowered.Value);
            }

            foreach (var scaleTrials in RankScaleTrials(partialTrials).GroupBy(trial => trial.Scale))
            {
                int scale = scaleTrials.Key;
                if (preview) return CompleteLayout(scale, scaleTrials.First().LoweredMillimetres);
                double? lowered = TryLayoutAtScale(scale, scaleTrials.Select(trial => trial.Gap), preview: false,
                    attempts: result.Attempts, seekFullAllowance: true);
                if (lowered.HasValue) return CompleteLayout(scale, lowered.Value);
            }
            return RepairAfterFailedLayout(result, preview);

            SheetLayoutResult CompleteLayout(int scale, double lowered)
            {
                result.Scale = scale;
                result.LoweredMillimetres = lowered;
                result.PreparedFreshSheet = true;
                result.Committed = !preview;
                return result;
            }
        }

        private double? TryLayoutAtScale(int scale, IEnumerable<double> gaps, bool preview, List<string> attempts,
            bool seekFullAllowance = false, List<(int Scale, double Gap, double LoweredMillimetres)> partialTrials = null)
        {
            using (var group = new TransactionGroup(doc, "AutoSheet Layout"))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start the layout transaction group.");
                try
                {
                    layoutGeometry = new Dictionary<Target, LayoutRect>();
                    HashSet<long> recoveredPlanModels;
                    using (var transaction = NewTransaction("Prepare section markers at drawing scale", out var preparationFailures))
                    {
                        foreach (var t in targets.Values)
                        {
                            if (t.View.Scale != scale) t.View.Scale = scale;
                        }
                        doc.Regenerate();
                        foreach (var t in targets.Values)
                        {
                            if (t.View.Scale != scale)
                                throw new InvalidOperationException(t.View.Name + $" did not accept scale 1:{scale}.");
                        }
                        recoveredPlanModels = PrepareLayoutMarkers(scale, scale);
                        Commit(transaction, preparationFailures);
                    }
                    // The preparation commit settles the projections once for all gaps at this scale.
                    foreach (double gap in gaps)
                    {
                        double? lowered = TryFitAtTitleGap(scale, gap, recoveredPlanModels, attempts,
                            seekFullAllowance, partialTrials);
                        if (!lowered.HasValue) continue;
                        if (preview)
                            RollBackGroup(group, "Layout preview");
                        else if (group.Assimilate() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit did not commit the layout group.");
                        return lowered;
                    }
                    RollBackGroup(group, "Layout");
                    return null;
                }
                catch (Exception error)
                {
                    if (error is AutoSheetRollbackException) throw;
                    RollBackGroup(group, "Layout", error);
                    if (error is RegenerationFailedException || error is AutoSheetCentralModelUnavailableException) throw;
                    attempts.Add($"1:{scale}: {error.Message}");
                    return null;
                }
                finally
                {
                    layoutGeometry = null;
                }
            }
        }

        private double? TryFitAtTitleGap(int scale, double gap, HashSet<long> recoveredPlanModels, List<string> attempts,
            bool seekFullAllowance, List<(int Scale, double Gap, double LoweredMillimetres)> partialTrials)
        {
            labelGap = gap;
            layoutGeometry.Clear();
            using (var group = new TransactionGroup(doc, "Fit prepared views at title gap"))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start the title gap transaction group.");
                try
                {
                    using (var transaction = NewTransaction("Fit prepared views to sheet", out var placementFailures))
                    {
                        doc.Regenerate();
                        VerifyRecoveredPlanModels(recoveredPlanModels);
                        VerifyMarkers(scale);
                        ReanchorTitles();
                        PlaceViews();
                        Commit(transaction, placementFailures);
                    }
                    double lowered;
                    using (var transaction = NewTransaction("Settle layout and reserve dimensioning space", out var settlingFailures))
                    {
                        doc.Regenerate();
                        ReanchorTitles();
                        PlaceViews();
                        lowered = LowerForDimensions(seekFullAllowance);
                        Commit(transaction, settlingFailures);
                    }
                    layoutGeometry.Clear();
                    ValidateCurrent();
                    VerifyRecoveredPlanModels(recoveredPlanModels);
                    VerifyMarkers(scale);

                    if (partialTrials != null && lowered < DimensioningAllowanceMm)
                    {
                        RollBackGroup(group, "Title gap trial");
                        partialTrials.Add((scale, gap, lowered));
                        return null;
                    }
                    if (group.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not commit the title gap trial.");
                    return lowered;
                }
                catch (Exception error)
                {
                    if (error is AutoSheetRollbackException) throw;
                    RollBackGroup(group, "Title gap trial", error);
                    if (error is RegenerationFailedException || error is AutoSheetCentralModelUnavailableException) throw;
                    attempts.Add($"1:{scale}, title gap {gap} mm: {error.Message}");
                    return null;
                }
            }
        }

        internal void RunWithoutScaling(ViewSheet activeSheet)
        {
            if (doc.IsReadOnly || doc.IsModifiable) throw new InvalidOperationException("The project must be editable with no active transaction.");
            if (activeSheet == null || !activeSheet.Document.Equals(doc) || activeSheet.IsPlaceholder)
                throw new InvalidOperationException("Select an assembly sheet before running Layout without Scaling.");

            sheet = activeSheet;
            targets = DiscoverTargets();
            var original = targets.ToDictionary(pair => pair.Key, pair =>
            {
                var target = pair.Value;
                var bounds = MeasureModelOnSheet(target, out var modelIds);
                return (Bounds: bounds, ModelIds: modelIds, Scale: target.View.Scale);
            });
            int planScale = original["plan"].Scale;
            int leftScale = original["left"].Scale;
            labelGap = DefaultLabelGap;

            const string operation = "Layout without Scaling";
            using (var group = new TransactionGroup(doc, operation))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start the layout transaction group.");
                try
                {
                    var hiddenMarkers = FindHiddenPlanMarkers();
                    if (NeedsViewNameAndMarkerRepair(hiddenMarkers))
                        RepairViewNamesAndMarkerVisibility(hiddenMarkers, preview: false, recoverEmptyPlan: true);

                    HashSet<long> recoveredPlanModels;
                    using (var transaction = NewTransaction("Prepare section markers at current scales", out var preparationFailures))
                    {
                        recoveredPlanModels = PrepareLayoutMarkers(planScale, leftScale);
                        Commit(transaction, preparationFailures);
                    }
                    using (var transaction = NewTransaction("Preserve drawing positions and align view titles", out var titleFailures))
                    {
                        doc.Regenerate();
                        foreach (var pair in targets)
                        {
                            var before = original[pair.Key];
                            if (before.Bounds != null)
                                RestoreDrawingPosition(pair.Value, before.Bounds,
                                    MeasureModelOnSheet(pair.Value, out _, before.ModelIds));
                        }
                        doc.Regenerate();
                        ReanchorTitles(alignAtCurrentPositions: true);
                        Commit(transaction, titleFailures);
                    }
                    foreach (var pair in targets)
                    {
                        var before = original[pair.Key];
                        var after = MeasureModelOnSheet(pair.Value, out _, before.ModelIds);
                        VerifyDrawingPosition(pair.Value, before.Bounds, after, before.Scale);
                    }
                    VerifyRecoveredPlanModels(recoveredPlanModels);
                    VerifyMarkers(planScale);
                    VerifyTitleAlignment();
                    VerifyPlanTitleTail();
                    if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not commit the layout group.");
                }
                catch (Exception error)
                {
                    RollBackGroup(group, operation, error);
                    throw;
                }
            }
        }

        private HashSet<long> PrepareLayoutMarkers(int planScale, int leftScale)
        {
            var recoveredPlanModels = PositionPlanCut(leftScale, recoverClippedPlan: true);
            markers = DiscoverMarkers();
            PrepareMarkers(planScale);
            var planPort = targets["plan"].Port;
            if (Label(planPort) != null)
            {
                planPort.LabelLineLength = SharedPlanFrontLineLength(
                    ModelOnSheet(targets["plan"]), ModelOnSheet(targets["front"]));
                doc.Regenerate();
                ExtendVerticalTailBelowPlanTitle();
            }
            return recoveredPlanModels;
        }

        private SheetLayoutResult RepairAfterFailedLayout(SheetLayoutResult result, bool preview)
        {
            try
            {
                RepairViewNamesAndMarkerVisibility(FindHiddenPlanMarkers(), preview, recoverEmptyPlan: true);
                result.RepairedAtCurrentScales = true;
                result.LoweredMillimetres = 0;
                result.Committed = !preview;
                return result;
            }
            catch (Exception error) when (!(error is AutoSheetRollbackException || error is RegenerationFailedException
                || error is AutoSheetCentralModelUnavailableException))
            {
                throw new InvalidOperationException("Layout could not fit the sheet, and repair at the current scales failed.\n\n"
                    + string.Join("\n", result.Attempts.Distinct()) + "\n\nRepair failed. " + error.Message, error);
            }
        }

        private bool NeedsViewNameAndMarkerRepair(ICollection<ElementId> hiddenMarkers) =>
            hiddenMarkers.Count > 0 || targets.Any(pair =>
                pair.Value.View.Name != TargetNames[pair.Key] ||
                TitleOnSheet(pair.Value.View)?.AsString() != TargetNames[pair.Key]);

        private static Parameter TitleOnSheet(View view) => view.get_Parameter(BuiltInParameter.VIEW_DESCRIPTION);

        // Repair annotations without running the layout solver or changing scales.
        public void FixViewNamesAndMarkerVisibility(ViewSheet activeSheet)
        {
            if (doc.IsReadOnly || doc.IsModifiable) throw new InvalidOperationException("The project must be editable with no active transaction.");
            if (activeSheet == null || !activeSheet.Document.Equals(doc) || activeSheet.IsPlaceholder)
                throw new InvalidOperationException("Select an assembly sheet before fixing view names and marker visibility.");
            sheet = activeSheet;
            targets = DiscoverTargets();
            RepairViewNamesAndMarkerVisibility(FindHiddenPlanMarkers(), preview: false);
        }

        private void RepairViewNamesAndMarkerVisibility(List<ElementId> hiddenMarkers, bool preview, bool recoverEmptyPlan = false)
        {
            if (hiddenMarkers.Count == 0) markers = DiscoverMarkers();
            var labels = targets.ToDictionary(p => p.Key, p => Label(p.Value.Port));
            var original = targets.ToDictionary(p => p.Key, p =>
            {
                var target = p.Value;
                var bounds = recoverEmptyPlan && p.Key == "plan"
                    ? MeasureModelOnSheet(target, out var modelIds)
                    : Project(target, ModelBounds(target.View, out modelIds));
                return (Bounds: bounds, ModelIds: modelIds, Scale: target.View.Scale);
            });
            var annotationIds = targets.ToDictionary(p => p.Key, p => AnnotationIds(p.Value.View));
            var plan = targets["plan"].View;
            using (var group = new TransactionGroup(doc, "Fix View Names and Marker Visibility"))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start the repair transaction group.");
                try
                {
                    if (hiddenMarkers.Count > 0)
                    {
                        using (var transaction = NewTransaction("Show elevation section markers in Plan Detail", out var visibilityFailures))
                        {
                            plan.UnhideElements(hiddenMarkers);
                            Commit(transaction, visibilityFailures);
                        }
                        markers = DiscoverMarkers();
                        annotationIds["plan"].UnionWith(AnnotationIds(plan));
                    }
                    HashSet<long> expectedPlanModels;
                    using (var transaction = NewTransaction("Fix section markers", out var markerFailures))
                    {
                        if (original["plan"].Bounds == null)
                        {
                            if (PositionPlanCut(original["left"].Scale, recoverClippedPlan: true) == null)
                                throw new InvalidOperationException(plan.Name + " has no measurable drawing content after section cut recovery.");
                        }
                        else
                        {
                            MoveHiddenPlanCut(original["left"].Scale);
                        }
                        // Correcting the cut can reveal model elements and annotations in Plan Detail.
                        ModelBounds(plan, out expectedPlanModels);
                        annotationIds["plan"].UnionWith(AnnotationIds(plan));
                        PrepareMarkers(original["plan"].Scale);
                        Commit(transaction, markerFailures);
                    }
                    using (var transaction = NewTransaction("Fix sheet labels and preserve drawing positions", out var labelFailures))
                    {
                        doc.Regenerate();
                        foreach (var pair in targets)
                        {
                            var target = pair.Value;
                            string name = TargetNames[pair.Key];
                            var title = TitleOnSheet(target.View);
                            if (title == null || (title.AsString() != name &&
                                (title.IsReadOnly || !title.Set(name))))
                                throw new InvalidOperationException(target.View.Name + " title on sheet could not be updated.");
                            if (target.View.Name != name)
                                target.View.Name = name;
                        }
                        doc.Regenerate();
                        ExtendVerticalTailBelowPlanTitle();
                        foreach (var pair in targets)
                        {
                            var before = original[pair.Key];
                            if (before.Bounds != null)
                                RestoreDrawingPosition(pair.Value, before.Bounds,
                                    MeasureModelOnSheet(pair.Value, out _, before.ModelIds));
                        }
                        doc.Regenerate();
                        // Preserve the other titles' sheet anchors, including any crop-induced shift.
                        foreach (var pair in targets.Where(p => p.Key != "plan"))
                        {
                            var before = labels[pair.Key];
                            var after = Label(pair.Value.Port);
                            if (before == null || after == null) continue;
                            var offset = pair.Value.Port.LabelOffset;
                            pair.Value.Port.LabelOffset = offset + new XYZ(before.X0 - after.X0, before.Y1 - after.Y1, 0);
                        }
                        ReanchorTitles(true);
                        Commit(transaction, labelFailures);
                    }
                    VerifyMarkers(original["plan"].Scale);
                    VerifyPlanTitleTail();
                    foreach (var pair in targets)
                    {
                        var before = original[pair.Key];
                        EnsureContent(pair.Value.View, pair.Key == "plan" ? expectedPlanModels : before.ModelIds, annotationIds[pair.Key]);
                        VerifyDrawingPosition(pair.Value, before.Bounds,
                            MeasureModelOnSheet(pair.Value, out _, before.ModelIds), before.Scale);
                        if (pair.Key != "plan" && labels[pair.Key] != null)
                        {
                            var title = Label(pair.Value.Port);
                            if (title == null || Math.Abs(title.X0 - labels[pair.Key].X0) > Mm(.1) ||
                                Math.Abs(title.Y1 - labels[pair.Key].Y1) > Mm(.1))
                                throw new InvalidOperationException(pair.Value.View.Name + " title position changed; repairs were rolled back.");
                        }
                    }
                    if (preview)
                        RollBackGroup(group, "Repair preview");
                    else if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not commit the repairs.");
                }
                catch (Exception error)
                {
                    if (!(error is AutoSheetRollbackException)) RollBackGroup(group, "Repair", error);
                    throw;
                }
            }
        }

        private static void RestoreDrawingPosition(Target target, LayoutRect before, LayoutRect after)
        {
            var shift = new XYZ(before.X - after.X, before.Y - after.Y, 0);
            if (!shift.IsZeroLength())
                target.Port.SetBoxCenter(target.Port.GetBoxCenter() + shift);
        }

        private static void VerifyDrawingPosition(Target target, LayoutRect before, LayoutRect after, int scale)
        {
            double tolerance = Mm(.1);
            if (target.View.Scale != scale || (before != null &&
                (Math.Abs(before.X0 - after.X0) > tolerance || Math.Abs(before.X1 - after.X1) > tolerance ||
                 Math.Abs(before.Y0 - after.Y0) > tolerance || Math.Abs(before.Y1 - after.Y1) > tolerance)))
                throw new InvalidOperationException(target.View.Name + " drawing position or scale changed; repairs were rolled back.");
        }

        private static void RollBackGroup(TransactionGroup group, string operation, Exception cause = null)
        {
            string message = $"{operation} rollback failed. Stop and inspect the project.";
            TransactionStatus status;
            try
            {
                status = group.GetStatus();
                if (status == TransactionStatus.Started) status = group.RollBack();
            }
            catch (Exception error)
            {
                throw new AutoSheetRollbackException(message,
                    cause == null ? error : new AggregateException(cause, error));
            }
            if (status != TransactionStatus.RolledBack)
                throw new AutoSheetRollbackException(message, cause);
        }

        private Transaction NewTransaction(string name, out LayoutFailures failures)
        {
            var t = new Transaction(doc, name);
            t.Start();
            failures = new LayoutFailures();
            t.SetFailureHandlingOptions(t.GetFailureHandlingOptions().SetFailuresPreprocessor(failures).SetClearAfterRollback(true));
            return t;
        }
        private sealed class LayoutFailures : IFailuresPreprocessor
        {
            internal readonly List<string> Errors = new List<string>();
            internal bool CentralModelUnavailable { get; private set; }

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                foreach (var failure in accessor.GetFailureMessages())
                {
                    if (failure.GetSeverity() == FailureSeverity.Warning)
                    {
                        accessor.DeleteWarning(failure);
                        continue;
                    }

                    Errors.Add(failure.GetDescriptionText());
                    CentralModelUnavailable |= failure.GetFailureDefinitionId() == BuiltInFailures.EditingFailures.BorrowElementsAtRisk;
                }

                return Errors.Count == 0 ? FailureProcessingResult.Continue : FailureProcessingResult.ProceedWithRollBack;
            }
        }
        private static void Commit(Transaction t, LayoutFailures failures)
        {
            string name = t.GetName();
            var status = t.Commit();
            if (status == TransactionStatus.Committed) return;
            if (failures.CentralModelUnavailable) throw new AutoSheetCentralModelUnavailableException(name);

            var details = string.Join("\n", failures.Errors.Where(message => !string.IsNullOrWhiteSpace(message)).Distinct());
            throw new InvalidOperationException(string.IsNullOrEmpty(details)
                ? $"Revit rejected '{name}' ({status})."
                : $"Revit rejected '{name}'.\n{details}");
        }

        private Dictionary<string, Target> DiscoverTargets()
        {
            var placed = sheet.GetAllViewports().Select(id => (Viewport)doc.GetElement(id))
                .Select(vp => new Target { Port = vp, View = (View)doc.GetElement(vp.ViewId) }).ToList();
            var found = new Dictionary<string, Target>();
            foreach (var p in TargetNames)
            {
                var hits = placed.Where(t =>
                {
                    string name = t.View.Name.Trim();
                    if (!name.StartsWith(p.Value, StringComparison.OrdinalIgnoreCase)) return false;
                    var suffix = name.Substring(p.Value.Length).Trim();
                    return suffix.All(c => c >= '0' && c <= '9');
                }).ToList();
                if (hits.Count != 1) throw new InvalidOperationException($"Expected one placed view named '{p.Value}'; found {hits.Count}.");
                var t = hits[0];
                if (t.Port.Pinned || t.View.IsTemplate || t.Port.Rotation != ViewportRotation.None)
                    throw new InvalidOperationException($"{p.Value} is pinned, rotated, or a template. Layout requires unrotated editable views.");
                if (t.View is View3D three && three.IsPerspective) throw new InvalidOperationException("Use an orthographic 3D view.");
                found.Add(p.Key, t);
            }
            return found;
        }
        private static long Id(ElementId id) => id?.Value ?? -1;
        private static bool MarkerCategory(Element e) => e != null && !(e is View) && e.Category != null &&
            SectionMarkerCategories.Any(category => Id(e.Category.Id) == (long)category);
        private ElementId LinkedView(Element e)
        {
            try { return ReferenceableViewUtils.GetReferencedViewId(doc, e.Id); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { return ElementId.InvalidElementId; }
        }
        private static bool MatchesMarkerName(Element marker, View source) =>
            string.Equals(marker.Name.Trim(), source.Name.Trim(), StringComparison.OrdinalIgnoreCase);

        private List<Element> VisiblePlanMarkers(View plan) => Visible(plan).Where(e => MarkerCategory(e) &&
            !e.IsHidden(plan) && e.CanBeHidden(plan) && e.get_BoundingBox(plan) != null).ToList();

        private List<ElementId> FindHiddenPlanMarkers()
        {
            var plan = targets["plan"].View;
            var visible = VisiblePlanMarkers(plan);
            var hidden = new List<ElementId>();
            foreach (string role in PlanMarkerRoles)
            {
                var source = targets[role].View;
                if (!(source is ViewSection) || visible.Any(e => MatchesMarkerName(e, source))) continue;

                bool IsHiddenCandidate(Element e) => MarkerCategory(e) && MatchesMarkerName(e, source) &&
                    e.IsHidden(plan) && e.CanBeHidden(plan);

                var paired = doc.GetElement(new ElementId(Id(source.Id) - 1));
                if (IsHiddenCandidate(paired))
                {
                    var linked = LinkedView(paired);
                    // Revit's original assembly section markers can lack an explicit reference.
                    if (linked == source.Id || linked == ElementId.InvalidElementId)
                    {
                        hidden.Add(paired.Id);
                        continue;
                    }
                }

                using (var collector = new FilteredElementCollector(doc)
                    .WherePasses(new ElementMulticategoryFilter(SectionMarkerCategories)).WhereElementIsNotElementType())
                {
                    var linked = collector.Where(e => IsHiddenCandidate(e) && LinkedView(e) == source.Id).Take(2).ToList();
                    if (linked.Count == 1) hidden.Add(linked[0].Id);
                }
            }
            return hidden;
        }

        private List<Marker> DiscoverMarkers()
        {
            var plan = targets["plan"].View;
            var all = VisiblePlanMarkers(plan);
            var found = new List<Marker>();
            foreach (string role in PlanMarkerRoles)
            {
                var source = targets[role].View;
                if (!(source is ViewSection)) throw new InvalidOperationException(source.Name + " must be a source section/detail view.");
                var candidates = all.Where(e => MatchesMarkerName(e, source)).ToList();
                var linked = candidates.Where(e => LinkedView(e) == source.Id).ToList();
                var eligible = linked.Count > 0 ? linked : candidates;
                if (eligible.Count != 1) throw new InvalidOperationException("Cannot uniquely identify the original " + source.Name + " marker in Plan Detail.");
                if (eligible[0].Pinned) throw new InvalidOperationException(source.Name + " marker is pinned.");
                found.Add(new Marker { Element = eligible[0], Source = source, Vertical = role == "left" });
            }
            return found;
        }

        private IEnumerable<Element> Visible(View view) => new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType();
        private static IEnumerable<XYZ> Corners(BoundingBoxXYZ bb)
        {
            foreach (double x in new[] { bb.Min.X, bb.Max.X })
            foreach (double y in new[] { bb.Min.Y, bb.Max.Y })
            foreach (double z in new[] { bb.Min.Z, bb.Max.Z }) yield return bb.Transform.OfPoint(new XYZ(x, y, z));
        }
        private static LayoutRect Bounds(BoundingBoxXYZ bb, View view)
        {
            if (bb == null) return null;
            var local = Corners(bb).Select(p => p - view.Origin).ToList();
            return new LayoutRect(local.Min(p => p.DotProduct(view.RightDirection)), local.Min(p => p.DotProduct(view.UpDirection)),
                local.Max(p => p.DotProduct(view.RightDirection)), local.Max(p => p.DotProduct(view.UpDirection)));
        }
        private LayoutRect ModelBounds(View view, out HashSet<long> ids, HashSet<long> annotationIds = null)
        {
            var bound = LayoutRect.Union(MeasureModelBounds(view, out ids, annotationIds: annotationIds));
            var crop = view.CropBoxActive ? view.CropBox : null;
            if (crop != null && (bound.Width > Math.Max(5, Math.Abs(crop.Max.X - crop.Min.X) * 1.6)
                || bound.Height > Math.Max(5, Math.Abs(crop.Max.Y - crop.Min.Y) * 1.6)))
                throw new InvalidOperationException(view.Name + " model bounds exceed the assembly crop neighborhood.");
            return bound;
        }
        private List<LayoutRect> MeasureModelBounds(View view, out HashSet<long> ids, HashSet<long> originalIds = null,
            HashSet<long> annotationIds = null)
        {
            ids = new HashSet<long>();
            var boxes = new List<LayoutRect>();
            foreach (var e in Visible(view))
            {
                var category = e.Category?.CategoryType;
                if (category != CategoryType.Model)
                {
                    if (annotationIds != null && category == CategoryType.Annotation && !e.IsHidden(view))
                        annotationIds.Add(Id(e.Id));
                    continue;
                }
                long id = Id(e.Id);
                if (originalIds != null && !originalIds.Contains(id)) continue;
                var b = Bounds(e.get_BoundingBox(view), view);
                if (b == null || b.Width <= 0 || b.Height <= 0) continue;
                boxes.Add(b); ids.Add(id);
            }
            return boxes;
        }

        private (HashSet<long> Models, HashSet<long> Annotations) ReadVisibleContent(View view)
        {
            var annotations = new HashSet<long>();
            ModelBounds(view, out var models, annotations);
            return (models, annotations);
        }

        private HashSet<long> AnnotationIds(View view) => new HashSet<long>(Visible(view)
            .Where(e => e.Category?.CategoryType == CategoryType.Annotation && !e.IsHidden(view)).Select(e => Id(e.Id)));
        private static LayoutRect OutlineRect(Outline outline)
        {
            if (outline == null) return null;
            XYZ a = outline.MinimumPoint, b = outline.MaximumPoint;
            if (new[] { a.X, a.Y, b.X, b.Y }.Any(v => double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 10000)
                || a.X >= b.X || a.Y >= b.Y) return null;
            return new LayoutRect(a.X, a.Y, b.X, b.Y);
        }
        private static LayoutRect PortBounds(Viewport vp) => OutlineRect(vp.GetBoxOutline())
            ?? throw new InvalidOperationException("Invalid viewport outline.");
        private static LayoutRect Label(Viewport vp) => OutlineRect(vp.GetLabelOutline());
        private static double LabelLineY(Viewport vp) => PortBounds(vp).Y0 + vp.LabelOffset.Y;
        private static LayoutRect PortFootprint(Viewport vp)
        {
            var label = Label(vp);
            return label == null ? PortBounds(vp) : LayoutRect.Union(new[] { PortBounds(vp), label });
        }
        private static Transform ModelToSheet(Target target)
        {
            var view = target.View;
            var transforms = view.GetModelToProjectionTransforms();
            if (transforms.Count != 1) throw new InvalidOperationException(view.Name + ": split crops are unsupported.");
            return target.Port.GetProjectionToSheetTransform().Multiply(transforms[0].GetModelToProjectionTransform());
        }
        private static LayoutRect Project(Target target, LayoutRect local)
        {
            var view = target.View;
            var modelToSheet = ModelToSheet(target);
            var points = new List<XYZ>();
            foreach (double x in new[] { local.X0, local.X1 })
            foreach (double y in new[] { local.Y0, local.Y1 })
                points.Add(modelToSheet.OfPoint(view.Origin + view.RightDirection * x + view.UpDirection * y));
            return new LayoutRect(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
        }
        private LayoutRect ModelOnSheet(Target target)
        {
            if (layoutGeometry == null) return Project(target, ModelBounds(target.View, out _));
            if (!layoutGeometry.TryGetValue(target, out var bounds))
            {
                bounds = MeasureVisibleLayoutGeometry(target.View);
                layoutGeometry.Add(target, bounds);
            }
            return Project(target, bounds);
        }

        private LayoutRect MeasureVisibleLayoutGeometry(View view)
        {
            var parts = new List<LayoutRect>();
            using (var options = new Options { View = view, IncludeNonVisibleObjects = false })
            {
                foreach (var element in Visible(view))
                {
                    var category = element.Category;
                    if (category?.CategoryType != CategoryType.Model || element is AssemblyInstance
                        || element.IsHidden(view) || view.GetCategoryHidden(category.Id)) continue;

                    var measured = VisibleElementGeometry(element, view, options);
                    if (measured != null)
                    {
                        parts.Add(measured);
                        continue;
                    }

                    var fallback = Bounds(element.get_BoundingBox(view), view);
                    if (fallback != null && fallback.Width > 0 && fallback.Height > 0)
                        parts.Add(fallback);
                }
            }
            return LayoutRect.Union(parts);
        }

        private static LayoutRect VisibleElementGeometry(Element element, View view, Options options)
        {
            var origin = view.Origin;
            var right = view.RightDirection;
            var up = view.UpDirection;
            double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity;
            double y0 = double.PositiveInfinity, y1 = double.NegativeInfinity;

            void Include(IEnumerable<XYZ> points, Transform transform)
            {
                foreach (var point in points)
                {
                    var local = transform.OfPoint(point) - origin;
                    double x = local.DotProduct(right), y = local.DotProduct(up);
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                    y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                }
            }

            void Read(GeometryElement geometry, Transform transform)
            {
                if (geometry == null) return;
                foreach (var item in geometry)
                {
                    switch (item)
                    {
                        case GeometryInstance instance:
                            Read(instance.GetSymbolGeometry(), transform.Multiply(instance.Transform));
                            break;
                        case Solid solid:
                            foreach (Edge edge in solid.Edges)
                                Include(edge.Tessellate(), transform);
                            // Curved faces can extend past all their edge vertices.
                            foreach (Face face in solid.Faces)
                                if (!(face is PlanarFace))
                                    Include(face.Triangulate().Vertices, transform);
                            break;
                        case Mesh mesh:
                            Include(mesh.Vertices, transform);
                            break;
                        case Curve curve when curve.IsBound:
                            Include(curve.Tessellate(), transform);
                            break;
                        case PolyLine line:
                            Include(line.GetCoordinates(), transform);
                            break;
                    }
                }
            }

            try
            {
                Read(element.get_Geometry(options), Transform.Identity);
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                return null;
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                return null;
            }
            return x0 <= x1 ? new LayoutRect(x0, y0, x1, y1) : null;
        }

        private LayoutRect MeasureModelOnSheet(Target target, out HashSet<long> ids, HashSet<long> originalIds = null)
        {
            // Plan cut recovery can reveal additional elements. Measure the same elements before and after.
            var bounds = MeasureModelBounds(target.View, out ids, originalIds);
            if (originalIds != null && !ids.SetEquals(originalIds))
                throw new InvalidOperationException(target.View.Name + " lost visible model geometry; repairs were rolled back.");
            return bounds.Count == 0 ? null : Project(target, LayoutRect.Union(bounds));
        }

        private LayoutDrawing ReadDrawing(Target target, LayoutRect model, bool includeTitle = true, bool checkFitLimits = true)
        {
            if (checkFitLimits && !new LayoutRect(model.X, model.Y, model.X, model.Y).Fits(PortBounds(target.Port).Expand(Mm(6))))
                throw new InvalidOperationException(target.View.Name + " model center projects outside its viewport.");
            var parts = new List<LayoutPart> { new LayoutPart("model", model) };
            var verticalMarker = includeTitle && target == targets["plan"] ? markers?.SingleOrDefault(m => m.Vertical) : null;
            foreach (var e in Visible(target.View))
            {
                if (e.Category == null || e.Category.CategoryType == CategoryType.Model || e.IsHidden(target.View)
                    || (layoutGeometry != null && e is AssemblyInstance)) continue;
                var b = Bounds(e.get_BoundingBox(target.View), target.View);
                if (b == null || b.Width <= 0 || b.Height <= 0) continue;
                var projected = Project(target, b);
                double? printableBottom = verticalMarker != null && verticalMarker.Element.Id == e.Id
                    ? PlanMarkerPrintableBottom(verticalMarker, projected) : null;
                parts.Add(new LayoutPart("annotation " + Id(e.Id), projected, printableBottom));
                if (checkFitLimits && parts.Count > 80)
                    throw new InvalidOperationException(target.View.Name + " exceeds the 80 printed-part layout limit.");
            }
            var label = Label(target.Port);
            if (includeTitle && label != null) parts.Add(new LayoutPart("title", label));
            var drawing = new LayoutDrawing { Parts = parts, X = model.X, Y = model.Y };
            if (checkFitLimits && (drawing.Bounds.Width > Mm(1500) || drawing.Bounds.Height > Mm(1500)))
                throw new InvalidOperationException(target.View.Name + " has implausibly large content bounds.");
            return drawing;
        }
        private Dictionary<string, LayoutDrawing> Drawings()
        {
            var drawings = targets.ToDictionary(p => p.Key, p => ReadDrawing(p.Value, ModelOnSheet(p.Value)));
            // Keep the Plan drawing center as the shared X anchor and retain
            // both views' actual printed bounds for collision checks.
            drawings["front"].X = drawings["plan"].X + FrontOffsetFromPlan();
            return drawings;
        }
        private double FrontOffsetFromPlan()
        {
            var plan = ModelToSheet(targets["plan"]);
            var front = ModelToSheet(targets["front"]);
            var planHorizontal = new XYZ(plan.BasisX.X, plan.BasisY.X, plan.BasisZ.X);
            var frontHorizontal = new XYZ(front.BasisX.X, front.BasisY.X, front.BasisZ.X);
            if (planHorizontal.DistanceTo(frontHorizontal) > 1e-8)
                throw new InvalidOperationException("Plan Detail and Elevation Front must project the same horizontal direction and scale.");

            // Matching horizontal projections make this offset the same for any
            // model point.
            var reference = targets["plan"].View.Origin;
            return front.OfPoint(reference).X - plan.OfPoint(reference).X;
        }

        private List<LayoutPart> ReadObstacles()
        {
            var result = new List<LayoutPart>();
            foreach (FamilyInstance tb in new FilteredElementCollector(doc, sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType())
            {
                var familyDoc = doc.EditFamily(tb.Symbol.Family);
                try
                {
                    var lines = new List<double[]>();
                    foreach (CurveElement e in new FilteredElementCollector(familyDoc).OfClass(typeof(CurveElement)))
                    {
                        var curve = e.GeometryCurve;
                        if (curve == null || !curve.IsBound) continue;
                        var a = tb.GetTransform().OfPoint(curve.GetEndPoint(0));
                        var b = tb.GetTransform().OfPoint(curve.GetEndPoint(1));
                        lines.Add(new[] { a.X, a.Y, b.X, b.Y });
                    }
                    result.AddRange(TableFrames(lines, page).Select(r => new LayoutPart("title-block table", r)));
                }
                finally { familyDoc.Close(false); }
            }
            var known = new HashSet<long>(targets.Values.Select(t => Id(t.Port.Id)));
            foreach (var id in sheet.GetAllViewports().Where(id => !known.Contains(Id(id))))
                result.Add(new LayoutPart("another viewport " + Id(id), PortFootprint((Viewport)doc.GetElement(id))));
            var headers = new List<double>();
            var extraCategories = new[] { BuiltInCategory.OST_GenericAnnotation, BuiltInCategory.OST_DetailComponents,
                BuiltInCategory.OST_RasterImages, BuiltInCategory.OST_RevisionClouds }.Select(c => (long)c).ToArray();
            foreach (var e in Visible(sheet))
            {
                if (e is Viewport || e.Category == null || Id(e.Category.Id) == (long)BuiltInCategory.OST_TitleBlocks) continue;
                if (e.ViewSpecific && e.OwnerViewId != sheet.Id) continue;
                if (!(e is ScheduleSheetInstance || e is TextNote || e is FamilyInstance) && !extraCategories.Contains(Id(e.Category.Id))) continue;
                var bb = e.get_BoundingBox(sheet);
                if (bb == null) continue;
                var points = Corners(bb).ToList();
                var r = new LayoutRect(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
                if (r.Width <= 0 || r.Height <= 0) continue;
                result.Add(new LayoutPart(e.Name + " " + Id(e.Id), r));
                if (e is TextNote text && new[] { "Mark", "Size", "Qty", "Description" }.Contains(text.Text.Trim())
                    && r.X0 > page.X0 + page.Width * .55 && r.Y1 > page.Y1 - Mm(45)) headers.Add(r.X0);
            }
            if (headers.Count == 0) throw new InvalidOperationException("BOM headers were not detected. Layout requires the sheet's BOM header labels (Mark, Size, Qty or Description).");
            double boundary = headers.Min() - Mm(10);
            if (boundary < page.X0 + .45 * page.Width) throw new InvalidOperationException("BOM boundary is implausibly far left.");
            result.Add(new LayoutPart("BOM clearance", new LayoutRect(boundary, page.Y1 - Mm(80), page.X1, page.Y1)));
            return result;
        }

        private static double DefaultTitleLineLength(double width) => Math.Min(Mm(40), Math.Max(Mm(22), width * .45));
        private static double SharedPlanFrontLineLength(LayoutRect plan, LayoutRect front) =>
            1.5 * DefaultTitleLineLength(Math.Max(plan.Width, front.Width));

        private void ReanchorTitles(bool planOnly = false, bool alignAtCurrentPositions = false)
        {
            var titleTargets = targets.Where(p => !planOnly || p.Key == "plan").ToList();
            var models = titleTargets.ToDictionary(p => p.Key, p => ModelOnSheet(p.Value));
            if (!planOnly)
            {
                double sharedLength = SharedPlanFrontLineLength(models["plan"], models["front"]);
                foreach (var pair in titleTargets)
                {
                    var port = pair.Value.Port;
                    if (Label(port) == null) continue;
                    port.LabelOffset = new XYZ(0, -Mm(labelGap), 0);
                    port.LabelLineLength = pair.Key == "plan" || pair.Key == "front"
                        ? sharedLength : DefaultTitleLineLength(PortBounds(port).Width) * (pair.Key == "iso" ? 1 : 1.5);
                }
            }
            doc.Regenerate();
            var labels = titleTargets.ToDictionary(p => p.Key, p => Label(p.Value.Port));
            var drawings = titleTargets.Where(p => labels[p.Key] != null)
                .ToDictionary(p => p.Key, p => ReadDrawing(p.Value, models[p.Key],
                    includeTitle: false, checkFitLimits: !alignAtCurrentPositions).Bounds);

            // Fit uses the future common model center. Fixed placements share an absolute sheet line.
            double ElevationReferenceY(string role) => alignAtCurrentPositions ? 0 : models[role].Y;
            double elevationLineOffset = double.PositiveInfinity;
            foreach (string role in new[] { "front", "left" })
            {
                if (!drawings.TryGetValue(role, out var drawing)) continue;
                double topAboveLine = labels[role].Y1 - LabelLineY(targets[role].Port);
                double lineOffset = drawing.Y0 - Mm(labelGap) - topAboveLine - ElevationReferenceY(role);
                elevationLineOffset = Math.Min(elevationLineOffset, lineOffset);
            }

            var desired = new Dictionary<string, (double Left, double Top)>();
            foreach (var pair in titleTargets)
            {
                var t = pair.Value;
                var label = labels[pair.Key];
                if (label == null) continue;
                if (label.Height > Mm(45)) throw new InvalidOperationException(t.View.Name + " title height exceeds 45 mm.");
                var model = models[pair.Key];
                var drawing = drawings[pair.Key];
                double left = drawing.X0, top = drawing.Y0 - Mm(labelGap);
                if (pair.Key == "plan")
                {
                    left = model.X0 - Mm(3);
                    top = PlanTitleTop(model);
                }
                else if (pair.Key == "front" || pair.Key == "left")
                {
                    left = model.X0 - Mm(2);
                    if (pair.Key == "front")
                    {
                        left = models["plan"].X0 - Mm(3);
                        if (!alignAtCurrentPositions) left += FrontOffsetFromPlan();
                    }
                    top = ElevationReferenceY(pair.Key) + elevationLineOffset + label.Y1 - LabelLineY(t.Port);
                }
                desired.Add(pair.Key, (left, top));
                var offset = t.Port.LabelOffset;
                t.Port.LabelOffset = new XYZ(offset.X + left - label.X0, offset.Y + top - label.Y1, 0);
            }
            doc.Regenerate();
            foreach (var goal in desired)
            {
                var actual = Label(targets[goal.Key].Port);
                if (actual == null || Math.Abs(actual.X0 - goal.Value.Left) > Mm(1.5) || Math.Abs(actual.Y1 - goal.Value.Top) > Mm(1.5))
                    throw new InvalidOperationException(goal.Key + " title failed to reach its geometry anchor.");
            }
        }
        private void PlaceViews()
        {
            var drawings = Drawings();
            var centers = Solve(drawings, page, obstacles);
            if (centers == null) throw new InvalidOperationException("No collision-free layout found at this scale.");
            MoveViews(drawings, centers);
            ValidateCurrent();
        }

        private void MoveViews(Dictionary<string, LayoutDrawing> drawings, Dictionary<string, double[]> centers)
        {
            foreach (var p in targets)
            {
                var before = p.Value.Port.GetBoxCenter();
                var goal = centers[p.Key]; var actual = drawings[p.Key];
                p.Value.Port.SetBoxCenter(before + new XYZ(goal[0] - actual.X, goal[1] - actual.Y, 0));
            }
            doc.Regenerate();
            ReanchorTitles();
        }
        private void ValidateCurrent()
        {
            var drawing = Drawings();
            string error = Validate(drawing.ToDictionary(p => p.Key, p => p.Value.Parts), page.Expand(-Mm(2)), obstacles);
            if (error != null) throw new InvalidOperationException(error);
            if (Math.Abs(drawing["front"].X - drawing["plan"].X) > Mm(.1))
                throw new InvalidOperationException("Front and Plan geometry are no longer aligned.");
            VerifyTitleAlignment();
            VerifyPlanTitleTail();
            if (drawing["front"].Y <= drawing["plan"].Y || drawing["left"].Y <= drawing["iso"].Y ||
                drawing["left"].X <= drawing["front"].X || drawing["iso"].X <= drawing["plan"].X)
                throw new InvalidOperationException("The required row or column ordering changed.");
        }

        private void VerifyTitleAlignment()
        {
            var planPort = targets["plan"].Port;
            var frontPort = targets["front"].Port;
            var leftPort = targets["left"].Port;
            var planTitle = Label(planPort);
            var frontTitle = Label(frontPort);
            if (frontTitle != null && planTitle != null)
            {
                if (Math.Abs(frontTitle.X0 - planTitle.X0) > Mm(.1))
                    throw new InvalidOperationException("Elevation Front and Plan Detail titles are no longer aligned.");
                if (Math.Abs(frontPort.LabelLineLength - planPort.LabelLineLength) > Mm(.1))
                    throw new InvalidOperationException("Elevation Front and Plan Detail title lines no longer match in length.");
            }
            if (frontTitle != null && Label(leftPort) != null && Math.Abs(LabelLineY(frontPort) - LabelLineY(leftPort)) > Mm(.1))
                throw new InvalidOperationException("Elevation Front and Elevation Left title lines are no longer aligned.");
        }
        private bool FitsAfterLowering(Dictionary<string, LayoutDrawing> drawings, double mm)
        {
            var moved = drawings.ToDictionary(p => p.Key, p => Translate(p.Value.Parts, 0, -Mm(mm)));
            return Validate(moved, page.Expand(-Mm(2)), obstacles) == null;
        }

        private bool TryRepositionForDimensioning(Dictionary<string, LayoutDrawing> drawings)
        {
            var centers = SolveWithDimensioningAllowance(drawings, page, obstacles);
            if (centers == null) return false;

            using (var placement = new SubTransaction(doc))
            {
                if (placement.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start the alternate placement.");
                MoveViews(drawings, centers);
                var repositioned = Drawings();
                if (FitsAfterLowering(repositioned, 0) && FitsAfterLowering(repositioned, DimensioningAllowanceMm))
                {
                    if (placement.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit could not commit the alternate placement.");
                    return true;
                }

                if (placement.RollBack() != TransactionStatus.RolledBack)
                    throw new InvalidOperationException("Revit could not restore the initial placement.");
                return false;
            }
        }

        private double LowerForDimensions(bool seekFullAllowance)
        {
            var drawings = Drawings();
            if (seekFullAllowance && !FitsAfterLowering(drawings, DimensioningAllowanceMm)
                && TryRepositionForDimensioning(drawings))
                drawings = Drawings();

            for (double mm = DimensioningAllowanceMm; mm >= 0; mm -= .5)
            {
                if (!FitsAfterLowering(drawings, mm)) continue;
                foreach (var t in targets.Values) t.Port.SetBoxCenter(t.Port.GetBoxCenter() - new XYZ(0, Mm(mm), 0));
                doc.Regenerate(); ValidateCurrent(); return mm;
            }
            throw new InvalidOperationException("No safe position for dimensioning clearance.");
        }
    }
}
#endif
