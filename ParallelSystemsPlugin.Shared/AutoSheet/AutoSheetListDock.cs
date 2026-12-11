using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using WpfBinding = System.Windows.Data.Binding;
using WpfColor = System.Windows.Media.Color;
using WpfTextBox = System.Windows.Controls.TextBox;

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
        private readonly ObservableCollection<AutoSheetSheetRow> _rows =
            new ObservableCollection<AutoSheetSheetRow>();
        private readonly ICollectionView _rowsView;
        private readonly TextBlock _status;
        private readonly TextBlock _emptyMessage;
        private readonly Button _layoutButton;
        private readonly Button _fixButton;
        private Document _document;
        private string _searchText = string.Empty;

        internal AutoSheetListPane(
            AutoSheetLayoutBatchHandler handler,
            ExternalEvent externalEvent)
        {
            _handler = handler;
            _externalEvent = externalEvent;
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

            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            header.Children.Add(new TextBlock
            {
                Text = "Autosheets",
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = textColor,
                Margin = new Thickness(0, 0, 0, 8)
            });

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
                _rowsView.Refresh();
                UpdateEmptyMessage();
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
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            _layoutButton = new Button
            {
                Content = "Layout Sheets",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 7, 10, 7),
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(WpfColor.FromRgb(35, 105, 150)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(28, 85, 122))
            };
            _layoutButton.Click += OnLayoutSheetsClick;
            footer.Children.Add(_layoutButton);
            _fixButton = new Button
            {
                Content = "Fix Markers and Labels",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(10, 7, 10, 7),
                Foreground = textColor,
                Background = Brushes.White
            };
            _fixButton.Click += (sender, args) => QueueBatch(true);
            footer.Children.Add(_fixButton);
            _status = new TextBlock
            {
                Text = "Open a project to view assembly sheets.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = new SolidColorBrush(WpfColor.FromRgb(75, 85, 95))
            };
            footer.Children.Add(_status);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var list = new ListBox
            {
                ItemsSource = _rowsView,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(210, 218, 225)),
                Background = Brushes.White,
                Foreground = textColor,
                ItemTemplate = CreateRowTemplate(textColor)
            };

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
            root.Children.Add(listArea);
            UpdateEmptyMessage();
            Content = root;
        }

        internal void Refresh(Document document)
        {
            var previousSelection = new HashSet<ElementId>(
                _rows.Where(row => row.IsSelected).Select(row => row.Id));
            _document = document;
            _rows.Clear();
            if (document == null || !document.IsValidObject)
            {
                _status.Text = "Open a project to view assembly sheets.";
                return;
            }

            try
            {
                var sheets = new FilteredElementCollector(document)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .Where(sheet => !sheet.IsPlaceholder && IsAssemblySheet(document, sheet))
                    .OrderBy(sheet => sheet.SheetNumber, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(sheet => sheet.Name, StringComparer.OrdinalIgnoreCase);

                foreach (ViewSheet sheet in sheets)
                {
                    _rows.Add(new AutoSheetSheetRow(
                        sheet.Id,
                        sheet.SheetNumber,
                        sheet.Name,
                        previousSelection.Contains(sheet.Id)));
                }

                _rowsView.Refresh();
                UpdateEmptyMessage();
                _status.Text = _rows.Count == 0
                    ? "No assembly sheets were found in this project."
                    : $"{_rows.Count} assembly sheet(s). Select sheets, then choose Layout Sheets or Fix Markers and Labels.";
            }
            catch (Exception error)
            {
                _rows.Clear();
                UpdateEmptyMessage();
                _status.Text = "Could not load assembly sheets: " + error.Message;
            }
        }

        private void UpdateEmptyMessage()
        {
            if (_emptyMessage == null)
                return;
            _emptyMessage.Text = _rows.Count == 0
                ? "No assembly sheets found."
                : "No sheets match your search.";
            _emptyMessage.Visibility = _rowsView.IsEmpty
                ? System.Windows.Visibility.Visible
                : System.Windows.Visibility.Collapsed;
        }

        internal void RefreshForActiveDocumentChange(Document document)
        {
            if (document != null && document.IsValidObject &&
                _document != null && _document.IsValidObject &&
                _document.Equals(document))
                return;

            Refresh(document);
        }

        private static bool IsAssemblySheet(Document document, ViewSheet sheet)
        {
            if (sheet.AssociatedAssemblyInstanceId != ElementId.InvalidElementId)
                return true;

            return sheet.GetAllPlacedViews()
                .Select(document.GetElement)
                .OfType<View>()
                .Any(view => view.AssociatedAssemblyInstanceId != ElementId.InvalidElementId);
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

        private static DataTemplate CreateRowTemplate(Brush foreground)
        {
            var checkBox = new FrameworkElementFactory(typeof(CheckBox));
            checkBox.SetBinding(ContentControl.ContentProperty,
                new WpfBinding(nameof(AutoSheetSheetRow.DisplayText)));
            checkBox.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new WpfBinding(nameof(AutoSheetSheetRow.IsSelected))
                {
                    Mode = BindingMode.TwoWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
                });
            checkBox.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 6, 4, 6));
            checkBox.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
                checkBox.SetValue(System.Windows.Controls.Control.ForegroundProperty, foreground);
                return new DataTemplate { VisualTree = checkBox };
        }

        private void OnLayoutSheetsClick(object sender, RoutedEventArgs args)
        {
            QueueBatch(false);
        }

        private void QueueBatch(bool fixMarkersAndLabels)
        {
            string action = fixMarkersAndLabels ? "Fix Markers and Labels" : "Layout Sheets";
            if (_document == null || !_document.IsValidObject)
            {
                _status.Text = "Open a project before updating sheets.";
                return;
            }

            List<ElementId> selectedIds = _rows
                .Where(row => row.IsSelected)
                .Select(row => row.Id)
                .ToList();
            if (selectedIds.Count == 0)
            {
                _status.Text = "Select at least one assembly sheet.";
                return;
            }

            if (!_handler.TryQueue(_document, selectedIds, fixMarkersAndLabels))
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

                _layoutButton.IsEnabled = false;
                _fixButton.IsEnabled = false;
                _status.Text = $"Queued {action} for {selectedIds.Count} sheet(s)...";
            }
            catch (Exception error)
            {
                _handler.CancelPending();
                _status.Text = "Unable to queue the batch: " + error.Message;
            }
        }

        private void OnBatchCompleted(IList<AutoSheetLayoutItemResult> results)
        {
            _layoutButton.IsEnabled = true;
            _fixButton.IsEnabled = true;
            int succeeded = results.Count(result => result.Succeeded);
            var lines = results.Select(result => result.Succeeded
                ? result.FixMarkersAndLabels
                    ? $"{result.SheetNumber}: markers and labels fixed."
                    : $"{result.SheetNumber}: laid out at 1:{result.Scale}."
                : $"{result.SheetNumber}: failed - {result.Error}");
            _status.Text = $"Batch finished: {succeeded} of {results.Count} sheet(s) succeeded.\n"
                + string.Join("\n", lines);
        }

        public void Dispose()
        {
            _handler.Completed -= OnBatchCompleted;
        }
    }

    internal sealed class AutoSheetSheetRow : INotifyPropertyChanged
    {
        private bool _isSelected;

        internal AutoSheetSheetRow(
            ElementId id,
            string sheetNumber,
            string name,
            bool isSelected)
        {
            Id = id;
            SheetNumber = sheetNumber ?? string.Empty;
            Name = name ?? string.Empty;
            _isSelected = isSelected;
        }

        internal ElementId Id { get; }
        internal string SheetNumber { get; }
        internal string Name { get; }
        public string DisplayText => $"{SheetNumber} | {Name}";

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

    internal sealed class AutoSheetLayoutItemResult
    {
        internal string SheetNumber { get; set; }
        internal int Scale { get; set; }
        internal bool FixMarkersAndLabels { get; set; }
        internal string Error { get; set; }
        internal bool Succeeded => Error == null;
    }

    internal sealed class AutoSheetLayoutBatchHandler : IExternalEventHandler
    {
        private readonly object _sync = new object();
        private BatchRequest _request;

        internal event Action<IList<AutoSheetLayoutItemResult>> Completed;

        internal bool TryQueue(Document document, IList<ElementId> sheetIds, bool fixMarkersAndLabels = false)
        {
            lock (_sync)
            {
                if (_request != null)
                    return false;
                _request = new BatchRequest(document, sheetIds.ToList(), fixMarkersAndLabels);
                return true;
            }
        }

        internal void CancelPending()
        {
            lock (_sync)
                _request = null;
        }

        public void Execute(UIApplication application)
        {
            BatchRequest request;
            lock (_sync)
            {
                request = _request;
                _request = null;
            }
            if (request == null)
                return;

            var results = new List<AutoSheetLayoutItemResult>();
            Document activeDocument = application.ActiveUIDocument?.Document;
            if (activeDocument == null || !activeDocument.Equals(request.Document))
            {
                results.AddRange(request.SheetIds.Select(id => new AutoSheetLayoutItemResult
                {
                    SheetNumber = id.ToString(),
                    Error = "The active project changed before the batch could run."
                }));
            }
            else if (!App.IsUserAuthorized)
            {
                results.AddRange(request.SheetIds.Select(id => new AutoSheetLayoutItemResult
                {
                    SheetNumber = id.ToString(),
                    Error = "Access denied. Authorization is required to use AutoSheets Layout."
                }));
            }
            else
            {
                foreach (ElementId id in request.SheetIds)
                {
                    var item = new AutoSheetLayoutItemResult
                    {
                        SheetNumber = id.ToString(),
                        FixMarkersAndLabels = request.FixMarkersAndLabels
                    };
                    try
                    {
#if REVIT2024_OR_GREATER
                        var sheet = activeDocument.GetElement(id) as ViewSheet;
                        if (sheet == null || sheet.IsPlaceholder)
                            throw new InvalidOperationException("The selected sheet is no longer available.");

                        item.SheetNumber = sheet.SheetNumber;
                        var service = new AutoSheet.SheetLayoutService(activeDocument);
                        if (request.FixMarkersAndLabels)
                            service.FixMarkersAndLabels(sheet);
                        else
                            item.Scale = service.Run(sheet).Scale;
#else
                        throw new InvalidOperationException("AutoSheets Layout requires Revit 2024 or later.");
#endif
                    }
                    catch (Exception error)
                    {
                        item.Error = error.Message;
                    }
                    results.Add(item);
                }
            }

            Completed?.Invoke(results);
        }

        public string GetName() => "Parallel Systems - AutoSheets Layout Batch";

        private sealed class BatchRequest
        {
            internal BatchRequest(Document document, List<ElementId> sheetIds, bool fixMarkersAndLabels)
            {
                Document = document;
                SheetIds = sheetIds;
                FixMarkersAndLabels = fixMarkersAndLabels;
            }

            internal Document Document { get; }
            internal List<ElementId> SheetIds { get; }
            internal bool FixMarkersAndLabels { get; }
        }
    }
}
