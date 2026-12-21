using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using ParallelSystemsPlugin.Compatibility;
using ParallelSystemsPlugin.Models.Configs;

namespace ParallelSystemsPlugin.Helpers
{
    internal sealed class EndPrepProximity
    {
        private const double MillimetresPerFoot = 304.8;
        private readonly Dictionary<(long OwnerId, int ConnectorId), Element> _neighbors =
            new Dictionary<(long OwnerId, int ConnectorId), Element>();

        internal static EndPrepProximity Create(Document doc, ElementId viewId, AutoConnectEndPrepConfig settings)
        {
            if (settings?.Enabled != true || !AutoConnectEndPrepConfig.IsValidThreshold(settings.ThresholdMillimetres))
                return null;

            var elements = new FilteredElementCollector(doc, viewId)
                .WherePasses(new ElementMulticlassFilter(new List<Type> { typeof(MEPCurve), typeof(FamilyInstance) }))
                .WhereElementIsNotElementType();
            var ports = new List<(long OwnerId, double X, double Y, double Z)>();
            var connectors = new List<(Element Owner, int ConnectorId)>();
            var openConnectors = new List<Connector>();
            var headers = new List<(Pipe Pipe, XYZ Start, XYZ End, double Radius)>();

            foreach (Element element in elements)
            {
                // Header ends may already be connected; side takeoffs do not use those ends.
                if (element is Pipe pipe && pipe.Location is LocationCurve location && location.Curve is Line line)
                {
                    double radius = (pipe.get_Parameter(BuiltInParameter.RBS_PIPE_OUTER_DIAMETER)?.AsDouble() ?? 0) / 2;
                    if (radius > 0)
                        headers.Add((pipe, line.GetEndPoint(0), line.GetEndPoint(1), radius));
                }
                ConnectorManager manager = (element as MEPCurve)?.ConnectorManager ??
                    (element as FamilyInstance)?.MEPModel?.ConnectorManager;
                if (manager == null)
                    continue;

                long ownerId = RevitApiCompatibility.GetElementIdValue(element.Id);
                foreach (Connector connector in manager.Connectors)
                {
                    if (!IsOpenPipingEnd(connector))
                        continue;

                    XYZ origin = connector.Origin;
                    ports.Add((ownerId, origin.X * MillimetresPerFoot, origin.Y * MillimetresPerFoot,
                        origin.Z * MillimetresPerFoot));
                    connectors.Add((element, connector.Id));
                    openConnectors.Add(connector);
                }
            }

            int[] matches = EndPrepGapMatcher.Match(ports, settings.ThresholdMillimetres);
            var proximity = new EndPrepProximity();
            for (int i = 0; i < matches.Length; i++)
            {
                if (matches[i] >= 0)
                    proximity._neighbors[(ports[i].OwnerId, connectors[i].ConnectorId)] = connectors[matches[i]].Owner;
            }

            for (int i = 0; i < matches.Length; i++)
            {
                if (matches[i] >= 0 || !IsBranch(connectors[i].Owner))
                    continue;

                Connector connector = openConnectors[i];
                Pipe candidate = null;
                foreach (var header in headers)
                {
                    if (!EndPrepPipeSurfaceMatcher.IsMatch(
                        Coordinates(connector.Origin), Coordinates(connector.CoordinateSystem.BasisZ),
                        Coordinates(header.Start), Coordinates(header.End), header.Radius,
                        settings.ThresholdMillimetres / MillimetresPerFoot))
                        continue;

                    // Do not guess between overlapping or closely spaced headers.
                    if (candidate != null)
                    {
                        candidate = null;
                        break;
                    }
                    candidate = header.Pipe;
                }
                if (candidate != null)
                    proximity._neighbors[(ports[i].OwnerId, connectors[i].ConnectorId)] = candidate;
            }

            return proximity;
        }

        private static (double X, double Y, double Z) Coordinates(XYZ point) => (point.X, point.Y, point.Z);

        private static bool IsBranch(Element element)
        {
            return element is FamilyInstance instance &&
                RevitApiCompatibility.GetElementIdValue(element.Category.Id) == (long)BuiltInCategory.OST_PipeFitting &&
                $"{instance.Symbol?.Family?.Name} {instance.Name}".IndexOf("branch", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal Element GetNeighbor(Connector connector)
        {
            if (!IsOpenPipingEnd(connector))
                return null;

            long ownerId = RevitApiCompatibility.GetElementIdValue(connector.Owner.Id);
            return _neighbors.TryGetValue((ownerId, connector.Id), out Element neighbor) ? neighbor : null;
        }

        private static bool IsOpenPipingEnd(Connector connector)
        {
            return connector != null && connector.IsValidObject &&
                connector.ConnectorType == ConnectorType.End && connector.Domain == Domain.DomainPiping &&
                !connector.IsConnected;
        }
    }
}
