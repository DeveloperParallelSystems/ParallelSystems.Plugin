using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ParallelSystemPlugin.UI; // ProgressWindow
using ParallelSystemsPlugin;
using ParallelSystemsPlugin.Configs;
using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Interop;

namespace ParallelSystemPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class ClearPipesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            if (!App.IsUserAuthorized)
            {
                AppDialog.Warn(
                    "Access Denied",
                    "Your account is not authorized to use this function.");

                return Result.Cancelled;
            }

            UIApplication uiapp = data.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            View activeView = uidoc.ActiveView;

            var config = AppConfig.CurrentConfig;
            var pipes = MapPipesCommand.CollectPipes(doc, activeView.Id);
            var branches = MapPipesCommand.CollectBranches(doc, activeView.Id, config.PipeBranchFilter);

            if (pipes.Count == 0 && branches.Count == 0)
            {
                AppDialog.Info(uiapp, "Pipe End Prep", "No pipes or matching branch fittings found in the active view.");
                return Result.Succeeded;
            }

            var pipeConfig = config.PipeMapParameters;
            var textParameters = new[] { pipeConfig?.End1, pipeConfig?.End2, pipeConfig?.EndPrep }
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct()
                .ToList();
            string headerND = (pipeConfig?.HeaderND ?? string.Empty).Trim();
            bool clearHeader = branches.Count > 0 && headerND.Length > 0;

            if (textParameters.Count == 0 && !clearHeader)
            {
                AppDialog.Info(
                    uiapp,
                    "Pipe End Prep",
                    "No end-prep parameters are configured for the targets in this view.");
                return Result.Succeeded;
            }

            int pipeCount = textParameters.Count > 0 ? pipes.Count : 0;
            string confirmation = textParameters.Count > 0
                ? $"Clear {string.Join(", ", textParameters)} on {pipeCount} pipe(s) and {branches.Count} matching branch fitting(s)?"
                : $"Clear \"{headerND}\" on {branches.Count} matching branch fitting(s)?";
            if (clearHeader && textParameters.Count > 0)
                confirmation += $"\n\nThe branch parameter \"{headerND}\" will also be cleared.";

            var result = AppDialog.Show(
               "Confirm Clear",
               confirmation,
               MessageDialogIcon.Warning,
               MessageDialogButtons.YesNo);

            if (result != MessageDialogResult.Yes)
                return Result.Succeeded;

            var targets = pipes.Take(pipeCount).Select(pipe => (Element: pipe, IsBranch: false))
                .Concat(branches.Select(branch => (Element: branch, IsBranch: true)))
                .ToList();
            int processed = 0, paramResets = 0;

            var win = new ProgressWindow();
            try
            {
                var hwnd = Process.GetCurrentProcess().MainWindowHandle;
                new WindowInteropHelper(win).Owner = hwnd;

                win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                win.Initialize(targets.Count, "Clearing Pipe End Prep…", "Processing pipes and branch fittings…");
                win.Show();

                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

                using (Transaction tx = new Transaction(doc, "Clear Pipe End Prep"))
                {
                    tx.Start();

                    foreach (var target in targets)
                    {
                        if (win.IsCanceled)
                            break;

                        foreach (string name in textParameters)
                            paramResets += ClearParam(target.Element, name);
                        if (target.IsBranch && clearHeader)
                            paramResets += ClearParam(target.Element, headerND, allowNumeric: true);

                        processed++;
                        win.UpdateSmart(processed, targets.Count, $"Clearing… {processed} / {targets.Count}");
                    }

                    if (win.IsCanceled)
                    {
                        tx.RollBack();
                        win.Canceled("Clearing Cancelled", processed, "Clearing pipe end prep has been cancelled");
                        return Result.Cancelled;
                    }
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit could not commit the end-prep clear operation.");
                }

                win.Done($"Cleared {paramResets} end-prep parameter value(s).", targets.Count, "Clearing Pipe End Prep Completed");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                if (win.IsVisible) win.Close();
                message = ex.Message;
                return Result.Failed;
            }
        }

        private static int ClearParam(Element e, string paramName, bool allowNumeric = false)
        {
            if (e == null || string.IsNullOrWhiteSpace(paramName))
                return 0;

            Parameter p = e.LookupParameter(paramName.Trim());
            if (p == null || p.IsReadOnly) return 0;

            try
            {
                switch (p.StorageType)
                {
                    case StorageType.String:
                        return !string.IsNullOrEmpty(p.AsString()) && p.Set(string.Empty) ? 1 : 0;
                    case StorageType.Integer when allowNumeric:
                        return p.AsInteger() != 0 && p.Set(0) ? 1 : 0;
                    case StorageType.Double when allowNumeric:
                        return Math.Abs(p.AsDouble()) > 1e-09 && p.Set(0.0) ? 1 : 0;
                }
            }
            catch { /* read-only etc. */ }

            return 0;
        }
    }
}
