using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ParallelSystemPlugin.UI;
using ParallelSystemsPlugin;
using ParallelSystemsPlugin.Compatibility;

namespace ParallelSystemPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class ApplyEndPrepFilterCommand : IExternalCommand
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

            UIDocument uiDoc = commandData.Application.ActiveUIDocument;
            Document doc = uiDoc.Document;
            View view = doc.ActiveView;

            if (!view.AreGraphicsOverridesAllowed())
            {
                AppDialog.Warn("Apply End Prep Filter", "Open a model view that supports visibility and graphics overrides.");
                return Result.Cancelled;
            }

            UIApplication uiapp = commandData.Application;

            using (Transaction trans = new Transaction(doc, "Create End Prep Filters"))
            {
                trans.Start();

                ElementId pipeEndPrepParamId = GetPipeEndPrepParameterId(doc);

                if (pipeEndPrepParamId == null)
                {
                    AppDialog.Error("Error", "Pipe End Prep parameter not found.");
                    return Result.Failed;
                }

                var filters = ParallelSystemsPlugin.Helpers.EndPrepFilter.GetFilterConfigurations();

                var categories = new List<ElementId>
                {
                    new ElementId(BuiltInCategory.OST_PipeCurves),
                    new ElementId(BuiltInCategory.OST_PipeFitting)
                };

                var coloredFilters = new List<(ElementId, Color)>();
                var existingFilterIds = view.GetFilters();
                foreach (var filter in filters)
                {
                    var filterElement = GetOrCreateFilter(doc, filter.Name, categories,
                        CreateEqualsRule(filter.Values, pipeEndPrepParamId));

                    var color = filter.Color;
                    if (color.Red == 255 && color.Green == 255 && color.Blue == 255)
                    {
                        if (existingFilterIds.Contains(filterElement.Id))
                        {
                            view.SetIsFilterEnabled(filterElement.Id, false);
                        }

                        continue;
                    }

                    coloredFilters.Add((filterElement.Id, new Color(color.Red, color.Green, color.Blue)));
                }

                CheckFilterGraphics.Apply(view, coloredFilters);

                if (trans.Commit() != TransactionStatus.Committed)
                {
                    return Result.Cancelled;
                }
            }

            AppDialog.Info(uiapp, "End Prep Filter", "End Prep filters created");

            return Result.Succeeded;
        }

        private ElementId GetPipeEndPrepParameterId(Document doc)
        {
            var element = new FilteredElementCollector(doc, doc.ActiveView.Id)
                .WhereElementIsNotElementType()
                .OfCategory(BuiltInCategory.OST_PipeCurves)
                .FirstOrDefault();

            if (element == null)
                return null;

            var param = element.LookupParameter("Pipe End Prep");

            if (param == null)
                return null;

            return param.Id;
        }

        private ElementFilter CreateEqualsRule(List<string> values, ElementId paramId)
        {
            List<ElementFilter> filters = new List<ElementFilter>();

            foreach (string value in values)
            {
                FilterRule rule = RevitApiCompatibility.CreateCaseInsensitiveEqualsRule(paramId, value);
                filters.Add(new ElementParameterFilter(rule));
            }

            // OR condition
            return new LogicalOrFilter(filters);
        }

        private ParameterFilterElement GetOrCreateFilter(
            Document doc,
            string name,
            ICollection<ElementId> categoryIds,
            ElementFilter ruleFilter)
        {
            ParameterFilterElement filter = new FilteredElementCollector(doc)
                .OfClass(typeof(ParameterFilterElement))
                .Cast<ParameterFilterElement>()
                .FirstOrDefault(f => f.Name == name);

            if (filter == null)
            {
                filter = ParameterFilterElement.Create(
                    doc,
                    name,
                    categoryIds
                );
            }
            else
            {
                // Reset categories in case user modified them
                filter.SetCategories(categoryIds);
            }

            // Overwrite the filter rule
            filter.SetElementFilter(ruleFilter);

            return filter;
        }
    }
}
