using Autodesk.Revit.DB;
using ParallelSystemsPlugin.AssemblyDuplication;
using ParallelSystemsPlugin.Compatibility;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ParallelSystemPlugin.UI
{
    public partial class DuplicateAssembliesDialog : Window
    {
        private sealed class DropdownLevelItem
        {
            public ElementId LevelId { get; set; }
            public string DisplayText { get; set; }
        }

        private sealed class GroupGridRow : INotifyPropertyChanged
        {
            private bool isSelected;
            private string proposedTargetDisplay = "(check to preview)";
            private string proposedTooltip;
            private Brush proposedForeground = Brushes.DimGray;

            public long SourceTypeId { get; set; }
            public string SourceName { get; set; }
            public int Quantity { get; set; }
            public string SourceLevel { get; set; }
            public bool IsBlocked { get; set; }
            public string BlockedReason { get; set; }
            public bool IsSelectable => !IsBlocked;
            public string RowTooltip => IsBlocked ? BlockedReason : SourceName;

            public bool IsSelected
            {
                get => isSelected;
                set
                {
                    if (isSelected == value)
                        return;
                    isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }

            public string ProposedTargetDisplay
            {
                get => proposedTargetDisplay;
                set
                {
                    if (string.Equals(proposedTargetDisplay, value, StringComparison.Ordinal))
                        return;
                    proposedTargetDisplay = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProposedTargetDisplay)));
                }
            }

            public string ProposedTooltip
            {
                get => proposedTooltip;
                set
                {
                    if (string.Equals(proposedTooltip, value, StringComparison.Ordinal))
                        return;
                    proposedTooltip = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProposedTooltip)));
                }
            }

            public Brush ProposedForeground
            {
                get => proposedForeground;
                set
                {
                    if (Equals(proposedForeground, value))
                        return;
                    proposedForeground = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProposedForeground)));
                }
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }

        private readonly Document document;
        private readonly IReadOnlyList<AssemblyTypeGroupCandidate> candidates;
        private readonly ObservableCollection<GroupGridRow> rows = new ObservableCollection<GroupGridRow>();
        private AssemblyGroupPreviewSummary lastPreview;
        private bool suppressRefresh = true;

        internal AssemblyBatchPlan ConfirmedPlan { get; private set; }

        internal DuplicateAssembliesDialog(
            IntPtr ownerHandle,
            Document document,
            IReadOnlyList<AssemblyLevelOption> levels,
            IReadOnlyList<AssemblyRevisionOption> revisions,
            IReadOnlyList<AssemblyTypeGroupCandidate> candidates)
        {
            InitializeComponent();
            this.document = document ?? throw new ArgumentNullException(nameof(document));
            this.candidates = candidates ?? throw new ArgumentNullException(nameof(candidates));

            Icon = AppDialog.LoadWindowIcon();
            if (ownerHandle != IntPtr.Zero)
                new WindowInteropHelper(this) { Owner = ownerHandle };

            suppressRefresh = true;

            var levelItems = (levels ?? Array.Empty<AssemblyLevelOption>())
                .Select(l => new DropdownLevelItem
                {
                    LevelId = l.LevelId,
                    DisplayText = l.DisplayName
                })
                .ToList();
            DestinationLevelComboBox.ItemsSource = levelItems;
            DestinationLevelComboBox.SelectedIndex = -1;

            var baseLevelItems = new List<DropdownLevelItem>
            {
                new DropdownLevelItem
                {
                    LevelId = ElementId.InvalidElementId,
                    DisplayText = "AUTO — each source level"
                }
            };
            baseLevelItems.AddRange(levelItems);
            SourceBaseLevelComboBox.ItemsSource = baseLevelItems;
            int defaultBaseLevelIndex = 0;
            Level activePlanLevel = document.ActiveView?.GenLevel;
            if (activePlanLevel != null)
            {
                int matchedIndex = baseLevelItems.FindIndex(item =>
                    item.LevelId != null && item.LevelId.Equals(activePlanLevel.Id));
                if (matchedIndex > 0)
                    defaultBaseLevelIndex = matchedIndex;
            }
            SourceBaseLevelComboBox.SelectedIndex = defaultBaseLevelIndex;

            var revisionItems = new List<AssemblyRevisionOption>
            {
                new AssemblyRevisionOption
                {
                    RevisionId = null,
                    Label = "NO REVISION"
                }
            };
            if (revisions != null)
                revisionItems.AddRange(revisions);
            RevisionComboBox.ItemsSource = revisionItems;
            RevisionComboBox.SelectedIndex = 0;

            foreach (AssemblyTypeGroupCandidate candidate in this.candidates)
            {
                rows.Add(new GroupGridRow
                {
                    SourceTypeId = candidate.SourceTypeId,
                    SourceName = candidate.SourceName,
                    Quantity = candidate.Quantity,
                    SourceLevel = string.IsNullOrWhiteSpace(candidate.SourceLevelLabel)
                        ? "UNAVAILABLE"
                        : candidate.SourceLevelLabel,
                    IsBlocked = candidate.IsBlocked,
                    BlockedReason = candidate.BlockedReason
                });
            }

            GroupsDataGrid.ItemsSource = rows;
            suppressRefresh = false;

            RefreshPreview();
        }

        private void OnInputChanged(object sender, EventArgs e)
        {
            RefreshPreview();
        }

        private void OnRowCheckChanged(object sender, RoutedEventArgs e)
        {
            RefreshPreview();
        }

        private void OnSelectAllClick(object sender, RoutedEventArgs e)
        {
            suppressRefresh = true;
            foreach (GroupGridRow row in rows)
            {
                if (!row.IsBlocked)
                    row.IsSelected = true;
            }
            suppressRefresh = false;
            RefreshPreview();
        }

        private void OnClearSelectionClick(object sender, RoutedEventArgs e)
        {
            suppressRefresh = true;
            foreach (GroupGridRow row in rows)
                row.IsSelected = false;
            suppressRefresh = false;
            RefreshPreview();
        }

        private void OnRunSelectedClick(object sender, RoutedEventArgs e)
        {
            RefreshPreview();
            if (lastPreview == null || !lastPreview.IsValid || lastPreview.PlannedGroups.Count == 0)
            {
                AppDialog.Warn(Title, StatusTextBlock.Text);
                return;
            }

            var destItem = DestinationLevelComboBox.SelectedItem as DropdownLevelItem;
            var baseItem = SourceBaseLevelComboBox.SelectedItem as DropdownLevelItem;
            var revItem = RevisionComboBox.SelectedItem as AssemblyRevisionOption;
            long startingNumber;
            if (!long.TryParse(StartingNumberTextBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out startingNumber) ||
                startingNumber < 0)
            {
                AppDialog.Warn(Title, "Starting target number must be a non-negative integer.");
                return;
            }

            try
            {
                ElementId baseLevelId = baseItem != null && !RevitApiCompatibility.IsInvalidElementId(baseItem.LevelId)
                    ? baseItem.LevelId
                    : ElementId.InvalidElementId;

                ConfirmedPlan = AssemblyGroupPlanningService.CreateConfirmedPlan(
                    document,
                    lastPreview.PlannedGroups,
                    destItem.LevelId,
                    baseLevelId,
                    startingNumber,
                    FindTextBox.Text,
                    ReplaceWithTextBox.Text,
                    revItem?.RevisionId);

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                AppDialog.Warn(Title, ex.Message);
            }
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void RefreshPreview()
        {
            if (suppressRefresh ||
                RunSelectedButton == null ||
                StatusTextBlock == null ||
                DestinationLevelComboBox == null ||
                SourceBaseLevelComboBox == null)
            {
                return;
            }

            RunSelectedButton.IsEnabled = false;
            RunSelectedButton.Content = "RUN SELECTED";
            lastPreview = null;

            var selectedIds = new HashSet<long>(
                rows.Where(r => !r.IsBlocked && r.IsSelected).Select(r => r.SourceTypeId));

            var destItem = DestinationLevelComboBox.SelectedItem as DropdownLevelItem;
            var baseItem = SourceBaseLevelComboBox.SelectedItem as DropdownLevelItem;

            foreach (GroupGridRow row in rows)
            {
                if (!selectedIds.Contains(row.SourceTypeId))
                {
                    row.ProposedTargetDisplay = row.IsBlocked ? "UNAVAILABLE" : "(check to preview)";
                    row.ProposedForeground = row.IsBlocked ? Brushes.IndianRed : Brushes.DimGray;
                    row.ProposedTooltip = row.BlockedReason;
                }
            }

            if (destItem == null)
            {
                StatusTextBlock.Foreground = Brushes.DarkSlateGray;
                StatusTextBlock.Text = selectedIds.Count == 0
                    ? "Select a destination level and at least one eligible assembly."
                    : "Choose a destination level.";
                return;
            }

            if (selectedIds.Count == 0)
            {
                StatusTextBlock.Foreground = Brushes.DarkSlateGray;
                StatusTextBlock.Text = "Select one or more assembly groups to preview target names.";
                return;
            }

            long startingNumber;
            if (!long.TryParse(StartingNumberTextBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out startingNumber) ||
                startingNumber < 0)
            {
                StatusTextBlock.Foreground = Brushes.Firebrick;
                StatusTextBlock.Text = "REVIEW REQUIRED: Starting target number must be a non-negative integer.";
                MarkSelectedRowsInvalid("<invalid number>");
                return;
            }

            ElementId baseLevelId = baseItem != null && !RevitApiCompatibility.IsInvalidElementId(baseItem.LevelId)
                ? baseItem.LevelId
                : ElementId.InvalidElementId;

            AssemblyGroupPreviewSummary preview = AssemblyGroupPlanningService.BuildGroupPreview(
                document,
                candidates,
                selectedIds,
                destItem.LevelId,
                baseLevelId,
                startingNumber,
                FindTextBox.Text,
                ReplaceWithTextBox.Text);

            lastPreview = preview;
            var plannedById = preview.PlannedGroups.ToDictionary(p => p.SourceTypeId);

            foreach (GroupGridRow row in rows)
            {
                if (!selectedIds.Contains(row.SourceTypeId))
                    continue;

                if (plannedById.TryGetValue(row.SourceTypeId, out AssemblyGroupPlanItem plan))
                {
                    if (plan.Occupancy == AssemblyTargetOccupancyKind.SkippedExisting)
                    {
                        row.ProposedTargetDisplay = plan.TargetName + "  [SKIP: EXISTS]";
                        row.ProposedForeground = Brushes.SlateGray;
                        row.ProposedTooltip = plan.OccupancyReason;
                    }
                    else if (plan.Occupancy == AssemblyTargetOccupancyKind.Conflict)
                    {
                        row.ProposedTargetDisplay = plan.TargetName + "  [CONFLICT: DEFER]";
                        row.ProposedForeground = Brushes.DarkOrange;
                        row.ProposedTooltip = plan.OccupancyReason;
                    }
                    else
                    {
                        row.ProposedTargetDisplay = plan.TargetName;
                        row.ProposedForeground = Brushes.Black;
                        row.ProposedTooltip = "Target assembly and sheet number: " + plan.TargetName;
                    }
                }
                else if (!preview.IsValid)
                {
                    row.ProposedTargetDisplay = "<review required>";
                    row.ProposedForeground = Brushes.Firebrick;
                    row.ProposedTooltip = preview.StatusMessage;
                }
            }

            StatusTextBlock.Text = preview.StatusMessage;
            if (preview.IsValid)
            {
                StatusTextBlock.Foreground = Brushes.DarkGreen;
                RunSelectedButton.IsEnabled = preview.PlannedGroups.Count > 0;
                RunSelectedButton.Content = "RUN " + preview.PlannedGroups.Count + " SELECTED";
            }
            else
            {
                StatusTextBlock.Foreground = Brushes.Firebrick;
            }
        }

        private void MarkSelectedRowsInvalid(string label)
        {
            foreach (GroupGridRow row in rows.Where(r => r.IsSelected && !r.IsBlocked))
            {
                row.ProposedTargetDisplay = label;
                row.ProposedForeground = Brushes.Firebrick;
            }
        }
    }
}
