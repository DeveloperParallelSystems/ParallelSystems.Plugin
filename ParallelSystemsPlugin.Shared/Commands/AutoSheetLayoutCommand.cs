using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;

namespace ParallelSystemsPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public sealed class AutoSheetLayoutCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (!App.IsUserAuthorized) return Result.Cancelled;
#if REVIT2024_OR_GREATER
            var doc = commandData.Application.ActiveUIDocument?.Document;
            if (!(doc?.ActiveView is ViewSheet sheet))
            {
                TaskDialog.Show("AutoSheet Layout", "Open the assembly sheet you want to arrange.");
                return Result.Cancelled;
            }
            var dialog = new TaskDialog("AutoSheet Layout") {
                MainInstruction = "Arrange " + sheet.SheetNumber,
                MainContent = "Choose the drawing scale. Layout prepares section markers at that scale before fitting the four views and titles, and leaves space above pipes for dimensions.",
                VerificationText = "Front marker was already mirrored manually or by an older Layout (preserve it)",
                CommonButtons = TaskDialogCommonButtons.Cancel
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Automatic scale", "Try 1:10, 1:20, 1:25, 1:50, and 1:100 in order. Try saved sheet preferences first where available.");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Use 1:20");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "Use 1:25");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink4, "Use 1:100");
            int? scale;
            switch (dialog.Show())
            {
                case TaskDialogResult.CommandLink1: scale = null; break;
                case TaskDialogResult.CommandLink2: scale = 20; break;
                case TaskDialogResult.CommandLink3: scale = 25; break;
                case TaskDialogResult.CommandLink4: scale = 100; break;
                default: return Result.Cancelled;
            }
            try
            {
                var result = new AutoSheet.SheetLayoutService(doc).Run(sheet, scale,
                    frontAlreadyMirrored: dialog.WasVerificationChecked());
                commandData.Application.ActiveUIDocument.RefreshActiveView();
                TaskDialog.Show("AutoSheet Layout", $"Sheet {result.SheetNumber} arranged at 1:{result.Scale}.\n\n"
                    + $"Views lowered {result.LoweredMillimetres:0.#} mm for dimensioning space.\n"
                    + "Check the section head and tail graphics before detailing. Undo restores the previous layout.");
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
