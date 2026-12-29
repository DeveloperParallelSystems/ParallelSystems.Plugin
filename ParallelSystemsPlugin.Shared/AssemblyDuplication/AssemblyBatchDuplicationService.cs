using Autodesk.Revit.DB;
using ParallelSystemsPlugin.Compatibility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace ParallelSystemsPlugin.AssemblyDuplication
{
    // Created by Jhay: executes one immutable batch atomically through the locked engine.
    internal static class AssemblyBatchDuplicationService
    {
        public static AssemblyBatchResult Execute(
            Document document,
            AssemblyBatchPlan confirmedPlan,
            string assemblyDirectory)
        {
            return Execute(document, confirmedPlan, assemblyDirectory, null, null);
        }

        public static AssemblyBatchResult Execute(
            Document document,
            AssemblyBatchPlan confirmedPlan,
            string assemblyDirectory,
            Action<int, int, string> onProgress,
            Func<bool> isCancellationRequested)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (confirmedPlan == null)
                throw new ArgumentNullException(nameof(confirmedPlan));

            if (confirmedPlan.Groups != null && confirmedPlan.Groups.Count > 0)
            {
                return ExecuteGroupBatch(
                    document,
                    confirmedPlan,
                    assemblyDirectory,
                    onProgress,
                    isCancellationRequested);
            }

            return ExecuteLegacyBatch(document, confirmedPlan, assemblyDirectory);
        }

        private static AssemblyBatchResult ExecuteGroupBatch(
            Document document,
            AssemblyBatchPlan confirmedPlan,
            string assemblyDirectory,
            Action<int, int, string> onProgress,
            Func<bool> isCancellationRequested)
        {
            var stopwatch = Stopwatch.StartNew();
            var result = new AssemblyBatchResult
            {
                Plan = confirmedPlan
            };

            var itemResultBySourceId = new Dictionary<long, AssemblyBatchItemResult>();
            foreach (AssemblyBatchPlanItem item in confirmedPlan.Items)
            {
                var itemResult = new AssemblyBatchItemResult
                {
                    PlanItem = item,
                    Status = AssemblyBatchItemStatus.Planned
                };
                result.Items.Add(itemResult);
                itemResultBySourceId[item.SourceAssemblyId] = itemResult;
            }

            Exception fatalFailure = null;
            try
            {
                var preexistingTypeIds = new HashSet<long>(
                    new FilteredElementCollector(document)
                        .OfClass(typeof(AssemblyType))
                        .Select(type => Id(type.Id)));

                result.FamilyResolution = AssemblyIdentityFamilyService.ResolveOrLoad(
                    document,
                    assemblyDirectory);

                var destinationLevel = document.GetElement(
                    RevitApiCompatibility.CreateElementId(confirmedPlan.DestinationLevelId)) as Level;
                if (destinationLevel == null || !destinationLevel.IsValidObject)
                    throw new InvalidOperationException("Selected destination level is unavailable.");

                var engine = new AssemblyDuplicationEngine();
                int totalSteps = Math.Max(
                    1,
                    confirmedPlan.Items.Count + confirmedPlan.Groups.Count(g => g.DocumentationOwnerId.HasValue));
                int currentStep = 0;
                bool cancelled = false;

                var itemBySourceId = confirmedPlan.Items.ToDictionary(i => i.SourceAssemblyId);

                foreach (AssemblyGroupPlanItem group in confirmedPlan.Groups)
                {
                    var instanceIds = group.InstanceIds ?? Array.Empty<long>();
                    var groupResult = new AssemblyBatchGroupResult
                    {
                        SourceTypeId = group.SourceTypeId,
                        SourceName = group.SourceName,
                        TargetName = group.TargetName,
                        AssignedNumber = group.AssignedNumber,
                        ExpectedPhysicalQuantity = instanceIds.Count
                    };
                    result.GroupResults.Add(groupResult);

                    if (group.Occupancy == AssemblyTargetOccupancyKind.SkippedExisting ||
                        group.Occupancy == AssemblyTargetOccupancyKind.Conflict)
                    {
                        foreach (long sourceId in instanceIds)
                        {
                            if (itemResultBySourceId.TryGetValue(sourceId, out AssemblyBatchItemResult ir))
                            {
                                ir.Status = AssemblyBatchItemStatus.SkippedExisting;
                                ir.FailureMessage = group.OccupancyReason;
                            }
                        }
                        groupResult.Category = AssemblyGroupRunCategory.Skipped;
                        if (!string.IsNullOrWhiteSpace(group.OccupancyReason))
                            groupResult.Reasons.Add(group.OccupancyReason);
                        continue;
                    }

                    if (cancelled || (isCancellationRequested != null && isCancellationRequested()))
                    {
                        cancelled = true;
                        MarkGroupCancelled(group, itemResultBySourceId, groupResult);
                        continue;
                    }

                    AssemblyDocumentationDiscoveryResult ownerDocDiscovery = null;
                    AssemblyDocumentationPlan ownerDocPlan = null;
                    if (group.DocumentationOwnerId.HasValue)
                    {
                        if (itemBySourceId.TryGetValue(group.DocumentationOwnerId.Value, out AssemblyBatchPlanItem preplannedOwner) &&
                            preplannedOwner.Documentation != null)
                        {
                            ownerDocPlan = preplannedOwner.Documentation;
                        }
                        else
                        {
                            var ownerSource = document.GetElement(
                                RevitApiCompatibility.CreateElementId(group.DocumentationOwnerId.Value)) as AssemblyInstance;
                            if (ownerSource != null && ownerSource.IsValidObject)
                            {
                                ownerDocDiscovery = AssemblyDocumentationDiscoveryService.Discover(
                                    document,
                                    ownerSource,
                                    group.TargetName);
                                ownerDocPlan = ownerDocDiscovery?.Plan;
                            }
                        }
                    }

                    var markerContext = new AssemblyGroupMarkerContext
                    {
                        SourceTypeId = group.SourceTypeId,
                        TargetName = group.TargetName,
                        PreexistingAssemblyTypeIds = preexistingTypeIds
                    };

                    AssemblyBatchPlanItem sheetOwnerItem = null;
                    AssemblyDuplicationEngineResult sheetOwnerEngineResult = null;
                    AssemblyInstance sheetOwnerSource = null;
                    int committedCount = 0;

                    int instanceOrdinal = 0;
                    foreach (long sourceId in instanceIds)
                    {
                        instanceOrdinal++;
                        if (!itemBySourceId.TryGetValue(sourceId, out AssemblyBatchPlanItem planItem) ||
                            !itemResultBySourceId.TryGetValue(sourceId, out AssemblyBatchItemResult itemResult))
                        {
                            continue;
                        }

                        if (cancelled || (isCancellationRequested != null && isCancellationRequested()))
                        {
                            cancelled = true;
                            itemResult.Status = AssemblyBatchItemStatus.SkippedPhysical;
                            itemResult.FailureMessage = "Cancelled by user.";
                            if (!groupResult.Reasons.Contains("Run cancelled by user."))
                                groupResult.Reasons.Add("Run cancelled by user.");
                            continue;
                        }

                        currentStep++;
                        onProgress?.Invoke(
                            currentStep,
                            totalSteps,
                            "Copying " + group.SourceName + " -> " + group.TargetName +
                            " (" + instanceOrdinal + "/" + instanceIds.Count + ")...");

                        long? savedTargetTypeId = markerContext.TargetTypeId;
                        long? savedMarkerSymbolId = markerContext.MarkerSymbolId;
                        long? savedAnchorMarkerId = markerContext.AnchorMarkerId;

                        using (var instanceGroup = new TransactionGroup(
                            document,
                            "Duplicate Assembly " + group.TargetName + " #" + planItem.AssignedNumber))
                        {
                            try
                            {
                                if (instanceGroup.Start() != TransactionStatus.Started)
                                    throw new InvalidOperationException("Could not start transaction group for assembly " + sourceId + ".");

                                var source = document.GetElement(
                                    RevitApiCompatibility.CreateElementId(sourceId)) as AssemblyInstance;
                                if (source == null || !source.IsValidObject)
                                    throw new InvalidOperationException("Source assembly " + sourceId + " is unavailable.");

                                List<ElementId> sourceMemberIds = source.GetMemberIds().ToList();
                                if (sourceMemberIds.Count == 0)
                                    throw new InvalidOperationException("Source assembly " + sourceId + " has no production members.");

                                ElementId sourceBaseLevelElementId = confirmedPlan.SourceBaseLevelId.HasValue
                                    ? RevitApiCompatibility.CreateElementId(confirmedPlan.SourceBaseLevelId.Value)
                                    : null;
                                AssemblyDestinationLevelPlan destPlan = AssemblyDestinationLevelService.CreatePlan(
                                    document,
                                    source,
                                    sourceMemberIds,
                                    destinationLevel,
                                    sourceBaseLevelElementId);

                                AssemblyDuplicationEngineResult engineResult = engine.Duplicate(
                                    new AssemblyDuplicationEngineRequest(
                                        document,
                                        source,
                                        sourceMemberIds,
                                        group.TargetName,
                                        destPlan,
                                        result.FamilyResolution.BaseSymbol,
                                        "Target " + planItem.AssignedNumber + " (" + sourceId + ")",
                                        markerContext));

                                TransactionStatus assimilated = instanceGroup.Assimilate();
                                if (assimilated != TransactionStatus.Committed)
                                    throw new InvalidOperationException("Physical transaction group did not commit: " + assimilated + ".");

                                long targetId = Id(engineResult.TargetAssembly.Id);
                                long targetTypeId = Id(engineResult.TargetAssembly.GetTypeId());

                                itemResult.TargetInstanceId = targetId;
                                itemResult.TargetTypeId = targetTypeId;
                                itemResult.Evidence = engineResult.Evidence;
                                itemResult.Status = AssemblyBatchItemStatus.Succeeded;

                                committedCount++;
                                if (!groupResult.TargetTypeId.HasValue)
                                    groupResult.TargetTypeId = targetTypeId;

                                if (group.DocumentationOwnerId.HasValue && sourceId == group.DocumentationOwnerId.Value)
                                {
                                    sheetOwnerItem = planItem;
                                    sheetOwnerEngineResult = engineResult;
                                    sheetOwnerSource = source;
                                }
                            }
                            catch (Exception ex)
                            {
                                markerContext.TargetTypeId = savedTargetTypeId;
                                markerContext.MarkerSymbolId = savedMarkerSymbolId;
                                markerContext.AnchorMarkerId = savedAnchorMarkerId;

                                if (instanceGroup.GetStatus() == TransactionStatus.Started)
                                {
                                    try { instanceGroup.RollBack(); } catch { }
                                }

                                Exception root = UnwrapException(ex);
                                itemResult.Status = AssemblyBatchItemStatus.SkippedPhysical;
                                itemResult.FailureMessage = root.Message;
                                itemResult.FailedStage = (ex as AssemblyDuplicationEngineException)?.Stage ?? "physical duplication";
                                if (ex is AssemblyDuplicationEngineException engineEx)
                                    itemResult.Evidence = engineEx.Evidence;

                                string reasonText = "Source " + sourceId + ": " + root.Message;
                                if (!groupResult.Reasons.Contains(reasonText))
                                    groupResult.Reasons.Add(reasonText);
                            }
                        }
                    }

                    groupResult.CommittedPhysicalQuantity = committedCount;

                    if (groupResult.CommittedPhysicalQuantity == 0)
                    {
                        groupResult.DocumentationOutcome = group.SourceSheetId.HasValue
                            ? "NOT_ATTEMPTED"
                            : "NOT_APPLICABLE_NO_SOURCE_SHEET";
                        groupResult.Category = cancelled
                            ? AssemblyGroupRunCategory.Skipped
                            : AssemblyGroupRunCategory.Error;
                        continue;
                    }

                    if (!group.DocumentationOwnerId.HasValue)
                    {
                        groupResult.DocumentationOutcome = "NOT_APPLICABLE_NO_SOURCE_SHEET";
                    }
                    else if (sheetOwnerEngineResult != null && sheetOwnerSource != null && sheetOwnerItem != null)
                    {
                        currentStep++;
                        onProgress?.Invoke(
                            currentStep,
                            totalSteps,
                            "Creating sheet and views for " + group.TargetName + "...");

                        if (ownerDocPlan == null)
                            ownerDocPlan = sheetOwnerItem.Documentation;
                        if (ownerDocPlan == null)
                        {
                            ownerDocDiscovery = AssemblyDocumentationDiscoveryService.Discover(
                                document,
                                sheetOwnerSource,
                                group.TargetName);
                            ownerDocPlan = ownerDocDiscovery?.Plan;
                        }

                        if (ownerDocPlan == null)
                        {
                            string discoverReason = ownerDocDiscovery != null && ownerDocDiscovery.Issues.Count > 0
                                ? string.Join("; ", ownerDocDiscovery.Issues)
                                : "Documentation discovery returned no plan.";
                            groupResult.DocumentationOutcome = "REVIEW_REQUIRED";
                            groupResult.Repairs.Add(new AssemblyDocumentationRepairItem
                            {
                                Kind = "Documentation discovery",
                                ViewName = group.TargetName,
                                SourceElementId = group.DocumentationOwnerId.Value.ToString(),
                                Action = "Manually create views and sheet for " + group.TargetName + ": " + discoverReason
                            });
                        }
                        else
                        {
                            using (var docGroup = new TransactionGroup(
                                document,
                                "Duplicate Documentation " + group.TargetName))
                            {
                                try
                                {
                                    if (docGroup.Start() != TransactionStatus.Started)
                                        throw new InvalidOperationException("Could not start documentation transaction group.");

                                    AssemblyDocumentationResult docResult = AssemblyDocumentationDuplicationService.Duplicate(
                                        document,
                                        sheetOwnerSource,
                                        sheetOwnerEngineResult.TargetAssembly,
                                        ownerDocPlan,
                                        sheetOwnerEngineResult.SourceToTargetProductionMemberIds,
                                        confirmedPlan.RevisionId,
                                        allowRecoverableRepairs: true);

                                    if (docGroup.Assimilate() != TransactionStatus.Committed)
                                        throw new InvalidOperationException("Documentation transaction group did not commit.");

                                    groupResult.TargetSheetId = docResult.TargetSheetId;
                                    if (itemResultBySourceId.TryGetValue(sheetOwnerItem.SourceAssemblyId, out AssemblyBatchItemResult ownerIr))
                                    {
                                        ownerIr.Documentation = docResult;
                                        if (docResult.Evidence.Repairs.Count > 0)
                                            ownerIr.Status = AssemblyBatchItemStatus.CompletedWithWarnings;
                                    }

                                    foreach (AssemblyDocumentationRepairItem repair in docResult.Evidence.Repairs)
                                        groupResult.Repairs.Add(repair);

                                    groupResult.DocumentationOutcome =
                                        docResult.TargetSheetId.HasValue && groupResult.Repairs.Count == 0
                                            ? "COMPLETE"
                                            : "REVIEW_REQUIRED";
                                }
                                catch (Exception docEx)
                                {
                                    if (docGroup.GetStatus() == TransactionStatus.Started)
                                    {
                                        try { docGroup.RollBack(); } catch { }
                                    }

                                    Exception root = UnwrapException(docEx);
                                    groupResult.DocumentationOutcome = "REVIEW_REQUIRED";
                                    groupResult.Repairs.Add(new AssemblyDocumentationRepairItem
                                    {
                                        Kind = (docEx as AssemblyDocumentationException)?.Stage ?? "Documentation duplication",
                                        ViewName = group.TargetName,
                                        SourceElementId = (group.SourceSheetId ?? group.DocumentationOwnerId.Value).ToString(),
                                        Action = "Physical assemblies are retained. Recreate/repair sheet for " + group.TargetName + " manually: " + root.Message
                                    });
                                }
                            }
                        }
                    }
                    else
                    {
                        groupResult.DocumentationOutcome = "SHARED_GROUP_DOCUMENTATION_UNAVAILABLE";
                        groupResult.Repairs.Add(new AssemblyDocumentationRepairItem
                        {
                            Kind = "Group documentation owner",
                            ViewName = group.TargetName,
                            SourceElementId = group.DocumentationOwnerId.Value.ToString(),
                            Action = "The source sheet owner assembly (" + group.DocumentationOwnerId.Value + ") failed physical duplication. Review it manually; no sibling was substituted."
                        });
                    }

                    bool physicalComplete = groupResult.CommittedPhysicalQuantity == groupResult.ExpectedPhysicalQuantity;
                    bool docComplete = !group.SourceSheetId.HasValue ||
                        (groupResult.TargetSheetId.HasValue && groupResult.Repairs.Count == 0);
                    groupResult.Category = physicalComplete && docComplete
                        ? AssemblyGroupRunCategory.Success
                        : AssemblyGroupRunCategory.Warning;
                }

                bool anyWarning = result.GroupResults.Any(g => g.Category == AssemblyGroupRunCategory.Warning);
                bool anyError = result.GroupResults.Any(g => g.Category == AssemblyGroupRunCategory.Error);
                int totalCommitted = result.GroupResults.Sum(g => g.CommittedPhysicalQuantity);

                if (cancelled && totalCommitted == 0)
                    result.Status = AssemblyBatchStatus.Cancelled;
                else if (totalCommitted == 0 && anyError)
                    result.Status = AssemblyBatchStatus.NoAssembliesCopied;
                else if (anyWarning || anyError || cancelled)
                    result.Status = AssemblyBatchStatus.CompletedWithWarnings;
                else
                    result.Status = AssemblyBatchStatus.Succeeded;
            }
            catch (Exception ex)
            {
                fatalFailure = ex;
                result.Status = AssemblyBatchStatus.RolledBack;
                result.FailedStage = "batch setup";
                result.FailureMessage = ex.Message;
            }
            finally
            {
                stopwatch.Stop();
                result.Elapsed = stopwatch.Elapsed;
            }

            WriteReport(document, result, fatalFailure);
            WriteDetailedGroupLog(result);
            return result;
        }

        private static void MarkGroupCancelled(
            AssemblyGroupPlanItem group,
            IReadOnlyDictionary<long, AssemblyBatchItemResult> itemResultBySourceId,
            AssemblyBatchGroupResult groupResult)
        {
            foreach (long sourceId in group.InstanceIds ?? Array.Empty<long>())
            {
                if (itemResultBySourceId.TryGetValue(sourceId, out AssemblyBatchItemResult ir))
                {
                    ir.Status = AssemblyBatchItemStatus.SkippedPhysical;
                    ir.FailureMessage = "Cancelled by user.";
                }
            }
            groupResult.Category = AssemblyGroupRunCategory.Skipped;
            groupResult.Reasons.Add("Run cancelled by user before processing this group.");
        }

        private static Exception UnwrapException(Exception ex)
        {
            while (ex.InnerException != null)
                ex = ex.InnerException;
            return ex;
        }

        private static AssemblyBatchResult ExecuteLegacyBatch(
            Document document,
            AssemblyBatchPlan confirmedPlan,
            string assemblyDirectory)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (confirmedPlan == null)
                throw new ArgumentNullException(nameof(confirmedPlan));

            var result = new AssemblyBatchResult
            {
                Plan = confirmedPlan
            };
            foreach (AssemblyBatchPlanItem item in confirmedPlan.Items)
            {
                result.Items.Add(new AssemblyBatchItemResult
                {
                    PlanItem = item,
                    Status = AssemblyBatchItemStatus.Planned
                });
            }

            Exception failure = null;
            AssemblyBatchRevalidationResult revalidation =
                AssemblyBatchPreflightService.Revalidate(
                    document,
                    confirmedPlan,
                    assemblyDirectory);
            foreach (AssemblyBatchPreflightIssue issue in revalidation.Issues)
                result.RevalidationIssues.Add(issue);

            if (!revalidation.IsValid)
            {
                result.Status = AssemblyBatchStatus.StalePlan;
                result.FailedStage = "confirmed-plan revalidation";
                result.FailureMessage = string.Join(
                    Environment.NewLine,
                    revalidation.Issues.Select(issue => issue.Message));
                SetNotStarted(result.Items);
                WriteReport(document, result, null);
                return result;
            }

            int currentIndex = -1;
            string currentStage = "start batch transaction group";
            using (var group = new TransactionGroup(document, "Duplicate Assemblies Batch"))
            {
                try
                {
                    TransactionStatus start = group.Start();
                    result.GroupStartStatus = start;
                    if (start != TransactionStatus.Started)
                    {
                        throw new InvalidOperationException(
                            "Duplicate Assemblies Batch transaction group did not start: " + start + ".");
                    }

                    currentStage = "resolve assembly identity family";
                    result.FamilyResolution = AssemblyIdentityFamilyService.ResolveOrLoad(
                        document,
                        assemblyDirectory);

                    var engine = new AssemblyDuplicationEngine();
                    var engineResults = new List<AssemblyDuplicationEngineResult>();
                    var documentationResults = new List<AssemblyDocumentationResult>();
                    for (currentIndex = 0; currentIndex < revalidation.ExecutionItems.Count; currentIndex++)
                    {
                        AssemblyBatchExecutionItem execution =
                            revalidation.ExecutionItems[currentIndex];
                        AssemblyBatchItemResult itemResult = result.Items[currentIndex];
                        currentStage = "duplicate " + execution.ConfirmedItem.SourceAssemblyName;
                        try
                        {
                            AssemblyDuplicationEngineResult engineResult = engine.Duplicate(
                                new AssemblyDuplicationEngineRequest(
                                    document,
                                    execution.Source,
                                    execution.SourceProductionMemberIds,
                                    execution.ConfirmedItem.TargetAssemblyName,
                                    execution.DestinationPlan,
                                    result.FamilyResolution.BaseSymbol,
                                    "Target " + execution.ConfirmedItem.AssignedNumber));
                            engineResults.Add(engineResult);
                            itemResult.TargetInstanceId = Id(engineResult.TargetAssembly.Id);
                            itemResult.TargetTypeId = Id(engineResult.TargetAssembly.GetTypeId());
                            itemResult.Evidence = engineResult.Evidence;
                            currentStage = "duplicate documentation for " +
                                execution.ConfirmedItem.SourceAssemblyName;
                            AssemblyDocumentationResult documentationResult =
                                AssemblyDocumentationDuplicationService.Duplicate(
                                    document,
                                    execution.Source,
                                    engineResult.TargetAssembly,
                                    execution.ConfirmedItem.Documentation,
                                    engineResult.SourceToTargetProductionMemberIds);
                            documentationResults.Add(documentationResult);
                            itemResult.Status = AssemblyBatchItemStatus.Succeeded;
                            itemResult.Documentation = documentationResult;
                        }
                        catch (AssemblyDuplicationEngineException engineException)
                        {
                            itemResult.Status = AssemblyBatchItemStatus.Failed;
                            itemResult.FailedStage = engineException.Stage;
                            itemResult.FailureMessage = engineException.Message;
                            itemResult.Evidence = engineException.Evidence;
                            throw;
                        }
                        catch (AssemblyDocumentationException documentationException)
                        {
                            itemResult.Status = AssemblyBatchItemStatus.Failed;
                            itemResult.FailedStage = documentationException.Stage;
                            itemResult.FailureMessage = documentationException.Message;
                            itemResult.Documentation = new AssemblyDocumentationResult(
                                new Dictionary<long, long>(),
                                null,
                                documentationException.Evidence);
                            throw;
                        }
                    }

                    currentStage = "validate complete batch";
                    ValidateCompleteBatch(
                        document,
                        confirmedPlan,
                        engineResults,
                        documentationResults);

                    currentStage = "assimilate batch transaction group";
                    TransactionStatus assimilated = group.Assimilate();
                    result.GroupFinalStatus = assimilated;
                    if (assimilated != TransactionStatus.Committed)
                    {
                        throw new InvalidOperationException(
                            "Duplicate Assemblies Batch transaction group did not assimilate: " +
                            assimilated + ".");
                    }

                    result.Status = AssemblyBatchStatus.Succeeded;
                }
                catch (Exception exception)
                {
                    failure = exception;
                    result.Status = AssemblyBatchStatus.RolledBack;
                    var engineFailure = exception as AssemblyDuplicationEngineException;
                    var documentationFailure = exception as AssemblyDocumentationException;
                    result.FailedStage = engineFailure?.Stage ??
                        documentationFailure?.Stage ?? currentStage;
                    result.FailureMessage = exception.Message;

                    TransactionStatus status = group.GetStatus();
                    if (status == TransactionStatus.Started)
                    {
                        try
                        {
                            status = group.RollBack();
                        }
                        catch (Exception rollbackException)
                        {
                            result.FailureMessage += Environment.NewLine +
                                "Batch rollback could not be confirmed: " + rollbackException.Message;
                            status = group.GetStatus();
                        }
                    }
                    result.GroupFinalStatus = status;
                    MarkRollbackStatuses(result.Items, currentIndex);
                }
            }

            WriteReport(document, result, failure);
            return result;
        }

        public static string ExportLogsArchive(AssemblyBatchResult result, string destinationFolder)
        {
            if (result == null)
                throw new ArgumentNullException(nameof(result));
            if (string.IsNullOrWhiteSpace(destinationFolder))
                throw new ArgumentException("Destination folder is required.", nameof(destinationFolder));
            if (!Directory.Exists(destinationFolder))
                Directory.CreateDirectory(destinationFolder);

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string zipPath = Path.Combine(destinationFolder, "DuplicateAssemblies_Logs_" + stamp + ".zip");
            var entries = new List<Tuple<string, byte[]>>();

            if (!string.IsNullOrWhiteSpace(result.ReportPath) && File.Exists(result.ReportPath))
                entries.Add(Tuple.Create(Path.GetFileName(result.ReportPath), File.ReadAllBytes(result.ReportPath)));

            if (!string.IsNullOrWhiteSpace(result.LogDirectory) && Directory.Exists(result.LogDirectory))
            {
                foreach (string file in Directory.GetFiles(result.LogDirectory, "*.txt"))
                {
                    string name = Path.GetFileName(file);
                    if (!entries.Any(e => string.Equals(e.Item1, name, StringComparison.OrdinalIgnoreCase)))
                        entries.Add(Tuple.Create(name, File.ReadAllBytes(file)));
                }
            }

            if (entries.Count == 0)
            {
                entries.Add(Tuple.Create(
                    "run_summary.txt",
                    Encoding.UTF8.GetBytes(BuildGroupSummaryText(result))));
            }

            WriteMinimalZipArchive(zipPath, entries);
            return zipPath;
        }

        public static string BuildGroupSummaryText(AssemblyBatchResult result)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Parallel Systems — Duplicate Assemblies Run Summary");
            sb.AppendLine("Status: " + result.Status);
            sb.AppendLine("Elapsed: " + result.Elapsed.TotalSeconds.ToString("0.0") + " s");
            if (!string.IsNullOrWhiteSpace(result.FailureMessage))
                sb.AppendLine("Message: " + result.FailureMessage);
            sb.AppendLine();

            foreach (AssemblyBatchGroupResult group in result.GroupResults)
            {
                sb.AppendLine("[" + group.Category + "] " + group.SourceName + " -> " + group.TargetName +
                    " | Physical: " + group.CommittedPhysicalQuantity + " / " + group.ExpectedPhysicalQuantity +
                    " | Doc: " + (group.DocumentationOutcome ?? "-"));
                foreach (AssemblyDocumentationRepairItem repair in group.Repairs)
                {
                    sb.AppendLine("  - REPAIR (" + repair.Kind + " | " + repair.ViewName +
                        " | Source " + repair.SourceElementId + "): " + repair.Action);
                }
                foreach (string reason in group.Reasons)
                    sb.AppendLine("  - ERROR: " + reason);
            }

            return sb.ToString();
        }

        private static void WriteDetailedGroupLog(AssemblyBatchResult result)
        {
            try
            {
                string folder = !string.IsNullOrWhiteSpace(result.ReportPath)
                    ? Path.GetDirectoryName(result.ReportPath)
                    : Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "ParallelSystemsPlugin",
                        "Logs",
                        "DuplicateAssemblies");
                if (string.IsNullOrWhiteSpace(folder))
                    return;

                Directory.CreateDirectory(folder);
                result.LogDirectory = folder;
                string summaryFile = Path.Combine(
                    folder,
                    "DuplicateAssemblies_Summary_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");
                File.WriteAllText(summaryFile, BuildGroupSummaryText(result), Encoding.UTF8);
            }
            catch
            {
                // Best effort only; summary dialog still shows live in-memory data.
            }
        }

        private static void WriteMinimalZipArchive(string zipPath, IReadOnlyList<Tuple<string, byte[]>> entries)
        {
            using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                var centralRecords = new List<Tuple<string, uint, uint, uint, uint>>();
                foreach (Tuple<string, byte[]> entry in entries)
                {
                    string fileName = entry.Item1.Replace('\\', '/');
                    byte[] nameBytes = Encoding.UTF8.GetBytes(fileName);
                    byte[] rawData = entry.Item2 ?? Array.Empty<byte>();
                    uint crc = ComputeCrc32(rawData);

                    byte[] compressedData;
                    using (var compressedStream = new MemoryStream())
                    {
                        using (var deflate = new DeflateStream(compressedStream, CompressionMode.Compress, true))
                        {
                            deflate.Write(rawData, 0, rawData.Length);
                        }
                        compressedData = compressedStream.ToArray();
                    }

                    uint offset = (uint)stream.Position;
                    writer.Write(0x04034B50u); // Local file header signature
                    writer.Write((ushort)20);  // Version needed
                    writer.Write((ushort)0x0800); // UTF-8 filename flag
                    writer.Write((ushort)8);   // Deflate
                    writer.Write((ushort)0);   // Mod time
                    writer.Write((ushort)0);   // Mod date
                    writer.Write(crc);
                    writer.Write((uint)compressedData.Length);
                    writer.Write((uint)rawData.Length);
                    writer.Write((ushort)nameBytes.Length);
                    writer.Write((ushort)0);   // Extra length
                    writer.Write(nameBytes);
                    writer.Write(compressedData);

                    centralRecords.Add(Tuple.Create(fileName, crc, (uint)compressedData.Length, (uint)rawData.Length, offset));
                }

                uint centralStart = (uint)stream.Position;
                foreach (Tuple<string, uint, uint, uint, uint> rec in centralRecords)
                {
                    byte[] nameBytes = Encoding.UTF8.GetBytes(rec.Item1);
                    writer.Write(0x02014B50u); // Central file header
                    writer.Write((ushort)20);
                    writer.Write((ushort)20);
                    writer.Write((ushort)0x0800);
                    writer.Write((ushort)8);
                    writer.Write((ushort)0);
                    writer.Write((ushort)0);
                    writer.Write(rec.Item2);
                    writer.Write(rec.Item3);
                    writer.Write(rec.Item4);
                    writer.Write((ushort)nameBytes.Length);
                    writer.Write((ushort)0);
                    writer.Write((ushort)0);
                    writer.Write((ushort)0);
                    writer.Write((ushort)0);
                    writer.Write((uint)0);
                    writer.Write(rec.Item5);
                    writer.Write(nameBytes);
                }

                uint centralSize = (uint)stream.Position - centralStart;
                writer.Write(0x06054B50u); // End of central directory
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)centralRecords.Count);
                writer.Write((ushort)centralRecords.Count);
                writer.Write(centralSize);
                writer.Write(centralStart);
                writer.Write((ushort)0);
            }
        }

        private static uint ComputeCrc32(byte[] data)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= data[i];
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            return ~crc;
        }

        private static void ValidateCompleteBatch(
            Document document,
            AssemblyBatchPlan plan,
            IReadOnlyCollection<AssemblyDuplicationEngineResult> engineResults,
            IReadOnlyCollection<AssemblyDocumentationResult> documentationResults)
        {
            if (engineResults.Count != plan.Items.Count)
                throw new InvalidOperationException("The completed target count does not match the confirmed batch plan.");
            if (documentationResults.Count != plan.Items.Count)
                throw new InvalidOperationException("The completed documentation count does not match the confirmed batch plan.");

            var instanceIds = new HashSet<long>();
            var typeIds = new HashSet<long>();
            for (int index = 0; index < plan.Items.Count; index++)
            {
                AssemblyBatchPlanItem item = plan.Items[index];
                AssemblyDuplicationEngineResult engineResult = engineResults.ElementAt(index);
                AssemblyInstance target = engineResult.TargetAssembly;
                if (target == null || !target.IsValidObject)
                    throw new InvalidOperationException("Target '" + item.TargetAssemblyName + "' is unavailable before commit.");
                if (!instanceIds.Add(Id(target.Id)))
                    throw new InvalidOperationException("The batch produced a duplicate target AssemblyInstance id.");
                if (!typeIds.Add(Id(target.GetTypeId())))
                    throw new InvalidOperationException("The batch produced a shared target AssemblyType id.");
                if (!string.Equals(target.AssemblyTypeName, item.TargetAssemblyName, StringComparison.Ordinal))
                    throw new InvalidOperationException("Target assembly name changed before batch commit.");

                AssemblyInstance source = document.GetElement(
                    RevitApiCompatibility.CreateElementId(item.SourceAssemblyId)) as AssemblyInstance;
                if (source == null || !source.IsValidObject)
                    throw new InvalidOperationException("Source assembly became unavailable before batch commit.");
            }
        }

        private static void MarkRollbackStatuses(
            IList<AssemblyBatchItemResult> items,
            int currentIndex)
        {
            for (int index = 0; index < items.Count; index++)
            {
                AssemblyBatchItemResult item = items[index];
                if (index < currentIndex && item.Status == AssemblyBatchItemStatus.Succeeded)
                    item.Status = AssemblyBatchItemStatus.RolledBack;
                else if (index == currentIndex && item.Status == AssemblyBatchItemStatus.Planned)
                    item.Status = AssemblyBatchItemStatus.Failed;
                else if (index > currentIndex && item.Status == AssemblyBatchItemStatus.Planned)
                    item.Status = AssemblyBatchItemStatus.NotStarted;
                else if (currentIndex < 0 && item.Status == AssemblyBatchItemStatus.Planned)
                    item.Status = AssemblyBatchItemStatus.NotStarted;
            }
        }

        private static void SetNotStarted(IEnumerable<AssemblyBatchItemResult> items)
        {
            foreach (AssemblyBatchItemResult item in items)
                item.Status = AssemblyBatchItemStatus.NotStarted;
        }

        private static void WriteReport(
            Document document,
            AssemblyBatchResult result,
            Exception failure)
        {
            try
            {
                result.ReportPath = AssemblyBatchReport.Write(document, result, failure);
            }
            catch (Exception reportException)
            {
                result.ReportPath = string.Empty;
                result.FailureMessage = (result.FailureMessage ?? string.Empty) +
                    Environment.NewLine + "The batch report could not be written: " +
                    reportException.Message;
            }
        }

        private static long Id(ElementId id) => RevitApiCompatibility.GetElementIdValue(id);
    }
}
