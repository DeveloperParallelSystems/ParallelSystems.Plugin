using Autodesk.Revit.UI;
using ParallelSystemsPlugin.Commands;
using System.Windows;
using System.Windows.Media;

namespace ParallelSystemsPlugin.UI
{
    internal static class AutoSheetMenu
    {
        internal static void Build(RibbonPanel panel)
        {
            var data = new PushButtonData("PS_AutoSheetLayout", "Layout", typeof(App).Assembly.Location,
                typeof(AutoSheetLayoutCommand).FullName) {
                AvailabilityClassName = typeof(AutoSheetLayoutAvailability).FullName,
                ToolTip = "Arrange the active assembly sheet, its section markers and view titles.",
                LongDescription = "Fits Plan Detail, Elevation Front, Elevation Left and 3D Ortho at 1:10, 1:20, 1:25, 1:50, or 1:100, protects sheet tables and leaves space for dimensions. Requires Revit 2024 or later.",
                Image = Icon(16), LargeImage = Icon(32)
            };
            var layout = (SplitButton)panel.AddItem(new SplitButtonData("PS_AutoSheetLayoutSplit", "Layout"));
            layout.AddPushButton(data);
            layout.AddPushButton(new PushButtonData("PS_AutoSheetLayoutWithoutScaling", "Layout without Scaling",
                typeof(App).Assembly.Location, typeof(AutoSheetLayoutWithoutScalingCommand).FullName)
            {
                AvailabilityClassName = typeof(AutoSheetLayoutAvailability).FullName,
                ToolTip = "Fix section markers, crops and view titles while preserving drawing positions and scales.",
                Image = data.Image,
                LargeImage = data.LargeImage
            });
            layout.IsSynchronizedWithCurrentItem = false;

            var listData = new PushButtonData("PS_ShowAutoSheetList", "Show Autosheets\nList",
                typeof(App).Assembly.Location, typeof(ShowAutoSheetListCommand).FullName)
            {
                ToolTip = "Open the docked list of assembly sheets for batch AutoSheets Layout."
            };
            panel.AddItem(listData);
        }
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
