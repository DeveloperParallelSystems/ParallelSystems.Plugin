using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ParallelSystemsPlugin.AutoSheet;
using System;
using System.Linq;

namespace ParallelSystemsPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class AutoSheetLayoutCommand : IExternalCommand
    {
        protected virtual int? RequestedScale => null;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            ExecuteOperation(commandData, ref message, AutoSheetOperation.Layout, RequestedScale);

        internal static Result ExecuteOperation(ExternalCommandData commandData, ref string message,
            AutoSheetOperation operation, int? requestedScale = null)
        {
            if (!App.IsUserAuthorized) return Result.Cancelled;
#if REVIT2024_OR_GREATER
            var uiDoc = commandData.Application.ActiveUIDocument;
            var doc = uiDoc?.Document;
            string title = operation switch
            {
                AutoSheetOperation.LayoutWithoutScaling => "Layout without Scaling",
                AutoSheetOperation.FixViewNamesAndMarkerVisibility => "Fix View Names and Marker Visibility",
                _ => "AutoSheet Layout"
            };
            if (!(doc?.ActiveView is ViewSheet sheet))
            {
                TaskDialog.Show(title, "Open the assembly sheet you want to update.");
                return Result.Cancelled;
            }
            try
            {
                var service = new SheetLayoutService(doc);
                const string review = "Check the section head and tail graphics before detailing. Undo restores the previous layout.";
                if (operation == AutoSheetOperation.FixViewNamesAndMarkerVisibility)
                {
                    service.FixViewNamesAndMarkerVisibility(sheet);
                    uiDoc.RefreshActiveView();
                    TaskDialog.Show(title, $"Sheet {sheet.SheetNumber} repaired.\n\n" + review);
                    return Result.Succeeded;
                }
                if (operation == AutoSheetOperation.LayoutWithoutScaling)
                {
                    service.RunWithoutScaling(sheet);
                    uiDoc.RefreshActiveView();
                    TaskDialog.Show(title, $"Sheet {sheet.SheetNumber} updated.\n\n" + review);
                    return Result.Succeeded;
                }
                var result = service.Run(sheet, requestedScale);
                uiDoc.RefreshActiveView();
                if (result.RepairedAtCurrentScales)
                {
                    new TaskDialog(title)
                    {
                        MainInstruction = $"Sheet {result.SheetNumber} repaired at its current scales.",
                        MainContent = review,
                        ExpandedContent = string.Join("\n", result.Attempts.Distinct()),
                        CommonButtons = TaskDialogCommonButtons.Ok
                    }.Show();
                }
                else
                {
                    TaskDialog.Show(title, $"Sheet {result.SheetNumber} arranged at 1:{result.Scale}.\n\n"
                        + $"Views lowered {result.LoweredMillimetres:0.#} mm for dimensioning space.\n" + review);
                }
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                message = error.Message;
                TaskDialog.Show(title, message);
                return Result.Failed;
            }
#else
            TaskDialog.Show("AutoSheet Layout", "Layout requires Revit 2024 or later for accurate view-to-sheet projection.");
            return Result.Cancelled;
#endif
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class AutoSheetLayout10Command : AutoSheetLayoutCommand
    {
        protected override int? RequestedScale => 10;
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class AutoSheetLayout20Command : AutoSheetLayoutCommand
    {
        protected override int? RequestedScale => 20;
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class AutoSheetLayout25Command : AutoSheetLayoutCommand
    {
        protected override int? RequestedScale => 25;
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class AutoSheetLayout50Command : AutoSheetLayoutCommand
    {
        protected override int? RequestedScale => 50;
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class AutoSheetLayout100Command : AutoSheetLayoutCommand
    {
        protected override int? RequestedScale => 100;
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class AutoSheetLayoutWithoutScalingCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            AutoSheetLayoutCommand.ExecuteOperation(commandData, ref message, AutoSheetOperation.LayoutWithoutScaling);
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class FixViewNamesAndMarkerVisibilityCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            AutoSheetLayoutCommand.ExecuteOperation(commandData, ref message, AutoSheetOperation.FixViewNamesAndMarkerVisibility);
    }

    public sealed class AutoSheetLayoutAvailability : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories)
        {
#if REVIT2024_OR_GREATER
            return App.IsUserAuthorized && applicationData.ActiveUIDocument?.Document.ActiveView is ViewSheet;
#else
            return false;
#endif
        }
    }
}
