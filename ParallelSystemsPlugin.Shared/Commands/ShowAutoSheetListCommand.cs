using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ParallelSystemsPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public sealed class ShowAutoSheetListCommand : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            try
            {
                AutoSheet.AutoSheetListDock.Show(commandData.Application);
                return Result.Succeeded;
            }
            catch (System.Exception error)
            {
                message = error.Message;
                TaskDialog.Show("Autosheets List", message);
                return Result.Failed;
            }
        }
    }
}
