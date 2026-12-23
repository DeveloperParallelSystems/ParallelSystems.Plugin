using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Linq;

namespace ParallelSystemsPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public sealed class AutoSheetLayoutCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            ExecuteLayout(commandData, ref message, withoutScaling: false);

        internal static Result ExecuteLayout(ExternalCommandData commandData, ref string message, bool withoutScaling)
        {
            if (!App.IsUserAuthorized) return Result.Cancelled;
#if REVIT2024_OR_GREATER
            var doc = commandData.Application.ActiveUIDocument?.Document;
            if (!(doc?.ActiveView is ViewSheet sheet))
            {
                TaskDialog.Show("AutoSheet Layout", "Open the assembly sheet you want to arrange.");
                return Result.Cancelled;
            }
            try
            {
                var dialog = new AutoSheet.AutoSheetLayoutDialog(
                    commandData.Application.MainWindowHandle, sheet.SheetNumber, withoutScaling);
                if (dialog.ShowDialog() != true) return Result.Cancelled;

                var service = new AutoSheet.SheetLayoutService(doc);
                const string review = "Check the section head and tail graphics before detailing. Undo restores the previous layout.";
                if (withoutScaling)
                {
                    service.RunWithoutScaling(sheet);
                    commandData.Application.ActiveUIDocument.RefreshActiveView();
                    TaskDialog.Show("Layout without Scaling", $"Sheet {sheet.SheetNumber} updated.\n\n" + review);
                    return Result.Succeeded;
                }

                var result = service.Run(sheet, dialog.RequestedScale);
                commandData.Application.ActiveUIDocument.RefreshActiveView();
                if (result.RepairedAtCurrentScales)
                {
                    new TaskDialog("AutoSheet Layout")
                    {
                        MainInstruction = $"Sheet {result.SheetNumber} repaired at its current scales.",
                        MainContent = review,
                        ExpandedContent = string.Join("\n", result.Attempts.Distinct()),
                        CommonButtons = TaskDialogCommonButtons.Ok
                    }.Show();
                }
                else
                {
                    TaskDialog.Show("AutoSheet Layout", $"Sheet {result.SheetNumber} arranged at 1:{result.Scale}.\n\n"
                        + $"Views lowered {result.LoweredMillimetres:0.#} mm for dimensioning space.\n" + review);
                }
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                message = error.Message;
                TaskDialog.Show("AutoSheet Layout", message);
                return Result.Failed;
            }
#else
            TaskDialog.Show("AutoSheet Layout", "Layout requires Revit 2024 or later for accurate view-to-sheet projection.");
            return Result.Cancelled;
#endif
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class AutoSheetLayoutWithoutScalingCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            AutoSheetLayoutCommand.ExecuteLayout(commandData, ref message, withoutScaling: true);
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
