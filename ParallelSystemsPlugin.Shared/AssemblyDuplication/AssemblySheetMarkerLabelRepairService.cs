using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using ParallelSystemsPlugin.Compatibility;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ParallelSystemsPlugin.AssemblyDuplication
{
    /// <summary>
    /// Automatically repairs duplicated assembly sheet section markers and labels
    /// (ported from AutoSheet's FixMarkersAndLabels workflow) without changing scales
    /// or re-running full sheet layout.
    /// </summary>
    internal sealed class AssemblySheetMarkerLabelRepairService
    {
        private const double PlanMarkerGapMm = 3.0;
        private const double PlanMarkerToleranceMm = 0.1;
        private const double PlanMarkerTailPastCrossingMm = 16.0;
        private const double PlanMarkerTailToleranceMm = 1.0;
        private const double PlanTitleClearanceMm = 3.0;
        private const double PlanCutClearanceMm = 30.0;
        private const double DefaultLabelGap = 5.0;
        private static readonly int[] AutomaticScales = { 20, 25, 10, 50, 100 };
        private static readonly Guid FrontCorrectionSchemaId = new Guid("8b31f32a-280a-4e73-8341-fb82a6433790");

        private readonly Document doc;
        private ViewSheet sheet;
        private Dictionary<string, Target> targets;
        private List<Marker> markers;

        private sealed class Rect
        {
            internal readonly double X0, Y0, X1, Y1;

            internal Rect(double x0, double y0, double x1, double y1)
            {
                X0 = Math.Min(x0, x1);
                X1 = Math.Max(x0, x1);
                Y0 = Math.Min(y0, y1);
                Y1 = Math.Max(y0, y1);
            }

            internal double Width => X1 - X0;
            internal double Height => Y1 - Y0;
            internal double X => (X0 + X1) / 2.0;
            internal double Y => (Y0 + Y1) / 2.0;

            internal Rect Expand(double d) => new Rect(X0 - d, Y0 - d, X1 + d, Y1 + d);
            internal bool Fits(Rect b) => X0 >= b.X0 - 1e-7 && X1 <= b.X1 + 1e-7 && Y0 >= b.Y0 - 1e-7 && Y1 <= b.Y1 + 1e-7;

            internal static Rect Union(IEnumerable<Rect> rectangles)
            {
                var r = rectangles.ToList();
                if (r.Count == 0)
                    throw new InvalidOperationException("No measurable drawing content.");
                return new Rect(
                    r.Min(b => b.X0),
                    r.Min(b => b.Y0),
                    r.Max(b => b.X1),
                    r.Max(b => b.Y1));
            }
        }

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

        private sealed class RepairFailuresPreprocessor : IFailuresPreprocessor
        {
            internal readonly List<string> Errors = new List<string>();

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
                {
                    if (failure.GetSeverity() == FailureSeverity.Warning)
                    {
                        accessor.DeleteWarning(failure);
                        continue;
                    }

                    Errors.Add(failure.GetDescriptionText());
                }

                return Errors.Count == 0
                    ? FailureProcessingResult.Continue
                    : FailureProcessingResult.ProceedWithRollBack;
            }
        }

        private AssemblySheetMarkerLabelRepairService(Document document)
        {
            doc = document ?? throw new ArgumentNullException(nameof(document));
        }

        internal static void TryApplyToDuplicatedSheet(
            Document document,
            ViewSheet targetSheet,
            AssemblyDocumentationEvidence evidence,
            bool allowRecoverableRepairs)
        {
#if REVIT2022_OR_GREATER
            if (document == null || targetSheet == null || !targetSheet.IsValidObject || targetSheet.IsPlaceholder)
                return;

            try
            {
                var service = new AssemblySheetMarkerLabelRepairService(document);
                service.FixMarkersAndLabels(targetSheet);
                evidence?.Observations.Add(
                    "MARKER/LABEL REPAIR | Sheet '" + targetSheet.SheetNumber +
                    "' (" + Id(targetSheet.Id) + ") markers and labels repaired.");
            }
            catch (Exception ex)
            {
                evidence?.Observations.Add(
                    "MARKER/LABEL REPAIR SKIPPED | Sheet '" + targetSheet.SheetNumber +
                    "' (" + Id(targetSheet.Id) + "): " + ex.Message);
                if (!allowRecoverableRepairs)
                    throw;
                evidence?.Repairs.Add(new AssemblyDocumentationRepairItem
                {
                    Kind = "Marker and label repair",
                    ViewName = targetSheet.SheetNumber,
                    SourceElementId = Id(targetSheet.Id).ToString(),
                    Action = "Check Plan Detail section markers and view titles manually on sheet '" +
                        targetSheet.SheetNumber + "': " + ex.Message
                });
            }
#else
            evidence?.Observations.Add(
                "MARKER/LABEL REPAIR | Skipped on Revit 2021 (requires Revit 2022+ viewport projection/label API).");
#endif
        }

#if REVIT2022_OR_GREATER
        private static double Mm(double value) => value / 304.8;
        private static long Id(ElementId id) => RevitApiCompatibility.GetElementIdValue(id);

        private static double PlanMarkerTargetCut(double modelEdge, double markerEdge, double cut, int scale) =>
            modelEdge - Mm((PlanMarkerGapMm + PlanMarkerToleranceMm) * scale) - Math.Max(0, markerEdge - cut);

        private void FixMarkersAndLabels(ViewSheet activeSheet)
        {
            if (doc.IsReadOnly || doc.IsModifiable)
                throw new InvalidOperationException("The project must be editable with no active transaction.");
            if (activeSheet == null || !activeSheet.Document.Equals(doc) || activeSheet.IsPlaceholder)
                throw new InvalidOperationException("Select an assembly sheet before fixing markers and labels.");

            sheet = activeSheet;
            targets = DiscoverTargets(allowNumericSuffix: true);
            markers = DiscoverMarkers();

            var positions = targets.ToDictionary(p => p.Key, p => ModelOnSheet(p.Value));
            var labels = targets.ToDictionary(p => p.Key, p => Label(p.Value.Port));
            var scales = targets.ToDictionary(p => p.Key, p => p.Value.View.Scale);
            var modelIds = targets.ToDictionary(p => p.Key, p =>
            {
                ModelBounds(p.Value.View, out HashSet<long> ids);
                return ids;
            });
            var annotationIds = targets.ToDictionary(p => p.Key, p => AnnotationIds(p.Value.View));

            using (var group = new TransactionGroup(doc, "Fix Markers and Labels"))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start the repair transaction group.");

                try
                {
                    using (Transaction transaction = NewTransaction("Fix Markers and Labels", out RepairFailuresPreprocessor repairFailures))
                    {
                        MoveHiddenPlanCut(scales["left"]);
                        PrepareMarkers(scales["plan"]);

                        var titles = new Dictionary<string, string>
                        {
                            { "plan", "Plan Detail" },
                            { "left", "Elevation Left" },
                            { "front", "Elevation Front" },
                            { "iso", "3D Ortho" }
                        };
                        bool anyNameOrTitleChanged = false;
                        foreach (KeyValuePair<string, Target> pair in targets)
                        {
                            Target target = pair.Value;
                            Parameter title = target.View.get_Parameter(BuiltInParameter.VIEW_DESCRIPTION);
                            if (title == null)
                                throw new InvalidOperationException(target.View.Name + " title on sheet could not be updated.");
                            if (title.AsString() != titles[pair.Key])
                            {
                                if (title.IsReadOnly || !title.Set(titles[pair.Key]))
                                    throw new InvalidOperationException(target.View.Name + " title on sheet could not be updated.");
                                anyNameOrTitleChanged = true;
                            }
                            if (target.View.Name != titles[pair.Key])
                            {
                                target.View.Name = titles[pair.Key];
                                anyNameOrTitleChanged = true;
                            }
                        }

                        if (anyNameOrTitleChanged)
                            doc.Regenerate();

                        ExtendVerticalTailBelowPlanTitle();

                        bool anyViewportMoved = false;
                        foreach (KeyValuePair<string, Target> pair in targets)
                        {
                            Target target = pair.Value;
                            if (RestoreDrawingPosition(target, positions[pair.Key], ModelOnSheet(target)))
                                anyViewportMoved = true;
                        }

                        if (anyViewportMoved)
                            doc.Regenerate();

                        // Preserve the other titles' sheet anchors, including any crop-induced shift.
                        foreach (KeyValuePair<string, Target> pair in targets.Where(p => p.Key != "plan"))
                        {
                            Rect before = labels[pair.Key];
                            Rect after = Label(pair.Value.Port);
                            if (before == null || after == null)
                                continue;
                            double dx = before.X0 - after.X0;
                            double dy = before.Y1 - after.Y1;
                            if (Math.Abs(dx) > 1e-6 || Math.Abs(dy) > 1e-6)
                            {
                                XYZ offset = pair.Value.Port.LabelOffset;
                                pair.Value.Port.LabelOffset = offset + new XYZ(dx, dy, 0);
                            }
                        }

                        ReanchorPlanTitle();
                        Commit(transaction, repairFailures);
                    }

                    VerifyMarkers(scales["plan"]);
                    VerifyPlanTitleTail();
                    foreach (KeyValuePair<string, Target> pair in targets)
                    {
                        EnsureContent(pair.Value.View, modelIds[pair.Key], annotationIds[pair.Key]);
                        VerifyDrawingPosition(pair.Value, positions[pair.Key], ModelOnSheet(pair.Value), scales[pair.Key]);
                        if (pair.Key != "plan" && labels[pair.Key] != null)
                        {
                            Rect title = Label(pair.Value.Port);
                            if (title == null ||
                                Math.Abs(title.X0 - labels[pair.Key].X0) > Mm(0.1) ||
                                Math.Abs(title.Y1 - labels[pair.Key].Y1) > Mm(0.1))
                            {
                                throw new InvalidOperationException(pair.Value.View.Name + " title position changed; repairs were rolled back.");
                            }
                        }
                    }

                    if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not commit the marker and label repairs.");
                }
                catch
                {
                    if (group.GetStatus() == TransactionStatus.Started)
                    {
                        try { group.RollBack(); } catch { }
                    }
                    throw;
                }
            }
        }

        private Transaction NewTransaction(string name, out RepairFailuresPreprocessor failures)
        {
            var t = new Transaction(doc, name);
            t.Start();
            failures = new RepairFailuresPreprocessor();
            t.SetFailureHandlingOptions(
                t.GetFailureHandlingOptions()
                    .SetFailuresPreprocessor(failures)
                    .SetClearAfterRollback(true));
            return t;
        }

        private static void Commit(Transaction t, RepairFailuresPreprocessor failures)
        {
            string name = t.GetName();
            TransactionStatus status = t.Commit();
            if (status == TransactionStatus.Committed)
                return;

            string details = string.Join("\n", failures.Errors.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct());
            throw new InvalidOperationException(string.IsNullOrEmpty(details)
                ? "Revit rejected '" + name + "' (" + status + ")."
                : "Revit rejected '" + name + "'.\n" + details);
        }

        private Dictionary<string, Target> DiscoverTargets(bool allowNumericSuffix)
        {
            List<Target> placed = sheet.GetAllViewports()
                .Select(id => (Viewport)doc.GetElement(id))
                .Where(vp => vp != null)
                .Select(vp => new Target { Port = vp, View = doc.GetElement(vp.ViewId) as View })
                .Where(t => t.View != null)
                .ToList();

            var names = new Dictionary<string, string>
            {
                { "plan", "Plan Detail" },
                { "front", "Elevation Front" },
                { "left", "Elevation Left" },
                { "iso", "3D Ortho" }
            };

            var found = new Dictionary<string, Target>();
            foreach (KeyValuePair<string, string> p in names)
            {
                List<Target> hits = placed.Where(t =>
                {
                    string name = t.View.Name.Trim();
                    if (string.Equals(name, p.Value, StringComparison.OrdinalIgnoreCase))
                        return true;
                    return allowNumericSuffix &&
                        name.StartsWith(p.Value, StringComparison.OrdinalIgnoreCase) &&
                        name.Substring(p.Value.Length).Trim().Length > 0 &&
                        name.Substring(p.Value.Length).Trim().All(c => c >= '0' && c <= '9');
                }).ToList();

                if (hits.Count != 1)
                    throw new InvalidOperationException("Expected one placed view named '" + p.Value + "'; found " + hits.Count + ".");

                Target t = hits[0];
                if (t.Port.Pinned || t.View.IsTemplate || t.Port.Rotation != ViewportRotation.None)
                    throw new InvalidOperationException(p.Value + " is pinned, rotated, or a template.");
                if (t.View is View3D three && three.IsPerspective)
                    throw new InvalidOperationException("Use an orthographic 3D view.");
                found.Add(p.Key, t);
            }
            return found;
        }

        private static bool MarkerCategory(Element e) =>
            e != null && !(e is View) && e.Category != null &&
            (Id(e.Category.Id) == (long)BuiltInCategory.OST_Viewers ||
             Id(e.Category.Id) == (long)BuiltInCategory.OST_Sections ||
             Id(e.Category.Id) == (long)BuiltInCategory.OST_ReferenceViewer);

        private ElementId LinkedView(Element e)
        {
            try { return ReferenceableViewUtils.GetReferencedViewId(doc, e.Id); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { return ElementId.InvalidElementId; }
        }

        private List<Marker> DiscoverMarkers()
        {
            View plan = targets["plan"].View;
            List<Element> all = Visible(plan).Where(MarkerCategory).ToList();
            var found = new List<Marker>();
            foreach (string role in new[] { "left", "front" })
            {
                View source = targets[role].View;
                if (!(source is ViewSection))
                    throw new InvalidOperationException(source.Name + " must be a source section/detail view.");

                List<Element> candidates = all.Where(e =>
                    string.Equals(e.Name.Trim(), source.Name.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    !e.IsHidden(plan) && e.CanBeHidden(plan) &&
                    Bounds(e.get_BoundingBox(plan), plan) != null).ToList();
                List<Element> linked = candidates.Where(e => LinkedView(e) == source.Id).ToList();
                List<Element> eligible = linked.Count > 0 ? linked : candidates;
                if (eligible.Count != 1)
                    throw new InvalidOperationException("Cannot uniquely identify the original " + source.Name + " marker in Plan Detail.");
                if (eligible[0].Pinned)
                    throw new InvalidOperationException(source.Name + " marker is pinned.");
                found.Add(new Marker { Element = eligible[0], Source = source, Vertical = role == "left" });
            }
            return found;
        }

        private IEnumerable<Element> Visible(View view) =>
            new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType();

        private static IEnumerable<XYZ> Corners(BoundingBoxXYZ bb)
        {
            foreach (double x in new[] { bb.Min.X, bb.Max.X })
            foreach (double y in new[] { bb.Min.Y, bb.Max.Y })
            foreach (double z in new[] { bb.Min.Z, bb.Max.Z })
                yield return bb.Transform.OfPoint(new XYZ(x, y, z));
        }

        private static Rect Bounds(BoundingBoxXYZ bb, View view)
        {
            if (bb == null)
                return null;
            List<XYZ> local = Corners(bb).Select(p => p - view.Origin).ToList();
            return new Rect(
                local.Min(p => p.DotProduct(view.RightDirection)),
                local.Min(p => p.DotProduct(view.UpDirection)),
                local.Max(p => p.DotProduct(view.RightDirection)),
                local.Max(p => p.DotProduct(view.UpDirection)));
        }

        private Rect ModelBounds(View view, out HashSet<long> ids)
        {
            Rect bound = Rect.Union(MeasureModelBounds(view, out ids));
            BoundingBoxXYZ crop = view.CropBox;
            if (crop != null &&
                (bound.Width > Math.Max(5.0, Math.Abs(crop.Max.X - crop.Min.X) * 1.6) ||
                 bound.Height > Math.Max(5.0, Math.Abs(crop.Max.Y - crop.Min.Y) * 1.6)))
            {
                throw new InvalidOperationException(view.Name + " model bounds exceed the assembly crop neighborhood.");
            }
            return bound;
        }

        private List<Rect> MeasureModelBounds(View view, out HashSet<long> ids)
        {
            ids = new HashSet<long>();
            var boxes = new List<Rect>();
            foreach (Element e in Visible(view).Where(e => e.Category?.CategoryType == CategoryType.Model))
            {
                Rect b = Bounds(e.get_BoundingBox(view), view);
                if (b == null || b.Width <= 0 || b.Height <= 0)
                    continue;
                boxes.Add(b);
                ids.Add(Id(e.Id));
            }
            return boxes;
        }

        private HashSet<long> AnnotationIds(View view) =>
            new HashSet<long>(Visible(view)
                .Where(e => e.Category?.CategoryType == CategoryType.Annotation && !e.IsHidden(view))
                .Select(e => Id(e.Id)));

        private static Rect OutlineRect(Outline outline)
        {
            if (outline == null)
                return null;
            XYZ a = outline.MinimumPoint;
            XYZ b = outline.MaximumPoint;
            if (new[] { a.X, a.Y, b.X, b.Y }.Any(v => double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 10000) ||
                a.X >= b.X || a.Y >= b.Y)
            {
                return null;
            }
            return new Rect(a.X, a.Y, b.X, b.Y);
        }

        private static Rect Label(Viewport vp) => OutlineRect(vp.GetLabelOutline());

        private static Transform ModelToSheet(Target target)
        {
            View view = target.View;
            IList<TransformWithBoundary> transforms = view.GetModelToProjectionTransforms();
            if (transforms.Count != 1)
                throw new InvalidOperationException(view.Name + ": split crops are unsupported.");
            return target.Port.GetProjectionToSheetTransform()
                .Multiply(transforms[0].GetModelToProjectionTransform());
        }

        private static Rect Project(Target target, Rect local)
        {
            View view = target.View;
            Transform modelToSheet = ModelToSheet(target);
            var points = new List<XYZ>(4);
            foreach (double x in new[] { local.X0, local.X1 })
            foreach (double y in new[] { local.Y0, local.Y1 })
                points.Add(modelToSheet.OfPoint(view.Origin + view.RightDirection * x + view.UpDirection * y));
            return new Rect(
                points.Min(p => p.X),
                points.Min(p => p.Y),
                points.Max(p => p.X),
                points.Max(p => p.Y));
        }

        private Rect ModelOnSheet(Target target) => Project(target, ModelBounds(target.View, out _));

        private double CutCoordinate(Marker marker)
        {
            View plan = targets["plan"].View;
            XYZ normal = marker.Source.ViewDirection.Normalize();
            XYZ along = marker.Vertical ? plan.RightDirection.Normalize() : plan.UpDirection.Normalize();
            XYZ across = marker.Vertical ? plan.UpDirection.Normalize() : plan.RightDirection.Normalize();
            double denominator = normal.DotProduct(along);
            if (Math.Abs(denominator) < 0.999 || Math.Abs(normal.DotProduct(across)) > 0.001)
                throw new InvalidOperationException(marker.Source.Name + " is not axis-aligned in Plan Detail.");
            return (marker.Source.Origin - plan.Origin).DotProduct(normal) / denominator;
        }

        private (double tail, double head, bool minimumSide) TailExtent(Marker marker)
        {
            View plan = targets["plan"].View;
            BoundingBoxXYZ box = marker.Source.CropBox
                ?? throw new InvalidOperationException("Source section has no crop.");
            XYZ direction = marker.Vertical ? plan.UpDirection : plan.RightDirection;
            double a = (box.Transform.OfPoint(new XYZ(box.Min.X, 0, 0)) - plan.Origin).DotProduct(direction);
            double b = (box.Transform.OfPoint(new XYZ(box.Max.X, 0, 0)) - plan.Origin).DotProduct(direction);
            return (Math.Min(a, b), Math.Max(a, b), a < b);
        }

        private void EnsureContent(View source, HashSet<long> models, HashSet<long> annotations)
        {
            ModelBounds(source, out HashSet<long> after);
            HashSet<long> afterAnnotations = AnnotationIds(source);
            if (!models.SetEquals(after) || !annotations.SetEquals(afterAnnotations))
            {
                throw new InvalidOperationException(
                    source.Name + " visible content changed. " +
                    "Model IDs removed: [" + string.Join(", ", models.Except(after)) + "]; added: [" +
                    string.Join(", ", after.Except(models)) + "]. " +
                    "Annotation IDs removed: [" + string.Join(", ", annotations.Except(afterAnnotations)) +
                    "]; added: [" + string.Join(", ", afterAnnotations.Except(annotations)) + "]. " +
                    "The operation was rejected.");
            }
        }

        private static Schema FrontCorrectionSchema()
        {
            Schema schema = Schema.Lookup(FrontCorrectionSchemaId);
            if (schema != null)
                return schema;
            var builder = new SchemaBuilder(FrontCorrectionSchemaId);
            builder.SetSchemaName("ParallelSystemsFrontMarkerCorrection");
            builder.AddSimpleField("Applied", typeof(bool));
            return builder.Finish();
        }

        private static bool FrontCorrectionApplied(Marker marker)
        {
            Schema schema = FrontCorrectionSchema();
            Entity entity = marker.Element.GetEntity(schema);
            return entity.IsValid() && entity.Get<bool>(schema.GetField("Applied"));
        }

        private static bool? FrontMarkerMirrored(View source, View plan)
        {
            BoundingBoxXYZ crop = source.CropBox
                ?? throw new InvalidOperationException(source.Name + " has no source crop.");
            XYZ axis = plan.RightDirection.Normalize();
            XYZ origin = source.Origin;
            double first = (crop.Transform.OfPoint(new XYZ(crop.Min.X, 0, 0)) - origin).DotProduct(axis);
            double second = (crop.Transform.OfPoint(new XYZ(crop.Max.X, 0, 0)) - origin).DotProduct(axis);
            double min = Math.Min(first, second);
            double max = Math.Max(first, second);

            double tolerance = Math.Min(Mm(10), (max - min) / 10.0);
            if (max <= tolerance && min < -tolerance)
                return true;
            if (min >= -tolerance && max > tolerance)
                return false;
            return null;
        }

        private void OrientFrontMarker(Marker front, View plan)
        {
            bool? mirrored = FrontMarkerMirrored(front.Source, plan);
            bool recorded = FrontCorrectionApplied(front);
            if (!mirrored.HasValue && !recorded)
                throw new InvalidOperationException(front.Source.Name + " marker orientation could not be determined from its crop.");

            if (mirrored == false)
            {
                ModelBounds(front.Source, out HashSet<long> frontModels);
                HashSet<long> frontAnnotations = AnnotationIds(front.Source);
                if (!ElementTransformUtils.CanMirrorElement(doc, front.Element.Id))
                    throw new InvalidOperationException("The original Front marker cannot be mirrored.");
                BoundingBoxXYZ bb = front.Element.get_BoundingBox(plan)
                    ?? throw new InvalidOperationException("Front marker has no bounds.");
                XYZ center = bb.Transform.OfPoint((bb.Min + bb.Max) * 0.5);
                XYZ normal = plan.ViewDirection.Normalize();
                XYZ pivot = center - normal * (center - plan.Origin).DotProduct(normal);
                ElementTransformUtils.MirrorElements(
                    doc,
                    new List<ElementId> { front.Element.Id },
                    Plane.CreateByNormalAndOrigin(plan.RightDirection.Normalize(), pivot),
                    false);
                doc.Regenerate();
                EnsureContent(front.Source, frontModels, frontAnnotations);
                if (FrontMarkerMirrored(front.Source, plan) != true)
                    throw new InvalidOperationException(front.Source.Name + " marker orientation could not be verified after mirroring.");
            }

            if (!recorded)
            {
                Schema schema = FrontCorrectionSchema();
                var entity = new Entity(schema);
                entity.Set(schema.GetField("Applied"), true);
                front.Element.SetEntity(entity);
            }
        }

        private Rect PlanMarkerBounds(Marker marker)
        {
            View plan = targets["plan"].View;
            return Bounds(marker.Element.get_BoundingBox(plan), plan)
                ?? throw new InvalidOperationException(marker.Source.Name + " has no measurable marker bounds in Plan Detail.");
        }

        private double PlanMarkerEdge(Marker marker)
        {
            Rect bounds = PlanMarkerBounds(marker);
            return marker.Vertical ? bounds.X1 : bounds.Y1;
        }

        private bool AlignPlanMarker(Marker marker, int scale)
        {
            View plan = targets["plan"].View;
            Rect geometry = ModelBounds(plan, out _);
            double edge = marker.Vertical ? geometry.X0 : geometry.Y0;
            double cut = CutCoordinate(marker);
            double target = PlanMarkerTargetCut(edge, PlanMarkerEdge(marker), cut, scale);
            double delta = target - cut;
            if (Math.Abs(delta) > Mm(165 * scale))
                throw new InvalidOperationException(marker.Source.Name + " marker move exceeds 165 paper mm.");
            if (Math.Abs(delta) <= Mm(PlanMarkerToleranceMm * 0.5 * scale))
                return false;

            // Preserve both far-clip and near-clip planes in model space across the marker move.
            View source = marker.Source;
            XYZ origin = source.Origin;
            XYZ direction = source.ViewDirection.Normalize();
            BoundingBoxXYZ originalCrop = source.CropBox
                ?? throw new InvalidOperationException(source.Name + " has no source crop.");
            XYZ nearPlanePoint = originalCrop.Transform.OfPoint(new XYZ(0, 0, originalCrop.Max.Z));
            Parameter clipping = source.get_Parameter(BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
            Parameter farOffset = source.get_Parameter(BuiltInParameter.VIEWER_BOUND_OFFSET_FAR);
            bool preserveFarClip = clipping != null && clipping.AsInteger() != 0;
            double depth = preserveFarClip && farOffset != null ? farOffset.AsDouble() : 0;

            ElementTransformUtils.MoveElement(
                doc,
                marker.Element.Id,
                (marker.Vertical ? plan.RightDirection : plan.UpDirection).Normalize() * delta);
            doc.Regenerate();

            bool updatedFarClip = false;
            double correctedDepth = 0;
            if (preserveFarClip)
            {
                double shift = (source.Origin - origin).DotProduct(direction);
                if (Math.Abs(shift) > 1e-9)
                {
                    correctedDepth = depth + shift;
                    if (farOffset == null || farOffset.IsReadOnly || correctedDepth <= 0 || !farOffset.Set(correctedDepth))
                        throw new InvalidOperationException(source.Name + " far clipping plane could not be preserved while moving its marker.");
                    updatedFarClip = true;
                }
            }

            bool updatedNearClip = false;
            BoundingBoxXYZ crop = source.CropBox;
            double nearZ = crop.Transform.Inverse.OfPoint(nearPlanePoint).Z;
            if (Math.Abs(crop.Max.Z - nearZ) > 1e-9)
            {
                if (nearZ <= crop.Min.Z)
                    throw new InvalidOperationException(source.Name + " near clipping plane would cross its far plane.");
                crop.Max = new XYZ(crop.Max.X, crop.Max.Y, nearZ);
                source.CropBox = crop;
                updatedNearClip = true;
            }

            if (updatedFarClip || updatedNearClip)
            {
                doc.Regenerate();
                if (updatedFarClip && Math.Abs(farOffset.AsDouble() - correctedDepth) > 1e-7)
                    throw new InvalidOperationException(source.Name + " far clip offset did not retain its original model-space plane.");
                if (updatedNearClip)
                {
                    BoundingBoxXYZ actualCrop = source.CropBox;
                    XYZ actualNear = actualCrop.Transform.OfPoint(new XYZ(0, 0, actualCrop.Max.Z));
                    if (Math.Abs((actualNear - nearPlanePoint).DotProduct(direction)) > 1e-7)
                        throw new InvalidOperationException(source.Name + " near clipping plane could not be preserved while moving its marker.");
                }
            }

            return true;
        }

        private void PrepareMarkers(int scale)
        {
            View plan = targets["plan"].View;
            var references = new HashSet<long>(plan.GetReferenceSections().Select(Id));
            OrientFrontMarker(markers.Single(m => !m.Vertical), plan);

            foreach (Marker m in markers)
            {
                ModelBounds(m.Source, out HashSet<long> ids);
                HashSet<long> annotations = AnnotationIds(m.Source);
                if (AlignPlanMarker(m, scale))
                    EnsureContent(m.Source, ids, annotations);
                if (TryTrimCrop(m.Source, scale, ids, annotations))
                {
                    if (AlignPlanMarker(m, scale))
                        EnsureContent(m.Source, ids, annotations);
                }
            }

            foreach (Marker m in markers.OrderBy(m => m.Vertical))
            {
                Marker cross = markers.Single(other => other.Vertical != m.Vertical);
                double goal = CutCoordinate(cross) - Mm(PlanMarkerTailPastCrossingMm * scale);
                ExtendMarkerTail(m, goal, scale, PlanMarkerTailToleranceMm);
            }

            if (!references.SetEquals(plan.GetReferenceSections().Select(Id)))
                throw new InvalidOperationException("The original reference section list changed.");
            VerifyMarkers(scale);
        }

        private void ExtendMarkerTail(Marker marker, double goal, int scale, double toleranceMm)
        {
            var before = TailExtent(marker);
            double extension = before.tail - goal;
            if (extension <= Mm(toleranceMm * scale))
                return;
            if (extension > Mm(105 * scale))
                throw new InvalidOperationException("Tail extension exceeds 105 paper mm.");

            ModelBounds(marker.Source, out HashSet<long> ids);
            HashSet<long> annotations = AnnotationIds(marker.Source);
            BoundingBoxXYZ box = marker.Source.CropBox;
            if (before.minimumSide)
                box.Min = new XYZ(box.Min.X - extension, box.Min.Y, box.Min.Z);
            else
                box.Max = new XYZ(box.Max.X + extension, box.Max.Y, box.Max.Z);
            marker.Source.CropBox = box;
            doc.Regenerate();

            if (Math.Abs(TailExtent(marker).head - before.head) > Mm(0.1 * scale))
                throw new InvalidOperationException("Tail extension moved the opposite section crop endpoint.");
            EnsureContent(marker.Source, ids, annotations);
        }

        private double PlanCoordinateOnSheet(double y)
        {
            Target plan = targets["plan"];
            return ModelToSheet(plan).OfPoint(plan.View.Origin + plan.View.UpDirection * y).Y;
        }

        private double PlanTitleTop(Rect model)
        {
            Marker horizontal = markers.Single(m => !m.Vertical);
            Rect markerBounds = Project(targets["plan"], PlanMarkerBounds(horizontal));
            double crossingTail = PlanCoordinateOnSheet(CutCoordinate(horizontal)) - Mm(PlanMarkerTailPastCrossingMm);
            double contentBottom = Math.Min(model.Y0, markerBounds.Y0);
            double minimumGap = Mm(PlanTitleClearanceMm);
            double originalGap = Math.Max(0, contentBottom - crossingTail) + minimumGap;
            return contentBottom - Math.Max(minimumGap, originalGap / 2.0);
        }

        private void ExtendVerticalTailBelowPlanTitle()
        {
            Target plan = targets["plan"];
            Rect title = Label(plan.Port);
            if (title == null)
                return;
            Marker marker = markers.Single(m => m.Vertical);
            double tail = TailExtent(marker).tail;
            double lowestAllowed = PlanTitleTop(ModelOnSheet(plan)) - title.Height - Mm(PlanTitleClearanceMm);
            double shortfall = PlanCoordinateOnSheet(tail) - lowestAllowed;
            if (shortfall <= 1e-7)
                return;
            int scale = plan.View.Scale;
            ExtendMarkerTail(marker, tail - (shortfall + Mm(0.1)) * scale, scale, 0);
        }

        private void VerifyPlanTitleTail()
        {
            Rect title = Label(targets["plan"].Port);
            if (title == null)
                return;
            Marker marker = markers.Single(m => m.Vertical);
            if (PlanCoordinateOnSheet(TailExtent(marker).tail) > title.Y0 - Mm(PlanTitleClearanceMm) + 1e-7)
            {
                throw new InvalidOperationException(
                    "The vertical section tail must extend at least " + PlanTitleClearanceMm +
                    " paper mm below the Plan Detail title.");
            }
        }

        private void VerifyMarkers(int scale)
        {
            if (!FrontCorrectionApplied(markers.Single(m => !m.Vertical)))
                throw new InvalidOperationException("Front marker correction was not applied.");

            View plan = targets["plan"].View;
            Rect geom = ModelBounds(plan, out _);
            foreach (Marker m in markers)
            {
                if (doc.GetElement(m.Element.Id) == null || doc.GetElement(m.Source.Id) == null || m.Element.IsHidden(plan))
                    throw new InvalidOperationException("An original marker or its source view was lost or hidden.");
                double modelEdge = m.Vertical ? geom.X0 : geom.Y0;
                double nearest = Math.Max(CutCoordinate(m), PlanMarkerEdge(m));
                if (modelEdge - nearest < Mm(PlanMarkerGapMm * scale) - 1e-7)
                {
                    throw new InvalidOperationException(
                        m.Source.Name + " marker graphics are less than " + PlanMarkerGapMm +
                        " paper mm from Plan Detail geometry.");
                }
                Marker cross = markers.Single(other => other.Vertical != m.Vertical);
                double minimumPastCrossing = Mm((PlanMarkerTailPastCrossingMm - PlanMarkerTailToleranceMm) * scale);
                if (TailExtent(m).tail > CutCoordinate(cross) - minimumPastCrossing)
                    throw new InvalidOperationException("Original section crop tails do not extend past their crossing.");
            }
        }

        private bool TryTrimCrop(View source, int scale, HashSet<long> models, HashSet<long> annotations)
        {
            BoundingBoxXYZ box = source.CropBox;
            Transform inverse = box.Transform.Inverse;
            var values = new List<double>();
            foreach (Element e in Visible(source))
            {
                if (e.Category == null ||
                    (e.Category.CategoryType != CategoryType.Model &&
                     e.Category.CategoryType != CategoryType.Annotation))
                {
                    continue;
                }
                if (e.IsHidden(source))
                    continue;
                BoundingBoxXYZ bb = e.get_BoundingBox(source);
                if (bb != null)
                    values.AddRange(Corners(bb).Select(p => inverse.OfPoint(p).X));
            }
            if (values.Count == 0)
                throw new InvalidOperationException("Cannot measure source crop content.");

            double lo = Math.Max(box.Min.X, values.Min() - Mm(5 * scale));
            double hi = Math.Min(box.Max.X, values.Max() + Mm(5 * scale));
            if (hi <= lo)
                throw new InvalidOperationException("Visible source content has invalid crop extents.");

            double width = box.Max.X - box.Min.X;
            double minimum = Mm(20 * scale);
            if (hi - lo < minimum)
            {
                double center = (lo + hi) / 2.0;
                lo = Math.Max(box.Min.X, center - minimum / 2.0);
                hi = Math.Min(box.Max.X, center + minimum / 2.0);
                lo = Math.Max(box.Min.X, hi - minimum);
                hi = Math.Min(box.Max.X, lo + minimum);
            }
            if (hi - lo >= width - Mm(0.5 * scale))
                return false;

            bool trimmed = false;
            using (var sub = new SubTransaction(doc))
            {
                sub.Start();
                try
                {
                    box.Min = new XYZ(lo, box.Min.Y, box.Min.Z);
                    box.Max = new XYZ(hi, box.Max.Y, box.Max.Z);
                    source.CropBox = box;
                    doc.Regenerate();
                    EnsureContent(source, models, annotations);
                    if (source.CropBox.Max.X - source.CropBox.Min.X >= width - Mm(0.5 * scale))
                        throw new InvalidOperationException("Revit ignored crop trim.");
                    if (sub.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Crop trim did not commit.");
                    trimmed = true;
                }
                catch (Exception error) when (!(error is Autodesk.Revit.Exceptions.RegenerationFailedException))
                {
                    if (sub.GetStatus() == TransactionStatus.Started &&
                        sub.RollBack() != TransactionStatus.RolledBack)
                    {
                        throw;
                    }
                }
            }
            if (!trimmed)
                doc.Regenerate();
            return trimmed;
        }

        private void MoveHiddenPlanCut(int scale)
        {
            View plan = targets["plan"].View;
            View left = targets["left"].View;
            if (!(plan is ViewSection))
                return;

            var assembly = doc.GetElement(plan.AssociatedAssemblyInstanceId) as AssemblyInstance;
            if (assembly == null)
                throw new InvalidOperationException("Plan Detail has no assembly for full-sheet preparation.");

            var points = new List<XYZ>();
            foreach (ElementId id in assembly.GetMemberIds())
            {
                Element e = doc.GetElement(id);
                if (e?.Category?.CategoryType != CategoryType.Model)
                    continue;
                BoundingBoxXYZ bb = e.get_BoundingBox(null);
                if (bb == null)
                    throw new InvalidOperationException("Assembly member bounds are missing.");
                points.AddRange(Corners(bb));
            }
            if (points.Count == 0)
                throw new InvalidOperationException("Assembly has no measurable geometry.");

            List<XYZ> local = points.Select(p => p - left.Origin).ToList();
            double bottom = local.Min(p => p.DotProduct(left.UpDirection));
            double top = local.Max(p => p.DotProduct(left.UpDirection));
            double x0 = local.Min(p => p.DotProduct(left.RightDirection));
            double x1 = local.Max(p => p.DotProduct(left.RightDirection));
            double vicinity = Math.Max(Mm(500), (top - bottom) * 0.5);
            const double toleranceMm = 0.8;
            double TargetHeight(int drawingScale) => top + Mm(PlanCutClearanceMm * drawingScale);
            bool IsAtTargetHeight(double valY, int drawingScale) =>
                Math.Abs(valY - TargetHeight(drawingScale)) <= Mm(toleranceMm * drawingScale);
            double target = TargetHeight(scale);
            double tolerance = Mm(toleranceMm * scale);

            bool Matches(Element e, bool paired)
            {
                if (!MarkerCategory(e))
                    return false;
                ElementId linked = LinkedView(e);
                if (linked != ElementId.InvalidElementId && linked != plan.Id)
                    return false;
                bool name = string.Equals(e.Name, plan.Name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(e.Name, "X", StringComparison.OrdinalIgnoreCase);
                bool hidden = e.IsHidden(left) || left.GetCategoryHidden(e.Category.Id);
                Rect b = Bounds(e.get_BoundingBox(left), left);
                bool near = b != null && b.X >= x0 - vicinity && b.X <= x1 + vicinity &&
                    ((b.Y >= bottom - vicinity && b.Y <= top + vicinity) ||
                     (hidden && name && AutomaticScales.Any(candidateScale => IsAtTargetHeight(b.Y, candidateScale))));
                bool horizontal = near && b.Width > b.Height;
                if (paired)
                {
                    return name || linked == plan.Id ||
                        (hidden && horizontal &&
                         new[] { "section", "detail", "marker", "viewer" }.Any(s => e.Name.ToLowerInvariant().Contains(s)) &&
                         !e.Name.StartsWith("elevation ", StringComparison.OrdinalIgnoreCase));
                }
                if (linked == plan.Id)
                    return hidden || near || b == null;
                return name && ((hidden && (near || b == null)) || horizontal);
            }

            Element marker = doc.GetElement(RevitApiCompatibility.CreateElementId(Id(plan.Id) - 1));
            if (!Matches(marker, true))
            {
                var markerFilter = new ElementMulticategoryFilter(new[]
                {
                    BuiltInCategory.OST_Viewers,
                    BuiltInCategory.OST_Sections,
                    BuiltInCategory.OST_ReferenceViewer
                });
                List<Element> candidates = new FilteredElementCollector(doc)
                    .WherePasses(markerFilter)
                    .WhereElementIsNotElementType()
                    .Where(e => Matches(e, false))
                    .ToList();
                List<Element> linkedList = candidates.Where(e => LinkedView(e) == plan.Id).ToList();
                List<Element> named = candidates.Where(e => string.Equals(e.Name, plan.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                List<Element> eligible = linkedList.Count > 0 ? linkedList : named.Count > 0 ? named : candidates;
                if (eligible.Count != 1)
                    throw new InvalidOperationException("Cannot uniquely identify the hidden Plan Detail/X section marker.");
                marker = eligible[0];
            }

            if (marker.Pinned)
                throw new InvalidOperationException("Hidden Plan Detail marker is pinned.");

            bool wasHidden = marker.IsHidden(left);
            bool categoryHidden = left.GetCategoryHidden(marker.Category.Id);
            Rect before = Bounds(marker.get_BoundingBox(left), left);
            double y = before?.Y ?? (plan.Origin - left.Origin).DotProduct(left.UpDirection);
            double delta = target - y;
            double lowestLayoutHeight = top + Mm((PlanCutClearanceMm - toleranceMm) * AutomaticScales.Min());
            double highestLayoutHeight = top + Mm((PlanCutClearanceMm + toleranceMm) * AutomaticScales.Max());
            bool atLayoutHeight = Math.Abs(delta) <= tolerance || (y >= lowestLayoutHeight && y <= highestLayoutHeight);
            if (before == null && !atLayoutHeight && (y < bottom - vicinity || y > top + vicinity))
                throw new InvalidOperationException("Unmeasurable X graphic; Plan Detail origin is outside the assembly neighborhood.");

            bool atPreviousLayoutHeight = (wasHidden || categoryHidden) &&
                AutomaticScales.Any(candidateScale => IsAtTargetHeight(y, candidateScale));
            if (Math.Abs(delta) > Mm(180 * scale) && !atPreviousLayoutHeight)
                throw new InvalidOperationException("Hidden X marker move exceeds 180 paper mm.");

            ModelBounds(plan, out HashSet<long> modelIds);
            HashSet<long> annotationIds = AnnotationIds(plan);
            if (Math.Abs(delta) > tolerance)
            {
                ElementTransformUtils.MoveElement(doc, marker.Id, left.UpDirection.Normalize() * delta);
                doc.Regenerate();
            }

            double after = before == null
                ? (plan.Origin - left.Origin).DotProduct(left.UpDirection)
                : (Bounds(marker.get_BoundingBox(left), left)
                    ?? throw new InvalidOperationException("Lost hidden marker bounds.")).Y;
            if (Math.Abs(after - target) > tolerance ||
                marker.IsHidden(left) != wasHidden ||
                left.GetCategoryHidden(marker.Category.Id) != categoryHidden)
            {
                throw new InvalidOperationException("Hidden X marker position or visibility could not be preserved.");
            }

            ModelBounds(plan, out HashSet<long> nowIds);
            if (!modelIds.IsSubsetOf(nowIds) || !annotationIds.IsSubsetOf(AnnotationIds(plan)))
                throw new InvalidOperationException("Moving the hidden X cut removed visible Plan Detail content.");
        }

        private static bool RestoreDrawingPosition(Target target, Rect before, Rect after)
        {
            var shift = new XYZ(before.X - after.X, before.Y - after.Y, 0);
            if (shift.IsZeroLength())
                return false;
            target.Port.SetBoxCenter(target.Port.GetBoxCenter() + shift);
            return true;
        }

        private static void VerifyDrawingPosition(Target target, Rect before, Rect after, int scale)
        {
            double tolerance = Mm(0.1);
            if (target.View.Scale != scale ||
                (before != null &&
                 (Math.Abs(before.X0 - after.X0) > tolerance ||
                  Math.Abs(before.X1 - after.X1) > tolerance ||
                  Math.Abs(before.Y0 - after.Y0) > tolerance ||
                  Math.Abs(before.Y1 - after.Y1) > tolerance)))
            {
                throw new InvalidOperationException(
                    target.View.Name + " drawing position or scale changed; repairs were rolled back.");
            }
        }

        private void ReanchorPlanTitle()
        {
            Target plan = targets["plan"];
            Rect label = Label(plan.Port);
            if (label == null)
                return;
            if (label.Height > Mm(45))
                throw new InvalidOperationException(plan.View.Name + " title height exceeds 45 mm.");

            Rect model = ModelOnSheet(plan);
            double desiredLeft = model.X0 - Mm(3);
            double desiredTop = PlanTitleTop(model);
            double dx = desiredLeft - label.X0;
            double dy = desiredTop - label.Y1;
            if (Math.Abs(dx) <= 1e-6 && Math.Abs(dy) <= 1e-6)
                return;

            XYZ offset = plan.Port.LabelOffset;
            plan.Port.LabelOffset = new XYZ(
                offset.X + dx,
                offset.Y + dy,
                0);
            doc.Regenerate();

            Rect actual = Label(plan.Port);
            if (actual == null ||
                Math.Abs(actual.X0 - desiredLeft) > Mm(1.5) ||
                Math.Abs(actual.Y1 - desiredTop) > Mm(1.5))
            {
                throw new InvalidOperationException("Plan Detail title failed to reach its geometry anchor.");
            }
        }
#endif
    }
}
