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
        private readonly AutoSheetScalePicker _scalePicker = new AutoSheetScalePicker();
        private readonly CheckBox _frontAlreadyMirrored = new CheckBox
        {
            Content = "Front marker was already mirrored",
            ToolTip = "Preserve a Front marker mirrored manually or by an older Layout.",
            Margin = new Thickness(0, 12, 0, 0)
        };

        internal AutoSheetLayoutDialog(IntPtr owner, string sheetNumber)
        {
            Title = "AutoSheet Layout";
            Width = 400;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = owner == IntPtr.Zero ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            if (owner != IntPtr.Zero) new WindowInteropHelper(this).Owner = owner;

            var content = new StackPanel { Margin = new Thickness(16) };
            content.Children.Add(new TextBlock
            {
                Text = "Arrange " + sheetNumber,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new Label
            {
                Content = "Drawing scale",
                Target = _scalePicker,
                Padding = new Thickness(0, 12, 0, 4)
            });
            content.Children.Add(_scalePicker);
            content.Children.Add(_frontAlreadyMirrored);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            var layout = new Button { Content = "Layout", IsDefault = true, MinWidth = 80 };
            layout.Click += (sender, args) => DialogResult = true;
            buttons.Children.Add(layout);
            buttons.Children.Add(new Button
            {
                Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0)
            });
            content.Children.Add(buttons);
            Content = content;
            Loaded += (sender, args) => _scalePicker.Focus();
        }

        internal int? RequestedScale => _scalePicker.RequestedScale;
        internal bool FrontAlreadyMirrored => _frontAlreadyMirrored.IsChecked == true;
    }
}
#endif
