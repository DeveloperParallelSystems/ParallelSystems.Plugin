#if REVIT2024_OR_GREATER
using System.Windows.Controls;

namespace ParallelSystemsPlugin.AutoSheet
{
    internal sealed class AutoSheetScalePicker : ComboBox
    {
        internal AutoSheetScalePicker()
        {
            SelectedValuePath = nameof(ComboBoxItem.Tag);
            Items.Add(new ComboBoxItem { Content = "Automatic" });
            foreach (int scale in SheetLayoutService.SupportedScales)
                Items.Add(new ComboBoxItem { Content = $"1:{scale}", Tag = scale });
            SelectedIndex = 0;
            System.Windows.Automation.AutomationProperties.SetName(this, "Drawing scale");
        }

        internal int? RequestedScale => SelectedValue as int?;
    }
}
#endif
