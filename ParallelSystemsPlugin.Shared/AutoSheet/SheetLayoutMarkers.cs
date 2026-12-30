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
        private const double VerticalMarkerTailPastCrossingMm = 16;
        private const double HorizontalMarkerTailPastCrossingMm = 8;
        private const double PlanMarkerTailToleranceMm = 1;
        private const double PlanTitleClearanceMm = 3;
        private const double MarkerAnnotationClearanceFactor = .8;
        private const double VerticalMarkerBodyGapFactor = .25;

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
            var (after, afterAnnotations) = ReadVisibleContent(source);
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

        private static (bool? Strict, bool? WithOverhang) FrontMarkerCropOrientation(View source, View plan)
        {
            var crop = source.CropBox ?? throw new InvalidOperationException(source.Name + " has no source crop.");
            var axis = plan.RightDirection.Normalize();
            var origin = source.Origin;
            double first = (crop.Transform.OfPoint(new XYZ(crop.Min.X, 0, 0)) - origin).DotProduct(axis);
            double second = (crop.Transform.OfPoint(new XYZ(crop.Max.X, 0, 0)) - origin).DotProduct(axis);
            // The original assembly Front crop extends right from the section origin in
            // Plan Detail. Mirroring moves the origin to the other end of the crop.
            return FrontCropOrientation(Math.Min(first, second), Math.Max(first, second));
        }

        private bool ModelConfirmsFrontOrientation(View source, View plan, bool mirrored)
        {
            double alignment = source.RightDirection.Normalize().DotProduct(plan.RightDirection.Normalize());
            if (Math.Abs(alignment) < .999) return false;
            var bounds = MeasureModelBounds(source, out _);
            bool modelOnSourceLeft = mirrored != (alignment < 0);
            double tolerance = Mm(10);
            return bounds.Count > 0 && (modelOnSourceLeft
                ? bounds.All(b => b.X1 < -tolerance)
                : bounds.All(b => b.X0 > tolerance));
        }

        private void OrientFrontMarker(Marker front, View plan)
        {
            var orientation = FrontMarkerCropOrientation(front.Source, plan);
            bool? mirrored = orientation.Strict;
            bool recorded = FrontCorrectionApplied(front);
            if (!mirrored.HasValue && !recorded)
            {
                if (!orientation.WithOverhang.HasValue || !ModelConfirmsFrontOrientation(front.Source, plan, orientation.WithOverhang.Value))
                    throw new InvalidOperationException(front.Source.Name + " marker orientation could not be determined from its crop.");
                mirrored = orientation.WithOverhang;
            }

            if (mirrored == false)
            {
                var (frontModels, frontAnnotations) = ReadVisibleContent(front.Source);
                var detailAnchors = Visible(front.Source).OfType<DetailCurve>()
                    .Where(curve => curve.OwnerViewId == front.Source.Id && !curve.IsHidden(front.Source))
                    .Select(curve => (Curve: curve, Anchor: DetailCurveAnchor(curve))).ToList();
                var angularDimensions = Visible(front.Source).OfType<AngularDimension>()
                    .Where(dimension => dimension.OwnerViewId == front.Source.Id && !dimension.IsHidden(front.Source)
                        && dimension.AreReferencesAvailable)
                    .Select(dimension => (Dimension: dimension, Arc: dimension.Curve as Arc))
                    .Where(dimension => dimension.Arc != null)
                    .Select(dimension => new AngularDimensionPlacement(dimension.Dimension, dimension.Arc)).ToList();
                if (!ElementTransformUtils.CanMirrorElement(doc, front.Element.Id))
                    throw new InvalidOperationException("The original Front marker cannot be mirrored.");
                var bb = front.Element.get_BoundingBox(plan) ?? throw new InvalidOperationException("Front marker has no bounds.");
                var center = bb.Transform.OfPoint((bb.Min + bb.Max) * .5);
                var normal = plan.ViewDirection.Normalize();
                var pivot = center - normal * (center - plan.Origin).DotProduct(normal);
                ElementTransformUtils.MirrorElements(doc, new List<ElementId> { front.Element.Id },
                    Plane.CreateByNormalAndOrigin(plan.RightDirection.Normalize(), pivot), false);
                doc.Regenerate();
                RestoreFrontDetailCurves(front.Source, detailAnchors);
                RestoreFrontAngularDimensions(front.Source, angularDimensions);
                EnsureContent(front.Source, frontModels, frontAnnotations);
                if (FrontMarkerCropOrientation(front.Source, plan).WithOverhang != true)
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

        private static XYZ DetailCurveAnchor(DetailCurve detail)
        {
            var curve = detail.GeometryCurve;
            return curve.IsBound ? curve.GetEndPoint(0) : curve.Evaluate(0, false);
        }

        private void RestoreFrontDetailCurves(View source, List<(DetailCurve Curve, XYZ Anchor)> details)
        {
            if (details.Count == 0) return;
            var normal = source.ViewDirection.Normalize();
            // Revit can carry view-owned detail curves with the mirrored section origin.
            // Keep their position relative to the model in the section plane.
            XYZ Drift((DetailCurve Curve, XYZ Anchor) detail)
            {
                var shift = detail.Anchor - DetailCurveAnchor(detail.Curve);
                return shift - normal * shift.DotProduct(normal);
            }
            var moves = new List<(XYZ Shift, List<ElementId> Ids)>();
            foreach (var detail in details)
            {
                var shift = Drift(detail);
                if (shift.GetLength() <= 1e-7) continue;
                var matching = moves.Find(move => move.Shift.DistanceTo(shift) <= 1e-7);
                if (matching.Ids == null)
                    moves.Add((shift, new List<ElementId> { detail.Curve.Id }));
                else
                    matching.Ids.Add(detail.Curve.Id);
            }
            // Move related detail lines together so Revit can solve their dimension references once.
            foreach (var move in moves)
                ElementTransformUtils.MoveElements(doc, move.Ids, move.Shift);
            doc.Regenerate();
            double tolerance = Mm(.1 * source.Scale);
            foreach (var detail in details)
            {
                if (Drift(detail).GetLength() > tolerance)
                    throw new InvalidOperationException(source.Name + " detail line " + detail.Curve.Id + " moved relative to the model.");
            }
        }

        private sealed class AngularDimensionPlacement
        {
            internal readonly AngularDimension Dimension;
            internal readonly double Radius;
            internal readonly XYZ Center;
            internal readonly (XYZ Origin, double? Value, XYZ Text)[] Segments;

            internal AngularDimensionPlacement(AngularDimension dimension, Arc arc)
            {
                Dimension = dimension;
                Radius = arc.Radius;
                Center = arc.Center;
                Segments = ReadAngularSegments(dimension);
            }
        }

        private static (XYZ Origin, double? Value, XYZ Text)[] ReadAngularSegments(AngularDimension dimension)
        {
            if (dimension.NumberOfSegments == 0)
                return new[] { (dimension.Origin, dimension.Value,
                    dimension.IsTextPositionAdjustable() ? dimension.TextPosition : null) };
            return dimension.Segments.Cast<DimensionSegment>()
                .Select(segment => (segment.Origin, (double?)segment.Value,
                    segment.IsTextPositionAdjustable() ? segment.TextPosition : null)).ToArray();
        }

        private void RestoreFrontAngularDimensions(View source, List<AngularDimensionPlacement> dimensions)
        {
            if (dimensions.Count == 0) return;
            var normal = source.ViewDirection.Normalize();
            const double tolerance = 1e-6;

            XYZ OnDimensionPlane(XYZ point, XYZ current) => point + normal * (current - point).DotProduct(normal);
            bool SamePosition(XYZ saved, XYZ current) => saved == null ? current == null
                : current != null && OnDimensionPlane(saved, current).DistanceTo(current) <= tolerance;
            InvalidOperationException Changed(AngularDimension dimension) => new InvalidOperationException(
                source.Name + " angular dimension " + dimension.Id + " could not retain its placement after mirroring.");

            // Move the arc back to its original midpoint. Setting the API radius
            // alone can leave the printed arc and its witness lines displaced.
            foreach (var saved in dimensions)
            {
                var dimension = saved.Dimension;
                var origin = dimension.NumberOfSegments == 0 ? dimension.Origin : dimension.Segments.get_Item(0).Origin;
                if (!SamePosition(saved.Segments[0].Origin, origin))
                    ElementTransformUtils.MoveElement(doc, dimension.Id, OnDimensionPlane(saved.Segments[0].Origin, origin) - origin);
            }
            doc.Regenerate();

            foreach (var saved in dimensions)
            {
                var dimension = saved.Dimension;
                var current = ReadAngularSegments(dimension);
                if (current.Length != saved.Segments.Length) throw Changed(dimension);
                for (int i = 0; i < current.Length; i++)
                {
                    var before = saved.Segments[i].Text;
                    var after = current[i].Text;
                    if (before == null || after == null || SamePosition(before, after)) continue;
                    var point = OnDimensionPlane(before, after);
                    if (dimension.NumberOfSegments == 0) dimension.TextPosition = point;
                    else dimension.Segments.get_Item(i).TextPosition = point;
                }
            }
            doc.Regenerate();

            foreach (var saved in dimensions)
            {
                var dimension = saved.Dimension;
                if (!(dimension.Curve is Arc arc) || Math.Abs(arc.Radius - saved.Radius) > tolerance
                    || !SamePosition(saved.Center, arc.Center)) throw Changed(dimension);
                var current = ReadAngularSegments(dimension);
                if (current.Length != saved.Segments.Length) throw Changed(dimension);
                for (int i = 0; i < current.Length; i++)
                {
                    var before = saved.Segments[i];
                    var after = current[i];
                    if (before.Value.HasValue != after.Value.HasValue
                        || Math.Abs(before.Value.GetValueOrDefault() - after.Value.GetValueOrDefault()) > tolerance
                        || !SamePosition(before.Origin, after.Origin) || !SamePosition(before.Text, after.Text))
                        throw Changed(dimension);
                }
            }
        }

        private LayoutRect PlanMarkerBounds(Marker marker)
        {
            var plan = targets["plan"].View;
            return Bounds(marker.Element.get_BoundingBox(plan), plan)
                ?? throw new InvalidOperationException(marker.Source.Name + " has no measurable marker bounds in Plan Detail.");
        }

        private BoundingBoxXYZ PlanMarkerSymbolBounds(Marker marker, BuiltInParameter symbolParameter)
        {
            var sectionType = doc.GetElement(marker.Source.GetTypeId());
            var tagId = sectionType?.get_Parameter(BuiltInParameter.SECTION_TAG)?.AsElementId();
            var tag = tagId == null ? null : doc.GetElement(tagId);
            var symbolId = tag?.get_Parameter(symbolParameter)?.AsElementId();
            var symbol = symbolId == null ? null : doc.GetElement(symbolId) as FamilySymbol;
            return symbol?.get_BoundingBox(null);
        }

        private (double Width, double InwardReach)? PlanMarkerHeadSize(Marker marker, int scale)
        {
            var bounds = PlanMarkerSymbolBounds(marker, BuiltInParameter.SECTION_ATTR_HEAD_TAG);
            if (bounds == null) return null;
            var along = Corners(bounds).Select(point => point.X).ToArray();
            double inward = along.Max();
            double width = inward - along.Min();
            if (width <= 1e-7) return null;
            // Positive family X points back along the line from the head.
            return (width * scale, Math.Max(0, inward) * scale);
        }

        private double PlanMarkerPrintableBottom(Marker marker, LayoutRect bounds)
        {
            var cap = PlanMarkerSymbolBounds(marker, BuiltInParameter.SECTION_ATTR_TAIL_TAG);
            if (cap == null) return bounds.Y0;

            var extent = TailExtent(marker);
            // The tail family's negative X extends below the tail anchor on a vertical section.
            double capDepth = Math.Max(0, -Corners(cap).Min(point => point.X));
            return VerticalMarkerPrintableBottom(bounds, PlanCoordinateOnSheet(extent.head),
                PlanCoordinateOnSheet(extent.tail), capDepth);
        }

        private IEnumerable<(LayoutRect Bounds, bool IsDimension)> PlanMarkerAnnotations(View plan)
        {
            foreach (var element in Visible(plan))
            {
                bool isTag = element is IndependentTag || element is SpatialElementTag;
                bool isDimension = element is Dimension;
                if ((!isTag && !isDimension) || element.IsHidden(plan)) continue;
                if (element.Category != null && plan.GetCategoryHidden(element.Category.Id)) continue;
                var bounds = Bounds(element.get_BoundingBox(plan), plan);
                if (bounds != null) yield return (bounds, isDimension);
            }
        }

        private double PlanMarkerCutLimit(Marker marker, LayoutRect geometry, LayoutRect bounds,
            double cut, double clearance)
        {
            var plan = targets["plan"].View;
            var extent = TailExtent(marker);
            if (marker.Vertical)
            {
                double inward = PlanMarkerHeadSize(marker, plan.Scale)?.InwardReach
                    ?? VerticalMarkerSymbolReach(bounds, extent.tail, extent.head);
                return VerticalMarkerCutLimit(plan, geometry, bounds, extent.tail, extent.head, inward, cut, clearance);
            }

            double limit = PlanMarkerTargetCut(geometry.Y0, bounds.Y1, cut, clearance);
            foreach (var annotation in PlanMarkerAnnotations(plan))
            {
                bool reduceCutGap = !annotation.IsDimension &&
                    IsBetweenPlanMarkerSymbols(annotation.Bounds, bounds, extent.tail, extent.head, clearance);
                double factor = reduceCutGap ? MarkerAnnotationClearanceFactor : 1;
                limit = Math.Min(limit, PlanMarkerTargetCut(annotation.Bounds.Y0, bounds.Y1, cut, clearance, factor));
            }
            return limit;
        }

        private static double VerticalMarkerSymbolReach(LayoutRect bounds, double tail, double head) =>
            Math.Max(0, Math.Max(tail - bounds.Y0, bounds.Y1 - head));

        private double VerticalMarkerCutLimit(View plan, LayoutRect geometry, LayoutRect bounds,
            double tail, double head, double headInward, double cut, double clearance)
        {
            double reach = VerticalMarkerSymbolReach(bounds, tail, head) + clearance;
            double bodyEdge = geometry.X0;
            double referenceCut = PlanMarkerTargetCut(geometry.X0, bounds.X1, cut, clearance);
            // The model or highest dimension can meet the line at the head's inward edge.
            double limit = PlanMarkerEndOverlaps(geometry, tail, head, reach, headInward)
                ? referenceCut
                : geometry.X0 - clearance;
            foreach (var annotation in PlanMarkerAnnotations(plan))
            {
                double gap = annotation.IsDimension ? clearance * MarkerAnnotationClearanceFactor : clearance;
                var obstacle = annotation.Bounds;
                if (annotation.IsDimension) bodyEdge = Math.Min(bodyEdge, obstacle.X0);
                double symbolCut = PlanMarkerTargetCut(obstacle.X0, bounds.X1, cut, gap);
                referenceCut = Math.Min(referenceCut, symbolCut);
                double inward = annotation.IsDimension ? headInward : headInward + clearance;
                double obstacleLimit = PlanMarkerEndOverlaps(obstacle, tail, head, reach, inward)
                    ? symbolCut
                    : obstacle.X0 - gap;
                limit = Math.Min(limit, obstacleLimit);
            }
            return PlanMarkerCutForGap(bodyEdge, referenceCut, limit, VerticalMarkerBodyGapFactor);
        }

        private double VerticalMarkerHeadGoal(Marker marker, View plan, LayoutRect geometry, int scale)
        {
            double lineEnd = PlanMarkerAnnotations(plan)
                .Where(annotation => annotation.IsDimension)
                .Select(annotation => annotation.Bounds.Y1)
                .Append(geometry.Y1)
                .Max();
            // The visible line meets the head at the family's inward edge.
            return lineEnd + (PlanMarkerHeadSize(marker, scale)?.InwardReach ?? 0);
        }

        private void AlignVerticalMarkerHead(Marker marker, View plan, LayoutRect geometry, int scale)
        {
            var extent = TailExtent(marker);
            double headShift = VerticalMarkerHeadGoal(marker, plan, geometry, scale) - extent.head;
            if (Math.Abs(headShift) > Mm(PlanMarkerToleranceMm * scale))
                MoveMarkerEndpoint(marker, extent, headShift, scale, head: true);
        }

        private double HorizontalMarkerHeadGoal(View plan, LayoutRect geometry, LayoutRect bounds,
            double head, double? headWidth)
        {
            double dimensionRight = PlanMarkerAnnotations(plan)
                .Where(annotation => annotation.IsDimension)
                .Select(annotation => annotation.Bounds.X1)
                .DefaultIfEmpty(geometry.X1)
                .Max();
            double allowance = headWidth ?? Math.Max(bounds.Height, bounds.X1 - head);
            return PlanMarkerRightHeadGoal(geometry.X1, dimensionRight, allowance);
        }

        private bool AlignPlanMarker(Marker marker, int scale)
        {
            var plan = targets["plan"].View;
            double clearance = Mm((PlanMarkerGapMm + PlanMarkerToleranceMm) * scale);
            double cut = CutCoordinate(marker);
            double target = PlanMarkerCutLimit(marker, ModelBounds(plan, out _), PlanMarkerBounds(marker), cut, clearance);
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
                return true;
            }
            return false;
        }
        private void PrepareMarkers(int scale)
        {
            var plan = targets["plan"].View;
            var references = new HashSet<long>(plan.GetReferenceSections().Select(Id));
            OrientFrontMarker(markers.Single(m => !m.Vertical), plan);
            foreach (var m in markers)
            {
                var (ids, annotations) = ReadVisibleContent(m.Source);
                if (AlignPlanMarker(m, scale)) EnsureContent(m.Source, ids, annotations);
                // Recompute at the trial scale even on an already arranged sheet.
                // Otherwise old crop widths/tail extensions inflate the fit bounds.
                bool attemptedTrim = TryTrimCrop(m.Source, scale, ids, annotations);
                // Cropping can change the measured symbol bounds. Settle the gap
                // before computing the crossing-tail extents and sheet footprint.
                if (AlignPlanMarker(m, scale) || attemptedTrim) EnsureContent(m.Source, ids, annotations);
            }
            var vertical = markers.Single(m => m.Vertical);
            var horizontal = markers.Single(m => !m.Vertical);
            double verticalCrossingAllowance = Mm(VerticalMarkerTailPastCrossingMm * scale);
            ExtendMarkerEndpoint(vertical, CutCoordinate(horizontal) - verticalCrossingAllowance, scale, PlanMarkerTailToleranceMm);
            var geometry = ModelBounds(plan, out _);
            AlignVerticalMarkerHead(vertical, plan, geometry, scale);
            // Recheck the lateral clearance with the head at its final height.
            AlignPlanMarker(vertical, scale);
            double horizontalCrossingAllowance = Mm(HorizontalMarkerTailPastCrossingMm * scale);
            ExtendMarkerEndpoint(horizontal, CutCoordinate(vertical) - horizontalCrossingAllowance, scale, PlanMarkerTailToleranceMm);
            double horizontalHeadGoal = HorizontalMarkerHeadGoal(plan, geometry, PlanMarkerBounds(horizontal),
                TailExtent(horizontal).head, PlanMarkerHeadSize(horizontal, scale)?.Width);
            ExtendMarkerEndpoint(horizontal, horizontalHeadGoal, scale, 0, head: true);
            if (!references.SetEquals(plan.GetReferenceSections().Select(Id)))
                throw new InvalidOperationException("The original reference section list changed.");
            VerifyMarkers(scale);
        }

        private void ExtendMarkerEndpoint(Marker marker, double goal, int scale, double toleranceMm, bool head = false)
        {
            var before = TailExtent(marker);
            double extension = head ? goal - before.head : before.tail - goal;
            if (extension <= Math.Max(1e-7, Mm(toleranceMm * scale))) return;
            MoveMarkerEndpoint(marker, before, extension, scale, head);
        }

        private void MoveMarkerEndpoint(Marker marker, (double tail, double head, bool minimumSide) before,
            double outwardShift, int scale, bool head)
        {
            if (!head && outwardShift > Mm(105 * scale))
            {
                double tailStart = before.tail;
                if (!marker.Source.CropBoxActive)
                {
                    // An inactive source crop can end inside the assembly shown in Plan Detail.
                    var geometry = ModelBounds(targets["plan"].View, out _);
                    tailStart = Math.Min(tailStart, marker.Vertical ? geometry.Y0 : geometry.X0);
                }
                if (outwardShift - (before.tail - tailStart) > Mm(105 * scale))
                    throw new InvalidOperationException("Tail extension exceeds 105 paper mm.");
            }
            if (before.head - before.tail + outwardShift <= doc.Application.ShortCurveTolerance)
                throw new InvalidOperationException(marker.Source.Name + " marker line would be too short.");
            var beforeBounds = head ? PlanMarkerBounds(marker) : null;
            var (ids, annotations) = ReadVisibleContent(marker.Source);
            var box = marker.Source.CropBox;
            bool moveMinimum = head ? !before.minimumSide : before.minimumSide;
            if (moveMinimum) box.Min = new XYZ(box.Min.X - outwardShift, box.Min.Y, box.Min.Z);
            else box.Max = new XYZ(box.Max.X + outwardShift, box.Max.Y, box.Max.Z);
            marker.Source.CropBox = box;
            doc.Regenerate();
            var after = TailExtent(marker);
            double oppositeShift = head ? after.tail - before.tail : after.head - before.head;
            if (Math.Abs(oppositeShift) > Mm(.1 * scale))
                throw new InvalidOperationException(marker.Source.Name + " marker adjustment moved the opposite section crop endpoint.");
            if (head)
            {
                var afterBounds = PlanMarkerBounds(marker);
                double visibleShift = marker.Vertical ? afterBounds.Y1 - beforeBounds.Y1 : afterBounds.X1 - beforeBounds.X1;
                double tolerance = Mm(.1 * scale);
                if (marker.Vertical ? Math.Abs(visibleShift - outwardShift) > tolerance : visibleShift < outwardShift - tolerance)
                    throw new InvalidOperationException(marker.Source.Name + " marker head did not follow its source crop.");
            }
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
            double crossingTail = PlanCoordinateOnSheet(CutCoordinate(horizontal)) - Mm(VerticalMarkerTailPastCrossingMm);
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
            ExtendMarkerEndpoint(marker, tail - (shortfall + Mm(.1)) * scale, scale, 0);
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
            double clearance = Mm(PlanMarkerGapMm * scale);
            foreach (var m in markers)
            {
                if (doc.GetElement(m.Element.Id) == null || doc.GetElement(m.Source.Id) == null || m.Element.IsHidden(plan))
                    throw new InvalidOperationException("An original marker or its source view was lost or hidden.");
                var bounds = PlanMarkerBounds(m);
                var extent = TailExtent(m);
                double cut = CutCoordinate(m);
                double limit = PlanMarkerCutLimit(m, geom, bounds, cut, clearance);
                if (cut > limit + 1e-7)
                    throw new InvalidOperationException(m.Source.Name + " marker is too close to Plan Detail geometry, a tag, or a dimension.");
                var cross = markers.Single(other => other.Vertical != m.Vertical);
                double tailAllowance = m.Vertical ? VerticalMarkerTailPastCrossingMm : HorizontalMarkerTailPastCrossingMm;
                double minimumPastCrossing = Mm((tailAllowance - PlanMarkerTailToleranceMm) * scale);
                double crossing = CutCoordinate(cross) - minimumPastCrossing;
                if (m.Vertical)
                {
                    if (Math.Abs(extent.head - VerticalMarkerHeadGoal(m, plan, geom, scale)) > Mm(PlanMarkerToleranceMm * scale))
                        throw new InvalidOperationException(m.Source.Name + " marker line end did not align with the top of Plan Detail geometry and dimensions.");
                }
                else if (Math.Min(extent.head, bounds.X1) <
                    HorizontalMarkerHeadGoal(plan, geom, bounds, extent.head, PlanMarkerHeadSize(m, scale)?.Width) - 1e-7)
                {
                    throw new InvalidOperationException(m.Source.Name + " marker head did not extend past the Plan Detail geometry and dimensions.");
                }
                if (extent.tail > crossing + 1e-7)
                    throw new InvalidOperationException("Original section crop tails do not extend past their crossing.");
            }
        }

        private bool TryTrimCrop(View source, int scale, HashSet<long> models, HashSet<long> annotations)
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
            if (hi - lo >= width - Mm(.5 * scale)) return false;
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
            return true;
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
            var (modelIds, annotationIds) = ReadVisibleContent(plan);
            bool moved = Math.Abs(delta) > tolerance;
            if (moved)
            {
                ElementTransformUtils.MoveElement(doc, marker.Id, left.UpDirection.Normalize() * delta); doc.Regenerate();
            }
            double after = before == null ? (plan.Origin - left.Origin).DotProduct(left.UpDirection)
                : (Bounds(marker.get_BoundingBox(left), left) ?? throw new InvalidOperationException("Lost hidden marker bounds.")).Y;
            if (Math.Abs(after - target) > tolerance || marker.IsHidden(left) != wasHidden || left.GetCategoryHidden(marker.Category.Id) != categoryHidden)
                throw new InvalidOperationException("Hidden X marker position or visibility could not be preserved.");
            if (moved)
            {
                var (nowIds, nowAnnotations) = ReadVisibleContent(plan);
                if (!modelIds.IsSubsetOf(nowIds) || !annotationIds.IsSubsetOf(nowAnnotations))
                    throw new InvalidOperationException("Moving the hidden X cut removed visible Plan Detail content.");
            }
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

            var previousAnnotations = new HashSet<long>();
            MeasureModelBounds(plan, out var previousModels, annotationIds: previousAnnotations);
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

            var (modelIds, annotationIds) = ReadVisibleContent(plan);
            recoveredModels = modelIds;
            if (!recoveredModels.Overlaps(members) || !previousModels.IsSubsetOf(recoveredModels) ||
                !previousAnnotations.IsSubsetOf(annotationIds))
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
