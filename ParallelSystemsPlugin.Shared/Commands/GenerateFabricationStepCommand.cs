using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using ParallelSystemsPlugin.Fabrication;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ParallelSystemPlugin.UI;

namespace ParallelSystemsPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public sealed class GenerateFabricationStepCommand : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            return ExecuteInternal(
                commandData,
                ref message,
                elements,
                FabricationExportMode.Spool);
        }

        internal static Result ExecuteInternal(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements,
            FabricationExportMode exportMode)
        {
            string commandTitle =
                exportMode == FabricationExportMode.Module
                    ? "Module STEP"
                    : "Generate STEP";

            if (!App.IsUserAuthorized)
            {
                AppDialog.Warn(
                    "Access Denied",
                    "Your account is not authorized to use this function.");

                return Result.Cancelled;
            }

#if !REVIT2025_OR_GREATER
            AppDialog.Warn(
                commandTitle,
                "Native STEP export is available only in Revit 2025 or newer.\n\n" +
                "Use the Revit 2025 or Revit 2026 build of this add-in.");

            return Result.Cancelled;
#else
            string temporaryDirectory = null;

            try
            {
                UIApplication uiApp = commandData.Application;
                UIDocument uiDoc = uiApp.ActiveUIDocument;
                Document doc = uiDoc?.Document;

                if (doc == null)
                {
                    AppDialog.Warn(
                        uiApp,
                        commandTitle,
                        "No active Revit project is open.");

                    return Result.Cancelled;
                }

                if (doc.IsFamilyDocument)
                {
                    AppDialog.Warn(
                        uiApp,
                        commandTitle,
                        "This command must be run from a Revit project, not from the Family Editor.");

                    return Result.Cancelled;
                }

                FabricationSelection selection =
                    exportMode == FabricationExportMode.Module
                        ? FabricationStepService
                            .CollectModuleSelection(uiDoc)
                        : FabricationStepService
                            .CollectSelection(uiDoc);

                if (selection == null || selection.SourceElementIds.Count == 0)
                    return Result.Cancelled;

                if (exportMode == FabricationExportMode.Module &&
                    !ConfirmModuleSelection(uiApp, selection))
                {
                    return Result.Cancelled;
                }

                // Keep the original single-file workflow for manual welding
                // selections. Assembly exports and all cutting exports use
                // the shared assembly-folder workflow.
                int exportChoice = 0;
                StepExportConfiguration configuration = null;
                List<ElementId> cuttingIds = new List<ElementId>();
                bool assemblySelected = selection.SelectedAssemblyNames.Count > 0;
                if (exportMode == FabricationExportMode.Spool)
                {
                    cuttingIds = selection.SourceElementIds
                        .Distinct()
                        .Where(id => FabricationStepService.GetCuttingComponentType(
                            doc, doc.GetElement(id)) != null)
                        .OrderBy(id => id.Value)
                        .ToList();

                    configuration = StepExportConfiguration.Show(
                        uiApp, selection.SuggestedFileName, cuttingIds.Count,
                        assemblySelected);

                    if (configuration == null)
                        return Result.Cancelled;

                    exportChoice = configuration.ExportChoice;

                    if (exportChoice != 0 && cuttingIds.Count == 0)
                    {
                        AppDialog.Warn(uiApp, commandTitle,
                            "No eligible rigid pipes or shaped branches were selected. " +
                            "Use Welding STEP only for this selection.");
                        return Result.Cancelled;
                    }
                }

                FabricationPreflightResult preflight =
                    FabricationPreflightService.Check(
                        doc,
                        selection);

                if (!preflight.CanProceed)
                {
                    AppDialog.ShowDetailed(
                        uiApp,
                        commandTitle + " Preflight",
                        commandTitle + " cannot continue.",
                        preflight.BuildBlockingMessage(),
                        preflight.BuildDetails(),
                        MessageDialogIcon.Error);

                    return Result.Cancelled;
                }

                if (preflight.RequiresConfirmation)
                {
                    bool continueExport =
                        AppDialog.ConfirmDetailed(
                            uiApp,
                            commandTitle + " Preflight",
                            "Selected elements are owned by another user.",
                            preflight.BuildWarningMessage(),
                            preflight.BuildDetails(),
                            defaultNo: true);

                    if (!continueExport)
                        return Result.Cancelled;
                }

                IList<FabricationFlangeReferenceMatch> flangeMatches =
                    FabricationStepService.InspectSelectedFlanges(
                        doc,
                        selection);

                if (flangeMatches.Count > 0)
                {
                    int flangeChoice = AppDialog.Choose(
                        uiApp,
                        commandTitle + " - Flange Geometry",
                        flangeMatches.Count == 1
                            ? "A flange was detected. How would you like to generate it?"
                            : flangeMatches.Count.ToString() +
                              " flanges were detected. How would you like to generate them?",
                        BuildFlangeChoiceMessage(flangeMatches),
                        new[]
                        {
                            "Original model geometry - export each flange exactly as modelled, with no flange alterations",
                            "Atlas Steels configuration - rebuild each supported flange from its matched Atlas dimensions"
                        },
                        defaultOptionIndex: 0);

                    if (flangeChoice < 0)
                        return Result.Cancelled;

                    if (flangeChoice == 1)
                    {
                        List<FabricationFlangeReferenceMatch> unresolved =
                            flangeMatches
                                .Where(x => !x.IsMatched)
                                .ToList();

                        if (unresolved.Count > 0)
                        {
                            AppDialog.ShowDetailed(
                                uiApp,
                                commandTitle + " - Atlas Flange Configuration",
                                "Atlas-configured STEP generation cannot continue.",
                                "Every selected flange must resolve to exactly one Atlas table row from its name and physical connector nominal diameter.",
                                string.Join(
                                    Environment.NewLine,
                                    unresolved.Select(x =>
                                        x.ElementName + ": " + x.Error)),
                                MessageDialogIcon.Error);

                            return Result.Cancelled;
                        }

                        selection.FlangeGeometryMode =
                            FabricationFlangeGeometryMode.AtlasConfiguration;

                    }
                    else
                    {
                        selection.FlangeGeometryMode =
                            FabricationFlangeGeometryMode.OriginalModel;
                    }
                }

                // Generate and validate privately first. The user is not asked
                // for a destination, and no final STEP file is created, until
                // the complete fabrication generation succeeds without a
                // blocking issue.
                temporaryDirectory = CreateTemporaryDirectory();

                if (exportMode == FabricationExportMode.Spool &&
                    (assemblySelected || exportChoice != 0))
                {
                    return GenerateStepSet(uiApp, doc, selection, cuttingIds,
                        configuration, temporaryDirectory, commandTitle);
                }

                string temporaryStepPath = Path.Combine(
                    temporaryDirectory,
                    BuildTemporaryFileName(selection.SuggestedFileName));

                FabricationStepResult result =
                    FabricationStepService.Generate(
                        uiApp,
                        selection,
                        temporaryStepPath);

                if (!result.Succeeded)
                {
                    // The complete blocking report is shown directly to the
                    // user before any Save dialog is opened.
                    result.StepFilePath = null;

                    AppDialog.ShowDetailed(
                        uiApp,
                        commandTitle,
                        "The " + commandTitle + " was not generated.",
                        result.BuildUserMessage(),
                        result.BuildDetailedMessage(),
                        MessageDialogIcon.Error);

                    return Result.Failed;
                }

                if (string.IsNullOrWhiteSpace(result.StepFilePath) ||
                    !File.Exists(result.StepFilePath) ||
                    new FileInfo(result.StepFilePath).Length == 0)
                {
                    result.Issues.Add(new FabricationIssue
                    {
                        Severity = FabricationIssueSeverity.Blocking,
                        Message =
                            "Fabrication generation completed, but the temporary " +
                            "STEP file is missing or empty. Nothing was saved."
                    });

                    result.Succeeded = false;
                    result.StepFilePath = null;

                    AppDialog.ShowDetailed(
                        uiApp,
                        commandTitle,
                        "The " + commandTitle + " was not generated.",
                        result.BuildUserMessage(),
                        result.BuildDetailedMessage(),
                        MessageDialogIcon.Error);

                    return Result.Failed;
                }

                // Only now, after generation and blocking validation succeeded,
                // ask the user where the verified STEP file should be saved.
                SaveFileDialog dialog = new SaveFileDialog
                {
                    Title = "Save " + commandTitle,
                    Filter = "STEP file (*.step)|*.step",
                    DefaultExt = ".step",
                    AddExtension = true,
                    OverwritePrompt = true,
                    FileName = selection.SuggestedFileName + ".step"
                };

                bool? accepted = dialog.ShowDialog();
                if (accepted != true)
                    return Result.Cancelled;

                string outputPath = EnsureStepExtension(dialog.FileName);
                string outputDirectory = Path.GetDirectoryName(outputPath);

                if (string.IsNullOrWhiteSpace(outputDirectory) ||
                    !Directory.Exists(outputDirectory))
                {
                    AppDialog.Warn(
                        uiApp,
                        commandTitle,
                        "The selected output folder does not exist. Nothing was saved.");

                    return Result.Cancelled;
                }

                try
                {
                    CommitVerifiedFile(
                        result.StepFilePath,
                        outputPath,
                        requireNonEmpty: true);
                }
                catch (Exception ex)
                {
                    result.Issues.Add(new FabricationIssue
                    {
                        Severity = FabricationIssueSeverity.Blocking,
                        Message =
                            "The STEP geometry was generated successfully, but " +
                            "the verified file could not be saved to the selected " +
                            "destination: " + ex.Message
                    });

                    result.Succeeded = false;
                    result.StepFilePath = null;

                    AppDialog.ShowDetailed(
                        uiApp,
                        commandTitle,
                        "The " + commandTitle + " was not saved.",
                        result.BuildUserMessage(),
                        result.BuildDetailedMessage(),
                        MessageDialogIcon.Error);

                    return Result.Failed;
                }

                result.StepFilePath = outputPath;
                result.Succeeded = true;

                try
                {
                    FabricationProcessedRegistry.MarkProcessed(
                        doc,
                        selection.SourceElementIds);
                }
                catch (Exception ex)
                {
                    result.Issues.Add(new FabricationIssue
                    {
                        Severity = FabricationIssueSeverity.Warning,
                        Message =
                            "The STEP file was saved successfully, but the " +
                            "local fabrication-ready status could not be " +
                            "updated: " + ex.Message
                    });
                }

                AppDialog.ShowDetailed(
                    uiApp,
                    commandTitle,
                    commandTitle + " generated successfully.",
                    result.BuildUserMessage(),
                    result.BuildDetailedMessage(),
                    MessageDialogIcon.Success);

                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.ToString();

                AppDialog.Error(
                    commandData.Application,
                    commandTitle + " Error",
                    "An unexpected error occurred.\n\n" + ex.Message);

                return Result.Failed;
            }
            finally
            {
                TryDeleteDirectory(temporaryDirectory);
            }
#endif
        }

        private static string BuildFlangeChoiceMessage(
            IEnumerable<FabricationFlangeReferenceMatch> matches)
        {
            List<string> lines = (matches ??
                    Enumerable.Empty<FabricationFlangeReferenceMatch>())
                .GroupBy(x => new
                {
                    x.ElementName,
                    x.NominalDiameterMm,
                    x.ReferenceTable,
                    x.IsMatched,
                    x.Error
                })
                .Select(group =>
                    group.Count().ToString() + " x " +
                    group.Key.ElementName +
                    (group.Key.NominalDiameterMm > 0
                        ? " - DN " + group.Key.NominalDiameterMm.ToString()
                        : " - DN unresolved") +
                    (group.Key.IsMatched
                        ? " - " + group.Key.ReferenceTable
                        : " - Atlas match unavailable: " +
                          group.Key.Error))
                .ToList();

            return string.Join(Environment.NewLine, lines);
        }

#if REVIT2025_OR_GREATER
        // Visual-only fit-up references are a separate, optional post-export pass.
        // The existing solid export remains authoritative.
        private sealed class StepExportConfiguration
        {
            public int ExportChoice { get; private set; }
            public bool IncludeMarks { get; private set; }
            public int MarkCount { get; private set; }
            public double MarkLengthMm { get; private set; }

            public static StepExportConfiguration Show(
                UIApplication uiApp, string selectionName, int cuttingCount,
                bool assemblySelected)
            {
                var result = new StepExportConfiguration();
                var window = new System.Windows.Window
                {
                    Title = "GENERATE STEP",
                    Width = 540,
                    SizeToContent = System.Windows.SizeToContent.Height,
                    ResizeMode = System.Windows.ResizeMode.NoResize,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
                    ShowInTaskbar = false,
                    FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                    FontSize = 14,
                    Icon = AppDialog.LoadWindowIcon()
                };
                if (uiApp != null && uiApp.MainWindowHandle != IntPtr.Zero)
                    new System.Windows.Interop.WindowInteropHelper(window).Owner = uiApp.MainWindowHandle;

                var panel = new System.Windows.Controls.StackPanel
                {
                    Margin = new System.Windows.Thickness(20)
                };
                window.Content = panel;
                panel.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = "Selection: " + selectionName + "\nEligible cutting components: " + cuttingCount,
                    TextWrapping = System.Windows.TextWrapping.Wrap,
                    Margin = new System.Windows.Thickness(0, 0, 0, 12)
                });

                var output = new System.Windows.Controls.StackPanel();
                var welding = MakeRadio("Welding STEP file only", "OutputType");
                var cutting = MakeRadio("Cutting STEP files only", "OutputType");
                var both = MakeRadio("Welding + Cutting STEP files", "OutputType");
                output.Children.Add(welding);
                output.Children.Add(cutting);
                output.Children.Add(both);
                panel.Children.Add(MakeGroup("STEP Output Type", output));
                cutting.IsEnabled = both.IsEnabled = cuttingCount > 0;

                var options = new System.Windows.Controls.StackPanel();
                var include = new System.Windows.Controls.CheckBox
                {
                    Content = "Include Fit-Up Match Marks",
                    IsChecked = true,
                    Margin = new System.Windows.Thickness(0, 0, 0, 8)
                };
                options.Children.Add(include);
                var markPanel = new System.Windows.Controls.StackPanel();
                markPanel.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = "Reference marks per connection:"
                });
                var two = MakeRadio("2 marks", "ReferenceCount");
                var four = MakeRadio("4 marks", "ReferenceCount");
                four.IsChecked = true;
                markPanel.Children.Add(two);
                markPanel.Children.Add(four);
                markPanel.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = "Marking length (mm):",
                    Margin = new System.Windows.Thickness(0, 8, 0, 4)
                });
                var length = new System.Windows.Controls.TextBox
                {
                    Text = "20",
                    Width = 120,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Left
                };
                markPanel.Children.Add(length);
                options.Children.Add(markPanel);
                panel.Children.Add(MakeGroup("Cutting STEP Options", options));

                var preview = new System.Windows.Controls.TextBlock();
                panel.Children.Add(MakeGroup("Export Preview", preview));
                var validation = new System.Windows.Controls.TextBlock
                {
                    TextWrapping = System.Windows.TextWrapping.Wrap,
                    Margin = new System.Windows.Thickness(0, 4, 0, 8)
                };
                panel.Children.Add(validation);

                var buttons = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Right
                };
                var buttonStyle = MakeDialogButtonStyle();
                var generate = new System.Windows.Controls.Button
                {
                    Content = "Generate STEP", IsDefault = true,
                    Style = buttonStyle,
                    FontWeight = System.Windows.FontWeights.SemiBold,
                    MinWidth = 130, Height = 36,
                    Margin = new System.Windows.Thickness(0, 0, 8, 0)
                };
                var cancel = new System.Windows.Controls.Button
                {
                    Content = "Cancel", IsCancel = true, MinWidth = 96, Height = 36,
                    Style = buttonStyle
                };
                buttons.Children.Add(generate);
                buttons.Children.Add(cancel);
                panel.Children.Add(buttons);

                Func<int> getChoice = () => cutting.IsChecked == true ? 1 :
                    both.IsChecked == true ? 2 : 0;
                Func<bool> isMarking = () => getChoice() != 0 && include.IsChecked == true;
                Func<double?> parseLength = () =>
                {
                    double value;
                    if (!double.TryParse(length.Text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.CurrentCulture, out value) &&
                        !double.TryParse(length.Text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out value))
                        return null;
                    return value > 0 && !double.IsNaN(value) && !double.IsInfinity(value)
                        ? (double?)value : null;
                };

                Action refresh = () =>
                {
                    int choice = getChoice();
                    bool hasCutting = choice != 0 && cuttingCount > 0;
                    include.IsEnabled = hasCutting;
                    markPanel.IsEnabled = hasCutting && include.IsChecked == true;
                    int weldingFiles = choice == 1 ? 0 : 1;
                    int cuttingFiles = hasCutting ? cuttingCount : 0;
                    preview.Text = "Welding STEP files: " + weldingFiles + "\n" +
                        "Cutting STEP files: " + cuttingFiles + "\n" +
                        "Total STEP files: " + (weldingFiles + cuttingFiles);
                    bool valid = !isMarking() || parseLength().HasValue;
                    validation.Text = valid ? "" : "Enter a finite marking length greater than zero.";
                    generate.IsEnabled = valid && (choice == 0 || cuttingCount > 0);
                };

                welding.Checked += (s, e) => refresh();
                cutting.Checked += (s, e) => refresh();
                both.Checked += (s, e) => refresh();
                include.Checked += (s, e) => refresh();
                include.Unchecked += (s, e) => refresh();
                length.TextChanged += (s, e) => refresh();
                generate.Click += (s, e) =>
                {
                    if (isMarking() && !parseLength().HasValue)
                        return;
                    result.ExportChoice = getChoice();
                    result.IncludeMarks = isMarking();
                    result.MarkCount = two.IsChecked == true ? 2 : 4;
                    result.MarkLengthMm = parseLength() ?? 20;
                    window.DialogResult = true;
                };

                if (assemblySelected && cuttingCount > 0)
                    both.IsChecked = true;
                else
                    welding.IsChecked = true;
                refresh();
                return window.ShowDialog() == true ? result : null;
            }

            private static System.Windows.Style MakeDialogButtonStyle()
            {
                // Match the existing MessageDialog SecondaryButton template without
                // changing shared dialogs or creating a second hidden Window.
                return (System.Windows.Style)System.Windows.Markup.XamlReader.Parse(
                    @"<Style xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
       xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
       TargetType=""Button"">
            <Setter Property=""MinWidth"" Value=""100""/>
            <Setter Property=""Height"" Value=""36""/>
            <Setter Property=""Foreground"" Value=""{DynamicResource {x:Static SystemColors.ControlTextBrushKey}}""/>
            <Setter Property=""Background"" Value=""Transparent""/>
            <Setter Property=""FontWeight"" Value=""Normal""/>
            <Setter Property=""BorderBrush"" Value=""{DynamicResource {x:Static SystemColors.ControlDarkBrushKey}}""/>
            <Setter Property=""BorderThickness"" Value=""1.5""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""HorizontalAlignment"" Value=""Right""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""Button"">
                        <Border x:Name=""Border""
                                Background=""{TemplateBinding Background}""
                                BorderBrush=""{TemplateBinding BorderBrush}""
                                BorderThickness=""{TemplateBinding BorderThickness}""
                                CornerRadius=""12""
                                SnapsToDevicePixels=""True"">
                            <ContentPresenter HorizontalAlignment=""Center""
                                              VerticalAlignment=""Center""
                                              Margin=""10,0""
                                              RecognizesAccessKey=""True""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""Border"" Property=""Background"" Value=""#0F000000""/>
                            </Trigger>
                            <Trigger Property=""IsPressed"" Value=""True"">
                                <Setter TargetName=""Border"" Property=""Background"" Value=""#1A000000""/>
                            </Trigger>
                            <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                                <Setter TargetName=""Border"" Property=""BorderBrush""
                                        Value=""{DynamicResource {x:Static SystemColors.HighlightBrushKey}}""/>
                            </Trigger>
                            <Trigger Property=""IsEnabled"" Value=""False"">
                                <Setter TargetName=""Border"" Property=""Opacity"" Value=""0.5""/>
                                <Setter Property=""Cursor"" Value=""Arrow""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>");
            }

            private static System.Windows.Controls.RadioButton MakeRadio(string text, string group)
            {
                return new System.Windows.Controls.RadioButton
                {
                    Content = text,
                    GroupName = group,
                    Margin = new System.Windows.Thickness(0, 4, 0, 4)
                };
            }

            private static System.Windows.Controls.GroupBox MakeGroup(string title, object content)
            {
                return new System.Windows.Controls.GroupBox
                {
                    Header = title,
                    Content = content,
                    Padding = new System.Windows.Thickness(10),
                    Margin = new System.Windows.Thickness(0, 0, 0, 10)
                };
            }
        }

        private sealed class StepSetItem
        {
            public string FileName { get; set; }
            public ElementId CuttingElementId { get; set; }
            public FabricationStepResult Result { get; set; }
            public bool Saved { get; set; }
        }

        private static Result GenerateStepSet(
            UIApplication uiApp,
            Document doc,
            FabricationSelection selection,
            IList<ElementId> cuttingIds,
            StepExportConfiguration configuration,
            string temporaryDirectory,
            string commandTitle)
        {
            int exportChoice = configuration.ExportChoice;
            string baseName = selection.SuggestedFileName.Trim().TrimEnd('.');
            if (string.IsNullOrWhiteSpace(baseName))
                baseName = "Fabrication-Spool";

            var items = new List<StepSetItem>();
            if (exportChoice != 1)
                items.Add(new StepSetItem { FileName = baseName + ".step" });

            if (exportChoice != 0)
            {
                for (int index = 0; index < cuttingIds.Count; index++)
                {
                    ElementId id = cuttingIds[index];
                    string type = FabricationStepService.GetCuttingComponentType(
                        doc, doc.GetElement(id));
                    items.Add(new StepSetItem
                    {
                        FileName = baseName + "-CUT-" +
                            (index + 1).ToString("D3", System.Globalization.CultureInfo.InvariantCulture) +
                            "-" + type + ".step",
                        CuttingElementId = id
                    });
                }
            }

            string destination;
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "Select the parent folder for " + baseName + " STEPFILE";
                dialog.ShowNewFolderButton = true;
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                    return Result.Cancelled;
                destination = Path.Combine(dialog.SelectedPath, baseName + " STEPFILE");
            }

            // Never silently replace an earlier fabrication delivery. Allow
            // non-conflicting modes to be exported into the same folder.
            var conflicts = items.Where(x =>
                File.Exists(Path.Combine(destination, x.FileName)) ||
                Directory.Exists(Path.Combine(destination, x.FileName)))
                .Select(x => x.FileName).ToList();
            if (conflicts.Count > 0 || File.Exists(destination))
            {
                AppDialog.ShowDetailed(uiApp, commandTitle,
                    "Existing output would be overwritten.",
                    "Choose a different parent folder or move the existing files first. Nothing was generated.",
                    string.Join(Environment.NewLine, conflicts), MessageDialogIcon.Warning);
                return Result.Cancelled;
            }

            var details = new StringBuilder();
            bool markingRequested = exportChoice != 0 && configuration.IncludeMarks;
            if (markingRequested)
            {
                details.AppendLine("FIT-UP MATCH MARKS (visual proof of concept only)");
                details.AppendLine("Requested references per connection: " + configuration.MarkCount);
                details.AppendLine("Requested length (mm): " +
                    configuration.MarkLengthMm.ToString("G", System.Globalization.CultureInfo.InvariantCulture));
                details.AppendLine("Original solids are preserved. Not validated for CAM or fabrication.");
                details.AppendLine();
            }

            // When references are requested, stage every solid first. This allows
            // the marking pass to check both components of each selected connection.
            // When disabled, keep the existing generate-and-publish behavior.
            var generatedItems = new List<StepSetItem>();
            foreach (StepSetItem item in items)
            {
                try
                {
                    string temporaryPath = Path.Combine(temporaryDirectory, item.FileName);
                    bool markItem = markingRequested && item.CuttingElementId != null;
                    item.Result = FabricationStepService.Generate(uiApp, selection,
                        temporaryPath, item.CuttingElementId,
                        markItem ? configuration.MarkCount : 0,
                        markItem ? configuration.MarkLengthMm : 0);
                    if (item.Result == null || !item.Result.Succeeded ||
                        string.IsNullOrWhiteSpace(item.Result.StepFilePath) ||
                        !File.Exists(item.Result.StepFilePath) ||
                        new FileInfo(item.Result.StepFilePath).Length == 0)
                    {
                        details.AppendLine("FAILED: " + item.FileName);
                        if (item.CuttingElementId != null)
                            details.AppendLine("Source element ID: " + item.CuttingElementId);
                        details.AppendLine(item.Result?.BuildDetailedMessage() ?? "No verified STEP file was returned.");
                        details.AppendLine();
                        continue;
                    }

                    if (markingRequested)
                        generatedItems.Add(item);
                    else
                        PublishStepSetItem(doc, selection, destination, item, false, details);
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    details.AppendLine("CANCELLED: " + item.FileName + ". Remaining exports were not attempted.");
                    break;
                }
                catch (Exception ex)
                {
                    details.AppendLine("FAILED: " + item.FileName + " - " + ex.Message);
                }
            }

            if (markingRequested)
            {
                // This method only publishes validated copies to the private
                // staging results; a rejected marking pass retains the original
                // unmarked solid files, including any successfully exported set.
                FabricationStepService.ApplyVisualFitUpReferences(generatedItems
                    .Where(x => x.CuttingElementId != null).Select(x => x.Result).ToList());
                foreach (StepSetItem item in generatedItems)
                {
                    try
                    {
                        PublishStepSetItem(doc, selection, destination, item, true, details);
                    }
                    catch (Exception ex)
                    {
                        details.AppendLine("FAILED TO SAVE: " + item.FileName + " - " + ex.Message);
                    }
                }
            }

            int saved = items.Count(x => x.Saved);
            int weldingSaved = items.Count(x => x.Saved && x.CuttingElementId == null);
            int cuttingSaved = items.Count(x => x.Saved && x.CuttingElementId != null);
            int cuttingRequested = items.Count(x => x.CuttingElementId != null);
            int markedFiles = items.Count(x => x.Saved && x.CuttingElementId != null && x.Result.VisualReferenceCount > 0);
            int markedCurves = items.Where(x => x.Saved && x.CuttingElementId != null).Sum(x => x.Result.VisualReferenceCount);
            bool allSaved = saved == items.Count;
            bool marksComplete = markingRequested && cuttingRequested > 0 && cuttingSaved == cuttingRequested &&
                items.Where(x => x.CuttingElementId != null).All(x => x.Saved && x.Result.VisualMarkingComplete);
            string markingSummary = exportChoice == 0
                ? "Not applicable (welding only)"
                : !markingRequested
                    ? "Disabled"
                    : markedCurves + " visual-only curve(s) embedded in " + markedFiles + " / " + cuttingRequested +
                        " cutting file(s). " + (marksComplete ? "Requested plans complete; verify in viewer." : "Some references omitted; see details.");
            if (markingRequested && !allSaved)
                details.AppendLine("WARNING: not every selected file was saved; do not assume a complete paired reference set.");
            AppDialog.ShowDetailed(uiApp, commandTitle,
                allSaved
                    ? (markingRequested
                        ? (marksComplete ? "STEP solids and visual-only references saved. Viewer verification required."
                                         : "STEP solids saved; some requested references were not generated.")
                        : "All requested STEP files were generated.")
                    : "STEP generation did not complete for every requested file.",
                "Welding files saved: " + weldingSaved + "\n" +
                "Cutting files saved: " + cuttingSaved + "\n" +
                "Saved: " + saved + " / " + items.Count + "\n" +
                "Not saved: " + (items.Count - saved) + "\n" +
                "Fit-up match marks: " + markingSummary + "\n\n" + destination,
                details.ToString(),
                allSaved && (!markingRequested || marksComplete) ? MessageDialogIcon.Success : MessageDialogIcon.Warning);

            // Revit can roll back command changes when Failed is returned.
            // Keep an already saved welding inspection model on partial success.
            return saved > 0 ? Result.Succeeded : Result.Failed;
        }

        private static void PublishStepSetItem(Document doc, FabricationSelection selection,
            string destination, StepSetItem item, bool markingRequested, StringBuilder details)
        {
            Directory.CreateDirectory(destination);
            string outputPath = Path.Combine(destination, item.FileName);
            // Stage the copy on the destination volume, then publish without
            // overwrite (including a concurrent collision).
            string pendingPath = Path.Combine(destination, "." + Guid.NewGuid().ToString("N") + ".pending");
            try
            {
                File.Copy(item.Result.StepFilePath, pendingPath, false);
                if (new FileInfo(pendingPath).Length == 0)
                    throw new IOException("The staged STEP file is empty.");
                File.Move(pendingPath, outputPath);
            }
            finally
            {
                TryDeleteFile(pendingPath);
            }

            item.Saved = true;
            item.Result.StepFilePath = outputPath;
            details.AppendLine("SAVED: " + item.FileName);
            if (item.CuttingElementId != null)
                details.AppendLine("Source element ID: " + item.CuttingElementId);
            if (markingRequested && item.CuttingElementId != null)
                details.AppendLine("MARKING: " + (item.Result.VisualMarkingStatus ?? "No verified references."));
            details.AppendLine(item.Result.BuildDetailedMessage());
            details.AppendLine();

            try
            {
                FabricationProcessedRegistry.MarkProcessed(doc,
                    item.CuttingElementId == null
                        ? selection.SourceElementIds
                        : new List<ElementId> { item.CuttingElementId });
            }
            catch (Exception ex)
            {
                details.AppendLine("WARNING: Ready status could not be updated: " + ex.Message);
            }
        }

        private static bool ConfirmModuleSelection(
            UIApplication uiApp,
            FabricationSelection selection)
        {
            if (selection == null)
                return false;

            StringBuilder details = new StringBuilder();
            details.AppendLine("Assemblies:");

            foreach (string assemblyName in
                     selection.SelectedAssemblyNames ??
                     new List<string>())
            {
                details.AppendLine("- " + assemblyName);
            }

            details.AppendLine();
            details.AppendLine(
                "Included piping elements: " +
                selection.PipingElementCount.ToString());
            details.AppendLine(
                "Included support elements: " +
                selection.SupportElementCount.ToString());

            IList<FabricationSelectionExclusion> exclusions =
                selection.Exclusions ??
                new List<FabricationSelectionExclusion>();

            if (exclusions.Count > 0)
            {
                details.AppendLine();
                details.AppendLine("Pre-export omissions:");

                foreach (FabricationSelectionExclusion exclusion in
                         exclusions.Take(100))
                {
                    details.Append("- ");
                    details.Append(
                        string.IsNullOrWhiteSpace(exclusion.ElementName)
                            ? "Element"
                            : exclusion.ElementName);

                    if (exclusion.ElementId != null)
                    {
                        details.Append(" [");
                        details.Append(exclusion.ElementId.ToString());
                        details.Append(']');
                    }

                    details.Append(": ");
                    details.AppendLine(exclusion.Reason ?? string.Empty);
                }
            }

            return AppDialog.ConfirmDetailed(
                uiApp,
                "Module STEP Scope",
                "Review the combined module before export.",
                "The listed spool and support assemblies will be combined. " +
                "Butterfly valves, standalone wood blocks, embedded Wood " +
                "solids, KSH_FM_Clamp_DB upper halves, insulation, and " +
                "connection helpers are omitted.",
                details.ToString().Trim(),
                defaultNo: true);
        }

        private static string CreateTemporaryDirectory()
        {
            string directory = Path.Combine(
                Path.GetTempPath(),
                "ParallelSystems",
                "FabricationStep",
                Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(directory);
            return directory;
        }

        private static string BuildTemporaryFileName(string suggestedFileName)
        {
            string fileName = string.IsNullOrWhiteSpace(suggestedFileName)
                ? "Fabrication-Spool"
                : suggestedFileName.Trim();

            foreach (char invalidCharacter in Path.GetInvalidFileNameChars())
                fileName = fileName.Replace(invalidCharacter, '_');

            fileName = Path.GetFileNameWithoutExtension(fileName);

            if (string.IsNullOrWhiteSpace(fileName))
                fileName = "Fabrication-Spool";

            return fileName + ".step";
        }

        private static string EnsureStepExtension(string path)
        {
            if (string.Equals(
                    Path.GetExtension(path),
                    ".step",
                    StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }

            return Path.ChangeExtension(path, ".step");
        }

        private static void CommitVerifiedFile(
            string sourcePath,
            string destinationPath,
            bool requireNonEmpty)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) ||
                !File.Exists(sourcePath))
            {
                throw new FileNotFoundException(
                    "The verified temporary file does not exist.",
                    sourcePath);
            }

            if (requireNonEmpty && new FileInfo(sourcePath).Length == 0)
            {
                throw new InvalidDataException(
                    "The verified temporary file is empty.");
            }

            string destinationDirectory =
                Path.GetDirectoryName(destinationPath);

            if (string.IsNullOrWhiteSpace(destinationDirectory) ||
                !Directory.Exists(destinationDirectory))
            {
                throw new DirectoryNotFoundException(
                    "The selected destination folder does not exist.");
            }

            string pendingPath = Path.Combine(
                destinationDirectory,
                "." + Path.GetFileName(destinationPath) + "." +
                Guid.NewGuid().ToString("N") + ".pending");

            string backupPath = pendingPath + ".backup";

            try
            {
                File.Copy(sourcePath, pendingPath, true);

                if (!File.Exists(pendingPath) ||
                    (requireNonEmpty && new FileInfo(pendingPath).Length == 0))
                {
                    throw new IOException(
                        "The verified file could not be staged in the selected folder.");
                }

                if (File.Exists(destinationPath))
                {
                    File.Replace(
                        pendingPath,
                        destinationPath,
                        backupPath,
                        true);
                }
                else
                {
                    File.Move(pendingPath, destinationPath);
                }

                if (!File.Exists(destinationPath) ||
                    (requireNonEmpty &&
                     new FileInfo(destinationPath).Length == 0))
                {
                    throw new IOException(
                        "The saved file is missing or empty after the save operation.");
                }
            }
            finally
            {
                TryDeleteFile(pendingPath);
                TryDeleteFile(backupPath);
            }
        }

        private static void TryDeleteFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Cleanup failure must not replace the actual command result.
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, true);
            }
            catch
            {
                // Cleanup failure must not replace the actual command result.
            }
        }
#endif
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class GenerateModuleStepCommand : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            return GenerateFabricationStepCommand.ExecuteInternal(
                commandData,
                ref message,
                elements,
                FabricationExportMode.Module);
        }
    }
}
