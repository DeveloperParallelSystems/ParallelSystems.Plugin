using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ParallelSystemPlugin.UI;
using ParallelSystemsPlugin;
using ParallelSystemsPlugin.Configs;
using ParallelSystemsPlugin.Helpers;
using ParallelSystemsPlugin.UI.Dialogs;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Markup;

namespace ParallelSystemPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class RenameExportCommand : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {

            if (!App.IsUserAuthorized)
            {
                AppDialog.Warn(
                    "Access Denied",
                    "Your account is not authorized to use this function.");

                return Result.Cancelled;
            }

            Document doc = commandData.Application.ActiveUIDocument.Document;
            var uiapp = commandData.Application;
            
            string configuredPath = AppConfig.CurrentConfig.ToolsConfig?.RenamingConfig?.CsvPath ?? "";

            if (string.IsNullOrWhiteSpace(configuredPath))
            {
                AppDialog.Info(uiapp, "Export", "The renaming folder path is not defined in the configuration.");
                return Result.Succeeded;
            }

            string path = AssemblyCSVHelpers.ResolveProjectCsvPath(doc, configuredPath);

            if (File.Exists(path))
            {
                if (!AppDialog.Confirm(uiapp, "Export", $"The CSV file \"{Path.GetFileName(path)}\" already exists. Do you want to replace it and proceed with the export?"))
                {
                    return Result.Succeeded;
                }
            }

            try
            {
                AssemblyCSVHelpers.Export(doc, path);
                AppDialog.Info(uiapp, "Export", $"The CSV file was successfully exported:\n{path}");
            }
            catch (Exception)
            {
                AppDialog.Info(uiapp, "Export", "Something went wrong while exporting the CSV file.");
            }

            return Result.Succeeded;
        }
    }
}
