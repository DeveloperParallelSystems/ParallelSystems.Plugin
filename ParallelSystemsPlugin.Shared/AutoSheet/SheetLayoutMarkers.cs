#if REVIT2024_OR_GREATER
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using System;
using System.Collections.Generic;
using System.Linq;
using static ParallelSystemsPlugin.AutoSheet.LayoutGeometry;

namespace ParallelSystemsPlugin.AutoSheet
{
    public sealed partial class SheetLayoutService
    {
        private const double PlanMarkerTailPastCrossingMm = 16;
        private const double PlanMarkerTailToleranceMm = 1;
        private const double PlanTitleClearanceMm = 3;

        private double CutCoordinate(Marker marker)
        {
            var plan = targets["plan"].View;
            var normal = marker.Source.ViewDirection.Normalize();
            var along = marker.Vertical ? plan.RightDirection.Normalize() : plan.UpDirection.Normalize();
            var across = marker.Vertical ? plan.UpDirection.Normalize() : plan.RightDirection.Normalize();
            double denominator = normal.DotProduct(along);
            if (Math.Abs(denominator) < .999 || Math.Abs(normal.DotProduct(across)) > .001)
                throw new InvalidOperationException(marker.Source.Name + " is not axis-aligned in Plan Detail.");
            return (marker.Source.Origin - plan.Origin).DotProduct(normal) / denominator;
        }
        private (double tail, double head, bool minimumSide) TailExtent(Marker marker)
        {
            var plan = targets["plan"].View;
            var box = marker.Source.CropBox ?? throw new InvalidOperationException("Source section has no crop.");
            var direction = marker.Vertical ? plan.UpDirection : plan.RightDirection;
            double a = (box.Transform.OfPoint(new XYZ(box.Min.X, 0, 0)) - plan.Origin).DotProduct(direction);
            double b = (box.Transform.OfPoint(new XYZ(box.Max.X, 0, 0)) - plan.Origin).DotProduct(direction);
            return (Math.Min(a, b), Math.Max(a, b), a < b);
        }
        private void EnsureContent(View source, HashSet<long> models, HashSet<long> annotations)
        {
            ModelBounds(source, out var after);
            var afterAnnotations = AnnotationIds(source);
            if (!models.SetEquals(after) || !annotations.SetEquals(afterAnnotations))
                throw new InvalidOperationException(source.Name + " visible content changed. "
                    + $"Model IDs removed: [{string.Join(", ", models.Except(after))}]; added: [{string.Join(", ", after.Except(models))}]. "
                    + $"Annotation IDs removed: [{string.Join(", ", annotations.Except(afterAnnotations))}]; added: [{string.Join(", ", afterAnnotations.Except(annotations))}]. "
                    + "The operation was rejected.");
        }
        // Keep the correction history for crops that span the section origin.
        private static readonly Guid FrontCorrectionSchemaId = new Guid("8b31f32a-280a-4e73-8341-fb82a6433790");
        private static Schema FrontCorrectionSchema()
        {
            var schema = Schema.Lookup(FrontCorrectionSchemaId);
            if (schema != null) return schema;
            var builder = new SchemaBuilder(FrontCorrectionSchemaId);
            builder.SetSchemaName("ParallelSystemsFrontMarkerCorrection");
            builder.AddSimpleField("Applied", typeof(bool));
            return builder.Finish();
        }
        private bool FrontCorrectionApplied(Marker marker)
        {
            var schema = FrontCorrectionSchema();
            var entity = marker.Element.GetEntity(schema);
            return entity.IsValid() && entity.Get<bool>(schema.GetField("Applied"));
        }

        private static bool? FrontMarkerMirrored(View source, View plan)
        {
            var crop = source.CropBox ?? throw new InvalidOperationException(source.Name + " has no source crop.");
            var axis = plan.RightDirection.Normalize();
            var origin = source.Origin;
            double first = (crop.Transform.OfPoint(new XYZ(crop.Min.X, 0, 0)) - origin).DotProduct(axis);
            double second = (crop.Transform.OfPoint(new XYZ(crop.Max.X, 0, 0)) - origin).DotProduct(axis);
            double min = Math.Min(first, second);
            double max = Math.Max(first, second);

            // The original assembly Front crop extends right from the section origin in
            // Plan Detail. Mirroring moves the origin to the other end of the crop.
            // Allow for small overlaps from crop edits without guessing on a straddling crop.
            double tolerance = Math.Min(Mm(10), (max - min) / 10);
            if (max <= tolerance && min < -tolerance) return true;
            if (min >= -tolerance && max > tolerance) return false;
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
                ModelBounds(front.Source, out var frontModels);
                var frontAnnotations = AnnotationIds(front.Source);
                if (!ElementTransformUtils.CanMirrorElement(doc, front.Element.Id))
                    throw new InvalidOperationException("The original Front marker cannot be mirrored.");
                var bb = front.Element.get_BoundingBox(plan) ?? throw new InvalidOperationException("Front marker has no bounds.");
                var center = bb.Transform.OfPoint((bb.Min + bb.Max) * .5);
                var normal = plan.ViewDirection.Normalize();
                var pivot = center - normal * (center - plan.Origin).DotProduct(normal);
                ElementTransformUtils.MirrorElements(doc, new List<ElementId> { front.Element.Id },
                    Plane.CreateByNormalAndOrigin(plan.RightDirection.Normalize(), pivot), false);
                doc.Regenerate();
                EnsureContent(front.Source, frontModels, frontAnnotations);
                if (FrontMarkerMirrored(front.Source, plan) != true)
                    throw new InvalidOperationException(front.Source.Name + " marker orientation could not be verified after mirroring.");
            }

            if (!recorded)
            {
                var schema = FrontCorrectionSchema();
                var entity = new Entity(schema);
                entity.Set(schema.GetField("Applied"), true);
                front.Element.SetEntity(entity);
            }
        }
        private LayoutRect PlanMarkerBounds(Marker marker)
        {
            var plan = targets["plan"].View;
            return Bounds(marker.Element.get_BoundingBox(plan), plan)
                ?? throw new InvalidOperationException(marker.Source.Name + " has no measurable marker bounds in Plan Detail.");
        }
        private double PlanMarkerEdge(Marker marker)
        {
            var bounds = PlanMarkerBounds(marker);
            return marker.Vertical ? bounds.X1 : bounds.Y1;
        }
        private void AlignPlanMarker(Marker marker, int scale)
        {
            var plan = targets["plan"].View;
            var geometry = ModelBounds(plan, out _);
            double edge = marker.Vertical ? geometry.X0 : geometry.Y0;
            double cut = CutCoordinate(marker);
            double target = PlanMarkerTargetCut(edge, PlanMarkerEdge(marker), cut, scale);
            double delta = target - cut;
            if (Math.Abs(delta) > Mm(165 * scale))
                throw new InvalidOperationException(marker.Source.Name + " marker move exceeds 165 paper mm.");
            if (Math.Abs(delta) > Mm(PlanMarkerToleranceMm * .5 * scale))
            {
                // Moving a source section also moves its clipping planes. Keep
                // both planes fixed in model space, including a nonzero near
                // crop offset, so the marker move cannot cut through content.
                var source = marker.Source;
                var origin = source.Origin;
                var direction = source.ViewDirection.Normalize();
                var originalCrop = source.CropBox
                    ?? throw new InvalidOperationException(source.Name + " has no source crop.");
                var nearPlanePoint = originalCrop.Transform.OfPoint(new XYZ(0, 0, originalCrop.Max.Z));
                var clipping = source.get_Parameter(BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
                var farOffset = source.get_Parameter(BuiltInParameter.VIEWER_BOUND_OFFSET_FAR);
                bool preserveFarClip = clipping != null && clipping.AsInteger() != 0;
                double depth = preserveFarClip && farOffset != null ? farOffset.AsDouble() : 0;
                ElementTransformUtils.MoveElement(doc, marker.Element.Id,
                    (marker.Vertical ? plan.RightDirection : plan.UpDirection).Normalize() * delta);
                doc.Regenerate();
                if (preserveFarClip)
                {
                    double shift = (source.Origin - origin).DotProduct(direction);
                    if (Math.Abs(shift) > 1e-9)
                    {
                        double correctedDepth = depth + shift;
                        if (farOffset == null || farOffset.IsReadOnly || correctedDepth <= 0 || !farOffset.Set(correctedDepth))
                            throw new InvalidOperationException(source.Name + " far clipping plane could not be preserved while moving its marker.");
                        doc.Regenerate();
                        if (Math.Abs(farOffset.AsDouble() - correctedDepth) > 1e-7)
                            throw new InvalidOperationException(source.Name + " far clip offset did not retain its original model-space plane.");
                    }
                }
                var crop = source.CropBox;
                double nearZ = crop.Transform.Inverse.OfPoint(nearPlanePoint).Z;
                if (Math.Abs(crop.Max.Z - nearZ) > 1e-9)
                {
                    if (nearZ <= crop.Min.Z)
                        throw new InvalidOperationException(source.Name + " near clipping plane would cross its far plane.");
                    crop.Max = new XYZ(crop.Max.X, crop.Max.Y, nearZ);
                    source.CropBox = crop;
                    doc.Regenerate();
                    var actualCrop = source.CropBox;
                    var actualNear = actualCrop.Transform.OfPoint(new XYZ(0, 0, actualCrop.Max.Z));
                    if (Math.Abs((actualNear - nearPlanePoint).DotProduct(direction)) > 1e-7)
                        throw new InvalidOperationException(source.Name + " near clipping plane could not be preserved while moving its marker.");
                }
            }
        }
        private void PrepareMarkers(int scale)
        {
            var plan = targets["plan"].View;
            var references = new HashSet<long>(plan.GetReferenceSections().Select(Id));
            OrientFrontMarker(markers.Single(m => !m.Vertical), plan);
            foreach (var m in markers)
            {
                ModelBounds(m.Source, out var ids);
                var annotations = AnnotationIds(m.Source);
                AlignPlanMarker(m, scale);
                EnsureContent(m.Source, ids, annotations);
                // Recompute at the trial scale even on an already arranged sheet.
                // Otherwise old crop widths/tail extensions inflate the fit bounds.
                TryTrimCrop(m.Source, scale, ids, annotations);
                // Cropping can change the measured symbol bounds. Settle the gap
                // before computing the crossing-tail extents and sheet footprint.
                AlignPlanMarker(m, scale);
                EnsureContent(m.Source, ids, annotations);
            }
            foreach (var m in markers.OrderBy(m => m.Vertical))
            {
                var cross = markers.Single(other => other.Vertical != m.Vertical);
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
            if (extension <= Mm(toleranceMm * scale)) return;
            if (extension > Mm(105 * scale)) throw new InvalidOperationException("Tail extension exceeds 105 paper mm.");
            ModelBounds(marker.Source, out var ids);
            var annotations = AnnotationIds(marker.Source);
            var box = marker.Source.CropBox;
            if (before.minimumSide) box.Min = new XYZ(box.Min.X - extension, box.Min.Y, box.Min.Z);
            else box.Max = new XYZ(box.Max.X + extension, box.Max.Y, box.Max.Z);
            marker.Source.CropBox = box;
            doc.Regenerate();
            if (Math.Abs(TailExtent(marker).head - before.head) > Mm(.1 * scale))
                throw new InvalidOperationException("Tail extension moved the opposite section crop endpoint.");
            EnsureContent(marker.Source, ids, annotations);
        }

        private double PlanCoordinateOnSheet(double y)
        {
            var plan = targets["plan"];
            return ModelToSheet(plan).OfPoint(plan.View.Origin + plan.View.UpDirection * y).Y;
        }

        private double PlanTitleTop(LayoutRect model)
        {
            var horizontal = markers.Single(m => !m.Vertical);
            var markerBounds = Project(targets["plan"], PlanMarkerBounds(horizontal));
            // Base the title on the horizontal marker so extending the vertical tail leaves it in place.
            double crossingTail = PlanCoordinateOnSheet(CutCoordinate(horizontal)) - Mm(PlanMarkerTailPastCrossingMm);
            double contentBottom = Math.Min(model.Y0, markerBounds.Y0);
            double minimumGap = Mm(PlanTitleClearanceMm);
            double originalGap = Math.Max(0, contentBottom - crossingTail) + minimumGap;
            return contentBottom - Math.Max(minimumGap, originalGap / 2);
        }

        private void ExtendVerticalTailBelowPlanTitle()
        {
            var plan = targets["plan"];
            var title = Label(plan.Port);
            if (title == null) return;
            var marker = markers.Single(m => m.Vertical);
            double tail = TailExtent(marker).tail;
            double lowestAllowed = PlanTitleTop(ModelOnSheet(plan)) - title.Height - Mm(PlanTitleClearanceMm);
            double shortfall = PlanCoordinateOnSheet(tail) - lowestAllowed;
            if (shortfall <= 1e-7) return;
            int scale = plan.View.Scale;
            ExtendMarkerTail(marker, tail - (shortfall + Mm(.1)) * scale, scale, 0);
        }

        private void VerifyPlanTitleTail()
        {
            var title = Label(targets["plan"].Port);
            if (title == null) return;
            var marker = markers.Single(m => m.Vertical);
            if (PlanCoordinateOnSheet(TailExtent(marker).tail) > title.Y0 - Mm(PlanTitleClearanceMm) + 1e-7)
                throw new InvalidOperationException($"The vertical section tail must extend at least {PlanTitleClearanceMm} paper mm below the Plan Detail title.");
        }

        private void VerifyMarkers(int scale)
        {
            if (!FrontCorrectionApplied(markers.Single(m => !m.Vertical)))
                throw new InvalidOperationException("Front marker correction was not applied.");
            var plan = targets["plan"].View;
            var geom = ModelBounds(plan, out _);
            foreach (var m in markers)
            {
                if (doc.GetElement(m.Element.Id) == null || doc.GetElement(m.Source.Id) == null || m.Element.IsHidden(plan))
                    throw new InvalidOperationException("An original marker or its source view was lost or hidden.");
                double modelEdge = m.Vertical ? geom.X0 : geom.Y0;
                double nearest = Math.Max(CutCoordinate(m), PlanMarkerEdge(m));
                if (modelEdge - nearest < Mm(PlanMarkerGapMm * scale) - 1e-7)
                    throw new InvalidOperationException(m.Source.Name + $" marker graphics are less than {PlanMarkerGapMm} paper mm from Plan Detail geometry.");
                var cross = markers.Single(other => other.Vertical != m.Vertical);
                double minimumPastCrossing = Mm((PlanMarkerTailPastCrossingMm - PlanMarkerTailToleranceMm) * scale);
                if (TailExtent(m).tail > CutCoordinate(cross) - minimumPastCrossing)
                    throw new InvalidOperationException("Original section crop tails do not extend past their crossing.");
            }
        }

        private void TryTrimCrop(View source, int scale, HashSet<long> models, HashSet<long> annotations)
        {
            var box = source.CropBox;
            var inverse = box.Transform.Inverse;
            var values = new List<double>();
            foreach (var e in Visible(source))
            {
                if (e.Category == null || (e.Category.CategoryType != CategoryType.Model && e.Category.CategoryType != CategoryType.Annotation)) continue;
                if (e.IsHidden(source)) continue;
                var bb = e.get_BoundingBox(source);
                if (bb != null) values.AddRange(Corners(bb).Select(p => inverse.OfPoint(p).X));
            }
            if (values.Count == 0) throw new InvalidOperationException("Cannot measure source crop content.");
            double lo = Math.Max(box.Min.X, values.Min() - Mm(5 * scale));
            double hi = Math.Min(box.Max.X, values.Max() + Mm(5 * scale));
            if (hi <= lo) throw new InvalidOperationException("Visible source content has invalid crop extents.");
            double width = box.Max.X - box.Min.X;
            // Content bounds and the paper minimum determine the length, not a
            // fraction of the previous (possibly excessively long) crop width.
            double minimum = Mm(20 * scale);
            if (hi - lo < minimum)
            {
                double center = (lo + hi) / 2;
                lo = Math.Max(box.Min.X, center - minimum / 2);
                hi = Math.Min(box.Max.X, center + minimum / 2);
                lo = Math.Max(box.Min.X, hi - minimum); hi = Math.Min(box.Max.X, lo + minimum);
            }
            if (hi - lo >= width - Mm(.5 * scale)) return;
            using (var sub = new SubTransaction(doc))
            {
                sub.Start();
                try
                {
                    box.Min = new XYZ(lo, box.Min.Y, box.Min.Z); box.Max = new XYZ(hi, box.Max.Y, box.Max.Z);
                    source.CropBox = box; doc.Regenerate(); EnsureContent(source, models, annotations);
                    if (source.CropBox.Max.X - source.CropBox.Min.X >= width - Mm(.5 * scale))
                        throw new InvalidOperationException("Revit ignored crop trim.");
                    if (sub.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Crop trim did not commit.");
                }
                catch (Exception error) when (!(error is Autodesk.Revit.Exceptions.RegenerationFailedException))
                {
                    // Optional source crop shortening must never remove source content.
                    if (sub.GetStatus() == TransactionStatus.Started && sub.RollBack() != TransactionStatus.RolledBack) throw;
                }
            }
            doc.Regenerate();
        }

        private void MoveHiddenPlanCut(int scale) => PositionPlanCut(scale, false);

        private HashSet<long> PositionPlanCut(int scale, bool recoverClippedPlan)
        {
            var plan = targets["plan"].View; var left = targets["left"].View;
            if (!(plan is ViewSection)) return null;
            var assembly = doc.GetElement(plan.AssociatedAssemblyInstanceId) as AssemblyInstance
                ?? throw new InvalidOperationException("Plan Detail has no assembly for full-sheet preparation.");
            var points = new List<XYZ>();
            var members = new HashSet<long>();
            foreach (var id in assembly.GetMemberIds())
            {
                var e = doc.GetElement(id);
                if (e?.Category?.CategoryType != CategoryType.Model) continue;
                var bb = e.get_BoundingBox(null) ?? throw new InvalidOperationException("Assembly member bounds are missing.");
                points.AddRange(Corners(bb));
                members.Add(Id(id));
            }
            if (points.Count == 0) throw new InvalidOperationException("Assembly has no measurable geometry.");
            if (recoverClippedPlan && TryRecoverPlanCut(plan, scale, points, members, out var recoveredModels))
                return recoveredModels;

            var local = points.Select(p => p - left.Origin).ToList();
            double bottom = local.Min(p => p.DotProduct(left.UpDirection)), top = local.Max(p => p.DotProduct(left.UpDirection));
            double x0 = local.Min(p => p.DotProduct(left.RightDirection)), x1 = local.Max(p => p.DotProduct(left.RightDirection));
            double vicinity = Math.Max(Mm(500), (top - bottom) * .5);
            const double toleranceMm = .8;
            double TargetHeight(int drawingScale) => top + Mm(PlanCutClearanceMm * drawingScale);
            bool IsAtTargetHeight(double y, int drawingScale) =>
                Math.Abs(y - TargetHeight(drawingScale)) <= Mm(toleranceMm * drawingScale);
            double target = TargetHeight(scale), tolerance = Mm(toleranceMm * scale);

            bool Matches(Element e, bool paired)
            {
                if (!MarkerCategory(e)) return false;
                var linked = LinkedView(e);
                if (linked != ElementId.InvalidElementId && linked != plan.Id) return false;
                bool name = string.Equals(e.Name, plan.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name, "X", StringComparison.OrdinalIgnoreCase);
                bool hidden = e.IsHidden(left) || left.GetCategoryHidden(e.Category.Id);
                var b = Bounds(e.get_BoundingBox(left), left);
                // Previously positioned markers can sit above the discovery vicinity.
                bool near = b != null && b.X >= x0 - vicinity && b.X <= x1 + vicinity
                    && ((b.Y >= bottom - vicinity && b.Y <= top + vicinity) ||
                        (hidden && name && AutomaticScales.Any(candidateScale => IsAtTargetHeight(b.Y, candidateScale))));
                bool horizontal = near && b.Width > b.Height;
                if (paired) return name || linked == plan.Id || (hidden && horizontal &&
                    new[] { "section", "detail", "marker", "viewer" }.Any(s => e.Name.ToLowerInvariant().Contains(s)) &&
                    !e.Name.StartsWith("elevation ", StringComparison.OrdinalIgnoreCase));
                if (linked == plan.Id) return hidden || near || b == null;
                return name && ((hidden && (near || b == null)) || horizontal);
            }
            Element marker = doc.GetElement(new ElementId(Id(plan.Id) - 1));
            if (!Matches(marker, true))
            {
                var candidates = new FilteredElementCollector(doc).WhereElementIsNotElementType().Where(e => Matches(e, false)).ToList();
                var linked = candidates.Where(e => LinkedView(e) == plan.Id).ToList();
                var named = candidates.Where(e => string.Equals(e.Name, plan.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                var eligible = linked.Count > 0 ? linked : named.Count > 0 ? named : candidates;
                if (eligible.Count != 1) throw new InvalidOperationException("Cannot uniquely identify the hidden Plan Detail/X section marker.");
                marker = eligible[0];
            }
            if (marker.Pinned) throw new InvalidOperationException("Hidden Plan Detail marker is pinned.");
            bool wasHidden = marker.IsHidden(left), categoryHidden = left.GetCategoryHidden(marker.Category.Id);
            var before = Bounds(marker.get_BoundingBox(left), left);
            double y = before?.Y ?? (plan.Origin - left.Origin).DotProduct(left.UpDirection);
            double delta = target - y;
            double lowestLayoutHeight = top + Mm((PlanCutClearanceMm - toleranceMm) * AutomaticScales.Min());
            double highestLayoutHeight = top + Mm((PlanCutClearanceMm + toleranceMm) * AutomaticScales.Max());
            bool atLayoutHeight = Math.Abs(delta) <= tolerance || (y >= lowestLayoutHeight && y <= highestLayoutHeight);
            if (before == null && !atLayoutHeight && (y < bottom - vicinity || y > top + vicinity))
                throw new InvalidOperationException("Unmeasurable X graphic; Plan Detail origin is outside the assembly neighborhood.");
            // Returning from 1:100 to 1:10 requires a 270 paper mm move.
            bool atPreviousLayoutHeight = (wasHidden || categoryHidden) &&
                AutomaticScales.Any(candidateScale => IsAtTargetHeight(y, candidateScale));
            if (Math.Abs(delta) > Mm(180 * scale) && !atPreviousLayoutHeight)
                throw new InvalidOperationException("Hidden X marker move exceeds 180 paper mm.");
            ModelBounds(plan, out var modelIds); var annotationIds = AnnotationIds(plan);
            if (Math.Abs(delta) > tolerance)
            {
                ElementTransformUtils.MoveElement(doc, marker.Id, left.UpDirection.Normalize() * delta); doc.Regenerate();
            }
            double after = before == null ? (plan.Origin - left.Origin).DotProduct(left.UpDirection)
                : (Bounds(marker.get_BoundingBox(left), left) ?? throw new InvalidOperationException("Lost hidden marker bounds.")).Y;
            if (Math.Abs(after - target) > tolerance || marker.IsHidden(left) != wasHidden || left.GetCategoryHidden(marker.Category.Id) != categoryHidden)
                throw new InvalidOperationException("Hidden X marker position or visibility could not be preserved.");
            ModelBounds(plan, out var nowIds);
            if (!modelIds.IsSubsetOf(nowIds) || !annotationIds.IsSubsetOf(AnnotationIds(plan)))
                throw new InvalidOperationException("Moving the hidden X cut removed visible Plan Detail content.");
            return recoverClippedPlan && TryRecoverPlanCut(plan, scale, points, members, out recoveredModels)
                ? recoveredModels : null;
        }

        private const double PlanCutClearanceMm = 30;

        private bool TryRecoverPlanCut(View plan, int scale, List<XYZ> points, HashSet<long> members,
            out HashSet<long> recoveredModels)
        {
            recoveredModels = null;
            var crop = plan.CropBox ?? throw new InvalidOperationException("Plan Detail has no section depth.");
            var axis = crop.Transform.BasisZ.Normalize();
            double top = points.Max(p => p.DotProduct(axis)), bottom = points.Min(p => p.DotProduct(axis));
            double near = CropPlaneHeight(crop, axis, crop.Max.Z), far = CropPlaneHeight(crop, axis, crop.Min.Z);
            double target = top + Mm(PlanCutClearanceMm * scale);
            double tolerance = Mm(.1);
            var clipping = plan.get_Parameter(BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
            bool hasFarClip = clipping != null && clipping.AsInteger() != 0;
            // Assembly bounds catch partial cuts even when the view collector still returns the same element IDs.
            bool clipsNear = top > near + tolerance;
            bool clipsFar = hasFarClip && Math.Max(far, far + target - near) > bottom + tolerance;
            if (!clipsNear && !clipsFar) return false;

            var front = targets["front"].View;
            if (Math.Abs(front.UpDirection.Normalize().DotProduct(axis)) < .999)
                throw new InvalidOperationException("Plan Detail section depth is not aligned with Elevation Front.");

            // An original assembly section marker can be unmeasurable in both elevations when the cut misses the assembly.
            var marker = doc.GetElement(new ElementId(Id(plan.Id) - 1));
            var linked = MarkerCategory(marker) ? LinkedView(marker) : ElementId.InvalidElementId;
            bool originalPair = linked == ElementId.InvalidElementId && MarkerCategory(marker) &&
                (string.Equals(marker.Name.Trim(), plan.Name.Trim(), StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(marker.Name.Trim(), "X", StringComparison.OrdinalIgnoreCase));
            if (linked != plan.Id && !originalPair)
            {
                var filter = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Viewers,
                    BuiltInCategory.OST_Sections, BuiltInCategory.OST_ReferenceViewer });
                var linkedMarkers = new FilteredElementCollector(doc).WherePasses(filter).WhereElementIsNotElementType()
                    .Where(e => MarkerCategory(e) && LinkedView(e) == plan.Id).Take(2).ToList();
                if (linkedMarkers.Count != 1)
                    throw new InvalidOperationException("Cannot uniquely identify the Plan Detail section marker for Elevation Front.");
                marker = linkedMarkers[0];
            }
            if (marker.Pinned) throw new InvalidOperationException("The Plan Detail section marker is pinned.");

            MeasureModelBounds(plan, out var previousModels);
            var previousAnnotations = AnnotationIds(plan);
            double delta = target - near;
            if (Math.Abs(delta) > tolerance)
            {
                ElementTransformUtils.MoveElement(doc, marker.Id, axis * delta);
                doc.Regenerate();
            }
            crop = plan.CropBox;
            double movedFar = CropPlaneHeight(crop, axis, crop.Min.Z);
            if (hasFarClip && movedFar > bottom - tolerance)
            {
                var offset = plan.get_Parameter(BuiltInParameter.VIEWER_BOUND_OFFSET_FAR);
                double extension = movedFar - bottom + Mm(scale);
                if (offset == null || offset.IsReadOnly || !offset.Set(offset.AsDouble() + extension))
                    throw new InvalidOperationException("Plan Detail far clip could not be extended past the assembly.");
                doc.Regenerate();
                crop = plan.CropBox;
            }
            if (Math.Abs(CropPlaneHeight(crop, axis, crop.Max.Z) - target) > tolerance ||
                (hasFarClip && CropPlaneHeight(crop, axis, crop.Min.Z) > bottom + tolerance))
                throw new InvalidOperationException("Moving the Plan Detail marker did not put the assembly within the section depth.");

            ModelBounds(plan, out recoveredModels);
            if (!recoveredModels.Overlaps(members) || !previousModels.IsSubsetOf(recoveredModels) ||
                !previousAnnotations.IsSubsetOf(AnnotationIds(plan)))
                throw new InvalidOperationException("Moving the Plan Detail marker did not restore assembly geometry while preserving visible content.");
            return true;
        }

        private static double CropPlaneHeight(BoundingBoxXYZ crop, XYZ axis, double depth) =>
            crop.Transform.OfPoint(new XYZ(0, 0, depth)).DotProduct(axis);

        private void VerifyRecoveredPlanModels(HashSet<long> recoveredModels)
        {
            if (recoveredModels == null) return;
            ModelBounds(targets["plan"].View, out var visibleModels);
            if (!recoveredModels.IsSubsetOf(visibleModels))
                throw new InvalidOperationException("Layout removed restored Plan Detail geometry.");
        }
    }
}
#endif
