#if REVIT2024_OR_GREATER
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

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

    internal sealed class AutoSheetLayoutDialog : Window
    {
        private readonly AutoSheetScalePicker _scalePicker;

        internal AutoSheetLayoutDialog(IntPtr owner, string sheetNumber, bool withoutScaling)
        {
            Title = withoutScaling ? "Layout without Scaling" : "AutoSheet Layout";
            Width = 400;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = owner == IntPtr.Zero ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            if (owner != IntPtr.Zero) new WindowInteropHelper(this).Owner = owner;

            var content = new StackPanel { Margin = new Thickness(16) };
            content.Children.Add(new TextBlock
            {
                Text = (withoutScaling ? "Update " : "Arrange ") + sheetNumber,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            if (!withoutScaling)
            {
                _scalePicker = new AutoSheetScalePicker();
                content.Children.Add(new Label
                {
                    Content = "Drawing scale",
                    Target = _scalePicker,
                    Padding = new Thickness(0, 12, 0, 4)
                });
                content.Children.Add(_scalePicker);
            }

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            var layout = new Button
            {
                Content = withoutScaling ? "Layout without Scaling" : "Layout",
                IsDefault = true,
                MinWidth = 80,
                Padding = new Thickness(8, 2, 8, 2)
            };
            layout.Click += (sender, args) => DialogResult = true;
            buttons.Children.Add(layout);
            buttons.Children.Add(new Button
            {
                Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0)
            });
            content.Children.Add(buttons);
            Content = content;
            Loaded += (sender, args) => ((Control)_scalePicker ?? layout).Focus();
        }

        internal int? RequestedScale => _scalePicker?.RequestedScale;
    }
}
#endif
