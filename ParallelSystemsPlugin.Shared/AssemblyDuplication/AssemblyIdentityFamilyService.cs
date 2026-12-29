using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using ParallelSystemsPlugin.Compatibility;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ParallelSystemsPlugin.AssemblyDuplication
{
    internal static class AssemblyIdentityFamilyService
    {
        internal const string FamilyName = "PS_AssemblyIdentity";
        internal const string BaseSymbolName = "PS_ASSEMBLY_IDENTITY_BASE";
        internal const string RelativeAssetPath = @"Families\PS_AssemblyIdentity.rfa";
        private const double PlacementTolerance = 1e-6;

        // Created by Jhay: validate family availability during preflight without mutating Revit.
        public static AssemblyIdentityFamilyAvailability InspectAvailability(
            Document document,
            string assemblyDirectory)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (string.IsNullOrWhiteSpace(assemblyDirectory))
                throw new ArgumentException("The add-in assembly directory is required.", nameof(assemblyDirectory));

            string assetPath = Path.Combine(assemblyDirectory, RelativeAssetPath);
            Family family = FindFamily(document);
            if (family == null)
            {
                if (!File.Exists(assetPath))
                {
                    return new AssemblyIdentityFamilyAvailability(
                        assetPath, false, null, null, null, null, null, false,
                        "The deployed assembly identity family is missing: " + assetPath);
                }

                try
                {
                    using (FileStream stream = File.Open(
                        assetPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite))
                    {
                        if (stream.Length < 1)
                            throw new InvalidDataException("The identity-family asset is empty.");
                    }
                }
                catch (Exception exception)
                {
                    return new AssemblyIdentityFamilyAvailability(
                        assetPath, false, null, null, null, null, null, false,
                        "The deployed assembly identity family is not readable: " + exception.Message);
                }

                return new AssemblyIdentityFamilyAvailability(
                    assetPath, false, null, null, null, null, null, true, null);
            }

            try
            {
                ValidatedFamilyContract contract = ValidateFamilyContract(document, family);
                return new AssemblyIdentityFamilyAvailability(
                    assetPath,
                    true,
                    RevitApiCompatibility.GetElementIdValue(contract.Family.Id),
                    RevitApiCompatibility.GetElementIdValue(contract.BaseSymbol.Id),
                    contract.CategoryId,
                    contract.Category.Name,
                    contract.Family.FamilyPlacementType.ToString(),
                    true,
                    null);
            }
            catch (Exception exception)
            {
                return new AssemblyIdentityFamilyAvailability(
                    assetPath,
                    true,
                    RevitApiCompatibility.GetElementIdValue(family.Id),
                    null,
                    null,
                    family.FamilyCategory?.Name,
                    family.FamilyPlacementType.ToString(),
                    false,
                    exception.Message);
            }
        }

        public static AssemblyIdentityFamilyResolution ResolveOrLoad(
            Document document,
            string assemblyDirectory)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (string.IsNullOrWhiteSpace(assemblyDirectory))
                throw new ArgumentException("The add-in assembly directory is required.", nameof(assemblyDirectory));

            string assetPath = Path.Combine(assemblyDirectory, RelativeAssetPath);
            Family family = FindFamily(document);
            bool wasLoaded = false;
            TransactionStatus? loadStatus = null;

            if (family == null)
            {
                if (!File.Exists(assetPath))
                {
                    throw new FileNotFoundException(
                        "The deployed assembly identity family is missing.",
                        assetPath);
                }

                using (var transaction = new Transaction(document, "Load Assembly Identity Family"))
                {
                    TransactionStatus startStatus = transaction.Start();
                    if (startStatus != TransactionStatus.Started)
                        throw new InvalidOperationException("Identity family load transaction did not start: " + startStatus + ".");
                    AssemblyIdentityFailureHandling.Configure(transaction);

                    Family loadedFamily;
                    if (!document.LoadFamily(assetPath, out loadedFamily) || loadedFamily == null)
                        throw new InvalidOperationException("Revit did not load the assembly identity family.");

                    document.Regenerate();
                    loadStatus = transaction.Commit();
                    if (loadStatus != TransactionStatus.Committed)
                        throw new InvalidOperationException("Identity family load transaction did not commit: " + loadStatus + ".");
                }

                wasLoaded = true;
                family = FindFamily(document);
            }

            ValidatedFamilyContract contract = ValidateFamilyContract(document, family);
            Category category = contract.Category;
            long actualCategoryId = contract.CategoryId;

            return new AssemblyIdentityFamilyResolution
            {
                Family = contract.Family,
                BaseSymbol = contract.BaseSymbol,
                AssetPath = assetPath,
                WasLoaded = wasLoaded,
                FamilyId = RevitApiCompatibility.GetElementIdValue(contract.Family.Id),
                CategoryId = actualCategoryId,
                CategoryName = category.Name,
                PlacementType = contract.Family.FamilyPlacementType.ToString(),
                LoadTransactionStatus = loadStatus
            };
        }

        private static ValidatedFamilyContract ValidateFamilyContract(
            Document document,
            Family family)
        {
            if (family == null)
                throw new InvalidOperationException("The assembly identity family is unavailable after loading.");
            if (family.IsInPlace)
                throw new InvalidOperationException("The reserved assembly identity family name is used by an in-place family.");

            Category category = family.FamilyCategory;
            long expectedCategoryId = RevitApiCompatibility.GetElementIdValue(
                RevitApiCompatibility.CreateElementId((long)BuiltInCategory.OST_GenericModel));
            long actualCategoryId = category == null
                ? -1L
                : RevitApiCompatibility.GetElementIdValue(category.Id);
            if (actualCategoryId != expectedCategoryId)
            {
                throw new InvalidOperationException(
                    "A family named '" + FamilyName + "' already exists but is not a Generic Model. " +
                    "User content will not be overwritten.");
            }

            FamilySymbol baseSymbol = family.GetFamilySymbolIds()
                .Select(id => document.GetElement(id) as FamilySymbol)
                .FirstOrDefault(symbol => symbol != null &&
                    string.Equals(symbol.Name, BaseSymbolName, StringComparison.Ordinal));
            if (baseSymbol == null)
            {
                throw new InvalidOperationException(
                    "A family named '" + FamilyName + "' already exists without the required '" +
                    BaseSymbolName + "' type. User content will not be overwritten.");
            }

            List<string> unexpectedSymbols = family.GetFamilySymbolIds()
                .Select(id => document.GetElement(id) as FamilySymbol)
                .Where(symbol => symbol != null &&
                    !string.Equals(symbol.Name, BaseSymbolName, StringComparison.Ordinal) &&
                    !symbol.Name.StartsWith("PS_ASM_ID_", StringComparison.Ordinal))
                .Select(symbol => symbol.Name)
                .ToList();
            if (unexpectedSymbols.Count > 0)
            {
                throw new InvalidOperationException(
                    "A family named '" + FamilyName + "' contains unexpected types (" +
                    string.Join(", ", unexpectedSymbols) + "). User content will not be overwritten.");
            }

            if (family.FamilyPlacementType != FamilyPlacementType.OneLevelBased)
            {
                throw new InvalidOperationException(
                    "The assembly identity family placement type is unsupported: " +
                    family.FamilyPlacementType + ".");
            }

            return new ValidatedFamilyContract
            {
                Family = family,
                BaseSymbol = baseSymbol,
                Category = category,
                CategoryId = actualCategoryId,
            };
        }

        private sealed class ValidatedFamilyContract
        {
            public Family Family { get; set; }
            public FamilySymbol BaseSymbol { get; set; }
            public Category Category { get; set; }
            public long CategoryId { get; set; }
        }

        public static AssemblyIdentityMarkerPlacement CreateMarker(
            Document document,
            FamilySymbol baseSymbol,
            string targetName,
            AssemblyInstance source,
            IReadOnlyCollection<ElementId> sourceMemberIds)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (!document.IsModifiable)
                throw new InvalidOperationException("Marker creation requires an open transaction.");
            if (baseSymbol == null || !baseSymbol.IsValidObject)
                throw new ArgumentException("The base identity symbol is unavailable.", nameof(baseSymbol));
            if (source == null || !source.IsValidObject)
                throw new ArgumentException("The source assembly is unavailable.", nameof(source));
            if (sourceMemberIds == null)
                throw new ArgumentNullException(nameof(sourceMemberIds));

            XYZ origin = source.GetTransform().Origin;
            Level level = SelectLevel(document, source, sourceMemberIds, origin);
            return CreateMarker(document, baseSymbol, targetName, level, origin);
        }

        // Changed by Jhay: place the same identity marker at an explicit destination level/origin.
        public static AssemblyIdentityMarkerPlacement CreateMarker(
            Document document,
            FamilySymbol baseSymbol,
            string targetName,
            Level level,
            XYZ origin)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (!document.IsModifiable)
                throw new InvalidOperationException("Marker creation requires an open transaction.");
            if (baseSymbol == null || !baseSymbol.IsValidObject)
                throw new ArgumentException("The base identity symbol is unavailable.", nameof(baseSymbol));
            if (level == null || !level.IsValidObject)
                throw new ArgumentException("The marker level is unavailable.", nameof(level));
            if (origin == null)
                throw new ArgumentNullException(nameof(origin));

            string symbolName = CreateUnusedSymbolName(document, baseSymbol.Family, targetName);
            FamilySymbol symbol = baseSymbol.Duplicate(symbolName) as FamilySymbol;
            if (symbol == null)
                throw new InvalidOperationException("Identity symbol duplication failed.");

            if (!symbol.IsActive)
            {
                symbol.Activate();
                document.Regenerate();
            }

            XYZ levelPoint = new XYZ(origin.X, origin.Y, level.ProjectElevation);
            FamilyInstance marker = document.Create.NewFamilyInstance(
                levelPoint,
                symbol,
                level,
                StructuralType.NonStructural);
            if (marker == null)
                throw new InvalidOperationException("Revit did not create the assembly identity marker.");

            double requestedOffset = origin.Z - level.ProjectElevation;
            Parameter offset = marker.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
            if (offset != null && !offset.IsReadOnly)
                offset.Set(requestedOffset);

            document.Regenerate();
            ValidateMarkerContract(marker);
            var location = marker.Location as LocationPoint;
            if (location == null)
                throw new InvalidOperationException("The identity marker does not have a point location.");

            XYZ point = location.Point;
            if (!PointsMatch(origin, point))
            {
                throw new InvalidOperationException(
                    "The identity marker was not placed at the source assembly origin. " +
                    "Requested " + FormatPoint(origin) + ", actual " + FormatPoint(point) + ".");
            }

            double appliedOffset = offset == null ? requestedOffset : offset.AsDouble();
            return new AssemblyIdentityMarkerPlacement
            {
                Marker = marker,
                Symbol = symbol,
                Evidence = new AssemblyIdentityMarkerEvidence
                {
                    MarkerId = RevitApiCompatibility.GetElementIdValue(marker.Id),
                    SymbolId = RevitApiCompatibility.GetElementIdValue(symbol.Id),
                    SymbolName = symbol.Name,
                    LevelId = RevitApiCompatibility.GetElementIdValue(level.Id),
                    LevelName = level.Name,
                    LevelElevation = level.ProjectElevation,
                    Offset = appliedOffset,
                    RequestedX = origin.X,
                    RequestedY = origin.Y,
                    RequestedZ = origin.Z,
                    ResultX = point.X,
                    ResultY = point.Y,
                    ResultZ = point.Z
                }
            };
        }

        private static Family FindFamily(Document document)
        {
            return new FilteredElementCollector(document)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(item => string.Equals(item.Name, FamilyName, StringComparison.Ordinal));
        }

        private static string CreateUnusedSymbolName(Document document, Family family, string targetName)
        {
            var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (family != null && family.IsValidObject)
            {
                foreach (ElementId symbolId in family.GetFamilySymbolIds())
                {
                    Element symbolElement = document.GetElement(symbolId);
                    if (symbolElement != null && !string.IsNullOrEmpty(symbolElement.Name))
                        existingNames.Add(symbolElement.Name);
                }
            }
            else
            {
                foreach (Element element in new FilteredElementCollector(document).WhereElementIsElementType())
                {
                    if (!string.IsNullOrEmpty(element.Name))
                        existingNames.Add(element.Name);
                }
            }

            for (int attempt = 0; attempt < 20; attempt++)
            {
                string candidate = AssemblyIdentityMarkerName.Create(targetName, Guid.NewGuid());
                if (!existingNames.Contains(candidate))
                    return candidate;
            }

            throw new InvalidOperationException("A unique identity marker type name could not be generated.");
        }

        private static Level SelectLevel(
            Document document,
            AssemblyInstance source,
            IEnumerable<ElementId> sourceMemberIds,
            XYZ origin)
        {
            Level sourceLevel = ResolveLevel(document, source.LevelId);
            if (sourceLevel != null)
                return sourceLevel;

            var memberLevels = sourceMemberIds
                .Select(id => document.GetElement(id))
                .Where(element => element != null)
                .Select(element => ResolveLevel(document, element.LevelId))
                .Where(level => level != null)
                .GroupBy(level => RevitApiCompatibility.GetElementIdValue(level.Id))
                .Select(group => new { Level = group.First(), Count = group.Count() })
                .OrderByDescending(item => item.Count)
                .ThenBy(item => Math.Abs(item.Level.ProjectElevation - origin.Z))
                .ThenBy(item => RevitApiCompatibility.GetElementIdValue(item.Level.Id))
                .Select(item => item.Level)
                .FirstOrDefault();
            if (memberLevels != null)
                return memberLevels;

            Level closest = new FilteredElementCollector(document)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(level => Math.Abs(level.ProjectElevation - origin.Z))
                .ThenBy(level => RevitApiCompatibility.GetElementIdValue(level.Id))
                .FirstOrDefault();
            if (closest == null)
                throw new InvalidOperationException("The document has no level available for identity marker placement.");

            return closest;
        }

        private static Level ResolveLevel(Document document, ElementId levelId)
        {
            if (RevitApiCompatibility.IsInvalidElementId(levelId))
                return null;
            return document.GetElement(levelId) as Level;
        }

        private static bool PointsMatch(XYZ left, XYZ right)
        {
            return Math.Abs(left.X - right.X) <= PlacementTolerance &&
                   Math.Abs(left.Y - right.Y) <= PlacementTolerance &&
                   Math.Abs(left.Z - right.Z) <= PlacementTolerance;
        }

        private static void ValidateMarkerContract(FamilyInstance marker)
        {
            if (marker.Host != null)
                throw new InvalidOperationException("The assembly identity marker unexpectedly requires a host.");
            if (marker.GetSubComponentIds().Count != 0)
                throw new InvalidOperationException("The assembly identity marker contains nested family content.");
            if (marker.MEPModel?.ConnectorManager?.Connectors != null &&
                marker.MEPModel.ConnectorManager.Connectors.Size > 0)
                throw new InvalidOperationException("The assembly identity marker contains connectors.");

            using (var options = new Options())
            {
                GeometryElement geometry = marker.get_Geometry(options);
                if (geometry != null && HasModelGeometry(geometry))
                    throw new InvalidOperationException("The assembly identity marker contains model geometry.");
            }
        }

        private static bool HasModelGeometry(IEnumerable<GeometryObject> geometry)
        {
            foreach (GeometryObject item in geometry)
            {
                var instance = item as GeometryInstance;
                if (instance != null)
                {
                    GeometryElement instanceGeometry = instance.GetInstanceGeometry();
                    if (instanceGeometry != null && HasModelGeometry(instanceGeometry))
                        return true;
                    continue;
                }

                var solid = item as Solid;
                if (solid != null)
                {
                    if (solid.Faces.Size > 0 || solid.Edges.Size > 0 || solid.Volume > 0)
                        return true;
                    continue;
                }

                if (item is Curve || item is Mesh || item is Point || item is PolyLine)
                    return true;
            }

            return false;
        }

        private static string FormatPoint(XYZ point)
        {
            return "(" + point.X + ", " + point.Y + ", " + point.Z + ")";
        }
    }
}
