using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using ParallelSystemsPlugin.Compatibility;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ParallelSystemsPlugin.AssemblyDuplication
{
    internal sealed class AssemblyLevelOption
    {
        public ElementId LevelId { get; set; }
        public long NumericId { get; set; }
        public string Name { get; set; }
        public double ElevationFeet { get; set; }
        public string DisplayName { get; set; }
    }

    internal sealed class AssemblyGroupPreviewSummary
    {
        public bool IsValid { get; set; }
        public string StatusMessage { get; set; }
        public IReadOnlyList<AssemblyGroupPlanItem> PlannedGroups { get; set; }
        public int AvailableCount { get; set; }
        public int SkippedExistingCount { get; set; }
        public int ConflictCount { get; set; }
    }

    internal static class AssemblyGroupPlanningService
    {
        public static IReadOnlyList<AssemblyLevelOption> CollectLevels(Document doc)
        {
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));

            return new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(level => level.ProjectElevation)
                .ThenBy(level => level.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(level => Id(level.Id))
                .Select(level =>
                {
                    double mm = UnitUtils.ConvertFromInternalUnits(level.ProjectElevation, UnitTypeId.Millimeters);
                    long numericId = Id(level.Id);
                    return new AssemblyLevelOption
                    {
                        LevelId = level.Id,
                        NumericId = numericId,
                        Name = level.Name,
                        ElevationFeet = level.ProjectElevation,
                        DisplayName = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0} | {1:N3} mm | ID {2}",
                            level.Name,
                            mm,
                            numericId)
                    };
                })
                .ToList();
        }

        public static IReadOnlyList<AssemblyRevisionOption> CollectRevisionOptions(Document doc)
        {
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));

            return new FilteredElementCollector(doc)
                .OfClass(typeof(Revision))
                .Cast<Revision>()
                .OrderBy(r => r.SequenceNumber)
                .ThenBy(r => Id(r.Id))
                .Select(r =>
                {
                    string number = "Per-Sheet";
                    try
                    {
                        string rawNumber = r.RevisionNumber;
                        if (!string.IsNullOrWhiteSpace(rawNumber))
                            number = rawNumber.Trim();
                        else
                            number = "-";
                    }
                    catch
                    {
                        number = "Per-Sheet";
                    }
                    string desc = string.IsNullOrWhiteSpace(r.Description) ? "[No description]" : r.Description.Trim();
                    string date = string.IsNullOrWhiteSpace(r.RevisionDate) ? "[No date]" : r.RevisionDate.Trim();
                    long rid = Id(r.Id);
                    return new AssemblyRevisionOption
                    {
                        RevisionId = rid,
                        SequenceNumber = r.SequenceNumber,
                        RevisionNumber = number,
                        Description = desc,
                        RevisionDate = date,
                        Label = string.Format(
                            CultureInfo.InvariantCulture,
                            "Seq {0} | {1} | {2} | {3} (ID {4})",
                            r.SequenceNumber,
                            number,
                            desc,
                            date,
                            rid)
                    };
                })
                .ToList();
        }

        public static IReadOnlyList<AssemblyTypeGroupCandidate> DiscoverActiveViewGroups(Document doc)
        {
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));

            View activeView = doc.ActiveView;
            if (activeView == null || activeView is ViewSheet)
                throw new InvalidOperationException("Open a model view containing the assemblies, not a sheet, then run Duplicate Assemblies.");

            if (!FilteredElementCollector.IsViewValidForElementIteration(doc, activeView.Id))
                throw new InvalidOperationException("The active view cannot list model elements. Open a plan or 3D model view.");

            var visibleAssemblies = new Dictionary<long, AssemblyInstance>();
            using (var collector = new FilteredElementCollector(doc, activeView.Id).WhereElementIsNotElementType())
            {
                foreach (Element element in collector)
                {
                    AssemblyInstance assembly = element as AssemblyInstance;
                    if (assembly == null && !RevitApiCompatibility.IsInvalidElementId(element.AssemblyInstanceId))
                        assembly = doc.GetElement(element.AssemblyInstanceId) as AssemblyInstance;

                    if (assembly != null && assembly.IsValidObject)
                        visibleAssemblies[Id(assembly.Id)] = assembly;
                }
            }

            var sheetsByOwnerId = new Dictionary<long, ViewSheet>();
            foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
            {
                if (sheet.IsAssemblyView && !RevitApiCompatibility.IsInvalidElementId(sheet.AssociatedAssemblyInstanceId))
                {
                    long ownerId = Id(sheet.AssociatedAssemblyInstanceId);
                    if (!sheetsByOwnerId.ContainsKey(ownerId))
                        sheetsByOwnerId[ownerId] = sheet;
                }
            }

            var eligible = new List<AssemblyInstance>();
            foreach (AssemblyInstance assembly in visibleAssemblies.Values)
            {
                if (!ContainsSpecialtyEquipment(doc, assembly))
                    eligible.Add(assembly);
            }

            var grouped = eligible
                .GroupBy(a => Id(a.GetTypeId()))
                .Where(g => g.Key >= 0)
                .Select(g =>
                {
                    List<AssemblyInstance> orderedInstances = g
                        .OrderBy(a => Id(a.Id))
                        .ToList();
                    AssemblyInstance representative = orderedInstances[0];
                    string sourceName = representative.AssemblyTypeName ?? string.Empty;

                    AssemblyInstance docOwner = orderedInstances.FirstOrDefault(a => sheetsByOwnerId.ContainsKey(Id(a.Id)));
                    ViewSheet ownedSheet = docOwner != null ? sheetsByOwnerId[Id(docOwner.Id)] : null;

                    string blockedReason = null;
                    if (!AssemblyNameParser.TryParse(sourceName, out _, out string nameError))
                        blockedReason = nameError;
                    else if (ownedSheet == null)
                        blockedReason = "NO OWNED SOURCE SHEET";
                    else if (orderedInstances.Any(a => GetProductionMemberIds(doc, a).Count == 0))
                        blockedReason = "Assembly has no production members to duplicate.";

                    return new AssemblyTypeGroupCandidate
                    {
                        SourceTypeId = g.Key,
                        SourceName = sourceName,
                        InstanceIds = orderedInstances.Select(a => Id(a.Id)).ToList().AsReadOnly(),
                        DocumentationOwnerId = docOwner != null ? Id(docOwner.Id) : (long?)null,
                        SourceSheetId = ownedSheet != null ? Id(ownedSheet.Id) : (long?)null,
                        SourceLevelLabel = ResolvePreviewLevelLabel(doc, docOwner ?? representative),
                        BlockedReason = blockedReason
                    };
                })
                .OrderBy(item => item.SourceName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.SourceTypeId)
                .ToList();

            return grouped;
        }

        public static AssemblyGroupPreviewSummary BuildGroupPreview(
            Document doc,
            IReadOnlyList<AssemblyTypeGroupCandidate> allCandidates,
            ISet<long> selectedTypeIds,
            ElementId destinationLevelId,
            ElementId sourceBaseLevelId,
            long startingNumber,
            string findText,
            string replaceWith)
        {
            var summary = new AssemblyGroupPreviewSummary
            {
                PlannedGroups = Array.Empty<AssemblyGroupPlanItem>()
            };

            if (destinationLevelId == null || RevitApiCompatibility.IsInvalidElementId(destinationLevelId) ||
                !(doc.GetElement(destinationLevelId) is Level destinationLevel))
            {
                summary.StatusMessage = "REVIEW REQUIRED: Choose a destination level.";
                return summary;
            }

            if (selectedTypeIds == null || selectedTypeIds.Count == 0)
            {
                summary.StatusMessage = "Select a destination level and at least one eligible assembly.";
                return summary;
            }

            if (startingNumber < 0)
            {
                summary.StatusMessage = "REVIEW REQUIRED: Starting number cannot be negative.";
                return summary;
            }

            AssemblyNameReplacementRule rule;
            try
            {
                rule = AssemblyNameReplacementRule.ValidateAndCreate(findText, replaceWith);
            }
            catch (Exception ex)
            {
                summary.StatusMessage = "REVIEW REQUIRED: " + ex.Message;
                return summary;
            }

            List<AssemblyTypeGroupCandidate> selected = allCandidates
                .Where(c => !c.IsBlocked && selectedTypeIds.Contains(c.SourceTypeId))
                .OrderBy(c => c.SourceName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.SourceTypeId)
                .ToList();

            if (selected.Count == 0)
            {
                summary.StatusMessage = "Select one or more eligible assembly groups.";
                return summary;
            }

            TargetInventory inventory = CaptureTargetInventory(doc);
            var planned = new List<AssemblyGroupPlanItem>(selected.Count);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usedNumbers = new HashSet<long>();

            for (int index = 0; index < selected.Count; index++)
            {
                AssemblyTypeGroupCandidate candidate = selected[index];
                long assigned = checked(startingNumber + index);

                if (!AssemblyNameParser.TryParse(candidate.SourceName, out AssemblyNameParts parts, out string parseError))
                {
                    summary.StatusMessage = "REVIEW REQUIRED: " + parseError;
                    return summary;
                }

                string formattedNumber = assigned.ToString(
                    "D" + parts.MinimumWidth.ToString(CultureInfo.InvariantCulture),
                    CultureInfo.InvariantCulture);
                string baseTarget = parts.Prefix + formattedNumber + parts.Suffix;

                string finalTarget;
                try
                {
                    finalTarget = AssemblyNameSubstitution.ApplyOutsideFinalNumber(baseTarget, rule).TargetName;
                }
                catch (Exception ex)
                {
                    summary.StatusMessage = "REVIEW REQUIRED: " + ex.Message;
                    return summary;
                }

                if (!NamingUtils.IsValidName(finalTarget))
                {
                    summary.StatusMessage = "REVIEW REQUIRED: Revit rejects characters in '" + finalTarget + "'.";
                    return summary;
                }

                if (!usedNumbers.Add(assigned) || !usedNames.Add(finalTarget))
                {
                    summary.StatusMessage = "REVIEW REQUIRED: Duplicate target name or number within the selected run ('" + finalTarget + "').";
                    return summary;
                }

                (AssemblyTargetOccupancyKind occupancy, string reason) = ClassifyOccupancy(
                    candidate,
                    finalTarget,
                    inventory);

                if (occupancy == AssemblyTargetOccupancyKind.Available)
                    summary.AvailableCount++;
                else if (occupancy == AssemblyTargetOccupancyKind.SkippedExisting)
                    summary.SkippedExistingCount++;
                else
                    summary.ConflictCount++;

                planned.Add(new AssemblyGroupPlanItem
                {
                    SourceTypeId = candidate.SourceTypeId,
                    SourceName = candidate.SourceName,
                    AssignedNumber = assigned,
                    TargetName = finalTarget,
                    InstanceIds = candidate.InstanceIds,
                    DocumentationOwnerId = candidate.DocumentationOwnerId,
                    SourceSheetId = candidate.SourceSheetId,
                    Occupancy = occupancy,
                    OccupancyReason = reason
                });
            }

            summary.IsValid = true;
            summary.PlannedGroups = planned;
            summary.StatusMessage = string.Format(
                CultureInfo.InvariantCulture,
                "VALID | {0} selected / {1} ready / {2} existing-skipped / {3} conflicting-deferred | level {4} | numbering fixed",
                planned.Count,
                summary.AvailableCount,
                summary.SkippedExistingCount,
                summary.ConflictCount,
                destinationLevel.Name);
            return summary;
        }

        public static AssemblyBatchPlan CreateConfirmedPlan(
            Document doc,
            IReadOnlyList<AssemblyGroupPlanItem> plannedGroups,
            ElementId destinationLevelId,
            ElementId sourceBaseLevelId,
            long startingNumber,
            string findText,
            string replaceWith,
            long? revisionId)
        {
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));

            Level destinationLevel = doc.GetElement(destinationLevelId) as Level;
            if (destinationLevel == null || !destinationLevel.IsValidObject)
                throw new InvalidOperationException("Selected destination level is unavailable.");

            var items = new List<AssemblyBatchPlanItem>();
            int order = 1;
            foreach (AssemblyGroupPlanItem group in plannedGroups)
            {
                if (group.Occupancy != AssemblyTargetOccupancyKind.Available)
                    continue;

                foreach (long instanceId in group.InstanceIds)
                {
                    AssemblyInstance source = doc.GetElement(RevitApiCompatibility.CreateElementId(instanceId)) as AssemblyInstance;
                    if (source == null || !source.IsValidObject)
                        continue;

                    List<ElementId> productionIds = GetProductionMemberIds(doc, source);
                    AssemblyNameParser.TryParse(source.AssemblyTypeName, out AssemblyNameParts parts, out _);

                    bool isDocOwner = group.DocumentationOwnerId.HasValue && instanceId == group.DocumentationOwnerId.Value;
                    AssemblyDocumentationPlan docPlan = null;
                    if (isDocOwner)
                    {
                        AssemblyDocumentationDiscoveryResult discovery =
                            AssemblyDocumentationDiscoveryService.Discover(doc, source, group.TargetName);
                        docPlan = discovery.Plan;
                    }

                    AssemblyDestinationPlanSnapshot destSnapshot = null;
                    try
                    {
                        AssemblyDestinationLevelPlan destPlan = AssemblyDestinationLevelService.CreatePlan(
                            doc,
                            source,
                            productionIds,
                            destinationLevel,
                            sourceBaseLevelId);
                        destSnapshot = new AssemblyDestinationPlanSnapshot(
                            Id(destPlan.SourceLevel.Id),
                            destPlan.SourceLevel.Name,
                            destPlan.SourceLevel.ProjectElevation,
                            Id(destPlan.DestinationLevel.Id),
                            destPlan.DestinationLevel.Name,
                            destPlan.DestinationLevel.ProjectElevation,
                            destPlan.SourceAssemblyOffset,
                            destPlan.DeltaZ,
                            TransformSnapshot.Capture(destPlan.TargetTransform));
                    }
                    catch
                    {
                        // Group-level preparation in Execute isolates failures per type group instead of blocking the whole batch.
                    }

                    items.Add(new AssemblyBatchPlanItem(
                        order++,
                        instanceId,
                        source.AssemblyTypeName,
                        parts,
                        null,
                        group.AssignedNumber,
                        group.TargetName,
                        Array.Empty<string>(),
                        productionIds.Select(Id),
                        destSnapshot,
                        docPlan,
                        group.SourceTypeId,
                        isDocOwner,
                        group.DocumentationOwnerId));
                }
            }

            long? sourceBaseNumericId = sourceBaseLevelId != null && !RevitApiCompatibility.IsInvalidElementId(sourceBaseLevelId)
                ? Id(sourceBaseLevelId)
                : (long?)null;

            return new AssemblyBatchPlan(
                startingNumber,
                Id(destinationLevel.Id),
                destinationLevel.Name,
                destinationLevel.ProjectElevation,
                items,
                Array.Empty<string>(),
                sourceBaseNumericId,
                revisionId,
                findText,
                replaceWith,
                plannedGroups);
        }

        private static bool ContainsSpecialtyEquipment(Document doc, AssemblyInstance assembly)
        {
            long specialtyId = (long)BuiltInCategory.OST_SpecialityEquipment;
            if (Id(assembly.NamingCategoryId) == specialtyId)
                return true;

            foreach (ElementId memberId in assembly.GetMemberIds())
            {
                Element member = doc.GetElement(memberId);
                if (member?.Category != null && Id(member.Category.Id) == specialtyId)
                    return true;
            }
            return false;
        }

        internal static List<ElementId> GetProductionMemberIds(Document doc, AssemblyInstance assembly)
        {
            return assembly.GetMemberIds()
                .Where(id => !IsIdentityMarker(doc.GetElement(id)))
                .ToList();
        }

        private static bool IsIdentityMarker(Element element)
        {
            var instance = element as FamilyInstance;
            return instance?.Symbol?.Family != null &&
                string.Equals(instance.Symbol.Family.Name, AssemblyIdentityFamilyService.FamilyName, StringComparison.Ordinal) &&
                instance.Symbol.Name.StartsWith("PS_ASM_ID_", StringComparison.Ordinal);
        }

        private static string ResolvePreviewLevelLabel(Document doc, AssemblyInstance assembly)
        {
            if (assembly == null)
                return "Unavailable";

            var levelNames = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            int unresolved = 0;

            foreach (ElementId memberId in assembly.GetMemberIds())
            {
                Element member = doc.GetElement(memberId);
                if (member == null || IsIdentityMarker(member))
                    continue;

                if (member is PipeInsulation insulation)
                    member = doc.GetElement(insulation.HostElementId);

                Level level = ResolveMemberPreviewLevel(doc, member);
                if (level != null)
                    levelNames.Add(level.Name);
                else
                    unresolved++;
            }

            string text = levelNames.Count == 1
                ? levelNames.First()
                : levelNames.Count > 1
                    ? "Multiple: " + string.Join(", ", levelNames)
                    : "Unresolved";

            if (unresolved > 0)
            {
                text += levelNames.Count > 0
                    ? string.Format(CultureInfo.InvariantCulture, " (+{0} unresolved)", unresolved)
                    : string.Format(CultureInfo.InvariantCulture, " ({0} member{1})", unresolved, unresolved == 1 ? "" : "s");
            }

            return text;
        }

        private static Level ResolveMemberPreviewLevel(Document doc, Element element)
        {
            if (element == null || element is PipeInsulation)
                return null;

            if (element is MEPCurve curve)
                return curve.ReferenceLevel;

            foreach (BuiltInParameter bip in new[]
            {
                BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM,
                BuiltInParameter.FAMILY_LEVEL_PARAM,
                BuiltInParameter.SCHEDULE_LEVEL_PARAM
            })
            {
                Parameter p = element.get_Parameter(bip);
                if (p != null && p.StorageType == StorageType.ElementId)
                {
                    Level level = doc.GetElement(p.AsElementId()) as Level;
                    if (level != null)
                        return level;
                }
            }

            return doc.GetElement(element.LevelId) as Level;
        }

        private sealed class TargetInventory
        {
            public Dictionary<string, List<AssemblyType>> Types { get; } =
                new Dictionary<string, List<AssemblyType>>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, List<AssemblyInstance>> Instances { get; } =
                new Dictionary<string, List<AssemblyInstance>>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, List<ViewSheet>> Sheets { get; } =
                new Dictionary<string, List<ViewSheet>>(StringComparer.OrdinalIgnoreCase);
        }

        private static TargetInventory CaptureTargetInventory(Document doc)
        {
            var inv = new TargetInventory();

            foreach (AssemblyType type in new FilteredElementCollector(doc).OfClass(typeof(AssemblyType)).Cast<AssemblyType>())
            {
                string key = (type.Name ?? string.Empty).Trim();
                if (!inv.Types.TryGetValue(key, out List<AssemblyType> list))
                {
                    list = new List<AssemblyType>();
                    inv.Types[key] = list;
                }
                list.Add(type);
            }

            foreach (AssemblyInstance inst in new FilteredElementCollector(doc).OfClass(typeof(AssemblyInstance)).Cast<AssemblyInstance>())
            {
                string key = (inst.AssemblyTypeName ?? string.Empty).Trim();
                if (!inv.Instances.TryGetValue(key, out List<AssemblyInstance> list))
                {
                    list = new List<AssemblyInstance>();
                    inv.Instances[key] = list;
                }
                list.Add(inst);
            }

            foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
            {
                string key = (sheet.SheetNumber ?? string.Empty).Trim();
                if (!inv.Sheets.TryGetValue(key, out List<ViewSheet> list))
                {
                    list = new List<ViewSheet>();
                    inv.Sheets[key] = list;
                }
                list.Add(sheet);
            }

            return inv;
        }

        private static (AssemblyTargetOccupancyKind Kind, string Reason) ClassifyOccupancy(
            AssemblyTypeGroupCandidate candidate,
            string targetName,
            TargetInventory inventory)
        {
            inventory.Types.TryGetValue(targetName, out List<AssemblyType> types);
            inventory.Instances.TryGetValue(targetName, out List<AssemblyInstance> instances);
            inventory.Sheets.TryGetValue(targetName, out List<ViewSheet> sheets);

            types = types ?? new List<AssemblyType>();
            instances = instances ?? new List<AssemblyInstance>();
            sheets = sheets ?? new List<ViewSheet>();

            if (types.Count == 0 && instances.Count == 0 && sheets.Count == 0)
                return (AssemblyTargetOccupancyKind.Available, null);

            if (types.Count != 1 || instances.Count != candidate.Quantity || sheets.Count != 1)
                return (AssemblyTargetOccupancyKind.Conflict, "Incomplete or ambiguous existing type, instance, or sheet inventory.");

            long typeId = Id(types[0].Id);
            var sourceInstanceSet = new HashSet<long>(candidate.InstanceIds);
            if (typeId == candidate.SourceTypeId || instances.Any(i => sourceInstanceSet.Contains(Id(i.Id))))
                return (AssemblyTargetOccupancyKind.Conflict, "Proposed target matches the original source assembly.");

            if (instances.Any(i => Id(i.GetTypeId()) != typeId))
                return (AssemblyTargetOccupancyKind.Conflict, "Existing instances do not share exactly one target AssemblyType.");

            ViewSheet sheet = sheets[0];
            if (!sheet.IsAssemblyView)
                return (AssemblyTargetOccupancyKind.Conflict, "Number-matching sheet is not a native assembly-owned sheet.");

            var instanceIdSet = new HashSet<long>(instances.Select(i => Id(i.Id)));
            long ownerId = Id(sheet.AssociatedAssemblyInstanceId);
            if (!instanceIdSet.Contains(ownerId))
                return (AssemblyTargetOccupancyKind.Conflict, "Number-matching sheet belongs to a different assembly.");

            return (AssemblyTargetOccupancyKind.SkippedExisting, "Existing target assembly and owned sheet already present.");
        }

        private static long Id(ElementId id) => RevitApiCompatibility.GetElementIdValue(id);
    }
}
