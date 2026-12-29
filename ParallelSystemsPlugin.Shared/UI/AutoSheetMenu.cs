using Autodesk.Revit.UI;
using ParallelSystemsPlugin.AutoSheet;
using ParallelSystemsPlugin.Commands;
using System;
using System.Windows;
using System.Windows.Media;

namespace ParallelSystemsPlugin.UI
{
    internal static class AutoSheetMenu
    {
        internal static void Build(RibbonPanel panel)
        {
            var smallIcon = Icon(16);
            var largeIcon = Icon(32);
            var layout = (PulldownButton)panel.AddItem(new PulldownButtonData("PS_AutoSheetLayoutMenu", "Layout")
            {
                ToolTip = "Choose a scale and arrange the active assembly sheet.",
                LongDescription = "Fits Plan Detail, Elevation Front, Elevation Left and 3D Ortho, protects sheet tables and leaves space for dimensions. Requires Revit 2024 or later.",
                Image = smallIcon,
                LargeImage = largeIcon
            });
            layout.AddPushButton(CreateButton("PS_AutoSheetLayout", "Layout (Auto)",
                typeof(AutoSheetLayoutCommand), "Arrange the sheet at an automatically selected scale.", smallIcon, largeIcon));
#if REVIT2024_OR_GREATER
            foreach (int scale in SheetLayoutService.SupportedScales)
            {
                layout.AddPushButton(CreateButton($"PS_AutoSheetLayout{scale}", $"Layout (1:{scale})",
                    GetScaleCommand(scale), $"Arrange the sheet at 1:{scale}.", smallIcon, largeIcon));
            }
#else
            layout.Enabled = false;
#endif

            panel.AddItem(CreateButton("PS_AutoSheetLayoutWithoutScaling", "Layout without Scaling",
                typeof(AutoSheetLayoutWithoutScalingCommand),
                "Fix section markers, crops and view titles while preserving drawing positions and scales.", smallIcon, largeIcon));

            panel.AddItem(CreateButton("PS_FixViewNamesAndMarkerVisibility", "Fix View Names and Marker Visibility",
                typeof(FixViewNamesAndMarkerVisibilityCommand),
                "Restore standard view names and sheet titles and reveal hidden elevation markers in Plan Detail."));

            var listData = new PushButtonData("PS_ShowAutoSheetList", "Show Autosheets\nList",
                typeof(App).Assembly.Location, typeof(ShowAutoSheetListCommand).FullName)
            {
                ToolTip = "Open the docked list of assembly sheets for batch AutoSheets Layout."
            };
            panel.AddItem(listData);
        }

        private static PushButtonData CreateButton(string id, string text, Type command, string toolTip,
            ImageSource image = null, ImageSource largeImage = null) =>
            new PushButtonData(id, text, typeof(App).Assembly.Location, command.FullName)
            {
                AvailabilityClassName = typeof(AutoSheetLayoutAvailability).FullName,
                ToolTip = toolTip,
                Image = image,
                LargeImage = largeImage
            };

#if REVIT2024_OR_GREATER
        private static Type GetScaleCommand(int scale) => scale switch
        {
            10 => typeof(AutoSheetLayout10Command),
            20 => typeof(AutoSheetLayout20Command),
            25 => typeof(AutoSheetLayout25Command),
            50 => typeof(AutoSheetLayout50Command),
            100 => typeof(AutoSheetLayout100Command),
            _ => throw new ArgumentOutOfRangeException(nameof(scale))
        };
#endif

        private static ImageSource Icon(int size)
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                var ink = new SolidColorBrush(Color.FromRgb(47, 113, 160));
                var pen = new Pen(ink, 1.4);
                dc.DrawRectangle(Brushes.White, pen, new Rect(2, 3, 28, 25));
                foreach (var r in new[] { new Rect(5, 7, 11, 6), new Rect(19, 7, 7, 6), new Rect(5, 17, 11, 7), new Rect(19, 17, 7, 7) })
                    dc.DrawRectangle(ink, null, r);
            }
            drawing.Transform = new ScaleTransform(size / 32.0, size / 32.0);
            var image = new DrawingImage(drawing); image.Freeze(); return image;
        }
    }
}
