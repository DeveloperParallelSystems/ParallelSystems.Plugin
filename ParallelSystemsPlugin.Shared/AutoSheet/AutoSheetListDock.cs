using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationProperties = System.Windows.Automation.AutomationProperties;
using WpfBinding = System.Windows.Data.Binding;
using WpfColor = System.Windows.Media.Color;
using WpfContextMenu = System.Windows.Controls.ContextMenu;
using WpfMenuItem = System.Windows.Controls.MenuItem;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfToggleButton = System.Windows.Controls.Primitives.ToggleButton;

namespace ParallelSystemsPlugin.AutoSheet
{
    internal static class AutoSheetListDock
    {
        private static readonly DockablePaneId PaneId =
            new DockablePaneId(new Guid("C56A4BC4-9AD1-4C8A-928A-03A7DF15DDE7"));
        private static AutoSheetListPaneProvider _provider;

        internal static void Register(UIControlledApplication application)
        {
            _provider = new AutoSheetListPaneProvider();
            application.RegisterDockablePane(PaneId, "Autosheets List", _provider);
        }

        internal static void Show(UIApplication application)
        {
            if (_provider == null)
                throw new InvalidOperationException("The Autosheets dock has not been registered.");

            _provider.Refresh(application.ActiveUIDocument?.Document);
            application.GetDockablePane(PaneId).Show();
        }

        internal static void RefreshForActiveDocumentChange(Document document)
        {
            _provider?.RefreshForActiveDocumentChange(document);
        }

        internal static void Dispose()
        {
            _provider?.Dispose();
            _provider = null;
        }
    }

    internal sealed class AutoSheetListPaneProvider : IDockablePaneProvider, IDisposable
    {
        private readonly AutoSheetLayoutBatchHandler _handler;
        private readonly ExternalEvent _externalEvent;
        private readonly AutoSheetListPane _pane;

        internal AutoSheetListPaneProvider()
        {
            _handler = new AutoSheetLayoutBatchHandler();
            _externalEvent = ExternalEvent.Create(_handler);
            _pane = new AutoSheetListPane(_handler, _externalEvent);
        }

        public void SetupDockablePane(DockablePaneProviderData data)
        {
            data.FrameworkElement = _pane;
            data.InitialState = new DockablePaneState
            {
                DockPosition = DockPosition.Right
            };
        }

        internal void Refresh(Document document) => _pane.Refresh(document);

        internal void RefreshForActiveDocumentChange(Document document) =>
            _pane.RefreshForActiveDocumentChange(document);

        public void Dispose()
        {
            _pane.Dispose();
            _externalEvent.Dispose();
        }
    }

    internal sealed class AutoSheetListPane : UserControl, IDisposable
    {
        private readonly AutoSheetLayoutBatchHandler _handler;
        private readonly ExternalEvent _externalEvent;
        private readonly List<AutoSheetSheetRow> _rows = new List<AutoSheetSheetRow>();
        private readonly ICollectionView _rowsView;
        private readonly HashSet<CheckBox> _groupCheckBoxes = new HashSet<CheckBox>();
        private readonly DockPanel _sheetControls;
        private readonly TextBlock _status;
        private readonly TextBlock _emptyMessage;
        private readonly TextBlock _selectedCount;
        private readonly CheckBox _selectInView;
        private readonly CheckBox _stopOnError;
        private readonly WpfTextBox _logs;
#if REVIT2024_OR_GREATER
        private readonly AutoSheetScalePicker _scalePicker;
#endif
        private Document _document;
        private string _searchText = string.Empty;
        private bool _updatingSelection;
        private bool _batchRunning;

        internal AutoSheetListPane(
            AutoSheetLayoutBatchHandler handler,
            ExternalEvent externalEvent)
        {
            _handler = handler;
            _externalEvent = externalEvent;
            _handler.ItemProcessed += OnItemProcessed;
            _handler.Completed += OnBatchCompleted;
            _rowsView = CollectionViewSource.GetDefaultView(_rows);
            _rowsView.Filter = MatchesSearch;

            var surface = new SolidColorBrush(WpfColor.FromRgb(245, 247, 249));
            var textColor = new SolidColorBrush(WpfColor.FromRgb(31, 41, 51));
            var root = new DockPanel
            {
                Margin = new Thickness(12),
                Background = surface,
                LastChildFill = true
            };
            Background = surface;
            Foreground = textColor;

            _sheetControls = new DockPanel { Margin = new Thickness(8), LastChildFill = true };
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };

            var searchLabel = new TextBlock
            {
                Text = "Search sheet number or name",
                Foreground = textColor,
                Margin = new Thickness(0, 0, 0, 4)
            };
            header.Children.Add(searchLabel);
            var searchBox = new WpfTextBox
            {
                Padding = new Thickness(6),
                Foreground = textColor,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(180, 190, 200))
            };
            searchBox.TextChanged += (sender, args) =>
            {
                _searchText = searchBox.Text.Trim();
                RefreshRowsView();
            };
            header.Children.Add(searchBox);

            var refreshButton = new Button
            {
                Content = "Refresh Sheets",
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0),
                Padding = new Thickness(10, 5, 10, 5),
                Foreground = textColor,
                Background = Brushes.White
            };
            refreshButton.Click += (sender, args) => Refresh(_document);
            header.Children.Add(refreshButton);
            var groupOptions = new WrapPanel { Margin = new Thickness(6, 2, 6, 4) };
            var none = new RadioButton { Content = "None", Margin = new Thickness(0, 0, 12, 0) };
            var area = new RadioButton { Content = "Area", IsChecked = true, Margin = new Thickness(0, 0, 12, 0) };
            var zone = new RadioButton { Content = "Zone" };
            none.Checked += (sender, args) => GroupBy(null);
            area.Checked += (sender, args) => GroupBy(nameof(AutoSheetSheetRow.AreaGroup));
            zone.Checked += (sender, args) => GroupBy(nameof(AutoSheetSheetRow.ZoneGroup));
            groupOptions.Children.Add(none);
            groupOptions.Children.Add(area);
            groupOptions.Children.Add(zone);
            header.Children.Add(new GroupBox
            {
                Header = "Group By",
                Content = groupOptions,
                Margin = new Thickness(0, 8, 0, 0)
            });
            DockPanel.SetDock(header, Dock.Top);
            _sheetControls.Children.Add(header);

            var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var selectionBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var clearSelection = new Button { Content = "Unselect All", Padding = new Thickness(8, 3, 8, 3) };
            clearSelection.Click += (sender, args) => SetSelection(_rows, false);
            DockPanel.SetDock(clearSelection, Dock.Right);
            selectionBar.Children.Add(clearSelection);
            _selectedCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            selectionBar.Children.Add(_selectedCount);
            footer.Children.Add(selectionBar);
#if REVIT2024_OR_GREATER
            var scaleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _scalePicker = new AutoSheetScalePicker();
            scaleRow.Children.Add(new System.Windows.Controls.Label
            {
                Content = "Drawing scale", Target = _scalePicker, Padding = new Thickness(0, 3, 8, 3)
            });
            scaleRow.Children.Add(_scalePicker);
            footer.Children.Add(scaleRow);
#endif
            _stopOnError = new CheckBox { Content = "Stop on Error", Margin = new Thickness(0, 0, 0, 6) };
            footer.Children.Add(_stopOnError);

            var layoutButtons = new DockPanel();
            var layoutBackground = new SolidColorBrush(WpfColor.FromRgb(35, 105, 150));
            var layoutBorder = new SolidColorBrush(WpfColor.FromRgb(28, 85, 122));
            var layoutOptions = new Button
            {
                Content = "▾",
                Padding = new Thickness(10, 7, 10, 7),
                Foreground = Brushes.White,
                Background = layoutBackground,
                BorderBrush = layoutBorder,
                ToolTip = "Layout Sheets options"
            };
            AutomationProperties.SetName(layoutOptions, "Layout Sheets options");
            var layoutMenu = new WpfContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = layoutOptions };
            var withoutScaling = new WpfMenuItem
            {
                Header = "Layout without Scaling",
                ToolTip = "Fix section markers, crops and view titles while preserving drawing positions and scales."
            };
            withoutScaling.Click += (sender, args) => QueueBatch(AutoSheetOperation.LayoutWithoutScaling);
            layoutMenu.Items.Add(withoutScaling);
            layoutOptions.ContextMenu = layoutMenu;
            layoutOptions.Click += (sender, args) => layoutMenu.IsOpen = true;
            DockPanel.SetDock(layoutOptions, Dock.Right);
            layoutButtons.Children.Add(layoutOptions);

            var layoutButton = new Button
            {
                Content = "Layout Sheets",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 7, 10, 7),
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Background = layoutBackground,
                BorderBrush = layoutBorder
            };
            layoutButton.Click += (sender, args) => QueueBatch(AutoSheetOperation.Layout);
            layoutButtons.Children.Add(layoutButton);
            footer.Children.Add(layoutButtons);
            var fixButton = new Button
            {
                Content = "Fix View Names and Marker Visibility",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(10, 7, 10, 7),
                Foreground = textColor,
                Background = Brushes.White
            };
            fixButton.Click += (sender, args) => QueueBatch(AutoSheetOperation.FixViewNamesAndMarkerVisibility);
            footer.Children.Add(fixButton);
            DockPanel.SetDock(footer, Dock.Bottom);
            _sheetControls.Children.Add(footer);

            _status = new TextBlock
            {
                Text = "Open a project to view assembly sheets.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = new SolidColorBrush(WpfColor.FromRgb(75, 85, 95))
            };
            DockPanel.SetDock(_status, Dock.Bottom);
            root.Children.Add(_status);

            _selectInView = new CheckBox { Content = "Name", VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(_selectInView, "Select all sheets in view");
            _selectInView.ToolTip = "Select all sheets in view";
            _selectInView.Click += (sender, args) => ToggleSelection(_rowsView.Cast<AutoSheetSheetRow>());
            var columns = new GridView();
            columns.Columns.Add(new GridViewColumn { Header = _selectInView, Width = 235, CellTemplate = CreateNameTemplate() });
            columns.Columns.Add(new GridViewColumn { Header = "Area", Width = 76, DisplayMemberBinding = new WpfBinding(nameof(AutoSheetSheetRow.Area)) });
            columns.Columns.Add(new GridViewColumn { Header = "Zone", Width = 76, DisplayMemberBinding = new WpfBinding(nameof(AutoSheetSheetRow.Zone)) });
            var list = new ListView
            {
                ItemsSource = _rowsView,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(210, 218, 225)),
                Background = Brushes.White,
                Foreground = textColor,
                View = columns
            };
            list.GroupStyle.Add(new GroupStyle { HeaderTemplate = CreateGroupHeaderTemplate() });
            VirtualizingPanel.SetIsVirtualizingWhenGrouping(list, true);

            _emptyMessage = new TextBlock
            {
                Text = "No assembly sheets found.",
                Foreground = new SolidColorBrush(WpfColor.FromRgb(95, 105, 115)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(16),
                IsHitTestVisible = false
            };
            var listArea = new System.Windows.Controls.Grid();
            listArea.Children.Add(list);
            listArea.Children.Add(_emptyMessage);
            _sheetControls.Children.Add(listArea);

            _logs = new WpfTextBox
            {
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(8)
            };
            AutomationProperties.SetName(_logs, "Batch logs");
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "Sheets", Content = _sheetControls });
            tabs.Items.Add(new TabItem { Header = "Logs", Content = _logs });
            root.Children.Add(tabs);
            GroupBy(nameof(AutoSheetSheetRow.AreaGroup));
            Content = root;
        }

        internal void Refresh(Document document)
        {
            var previousSelection = new HashSet<ElementId>();
            if (IsSameDocument(document))
                previousSelection.UnionWith(_rows.Where(row => row.IsSelected).Select(row => row.Id));
            _document = document;
            ClearRows();
            if (document == null || !document.IsValidObject || document.IsFamilyDocument)
            {
                RefreshRowsView();
                if (!_batchRunning) _status.Text = "Open a project to view assembly sheets.";
                return;
            }

            try
            {
                var sheets = new FilteredElementCollector(document)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .Where(sheet => !sheet.IsPlaceholder)
                    .OrderBy(sheet => sheet.SheetNumber, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(sheet => sheet.Name, StringComparer.OrdinalIgnoreCase);

                foreach (ViewSheet sheet in sheets)
                {
                    var (isAssemblySheet, assembly) = GetSheetAssembly(document, sheet);
                    if (!isAssemblySheet) continue;

                    var assemblyType = assembly == null ? null : document.GetElement(assembly.GetTypeId()) as AssemblyType;
                    var row = new AutoSheetSheetRow(sheet.Id, sheet.SheetNumber, sheet.Name,
                        ReadAssemblyField(assembly, assemblyType, "Vic_Area_PT"),
                        ReadAssemblyField(assembly, assemblyType, "Vic_Zone"),
                        previousSelection.Contains(sheet.Id));
                    row.PropertyChanged += OnRowSelectionChanged;
                    _rows.Add(row);
                }

                RefreshRowsView();
                if (!_batchRunning) _status.Text = _rows.Count == 0 ? "No assembly sheets found." : "Ready.";
            }
            catch (Exception error)
            {
                ClearRows();
                RefreshRowsView();
                if (!_batchRunning) _status.Text = "Could not load assembly sheets. " + error.Message;
            }
        }

        private static string ReadAssemblyField(AssemblyInstance assembly, AssemblyType assemblyType, string name)
        {
            string value = Helpers.Elements.GetStringParam(assembly, name).Trim();
            return value.Length > 0 ? value : Helpers.Elements.GetStringParam(assemblyType, name).Trim();
        }

        private void ClearRows()
        {
            foreach (var row in _rows) row.PropertyChanged -= OnRowSelectionChanged;
            _rows.Clear();
        }

        private void RefreshRowsView()
        {
            _rowsView.Refresh();
            UpdateListState();
        }

        private void GroupBy(string propertyName)
        {
            using (_rowsView.DeferRefresh())
            {
                _rowsView.GroupDescriptions.Clear();
                if (propertyName != null)
                {
                    _rowsView.GroupDescriptions.Add(new PropertyGroupDescription(propertyName)
                    {
                        StringComparison = StringComparison.OrdinalIgnoreCase
                    });
                }
            }
            UpdateListState();
        }

        private void UpdateListState()
        {
            _emptyMessage.Text = _rows.Count == 0
                ? "No assembly sheets found."
                : "No sheets match your search.";
            _emptyMessage.Visibility = _rowsView.IsEmpty
                ? System.Windows.Visibility.Visible
                : System.Windows.Visibility.Collapsed;
            UpdateSelection();
        }

        internal void RefreshForActiveDocumentChange(Document document)
        {
            if (!IsSameDocument(document)) Refresh(document);
        }

        private bool IsSameDocument(Document document) => document != null && document.IsValidObject &&
            _document != null && _document.IsValidObject && _document.Equals(document);

        private static (bool IsAssemblySheet, AssemblyInstance Assembly) GetSheetAssembly(Document document, ViewSheet sheet)
        {
            if (sheet.AssociatedAssemblyInstanceId != ElementId.InvalidElementId)
                return (true, document.GetElement(sheet.AssociatedAssemblyInstanceId) as AssemblyInstance);

            var assemblyIds = sheet.GetAllPlacedViews()
                .Select(document.GetElement)
                .OfType<View>()
                .Select(view => view.AssociatedAssemblyInstanceId)
                .Where(id => id != ElementId.InvalidElementId)
                .Distinct()
                .Take(2)
                .ToArray();

            // A sheet with views from multiple assemblies has no single source for grouping values.
            var assembly = assemblyIds.Length == 1 ? document.GetElement(assemblyIds[0]) as AssemblyInstance : null;
            return (assemblyIds.Length > 0, assembly);
        }

        private bool MatchesSearch(object item)
        {
            if (string.IsNullOrWhiteSpace(_searchText))
                return true;

            var row = item as AutoSheetSheetRow;
            return row != null &&
                (row.SheetNumber.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 row.Name.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static DataTemplate CreateNameTemplate()
        {
            var checkBox = new FrameworkElementFactory(typeof(CheckBox));
            checkBox.SetBinding(ContentControl.ContentProperty, new WpfBinding(nameof(AutoSheetSheetRow.DisplayText)));
            checkBox.SetBinding(FrameworkElement.ToolTipProperty, new WpfBinding(nameof(AutoSheetSheetRow.DisplayText)));
            checkBox.SetBinding(WpfToggleButton.IsCheckedProperty,
                new WpfBinding(nameof(AutoSheetSheetRow.IsSelected))
                {
                    Mode = BindingMode.TwoWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
                });
            checkBox.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 3));
            return new DataTemplate { VisualTree = checkBox };
        }

        private DataTemplate CreateGroupHeaderTemplate()
        {
            var checkBox = new FrameworkElementFactory(typeof(CheckBox));
            checkBox.SetBinding(ContentControl.ContentProperty, new WpfBinding(nameof(CollectionViewGroup.Name)));
            checkBox.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 6, 0, 3));
            checkBox.SetValue(System.Windows.Controls.Control.FontWeightProperty, FontWeights.SemiBold);
            checkBox.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler(OnGroupHeaderLoaded));
            checkBox.AddHandler(FrameworkElement.UnloadedEvent, new RoutedEventHandler(OnGroupHeaderUnloaded));
            checkBox.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnGroupCheckBoxClicked));
            return new DataTemplate { VisualTree = checkBox };
        }

        private void OnGroupHeaderLoaded(object sender, RoutedEventArgs args)
        {
            var checkBox = (CheckBox)sender;
            if (_groupCheckBoxes.Add(checkBox)) checkBox.DataContextChanged += OnGroupHeaderChanged;
            UpdateGroupSelection(checkBox);
        }

        private void OnGroupHeaderUnloaded(object sender, RoutedEventArgs args)
        {
            var checkBox = (CheckBox)sender;
            if (_groupCheckBoxes.Remove(checkBox)) checkBox.DataContextChanged -= OnGroupHeaderChanged;
        }

        private void OnGroupHeaderChanged(object sender, DependencyPropertyChangedEventArgs args) =>
            UpdateGroupSelection((CheckBox)sender);

        private void OnGroupCheckBoxClicked(object sender, RoutedEventArgs args)
        {
            if (((CheckBox)sender).DataContext is CollectionViewGroup group)
                ToggleSelection(group.Items.Cast<AutoSheetSheetRow>());
        }

        private void ToggleSelection(IEnumerable<AutoSheetSheetRow> rows)
        {
            var items = rows.ToList();
            SetSelection(items, items.Any(row => !row.IsSelected));
        }

        private void SetSelection(IEnumerable<AutoSheetSheetRow> rows, bool selected)
        {
            _updatingSelection = true;
            try
            {
                foreach (var row in rows) row.IsSelected = selected;
            }
            finally
            {
                _updatingSelection = false;
                UpdateSelection();
            }
        }

        private void OnRowSelectionChanged(object sender, PropertyChangedEventArgs args)
        {
            if (!_updatingSelection) UpdateSelection();
        }

        private void UpdateSelection()
        {
            _selectedCount.Text = $"{_rows.Count(row => row.IsSelected)} selected";
            UpdateCheckBox(_selectInView, _rowsView.Cast<AutoSheetSheetRow>());
            foreach (var checkBox in _groupCheckBoxes) UpdateGroupSelection(checkBox);
        }

        private static void UpdateGroupSelection(CheckBox checkBox)
        {
            if (checkBox.DataContext is CollectionViewGroup group)
                UpdateCheckBox(checkBox, group.Items.Cast<AutoSheetSheetRow>());
        }

        private static void UpdateCheckBox(CheckBox checkBox, IEnumerable<AutoSheetSheetRow> rows)
        {
            bool hasChecked = false;
            bool hasUnchecked = false;
            foreach (var row in rows)
            {
                if (row.IsSelected) hasChecked = true;
                else hasUnchecked = true;
                if (hasChecked && hasUnchecked) break;
            }
            checkBox.IsEnabled = hasChecked || hasUnchecked;
            checkBox.IsChecked = hasChecked && hasUnchecked ? (bool?)null : hasChecked;
        }

        private void QueueBatch(AutoSheetOperation operation)
        {
            if (_batchRunning) return;
            if (_document == null || !_document.IsValidObject)
            {
                _status.Text = "Open a project before updating sheets.";
                return;
            }

            var selectedSheets = _rows
                .Where(row => row.IsSelected)
                .Select(row => (row.Id, row.SheetNumber))
                .ToList();
            if (selectedSheets.Count == 0)
            {
                _status.Text = "Select at least one assembly sheet.";
                return;
            }

            int? requestedScale = null;
#if REVIT2024_OR_GREATER
            if (operation == AutoSheetOperation.Layout) requestedScale = _scalePicker.RequestedScale;
#endif
            if (!_handler.TryQueue(_document, selectedSheets, operation, requestedScale, _stopOnError.IsChecked == true))
            {
                _status.Text = "An Autosheets batch is already queued.";
                return;
            }

            try
            {
                ExternalEventRequest request = _externalEvent.Raise();
                if (request != ExternalEventRequest.Accepted)
                {
                    _handler.CancelPending();
                    _status.Text = "Revit could not queue the batch. Try again when the current command finishes.";
                    return;
                }

                _batchRunning = true;
                _sheetControls.IsEnabled = false;
                _logs.Clear();
                _status.Text = $"Queued {selectedSheets.Count} sheet(s).";
            }
            catch (Exception error)
            {
                _handler.CancelPending();
                _status.Text = "Unable to queue the batch. " + error.Message;
            }
        }

        private void OnItemProcessed(Document document, AutoSheetLayoutItemResult item)
        {
            if (item.Succeeded && IsSameDocument(document))
            {
                var row = _rows.FirstOrDefault(candidate => candidate.Id == item.Id);
                if (row != null) row.IsSelected = false;
            }

            _status.Text = "Processing sheets…";
            string prefix = string.IsNullOrEmpty(item.SheetNumber) ? string.Empty : item.SheetNumber + " • ";
            AppendLog(prefix + item.Message);
            if (!string.IsNullOrEmpty(item.Details)) AppendLog(item.Details);

            // Render selection and log changes between Revit transactions.
            Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        }

        private void AppendLog(string line)
        {
            _logs.AppendText(line + Environment.NewLine);
            if (_logs.IsVisible) _logs.ScrollToEnd();
        }

        private void OnBatchCompleted(int succeeded, int errors, int remaining)
        {
            if (remaining > 0) AppendLog($"Batch stopped with {remaining} sheet(s) unattempted.");
            _batchRunning = false;
            _sheetControls.IsEnabled = true;
            _status.Text = $"Process Complete. {succeeded} processed, {errors} errors";
        }

        public void Dispose()
        {
            _handler.ItemProcessed -= OnItemProcessed;
            _handler.Completed -= OnBatchCompleted;
            foreach (var row in _rows) row.PropertyChanged -= OnRowSelectionChanged;
            foreach (var checkBox in _groupCheckBoxes) checkBox.DataContextChanged -= OnGroupHeaderChanged;
            _groupCheckBoxes.Clear();
        }
    }

    internal sealed class AutoSheetSheetRow : INotifyPropertyChanged
    {
        private bool _isSelected;

        internal AutoSheetSheetRow(
            ElementId id,
            string sheetNumber,
            string name,
            string area,
            string zone,
            bool isSelected)
        {
            Id = id;
            SheetNumber = sheetNumber ?? string.Empty;
            Name = name ?? string.Empty;
            Area = area;
            Zone = zone;
            _isSelected = isSelected;
        }

        internal ElementId Id { get; }
        internal string SheetNumber { get; }
        internal string Name { get; }
        public string DisplayText => $"{SheetNumber} | {Name}";
        public string Area { get; }
        public string Zone { get; }
        public string AreaGroup => string.IsNullOrEmpty(Area) ? "Unspecified" : Area;
        public string ZoneGroup => string.IsNullOrEmpty(Zone) ? "Unspecified" : Zone;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                    return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

}
