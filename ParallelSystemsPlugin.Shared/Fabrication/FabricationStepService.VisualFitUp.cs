#if REVIT2025_OR_GREATER
using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ParallelSystemsPlugin.Fabrication
{
    internal static partial class FabricationStepService
    {
        // Visual-only CAD references, not machining geometry or instructions.
        // No solid, Revit element, or existing STEP entity is edited.
        private const double VisualFitUpSetbackMm = 1.0;
        private const double VisualFitUpCheckToleranceMm = 0.05;

        internal sealed class VisualFitUpPlan
        {
            internal ElementId ComponentId;
            internal string Error;
            internal readonly List<VisualFitUpConnection> Connections = new List<VisualFitUpConnection>();
        }

        internal sealed class VisualFitUpConnection
        {
            internal ElementId BranchId;
            internal ElementId HeaderId;
            internal ElementId CounterpartId;
            internal bool RequiresCounterpart;
            internal string Error;
            internal readonly List<VisualFitUpCurve> Curves = new List<VisualFitUpCurve>();
        }

        internal sealed class VisualFitUpCurve
        {
            internal string Name;
            internal XYZ Start, End, CircleCenter, CircleNormal;
            internal double CircleRadius, Sweep;
            internal XYZ CylinderOrigin, CylinderDirection;
            internal double CylinderRadius;

            internal XYZ At(double fraction)
            {
                if (CircleCenter == null)
                    return Start + (End - Start) * fraction;
                XYZ radial = (Start - CircleCenter).Normalize();
                XYZ tangent = CircleNormal.CrossProduct(radial).Normalize();
                double angle = Sweep * fraction;
                return CircleCenter + (radial * Math.Cos(angle) + tangent * Math.Sin(angle)) * CircleRadius;
            }

            internal double Length => CircleCenter == null ? Start.DistanceTo(End) : CircleRadius * Sweep;

            internal void Center(XYZ projectCenter)
            {
                Start = Start - projectCenter;
                End = End - projectCenter;
                CylinderOrigin = CylinderOrigin - projectCenter;
                if (CircleCenter != null) CircleCenter = CircleCenter - projectCenter;
            }
        }

        private static VisualFitUpPlan PrepareVisualFitUpPlan(
            ElementId componentId, FabricationElementGeometry geometry,
            IEnumerable<ShapedBranchConnection> resolvedConnections,
            ISet<ElementId> selectedIds, int markCount, double markLengthMm)
        {
            var plan = new VisualFitUpPlan { ComponentId = componentId };
            try
            {
                if ((markCount != 2 && markCount != 4) || double.IsNaN(markLengthMm) ||
                    double.IsInfinity(markLengthMm) || markLengthMm <= 0)
                {
                    plan.Error = "Invalid visual reference settings.";
                    return plan;
                }
                if (geometry == null || !componentId.Equals(geometry.SourceElementId))
                {
                    plan.Error = "The generated cutting component could not be identified.";
                    return plan;
                }
                var connections = resolvedConnections.Where(c => c != null &&
                    (componentId.Equals(c.FittingId) || componentId.Equals(c.HeaderPipeId)))
                    .OrderBy(c => c.FittingId.Value).ToList();
                if (connections.Count == 0)
                    return plan;

                var solids = geometry.Geometry.OfType<Solid>().Where(s => s.Volume > 0).ToList();
                if (solids.Count != 1 || geometry.Geometry.Count != 1)
                {
                    plan.Error = "Reference placement requires one generated analytic solid.";
                    return plan;
                }
                foreach (var connection in connections)
                {
                    bool isBranch = componentId.Equals(connection.FittingId);
                    ElementId counterpart = isBranch ? connection.HeaderPipeId : connection.FittingId;
                    var entry = new VisualFitUpConnection
                    {
                        BranchId = connection.FittingId,
                        HeaderId = connection.HeaderPipeId,
                        CounterpartId = counterpart,
                        RequiresCounterpart = counterpart != null && selectedIds.Contains(counterpart)
                    };
                    plan.Connections.Add(entry);
                    try
                    {
                        if (!TryBuildVisualFitUpCurves(connection, isBranch, solids[0],
                                markCount, markLengthMm, entry.Curves, out string error))
                        {
                            entry.Curves.Clear();
                            entry.Error = error;
                        }
                    }
                    catch (Exception ex)
                    {
                        entry.Curves.Clear();
                        entry.Error = "Reference geometry validation failed: " + ex.Message;
                    }
                }
            }
            catch (Exception ex)
            {
                plan.Connections.Clear();
                plan.Error = "Could not prepare visual references: " + ex.Message;
            }
            return plan;
        }

        private static bool TryBuildVisualFitUpCurves(ShapedBranchConnection branch, bool isBranch,
            Solid solid, int markCount, double lengthMm, List<VisualFitUpCurve> curves, out string error)
        {
            error = null;
            if (branch.IsStandaloneComponent || branch.HeaderPipeId == null ||
                branch.HeaderPipeId.Equals(ElementId.InvalidElementId) || branch.HeaderDimensions == null ||
                branch.BranchDimensions == null || branch.OutletConnectorOrigin == null)
            {
                error = "No resolved shaped-branch/header connection.";
                return false;
            }
            if (!TryResolveSetOnBranchFrame(branch, out XYZ surfaceOrigin, out XYZ inwardAxis,
                    out XYZ radialInward, out XYZ headerAxisPoint, out error))
                return false;

            XYZ h = branch.HeaderAxisDirection.Normalize();
            XYZ inward = inwardAxis.Normalize();
            XYZ outward = -radialInward.Normalize();
            // The accepted visual convention is restricted to radial, perpendicular
            // SET-ON connections. Do not guess marks for skewed or offset geometry.
            if (Math.Abs(h.DotProduct(inward)) > 1e-5 || inward.DotProduct(-outward) < 1.0 - 1e-5)
            {
                error = "Only resolved perpendicular, radial SET-ON connections are supported in this visual proof of concept.";
                return false;
            }
            XYZ radialX = (h - inward * h.DotProduct(inward)).Normalize();
            XYZ radialY = inward.CrossProduct(radialX).Normalize();
            double r = branch.BranchDimensions.OutsideDiameter / 2.0;
            double headerR = branch.HeaderDimensions.OutsideDiameter / 2.0;
            double setback = VisualFitUpSetbackMm / FeetToMillimetres;
            double length = lengthMm / FeetToMillimetres;
            double rootR = branch.BranchDimensions.InsideDiameter / 2.0 + ChamferRootFaceMillimetres / FeetToMillimetres;
            double bevelDepth = (r - rootR) * Math.Tan(ChamferAngleDegrees * Math.PI / 180.0);
            if (!(r > rootR && rootR > 0 && headerR > r + setback && length > GeometryTolerance) ||
                double.IsInfinity(length) || lengthMm > 1000.0)
            {
                error = "The resolved radii or requested visual reference length are outside the supported range.";
                return false;
            }

            XYZ[] directions = markCount == 2
                ? new[] { radialX, -radialX }
                : new[] { radialX, -radialX, radialY, -radialY };
            for (int index = 0; index < directions.Length; index++)
            {
                XYZ d = directions[index];
                var curve = new VisualFitUpCurve
                {
                    Name = "VISUAL ONLY B" + branch.FittingId.Value.ToString(CultureInfo.InvariantCulture) +
                        " M" + (index + 1).ToString("D2", CultureInfo.InvariantCulture),
                    CylinderRadius = isBranch ? r : headerR,
                    CylinderOrigin = isBranch ? branch.OutletConnectorOrigin : headerAxisPoint,
                    CylinderDirection = isBranch ? inward : h
                };
                if (isBranch)
                {
                    // Use the same root-saddle resolution as the existing smooth BRep.
                    // The exterior point is checked against the already-built solid.
                    if (!TryResolveSetOnSaddlePoint(branch, surfaceOrigin, inward, d, rootR, out XYZ rootContact))
                    {
                        error = "The exterior saddle reference could not be resolved.";
                        return false;
                    }
                    curve.Start = rootContact + d * (r - rootR) - inward * (bevelDepth + setback);
                    curve.End = curve.Start - inward * length;
                }
                else if (index < 2)
                {
                    XYZ direction = index == 0 ? h : -h;
                    curve.Start = headerAxisPoint + outward * headerR + direction * (r + setback);
                    curve.End = curve.Start + direction * length;
                }
                else
                {
                    // Circumferential references follow the actual cylinder, not a
                    // floating straight chord. The arc is exact, not tessellated.
                    XYZ transverse = (d - h * d.DotProduct(h) - outward * d.DotProduct(outward)).Normalize();
                    double angle = Math.Asin((r + setback) / headerR);
                    double sweep = length / headerR;
                    if (angle + sweep >= Math.PI / 2.0)
                    {
                        error = "The requested transverse reference would extend beyond the supported near-side cylinder region.";
                        return false;
                    }
                    curve.CircleCenter = headerAxisPoint;
                    curve.CircleNormal = outward.CrossProduct(transverse).Normalize();
                    curve.CircleRadius = headerR;
                    curve.Sweep = sweep;
                    curve.Start = headerAxisPoint + (outward * Math.Cos(angle) + transverse * Math.Sin(angle)) * headerR;
                    curve.End = curve.At(1.0);
                }
                if (!IsFinitePoint(curve.Start) || !IsFinitePoint(curve.End) ||
                    Math.Abs(curve.Length * FeetToMillimetres - lengthMm) > 0.001 ||
                    !VisualFitUpCurveOnExterior(solid, curve))
                {
                    error = "A requested reference does not fit entirely on the generated exterior cylindrical face; no references were accepted for this connection.";
                    return false;
                }
                curves.Add(curve);
            }
            return true;
        }

        private static bool VisualFitUpCurveOnExterior(Solid solid, VisualFitUpCurve curve)
        {
            double tolerance = VisualFitUpCheckToleranceMm / FeetToMillimetres;
            var faces = new List<CylindricalFace>();
            foreach (Face face in solid.Faces)
            {
                if (face is CylindricalFace cylinder &&
                    Math.Abs(cylinder.get_Radius(0).GetLength() - curve.CylinderRadius) <= tolerance)
                    faces.Add(cylinder);
            }
            if (faces.Count == 0) return false;
            int samples = Math.Max(20, (int)Math.Ceiling(curve.Length * FeetToMillimetres / 0.5));
            for (int i = 0; i <= samples; i++)
            {
                XYZ point = curve.At((double)i / samples);
                XYZ v = point - curve.CylinderOrigin;
                XYZ radial = v - curve.CylinderDirection * v.DotProduct(curve.CylinderDirection);
                if (Math.Abs(radial.GetLength() - curve.CylinderRadius) > tolerance) return false;
                bool onFace = false;
                foreach (var face in faces)
                {
                    // Offset the query slightly outside the cylinder to avoid
                    // exact-surface projection ambiguity. Check the actual point.
                    try
                    {
                        IntersectionResult hit = face.Project(point + radial.Normalize() * (tolerance * 0.5));
                        if (hit != null && hit.XYZPoint.DistanceTo(point) <= tolerance && face.IsInside(hit.UVPoint))
                        {
                            onFace = true;
                            break;
                        }
                    }
                    catch { /* seam/boundary fallback below */ }
                    // A valid reference can coincide with a cylindrical seam.
                    foreach (EdgeArray loop in face.EdgeLoops)
                    {
                        foreach (Edge edge in loop)
                        {
                            try
                            {
                                Curve edgeCurve = edge.AsCurve();
                                IntersectionResult hit = edgeCurve.Project(point);
                                if (hit == null || hit.XYZPoint.DistanceTo(point) > tolerance) continue;
                                double a = edgeCurve.GetEndParameter(0), b = edgeCurve.GetEndParameter(1);
                                if (hit.Parameter >= Math.Min(a, b) - 1e-8 && hit.Parameter <= Math.Max(a, b) + 1e-8)
                                {
                                    onFace = true;
                                    break;
                                }
                            }
                            catch { /* not a usable bounded edge */ }
                        }
                        if (onFace) break;
                    }
                    if (onFace) break;
                }
                if (!onFace) return false;
            }
            return true;
        }

        // All successful solid files are staged before this pass. Where both
        // sides were selected, a connection must have a valid plan on BOTH files.
        // A writer failure discards all marked copies, never the original solids.
        internal static void ApplyVisualFitUpReferences(IList<FabricationStepResult> results)
        {
            var staged = new Dictionary<FabricationStepResult, string>();
            var originals = results.ToDictionary(r => r, r => r.StepFilePath);
            var accepted = new Dictionary<FabricationStepResult, List<VisualFitUpCurve>>();
            try
            {
                var byId = results.Where(r => r.VisualFitUpPlan != null)
                    .ToDictionary(r => r.VisualFitUpPlan.ComponentId);
                foreach (var result in results)
                {
                    var plan = result.VisualFitUpPlan;
                    result.VisualMarkingStatus = "No discoverable shaped-branch connection; original solid retained.";
                    if (plan == null || !string.IsNullOrEmpty(plan.Error))
                    {
                        result.VisualMarkingStatus = plan?.Error ?? "No validated reference plan; original solid retained.";
                        continue;
                    }
                    var curves = new List<VisualFitUpCurve>();
                    var notes = new List<string>();
                    foreach (var connection in plan.Connections)
                    {
                        string label = "Branch " + connection.BranchId.Value.ToString(CultureInfo.InvariantCulture);
                        if (connection.Curves.Count == 0 || !string.IsNullOrEmpty(connection.Error))
                        {
                            notes.Add(label + ": " + (connection.Error ?? "No valid references."));
                            continue;
                        }
                        if (connection.RequiresCounterpart)
                        {
                            if (!byId.TryGetValue(connection.CounterpartId, out var other) ||
                                !string.IsNullOrEmpty(other.VisualFitUpPlan.Error) ||
                                !other.VisualFitUpPlan.Connections.Any(c => c.BranchId.Equals(connection.BranchId) &&
                                    object.Equals(c.HeaderId, connection.HeaderId) && string.IsNullOrEmpty(c.Error) &&
                                    c.Curves.Count == connection.Curves.Count))
                            {
                                notes.Add(label + ": matching cutting component is unavailable or its reference plan failed; paired references omitted.");
                                continue;
                            }
                        }
                        else
                            notes.Add(label + ": counterpart was read as connection context only, not exported.");
                        curves.AddRange(connection.Curves);
                    }
                    if (curves.Count > 0) accepted.Add(result, curves);
                    if (notes.Count > 0) result.VisualMarkingStatus = string.Join(" | ", notes);
                    else if (curves.Count > 0) result.VisualMarkingStatus = null;
                    result.VisualMarkingComplete = curves.Count > 0 &&
                        plan.Connections.All(c => c.Curves.Count > 0 && string.IsNullOrEmpty(c.Error)) &&
                        curves.Count == plan.Connections.Sum(c => c.Curves.Count);
                }

                foreach (var pair in accepted)
                {
                    string candidate = Path.Combine(Path.GetDirectoryName(pair.Key.StepFilePath),
                        Guid.NewGuid().ToString("N") + ".visual.step");
                    staged.Add(pair.Key, candidate);
                    WriteVisualReferenceStepCopy(pair.Key.StepFilePath, candidate, pair.Value);
                }
                foreach (var pair in staged)
                {
                    pair.Key.StepFilePath = pair.Value;
                    pair.Key.VisualReferenceCount = accepted[pair.Key].Count;
                    pair.Key.VisualMarkingStatus = "Embedded and structurally checked " + pair.Key.VisualReferenceCount +
                        " visual-only reference curve(s); original solid entities preserved. " +
                        "Viewer/CAM acceptance of this live export is not established." +
                        (string.IsNullOrWhiteSpace(pair.Key.VisualMarkingStatus) ? "" : " " + pair.Key.VisualMarkingStatus);
                }
            }
            catch (Exception ex)
            {
                foreach (string path in staged.Values)
                {
                    try { if (File.Exists(path)) File.Delete(path); } catch { }
                }
                foreach (var result in results)
                {
                    result.StepFilePath = originals[result];
                    result.VisualReferenceCount = 0;
                    result.VisualMarkingComplete = false;
                    result.VisualMarkingStatus = "NOT GENERATED: staged reference batch rejected; original solids retained. " + ex.Message;
                }
            }
        }

        // AP242 representation pattern verified in the supplied sample files.
        // Intentionally fail closed on other schemas, units or non-identity
        // assembly placements; never infer a potentially incorrect frame.
        private static void WriteVisualReferenceStepCopy(string source, string output, IList<VisualFitUpCurve> curves)
        {
            byte[] original = File.ReadAllBytes(source);
            if (original.Any(b => b > 127)) throw new InvalidDataException("Unsupported non-ASCII STEP encoding.");
            string text = Encoding.ASCII.GetString(original);
            int dataStart = text.IndexOf("\nDATA;", StringComparison.Ordinal);
            int dataEnd = text.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
            if (!text.Contains("AP242_MANAGED_MODEL_BASED_3D_ENGINEERING_MIM_LF") || dataStart < 0 || dataEnd <= dataStart ||
                text.Substring(dataStart, dataEnd - dataStart).Contains("ENDSEC;") ||
                !text.Substring(dataEnd).Contains("END-ISO-10303-21;"))
                throw new InvalidDataException("Unsupported STEP schema or data-section layout.");
            string data = text.Substring(dataStart, dataEnd - dataStart);
            var entities = ParseVisualStepEntities(data);
            var breps = entities.Where(p => p.Value.StartsWith("ADVANCED_BREP_SHAPE_REPRESENTATION(", StringComparison.Ordinal)).ToList();
            if (breps.Count != 1 || entities.Values.Count(v => v.StartsWith("MANIFOLD_SOLID_BREP(", StringComparison.Ordinal)) != 1)
                throw new InvalidDataException("A single component BRep representation is required.");
            int brep = breps[0].Key;
            int ctx = VisualStepRefs(breps[0].Value).Last();
            var parents = entities.Values.Where(v => v.StartsWith("SHAPE_REPRESENTATION_RELATIONSHIP(", StringComparison.Ordinal))
                .Select(VisualStepRefs).Where(ids => ids.Length == 2 && ids[1] == brep).Select(ids => ids[0]).Distinct().ToList();
            if (parents.Count != 1 || !entities[parents[0]].StartsWith("SHAPE_REPRESENTATION(", StringComparison.Ordinal) ||
                VisualStepRefs(entities[parents[0]]).Last() != ctx)
                throw new InvalidDataException("Component representation linkage could not be verified.");
            string context = entities[ctx];
            Match units = Regex.Match(context, @"GLOBAL_UNIT_ASSIGNED_CONTEXT\s*\(\s*\(([^)]*)\)\s*\)");
            if (!units.Success || !Regex.IsMatch(context, @"GEOMETRIC_REPRESENTATION_CONTEXT\s*\(3\)"))
                throw new InvalidDataException("STEP three-dimensional unit context is missing.");
            var lengthUnits = VisualStepRefs(units.Groups[1].Value).Select(id => entities[id])
                .Where(v => Regex.IsMatch(v, @"\bLENGTH_UNIT\s*\(")).ToList();
            if (lengthUnits.Count != 1 || !Regex.IsMatch(lengthUnits[0], @"SI_UNIT\s*\(\s*\.MILLI\.\s*,\s*\.METRE\.\s*\)"))
                throw new InvalidDataException("STEP coordinates are not explicitly millimetres.");
            var transforms = entities.Values.Where(v => v.StartsWith("ITEM_DEFINED_TRANSFORMATION(", StringComparison.Ordinal)).ToList();
            if (transforms.Count == 0) throw new InvalidDataException("Expected native STEP assembly placements are missing.");
            foreach (string transform in transforms)
            {
                int[] refs = VisualStepRefs(transform);
                if (refs.Length != 2 || !VisualIdentityPlacement(entities, refs[0]) || !VisualIdentityPlacement(entities, refs[1]))
                    throw new InvalidDataException("Non-identity STEP assembly placement is not supported by this visual proof of concept.");
            }
            foreach (string rep in entities.Values.Where(v => v.StartsWith("SHAPE_REPRESENTATION(", StringComparison.Ordinal)))
            {
                int[] refs = VisualStepRefs(rep);
                if (refs.Length < 2 || refs.Take(refs.Length - 1).Any(id => !VisualIdentityPlacement(entities, id)))
                    throw new InvalidDataException("Unexpected native STEP representation placement.");
            }
            var vertices = entities.Values.Where(v => v.StartsWith("VERTEX_POINT(", StringComparison.Ordinal))
                .Select(v => VisualReadTriple(entities[VisualStepRefs(v).Single()], "CARTESIAN_POINT")).ToList();
            if (vertices.Count == 0) throw new InvalidDataException("No solid vertices found in staged STEP.");
            foreach (var curve in curves)
                ValidateVisualStepCylinder(entities, vertices, curve);

            int nextId = entities.Keys.Max();
            string newline = text.Contains("\r\n") ? "\r\n" : "\n";
            var added = new StringBuilder();
            Func<string, string> add = value =>
            {
                if (nextId == int.MaxValue) throw new InvalidDataException("STEP entity ID range exhausted.");
                string id = "#" + (++nextId).ToString(CultureInfo.InvariantCulture);
                added.Append(id).Append('=').Append(value).Append(';').Append(newline);
                return id;
            };
            var refsToCurves = new List<string>();
            foreach (var curve in curves)
            {
                string a = add("CARTESIAN_POINT(''," + VisualTriple(curve.Start * FeetToMillimetres) + ")");
                string b = add("CARTESIAN_POINT(''," + VisualTriple(curve.End * FeetToMillimetres) + ")");
                string basis;
                if (curve.CircleCenter == null)
                {
                    string direction = add("DIRECTION(''," + VisualTriple((curve.End - curve.Start).Normalize()) + ")");
                    string vector = add("VECTOR(''," + direction + ",1.)");
                    basis = add("LINE(''," + a + "," + vector + ")");
                }
                else
                {
                    string center = add("CARTESIAN_POINT(''," + VisualTriple(curve.CircleCenter * FeetToMillimetres) + ")");
                    string normal = add("DIRECTION(''," + VisualTriple(curve.CircleNormal) + ")");
                    string radial = add("DIRECTION(''," + VisualTriple((curve.Start - curve.CircleCenter).Normalize()) + ")");
                    string placement = add("AXIS2_PLACEMENT_3D(''," + center + "," + normal + "," + radial + ")");
                    basis = add("CIRCLE(''," + placement + "," + VisualNumber(curve.CircleRadius * FeetToMillimetres) + ")");
                }
                refsToCurves.Add(add("TRIMMED_CURVE('" + curve.Name + "'," + basis + ",(" + a + "),(" + b + "),.T.,.CARTESIAN.)"));
            }
            string set = add("GEOMETRIC_SET('VISUAL ONLY FIT-UP REFERENCES',(" + string.Join(",", refsToCurves) + "))");
            string representation = add("GEOMETRICALLY_BOUNDED_SURFACE_SHAPE_REPRESENTATION('VISUAL ONLY',(" + set + "),#" + ctx + ")");
            add("SHAPE_REPRESENTATION_RELATIONSHIP('Visual-only reference geometry',$,#" + parents[0] + "," + representation + ")");
            string inserted = added.ToString();
            string candidate = text.Insert(dataEnd, inserted);
            byte[] bytes = Encoding.ASCII.GetBytes(candidate);
            File.WriteAllBytes(output, bytes);
            byte[] readback = File.ReadAllBytes(output);
            if (!bytes.SequenceEqual(readback) || !original.Take(dataEnd).SequenceEqual(readback.Take(dataEnd)) ||
                !original.Skip(dataEnd).SequenceEqual(readback.Skip(dataEnd + inserted.Length)))
                throw new InvalidDataException("Original STEP bytes were not preserved in the staged copy.");
            var roundTrip = ParseVisualStepEntities(candidate.Substring(dataStart, dataEnd - dataStart + inserted.Length));
            if (entities.Any(p => !roundTrip.TryGetValue(p.Key, out string v) || v != p.Value) ||
                roundTrip.Values.Count(v => v.StartsWith("TRIMMED_CURVE('VISUAL ONLY B", StringComparison.Ordinal)) != curves.Count)
                throw new InvalidDataException("Staged STEP reference entity verification failed.");
            if (!TryValidateStagedStepTopology(source, 0, out var before, out string beforeError))
                throw new InvalidDataException(beforeError);
            if (!TryValidateStagedStepTopology(output, 0, out var after, out string afterError))
                throw new InvalidDataException(afterError);
            if (before.BuildMessage() != after.BuildMessage() || before.ManifoldSolidBRepCount != 1 || before.ClosedShellCount != 1 || before.OpenShellCount != 0)
                throw new InvalidDataException("Original solid topology check failed.");
        }

        private static Dictionary<int, string> ParseVisualStepEntities(string data)
        {
            var entries = new Dictionary<int, string>();
            // Quoted STEP strings may contain semicolons and escaped apostrophes.
            foreach (Match match in Regex.Matches(data, @"(?ms)^[ \t]*#(\d+)\s*=\s*((?:'(?:[^']|'')*'|[^';])*);"))
                entries.Add(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), match.Groups[2].Value.Trim());
            if (entries.Count == 0 || entries.Count != Regex.Matches(data, @"(?m)^[ \t]*#\d+\s*=").Count)
                throw new InvalidDataException("STEP entity records could not be parsed completely.");
            return entries;
        }

        private static int[] VisualStepRefs(string text) => Regex.Matches(text, @"#(\d+)").Cast<Match>()
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();

        private static XYZ VisualReadTriple(string entity, string type)
        {
            if (!entity.StartsWith(type + "(", StringComparison.Ordinal)) throw new InvalidDataException("Unexpected STEP coordinate type.");
            Match m = Regex.Match(entity, @",\s*\(([^()]*)\)\s*\)$");
            if (!m.Success) throw new InvalidDataException("Invalid STEP coordinate.");
            double[] v = m.Groups[1].Value.Split(',').Select(s => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
            if (v.Length != 3 || v.Any(x => double.IsNaN(x) || double.IsInfinity(x))) throw new InvalidDataException("Invalid STEP coordinate triple.");
            return new XYZ(v[0], v[1], v[2]);
        }

        private static bool VisualReadPlacement(IDictionary<int, string> entities, int id, out XYZ origin, out XYZ axis, out XYZ reference)
        {
            origin = axis = reference = null;
            if (!entities.TryGetValue(id, out string value) || !value.StartsWith("AXIS2_PLACEMENT_3D(", StringComparison.Ordinal)) return false;
            int[] refs = VisualStepRefs(value);
            if (refs.Length != 3) return false;
            origin = VisualReadTriple(entities[refs[0]], "CARTESIAN_POINT");
            axis = VisualReadTriple(entities[refs[1]], "DIRECTION").Normalize();
            reference = VisualReadTriple(entities[refs[2]], "DIRECTION").Normalize();
            return true;
        }

        private static bool VisualIdentityPlacement(IDictionary<int, string> entities, int id)
        {
            return VisualReadPlacement(entities, id, out XYZ origin, out XYZ axis, out XYZ reference) &&
                origin.GetLength() <= 1e-7 && axis.DistanceTo(XYZ.BasisZ) <= 1e-8 && reference.DistanceTo(XYZ.BasisX) <= 1e-8;
        }

        private static void ValidateVisualStepCylinder(IDictionary<int, string> entities, IList<XYZ> vertices, VisualFitUpCurve curve)
        {
            double tolerance = VisualFitUpCheckToleranceMm;
            XYZ axis = curve.CylinderDirection.Normalize();
            XYZ origin = curve.CylinderOrigin * FeetToMillimetres;
            double radius = curve.CylinderRadius * FeetToMillimetres;
            bool matched = false;
            foreach (string cylinder in entities.Values.Where(v => v.StartsWith("CYLINDRICAL_SURFACE(", StringComparison.Ordinal)))
            {
                int[] refs = VisualStepRefs(cylinder);
                Match r = Regex.Match(cylinder, @",\s*([+\-0-9.Ee]+)\s*\)$");
                if (refs.Length != 1 || !r.Success || !double.TryParse(r.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double stepRadius) ||
                    Math.Abs(stepRadius - radius) > tolerance ||
                    !VisualReadPlacement(entities, refs[0], out XYZ stepOrigin, out XYZ stepAxis, out XYZ unused)) continue;
                XYZ delta = stepOrigin - origin;
                if (Math.Abs(stepAxis.DotProduct(axis)) >= 1 - 1e-8 &&
                    (delta - axis * delta.DotProduct(axis)).GetLength() <= tolerance)
                {
                    matched = true;
                    break;
                }
            }
            if (!matched) throw new InvalidDataException("Reference cylinder does not match the exported STEP coordinate frame.");
            double min = vertices.Min(v => (v - origin).DotProduct(axis));
            double max = vertices.Max(v => (v - origin).DotProduct(axis));
            for (int i = 0; i <= 20; i++)
            {
                XYZ v = curve.At(i / 20.0) * FeetToMillimetres - origin;
                double axial = v.DotProduct(axis);
                if (axial < min - tolerance || axial > max + tolerance ||
                    Math.Abs((v - axis * axial).GetLength() - radius) > tolerance)
                    throw new InvalidDataException("A reference lies outside the verified STEP cylinder bounds.");
            }
        }

        private static string VisualNumber(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new InvalidDataException("Non-finite STEP number.");
            return value.ToString("0.0############", CultureInfo.InvariantCulture);
        }
        private static string VisualTriple(XYZ p) => "(" + VisualNumber(p.X) + "," + VisualNumber(p.Y) + "," + VisualNumber(p.Z) + ")";
    }
}
#endif
