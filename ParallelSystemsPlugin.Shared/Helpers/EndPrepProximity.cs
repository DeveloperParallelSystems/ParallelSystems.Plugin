using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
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

            foreach (Element element in elements)
            {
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
                }
            }

            int[] matches = EndPrepGapMatcher.Match(ports, settings.ThresholdMillimetres);
            var proximity = new EndPrepProximity();
            for (int i = 0; i < matches.Length; i++)
            {
                if (matches[i] >= 0)
                    proximity._neighbors[(ports[i].OwnerId, connectors[i].ConnectorId)] = connectors[matches[i]].Owner;
            }

            return proximity;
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
