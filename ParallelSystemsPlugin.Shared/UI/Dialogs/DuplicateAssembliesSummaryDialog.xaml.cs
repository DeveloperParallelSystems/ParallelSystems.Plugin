using ParallelSystemsPlugin.AssemblyDuplication;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ParallelSystemPlugin.UI
{
    public partial class DuplicateAssembliesSummaryDialog : Window
    {
        private static readonly Brush SuccessBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 128, 72));
        private static readonly Brush WarningBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(188, 97, 12));
        private static readonly Brush ErrorBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(190, 55, 52));
        private static readonly Brush SkippedBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(95, 105, 119));
        private static readonly Brush InkBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(31, 41, 55));
        private static readonly Brush MutedBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(95, 105, 119));

        private readonly AssemblyBatchResult batchResult;

        internal DuplicateAssembliesSummaryDialog(
            IntPtr ownerHandle,
            AssemblyBatchResult batchResult)
        {
            InitializeComponent();
            this.batchResult = batchResult ?? throw new ArgumentNullException(nameof(batchResult));

            Icon = AppDialog.LoadWindowIcon();
            if (ownerHandle != IntPtr.Zero)
                new WindowInteropHelper(this) { Owner = ownerHandle };

            Populate();
        }

        private void Populate()
        {
            List<AssemblyBatchGroupResult> successGroups = batchResult.GroupResults
                .Where(g => g.Category == AssemblyGroupRunCategory.Success)
                .ToList();
            List<AssemblyBatchGroupResult> warningGroups = batchResult.GroupResults
                .Where(g => g.Category == AssemblyGroupRunCategory.Warning)
                .ToList();
            List<AssemblyBatchGroupResult> errorGroups = batchResult.GroupResults
                .Where(g => g.Category == AssemblyGroupRunCategory.Error)
                .ToList();
            List<AssemblyBatchGroupResult> skippedGroups = batchResult.GroupResults
                .Where(g => g.Category == AssemblyGroupRunCategory.Skipped)
                .ToList();

            int totalGroups = batchResult.GroupResults.Count;
            int totalCommitted = batchResult.GroupResults.Sum(g => g.CommittedPhysicalQuantity);
            int totalRequested = batchResult.GroupResults.Sum(g => g.ExpectedPhysicalQuantity);
            int totalSeconds = (int)Math.Round(batchResult.Elapsed.TotalSeconds);
            int mins = totalSeconds / 60;
            int secs = totalSeconds % 60;

            SubtitleTextBlock.Text = string.Format(
                "{0} groups  |  {1} / {2} physical copies retained  |  Elapsed {3}m {4:00}s",
                totalGroups,
                totalCommitted,
                totalRequested,
                mins,
                secs);

            SuccessCountText.Text = successGroups.Count.ToString();
            WarningCountText.Text = warningGroups.Count.ToString();
            ErrorCountText.Text = errorGroups.Count.ToString();
            SkippedCountText.Text = skippedGroups.Count.ToString();

            SuccessTabItem.Header = "Success (" + successGroups.Count + ")";
            WarningTabItem.Header = "Warnings (" + warningGroups.Count + ")";
            ErrorTabItem.Header = "Errors (" + errorGroups.Count + ")";
            SkippedTabItem.Header = "Skipped (" + skippedGroups.Count + ")";

            PopulateTab(SuccessCardsPanel, successGroups, AssemblyGroupRunCategory.Success, "No success items in this run.");
            PopulateTab(WarningCardsPanel, warningGroups, AssemblyGroupRunCategory.Warning, "No warnings in this run.");
            PopulateTab(ErrorCardsPanel, errorGroups, AssemblyGroupRunCategory.Error, "No errors in this run.");
            PopulateTab(SkippedCardsPanel, skippedGroups, AssemblyGroupRunCategory.Skipped, "No skipped items in this run.");

            if (errorGroups.Count > 0)
                CategoryTabControl.SelectedIndex = 2;
            else if (warningGroups.Count > 0)
                CategoryTabControl.SelectedIndex = 1;
            else if (successGroups.Count > 0)
                CategoryTabControl.SelectedIndex = 0;
            else if (skippedGroups.Count > 0)
                CategoryTabControl.SelectedIndex = 3;
        }

        private static void PopulateTab(
            StackPanel panel,
            IReadOnlyList<AssemblyBatchGroupResult> groups,
            AssemblyGroupRunCategory category,
            string emptyMessage)
        {
            panel.Children.Clear();
            if (groups.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = emptyMessage,
                    FontSize = 13,
                    Foreground = MutedBrush,
                    Margin = new Thickness(6, 10, 6, 10)
                });
                return;
            }

            foreach (AssemblyBatchGroupResult group in groups)
                panel.Children.Add(BuildCard(group, category));
        }

        private static Border BuildCard(AssemblyBatchGroupResult group, AssemblyGroupRunCategory category)
        {
            Brush accent = category == AssemblyGroupRunCategory.Success ? SuccessBrush
                : category == AssemblyGroupRunCategory.Warning ? WarningBrush
                : category == AssemblyGroupRunCategory.Error ? ErrorBrush
                : SkippedBrush;

            var card = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(209, 213, 219)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 12)
            };

            var outerGrid = new Grid();
            outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var stripe = new Border { Background = accent };
            Grid.SetColumn(stripe, 0);
            outerGrid.Children.Add(stripe);

            var content = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
            Grid.SetColumn(content, 1);
            outerGrid.Children.Add(content);

            string headline;
            if (category == AssemblyGroupRunCategory.Success)
                headline = string.Format("SUCCESS  |  {0} / {1} physical instances retained", group.CommittedPhysicalQuantity, group.ExpectedPhysicalQuantity);
            else if (category == AssemblyGroupRunCategory.Warning)
                headline = string.Format("WARNING - REVIEW REQUIRED  |  {0} / {1} physical instances retained", group.CommittedPhysicalQuantity, group.ExpectedPhysicalQuantity);
            else if (category == AssemblyGroupRunCategory.Skipped)
                headline = "SKIPPED - EXISTING TARGET UNCHANGED  |  no new copies";
            else
                headline = string.Format("ERROR - NOT RETAINED  |  {0} / {1} physical instances retained", group.CommittedPhysicalQuantity, group.ExpectedPhysicalQuantity);

            content.Children.Add(new TextBlock
            {
                Text = headline,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = accent,
                Margin = new Thickness(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap
            });

            content.Children.Add(new TextBlock { Text = "ORIGINAL ASSEMBLY", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = MutedBrush });
            content.Children.Add(new TextBlock { Text = group.SourceName ?? string.Empty, FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = InkBrush, Margin = new Thickness(0, 1, 0, 8), TextWrapping = TextWrapping.Wrap });

            string targetLabel = category == AssemblyGroupRunCategory.Skipped
                ? "EXISTING TARGET - NOT MODIFIED"
                : category == AssemblyGroupRunCategory.Error
                    ? "ATTEMPTED NEW ASSEMBLY"
                    : "CREATED NEW ASSEMBLY";
            content.Children.Add(new TextBlock { Text = targetLabel, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = MutedBrush });
            content.Children.Add(new TextBlock { Text = group.TargetName ?? string.Empty, FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = InkBrush, Margin = new Thickness(0, 1, 0, 8), TextWrapping = TextWrapping.Wrap });

            if (category == AssemblyGroupRunCategory.Success)
            {
                content.Children.Add(new TextBlock
                {
                    Text = "The assembly and required sheet passed automated validation.",
                    FontSize = 12,
                    Foreground = MutedBrush,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else if (category == AssemblyGroupRunCategory.Skipped)
            {
                string skipNote = group.Reasons.Count > 0
                    ? string.Join(Environment.NewLine, group.Reasons)
                    : "Matching native assembly identity already occupies this target number. No new copy was attempted.";
                content.Children.Add(new TextBlock
                {
                    Text = skipNote,
                    FontSize = 12,
                    Foreground = MutedBrush,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else if (category == AssemblyGroupRunCategory.Warning)
            {
                if (group.Repairs.Count == 0 && group.Reasons.Count == 0)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = "Partial retention or sheet warning. Review the technical report for details.",
                        FontSize = 12,
                        Foreground = WarningBrush,
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                for (int i = 0; i < group.Repairs.Count; i++)
                {
                    AssemblyDocumentationRepairItem repair = group.Repairs[i];
                    content.Children.Add(new TextBlock
                    {
                        Text = string.Format("REPAIR {0}  |  {1}  |  Source element {2}", i + 1, repair.ViewName, repair.SourceElementId),
                        FontSize = 12,
                        FontWeight = FontWeights.Bold,
                        Foreground = WarningBrush,
                        Margin = new Thickness(0, 4, 0, 2),
                        TextWrapping = TextWrapping.Wrap
                    });
                    content.Children.Add(new TextBlock
                    {
                        Text = repair.Action ?? string.Empty,
                        FontSize = 12,
                        Foreground = InkBrush,
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                foreach (string reason in group.Reasons)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = reason,
                        FontSize = 12,
                        Foreground = InkBrush,
                        Margin = new Thickness(0, 4, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            }
            else
            {
                content.Children.Add(new TextBlock
                {
                    Text = "WHY IT WAS NOT RETAINED",
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = ErrorBrush,
                    Margin = new Thickness(0, 0, 0, 2)
                });
                foreach (string reason in group.Reasons)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = reason,
                        FontSize = 12,
                        Foreground = InkBrush,
                        Margin = new Thickness(0, 2, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            }

            card.Child = outerGrid;
            return card;
        }

        private void OnExportLogsClick(object sender, RoutedEventArgs e)
        {
            using (var folderDialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                folderDialog.Description = "Select where to save this run's diagnostic log ZIP.";
                if (folderDialog.ShowDialog() == System.Windows.Forms.DialogResult.OK &&
                    !string.IsNullOrWhiteSpace(folderDialog.SelectedPath))
                {
                    try
                    {
                        string savedZip = AssemblyBatchDuplicationService.ExportLogsArchive(
                            batchResult,
                            folderDialog.SelectedPath);
                        AppDialog.Info("Log Export Complete", "Log archive exported to:" + Environment.NewLine + savedZip);
                    }
                    catch (Exception ex)
                    {
                        AppDialog.Warn("Log Export Error", "Export failed; original logs were not changed." + Environment.NewLine + ex.Message);
                    }
                }
            }
        }

        private void OnTechnicalDetailsClick(object sender, RoutedEventArgs e)
        {
            string reportContent = string.Empty;
            if (!string.IsNullOrWhiteSpace(batchResult.ReportPath) && File.Exists(batchResult.ReportPath))
            {
                try
                {
                    reportContent = Environment.NewLine + Environment.NewLine + File.ReadAllText(batchResult.ReportPath);
                }
                catch { }
            }

            string text = AssemblyBatchDuplicationService.BuildGroupSummaryText(batchResult) + reportContent;

            var detailWindow = new Window
            {
                Title = "Run Details — Duplicate Assemblies",
                Width = 860,
                Height = 600,
                MinWidth = 620,
                MinHeight = 400,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Icon = Icon,
                Content = new TextBox
                {
                    Text = text,
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    FontFamily = new FontFamily("Consolas, Segoe UI"),
                    FontSize = 12,
                    Padding = new Thickness(12),
                    BorderThickness = new Thickness(0)
                }
            };
            detailWindow.ShowDialog();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
