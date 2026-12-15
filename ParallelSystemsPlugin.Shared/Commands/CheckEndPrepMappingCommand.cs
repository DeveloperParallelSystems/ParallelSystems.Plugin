using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ParallelSystemPlugin.UI;
using ParallelSystemsPlugin;
using ParallelSystemsPlugin.Commands;
using ParallelSystemsPlugin.Configs;
using ParallelSystemsPlugin.Helpers;
using ParallelSystemsPlugin.Models.Configs;

namespace ParallelSystemPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class CheckEndPrepMappingCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (!App.IsUserAuthorized)
            {
                AppDialog.Warn(
                    "Access Denied",
                    "Your account is not authorized to use this function.");

                return Result.Cancelled;
            }

            UIApplication uiapp = commandData.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc?.Document;
            View activeView = uidoc?.ActiveView ?? doc?.ActiveView;

            if (doc == null || activeView == null)
            {
                AppDialog.Warn(uiapp, "End Prep Alignment QA", "No active document or view.");
                return Result.Failed;
            }

            var config = AppConfig.CurrentConfig;
            var pipeConfig = config?.PipeMapParameters ?? new MapParameters();

            string end1 = (pipeConfig.End1 ?? string.Empty).Trim();
            string end2 = (pipeConfig.End2 ?? string.Empty).Trim();
            string endPrep = (pipeConfig.EndPrep ?? string.Empty).Trim();

            if (string.IsNullOrEmpty(end1) && string.IsNullOrEmpty(end2) && string.IsNullOrEmpty(endPrep))
            {
                AppDialog.Info(uiapp, "End Prep Alignment QA",
                    "No Pipe End Prep output parameters (End 1, End 2, or End Prep) are configured.");
                return Result.Succeeded;
            }

            var pipes = MapPipesCommand.CollectPipes(doc, activeView.Id);
            var branches = MapPipesCommand.CollectBranches(doc, activeView.Id);

            if (pipes.Count == 0 && branches.Count == 0)
            {
                AppDialog.Info(uiapp, "End Prep Alignment QA",
                    "No pipes or matching branch fittings found in the active view.");
                return Result.Succeeded;
            }

            var targets = pipes.Select(pipe => (Element: pipe, IsBranch: false))
                .Concat(branches.Select(branch => (Element: branch, IsBranch: true)))
                .ToList();

            var nameCache = new Dictionary<ElementId, string>();
            var cmCache = new Dictionary<ElementId, ConnectorManager>();
            var proximity = EndPrepProximity.Create(doc, activeView.Id, config?.AutoConnectEndPrep);

            string unconnected = pipeConfig.EnableMapping && !string.IsNullOrWhiteSpace(pipeConfig.Unconnected)
                ? pipeConfig.Unconnected
                : "Unconnected";

            var misalignedIds = new List<ElementId>();

            foreach (var target in targets)
            {
                var expected = MapPipesCommand.ComputeExpectedEndPrep(
                    doc,
                    target.Element,
                    target.IsBranch,
                    pipeConfig,
                    unconnected,
                    nameCache,
                    cmCache,
                    proximity,
                    out _);

                bool aligned =
                    (string.IsNullOrEmpty(end1) || MatchesParameter(target.Element, end1, expected.End1)) &&
                    (string.IsNullOrEmpty(end2) || MatchesParameter(target.Element, end2, expected.End2)) &&
                    (string.IsNullOrEmpty(endPrep) || MatchesParameter(target.Element, endPrep, expected.EndPrep));

                if (!aligned)
                    misalignedIds.Add(target.Element.Id);
            }

            if (misalignedIds.Count > 0)
            {
                using (Transaction t = new Transaction(doc, "Temporary Isolate Misaligned End Prep Elements"))
                {
                    t.Start();
                    activeView.IsolateElementsTemporary(misalignedIds);
                    t.Commit();
                }

                AppDialog.Warn("End Prep Alignment QA",
                    $"Temporary isolation applied.\n\n" +
                    $"Checked Elements: {targets.Count}\n" +
                    $"Misaligned Elements: {misalignedIds.Count}\n\n" +
                    $"Use 'Reset Temporary Hide/Isolate' to restore view.");
            }
            else
            {
                AppDialog.Success("End Prep Alignment QA",
                    $"All elements align with Pipe End Prep Mapping.\n\n" +
                    $"Checked Elements: {targets.Count}");
            }

            return Result.Succeeded;
        }

        private static bool MatchesParameter(Element element, string parameterName, string expectedValue)
        {
            Parameter parameter = element.LookupParameter(parameterName);
            if (parameter == null || parameter.StorageType != StorageType.String)
                return false;

            string actual = parameter.AsString() ?? string.Empty;
            return string.Equals(actual, expectedValue ?? string.Empty, StringComparison.Ordinal);
        }
    }
}
