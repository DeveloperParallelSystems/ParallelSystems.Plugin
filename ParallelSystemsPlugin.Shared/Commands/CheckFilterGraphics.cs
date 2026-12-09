using Autodesk.Revit.DB;
using System.Collections.Generic;
using System.Linq;

namespace ParallelSystemPlugin.Commands
{
    internal static class CheckFilterGraphics
    {
        internal static void Apply(View view, List<(ElementId Id, Color Color)> filters)
        {
            if (filters.Count == 0)
            {
                return;
            }

            var ids = new HashSet<ElementId>(filters.Select(filter => filter.Id));
            var existingFilterIds = view.GetOrderedFilters();
            var otherFilters = existingFilterIds
                .Where(id => !ids.Contains(id))
                .Select(id => (
                    Id: id,
                    Overrides: view.GetFilterOverrides(id),
                    Visible: view.GetFilterVisibility(id),
                    Enabled: view.GetIsFilterEnabled(id)))
                .ToList();

            // Revit appends filters. Give the active check priority over existing graphics.
            foreach (ElementId id in existingFilterIds)
            {
                view.RemoveFilter(id);
            }

            var solidFillId = GetSolidFillPattern(view.Document)?.Id;
            foreach (var filter in filters)
            {
                ApplyFilterToView(view, filter.Id, filter.Color, solidFillId);
            }

            foreach (var filter in otherFilters)
            {
                view.AddFilter(filter.Id);
                view.SetFilterOverrides(filter.Id, filter.Overrides);
                view.SetFilterVisibility(filter.Id, filter.Visible);
                view.SetIsFilterEnabled(filter.Id, filter.Enabled);
            }
        }

        private static FillPatternElement GetSolidFillPattern(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>()
                .FirstOrDefault(x => x.GetFillPattern().IsSolidFill &&
                                     x.GetFillPattern().Target == FillPatternTarget.Drafting);
        }

        // ------------------------------------------------
        // Apply Filter to View with Graphics
        // ------------------------------------------------
        private static void ApplyFilterToView(View view, ElementId filterId, Color color, ElementId solidFillId)
        {
            view.AddFilter(filterId);
            view.SetIsFilterEnabled(filterId, true);

            OverrideGraphicSettings ogs = new OverrideGraphicSettings();
            ogs.SetProjectionLineColor(color);
            ogs.SetCutLineColor(color);

            if (solidFillId != null)
            {
                ogs.SetSurfaceForegroundPatternId(solidFillId);
                ogs.SetSurfaceForegroundPatternColor(color);
                ogs.SetCutForegroundPatternId(solidFillId);
                ogs.SetCutForegroundPatternColor(color);
            }

            view.SetFilterOverrides(filterId, ogs);
        }

    }
}
