using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ParallelSystemPlugin.UI;
using ParallelSystemsPlugin.AssemblyDuplication;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ParallelSystemsPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public sealed class DuplicateAssembliesCommand : IExternalCommand
    {
        private const string DialogTitle = "Duplicate Assemblies";

        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            if (!App.IsUserAuthorized)
            {
                AppDialog.Warn("Access Denied", "Your account is not authorized to use this function.");
                return Result.Cancelled;
            }

            UIApplication uiApp = commandData.Application;
            UIDocument uiDocument = uiApp?.ActiveUIDocument;
            Document document = uiDocument?.Document;
            if (document == null)
            {
                AppDialog.Warn(uiApp, DialogTitle, "No active Revit project is open.");
                return Result.Cancelled;
            }
            if (document.IsFamilyDocument)
            {
                AppDialog.Warn(uiApp, DialogTitle, "Run this command from a Revit project.");
                return Result.Cancelled;
            }

            try
            {
                IReadOnlyList<AssemblyTypeGroupCandidate> candidates =
                    AssemblyGroupPlanningService.DiscoverActiveViewGroups(document);
                if (candidates.Count == 0)
                {
                    AppDialog.Warn(
                        uiApp,
                        DialogTitle,
                        "No source assemblies visible in the active model view.");
                    return Result.Cancelled;
                }

                IReadOnlyList<AssemblyLevelOption> levels =
                    AssemblyGroupPlanningService.CollectLevels(document);
                if (levels.Count == 0)
                {
                    AppDialog.Warn(uiApp, DialogTitle, "The project contains no destination levels.");
                    return Result.Cancelled;
                }

                IReadOnlyList<AssemblyRevisionOption> revisions =
                    AssemblyGroupPlanningService.CollectRevisionOptions(document);

                var dialog = new DuplicateAssembliesDialog(
                    uiApp.MainWindowHandle,
                    document,
                    levels,
                    revisions,
                    candidates);

                bool confirmed = dialog.ShowDialog() == true;
                AssemblyBatchPlan confirmedPlan = dialog.ConfirmedPlan;
                if (!confirmed || confirmedPlan == null)
                    return Result.Cancelled;

                string assemblyDirectory = Path.GetDirectoryName(typeof(App).Assembly.Location);
                int totalSteps = Math.Max(
                    1,
                    confirmedPlan.Items.Count +
                    confirmedPlan.Groups.Count(g => g.DocumentationOwnerId.HasValue));

                AssemblyBatchResult result;
                var progress = new ProgressWindow();
                try
                {
                    if (uiApp.MainWindowHandle != IntPtr.Zero)
                        new WindowInteropHelper(progress).Owner = uiApp.MainWindowHandle;
                    progress.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                    progress.Initialize(totalSteps, "Duplicating Assemblies…", "Preparing group batch…");
                    progress.Show();
                    progress.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    result = AssemblyBatchDuplicationService.Execute(
                        document,
                        confirmedPlan,
                        assemblyDirectory,
                        (current, total, statusText) => progress.Update(current, statusText),
                        () => progress.IsCanceled);
                }
                finally
                {
                    try { progress.Close(); } catch { }
                }

                var summaryDialog = new DuplicateAssembliesSummaryDialog(
                    uiApp.MainWindowHandle,
                    result);
                summaryDialog.ShowDialog();

                return result.Status == AssemblyBatchStatus.Cancelled &&
                       result.GroupResults.Sum(g => g.CommittedPhysicalQuantity) == 0
                    ? Result.Cancelled
                    : Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception exception)
            {
                message = exception.Message;
                AppDialog.ShowDetailed(
                    uiApp,
                    DialogTitle,
                    "Assembly duplication could not run.",
                    exception.Message,
                    exception.ToString(),
                    MessageDialogIcon.Error);
                return Result.Failed;
            }
        }
    }
}
