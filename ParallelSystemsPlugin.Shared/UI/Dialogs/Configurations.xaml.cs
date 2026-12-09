using RevitDoc =  Autodesk.Revit.DB.Document;
using RevitBuiltInParameter = Autodesk.Revit.DB.BuiltInParameter;
using RevitProjectInfo = Autodesk.Revit.DB.ProjectInfo;
using RevitParameter = Autodesk.Revit.DB.Parameter;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using ParallelSystemPlugin.UI;          // AppDialog
using ParallelSystemsPlugin.Helpers;
using ParallelSystemsPlugin.Models;
using ParallelSystemsPlugin.Models.Configs;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;

namespace ParallelSystemsPlugin.UI.Dialogs
{
    /// <summary>
    /// Interaction logic for Configurations.xaml
    /// </summary>
    public partial class Configurations : Window
    {
        #region Properties / Fields

        public ObservableCollection<EndPrep> PipeEndPreps { get; set; }
        public ObservableCollection<IgnoreComponent> PipeIgnoreComponents { get; set; }

        public ObservableCollection<EndPrep> FittingsEndPreps { get; set; }
        public ObservableCollection<IgnoreComponent> FittingsIgnoredComponents { get; set; }

        public ObservableCollection<AllowedMapFittingsElement> AllowedMappingElements { get; set; }
        public ObservableCollection<ElementsWeight> ElementsWeight { get; set; }
        public ObservableCollection<SystemAbbreviation> SystemAbbreviations { get; set; }
        public ObservableCollection<EndPrepFilterConfig> EndPrepFilters { get; set; }

        public List<double> AllowedAngles { get; private set; }
        public double Tolerance { get; private set; }

        private IReadOnlyList<AtlasFlangeReferenceRow>
            _fabricationReferenceRows =
                new List<AtlasFlangeReferenceRow>();

        private string _companyLogoPath = "";
        private string _clientLogoPath = "";

        // Remember owner handle so AppDialog can be modal to Revit
        private IntPtr _ownerHwnd = default(IntPtr);
        private RevitDoc _doc;
        private int? _updateYear;
        private readonly System.Windows.Threading.DispatcherTimer _updateTimer =
            new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        public bool UpdateRequested { get; private set; }

        #endregion

        #region Constructors

        public Configurations(RevitDoc doc, int? revitYear = null)
        {
            InitializeComponent();
            Icon = AppDialog.LoadWindowIcon();
            _doc = doc;
            _updateYear = revitYear ?? (doc == null ? (int?)null : int.Parse(doc.Application.VersionNumber));
            InitializeUpdates();
            LoadConfigurationData(Configs.AppConfig.CurrentConfig);

            if (string.IsNullOrWhiteSpace(ProcJobNumberTextBox.Text) &&
                string.IsNullOrWhiteSpace(ProcJobNameTextBox.Text))
            {
                AutoDetectProjectDetails();
            }

            InitializeFabricationConfigurations();
        }

        #endregion

        private void InitializeUpdates()
        {
            var assembly = typeof(App).Assembly;
            var info = Attribute.GetCustomAttribute(assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))
                as System.Reflection.AssemblyInformationalVersionAttribute;
            var version = (info?.InformationalVersion ?? assembly.GetName().Version?.ToString() ?? "0.0.0").Split('+')[0];
            if (version.Split('.').Length == 4 && version.EndsWith(".0", StringComparison.Ordinal))
                version = version.Substring(0, version.Length - 2);
            CurrentPluginVersion.Text = "Current v" + version;
            UpdatesTab.IsEnabled = _updateYear.HasValue;
            _updateTimer.Tick += (sender, args) => RefreshUpdates();
            Loaded += (sender, args) => { RefreshUpdates(); _updateTimer.Start(); };
            Closed += (sender, args) => _updateTimer.Stop();
        }

        private void RefreshUpdates()
        {
            if (!_updateYear.HasValue) return;
            PluginUpdateStatus.Text = ParallelSystems.ProductSupport.ProductLifecycle.UpdateLabel("plugin", _updateYear);
            var action = ParallelSystems.ProductSupport.ProductLifecycle.UpdateActionLabel("plugin", _updateYear);
            PluginUpdateAction.Content = string.IsNullOrEmpty(action) ? "No update available" : action;
            PluginUpdateAction.IsEnabled = !string.IsNullOrEmpty(action);
        }

        private void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ParallelSystems.ProductSupport.ProductLifecycle.CheckForUpdates("plugin", _updateYear);
                PluginUpdateStatus.Text = "Checking for updates…";
            }
            catch (Exception ex)
            {
                PluginUpdateStatus.Text = "The update check could not start. " + ex.Message;
            }
        }

        private void UpdateAction_Click(object sender, RoutedEventArgs e)
        {
            UpdateRequested = true;
            Close();
        }

        private static string GetProjectInfoValue(RevitDoc doc, RevitBuiltInParameter builtInParameter, params string[] fallbackParamNames)
        {
            if (doc == null || doc.ProjectInformation == null)
                return "";

            RevitProjectInfo pi = doc.ProjectInformation;

            RevitParameter p = pi.get_Parameter(builtInParameter);
            string value = p == null ? "" : (p.AsString() ?? p.AsValueString() ?? "");

            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();

            foreach (string name in fallbackParamNames ?? new string[0])
            {
                if (string.IsNullOrWhiteSpace(name)) continue;

                RevitParameter fallback = pi.LookupParameter(name);
                string fallbackValue = fallback == null ? "" : (fallback.AsString() ?? fallback.AsValueString() ?? "");

                if (!string.IsNullOrWhiteSpace(fallbackValue))
                    return fallbackValue.Trim();
            }

            return "";
        }

        private static string GetProjectNumber(RevitDoc doc)
        {
            return GetProjectInfoValue(
                doc,
                RevitBuiltInParameter.PROJECT_NUMBER,
                "Project Number",
                "Project No",
                "Job Number",
                "Job No");
        }

        private static string GetProjectName(RevitDoc doc)
        {
            return GetProjectInfoValue(
                doc,
                RevitBuiltInParameter.PROJECT_NAME,
                "Project Name",
                "Job Name");
        }
        #region Public

        public void ShowModal(IntPtr owner)
        {
            _ownerHwnd = owner;
            try { new WindowInteropHelper(this) { Owner = owner }; } catch { }
            ShowDialog();
        }

        #endregion

        #region Load/Refresh UI

        private void LoadConfigurationData(ApplicationConfig config)
        {
            // ===== Pipe End Prep =====
            PipeEndPreps = CopyEndPrepRules(config.PipeEndPreps);
            PipeEndPrepGrid.ItemsSource = PipeEndPreps;

            PipeIgnoreComponents = CopyIgnoreRules(config.PipeIgnoreComponents);
            PipeIgnoreComponentsGrid.ItemsSource = PipeIgnoreComponents;

            PipeEnd1TextBox.Text = config.PipeMapParameters?.End1 ?? "";
            PipeEnd2TextBox.Text = config.PipeMapParameters?.End2 ?? "";
            PipeEndPrepTextBox.Text = config.PipeMapParameters?.EndPrep ?? "";
            PipeHeaderNDTextBox.Text = config.PipeMapParameters?.HeaderND ?? "";

            PipeUnconnectedTextBox.Text = config.PipeMapParameters?.Unconnected ?? "";
            PipeEnableUnconnectedMappingCheckbox.IsChecked = config.PipeMapParameters?.EnableMapping ?? false;

            var autoConnect = config.AutoConnectEndPrep ?? new AutoConnectEndPrepConfig();
            AutoConnectEndPrepCheckBox.IsChecked = autoConnect.Enabled;
            AutoConnectEndPrepThresholdTextBox.Text = autoConnect.ThresholdMillimetres.ToString(CultureInfo.CurrentCulture);

            // Changed by Jhay: both DN bands are always populated, including
            // when an older configuration file has no band properties.
            FabricationConfig fabrication =
                config.Fabrication ?? new FabricationConfig();
            SlipOnSetbackDn125AndBelowTextBox.Text =
                fabrication
                    .SlipOnPipeFaceSetbackDn125AndBelowMillimetres
                    .ToString("0.###", CultureInfo.InvariantCulture);
            SlipOnSetbackDn150AndAboveTextBox.Text =
                fabrication
                    .SlipOnPipeFaceSetbackDn150AndAboveMillimetres
                    .ToString("0.###", CultureInfo.InvariantCulture);

            // ===== Fittings End Prep =====
            EnableLegacyFittingsEndPrepCheckBox.IsChecked = config.EnableLegacyFittingsEndPrep;
            FittingsEndPreps = CopyEndPrepRules(config.FittingsEndPreps);
            FittingsEndPrepGrid.ItemsSource = FittingsEndPreps;

            FittingsIgnoredComponents = CopyIgnoreRules(config.FittingsIgnoreComponents);
            FittingsIgnoredComponentsGrid.ItemsSource = FittingsIgnoredComponents;

            FittingsEnd1TextBox.Text = config.FittingsMapParameters?.End1 ?? "";
            FittingsEnd2TextBox.Text = config.FittingsMapParameters?.End2 ?? "";
            FittingsEndPrepTextBox.Text = config.FittingsMapParameters?.EndPrep ?? "";
            FittingsHeaderNDTextBox.Text = config.FittingsMapParameters?.HeaderND ?? "";

            FittingsUnconnectedTextBox.Text = config.FittingsMapParameters?.Unconnected ?? "";
            FittingsEnableUnconnectedMappingCheckbox.IsChecked = config.FittingsMapParameters?.EnableMapping ?? false;

            AllowedMappingElements = new ObservableCollection<AllowedMapFittingsElement>(
                (config.AllowedMapFittingsElements ?? Enumerable.Empty<AllowedMapFittingsElement>())
                    .Where(rule => rule != null)
                    .Select(rule => new AllowedMapFittingsElement { NameContains = rule.NameContains }));
            AllowdMapFittingsElementsGrid.ItemsSource = AllowedMappingElements;

            // ===== Pipe Weight =====
            DryParameterTextBox.Text = config.PipeWeightMapParameters?.DryWeight ?? "";
            WetParameterTextBox.Text = config.PipeWeightMapParameters?.WetWeight ?? "";
            CladdingWeightTextBox.Text = config.PipeWeightMapParameters?.CladdingWeight ?? "";
            InsulationWeightTextBox.Text = config.PipeWeightMapParameters?.InsulationWeight ?? "";
            FluidWeightTextBox.Text = config.PipeWeightMapParameters?.FluidWeight ?? "";
            TotalWeightTextBox.Text = config.PipeWeightMapParameters?.TotalWeight ?? "";
            ComputedOverallSizeTextBox.Text = config.PipeWeightMapParameters?.ComputedOverallSize ?? "";
            PipeWeightNumberDecimalsTextBox.Text = (config.PipeWeightMapParameters?.NumOfDecimals ?? 0).ToString(CultureInfo.InvariantCulture);

            PipeWeightCladdingThicknessTextBox.Text = (config.PipeWeightMaterialProperties?.CladdingThickness ?? 0).ToString(CultureInfo.InvariantCulture);
            PipeWeightCladdingDensityTextBox.Text = (config.PipeWeightMaterialProperties?.CladdingDensity ?? 0).ToString(CultureInfo.InvariantCulture);
            PipeWeightInsulationDensityTextBox.Text = (config.PipeWeightMaterialProperties?.InsulationDensity ?? 0).ToString(CultureInfo.InvariantCulture);

            ElementsWeight = new ObservableCollection<ElementsWeight>(config.ElementsWeight ?? new List<ElementsWeight>());
            ElementsGrid.ItemsSource = ElementsWeight;

            SystemAbbreviations = new ObservableCollection<SystemAbbreviation>(config.SystemAbbreviations ?? new List<SystemAbbreviation>());
            SystemAbbreviationGrid.ItemsSource = SystemAbbreviations;

            // ===== Procurement =====
            if (config.Procurement == null)
                config.Procurement = new ProcurementConfig();

            _companyLogoPath = config.Procurement.CompanyLogoPath ?? "";
            _clientLogoPath = config.Procurement.ClientLogoPath ?? "";

            ProcJobNumberTextBox.Text = config.Procurement.JobNumber ?? "";
            ProcJobNameTextBox.Text = config.Procurement.JobName ?? "";
           // ChkAutoDetect.IsChecked = config.Procurement.AutoDetect;
            ProcTargetFolderTextBox.Text = config.Procurement.TargetFolder ?? "";

            ProcPublishSiteTextBox.Text = config.Procurement.PublishSite ?? "";
            ProcPublishFileNameTextBox.Text = config.Procurement.PublishFileName ?? "";

            ProcCompanyLogoImage.Source = File.Exists(_companyLogoPath) ? new BitmapImage(new Uri(_companyLogoPath)) : null;
            ProcClientLogoImage.Source = File.Exists(_clientLogoPath) ? new BitmapImage(new Uri(_clientLogoPath)) : null;

            // Date
            var date = config.Procurement.Date == default(DateTime) ? DateTime.Today : config.Procurement.Date;
            ProcDatePicker.SelectedDate = date;
            ProcDateTextBox.Text = FormatProcDate(date);

            // Report checkboxes
            ChkBomAssemblyRegister.IsChecked = config.Procurement.BomAssemblyRegister;
            ChkBomCutList.IsChecked = config.Procurement.BomCutList;
            ChkBomFittingReport.IsChecked = config.Procurement.BomFittingReport;
            ChkIncludeWeld.IsChecked = config.Procurement.IncludeWeld;
            ChkBomLoadingReport.IsChecked = config.Procurement.BomLoadingReport;
            ChkBomPipeReport.IsChecked = config.Procurement.BomPipeReport;
            ChkLabelReport.IsChecked = config.Procurement.LabelReport;
            ChkBomFieldMaterialReport.IsChecked = config.Procurement.BomFieldMaterialReport;
            ChkBomAccessoryReport.IsChecked = config.Procurement.BomAccessoryReport;
            ChkIncludeSiteMeasure.IsChecked = config.Procurement.IncludeSiteMeasure;
            ChkGroupByPackage.IsChecked = config.Procurement.GroupByPackage;
            ChkCreatePackageWorksheets.IsChecked = config.Procurement.CreatePackageWorksheets;
            RdoExportExcel.IsChecked = config.Procurement.ExportReportsToExcel;
            RdoExportPdf.IsChecked = !config.Procurement.ExportReportsToExcel;

            // Cut list parameters
            ProcCutListMaximumLengthTextBox.Text = config.Procurement.CutListMaximumLength.ToString(CultureInfo.InvariantCulture);
            ProcCutListBladeThicknessTextBox.Text = config.Procurement.CutListBladeThickness.ToString(CultureInfo.InvariantCulture);
            ProcCutListNegativeAllowanceTextBox.Text = config.Procurement.CutListNegativeAllowance.ToString(CultureInfo.InvariantCulture);
            ProcOffcutThresholdTextBox.Text = config.Procurement.OffcutThreshold.ToString(CultureInfo.InvariantCulture);

            // Export flags
            ChkExportPdf.IsChecked = config.Procurement.ExportPdf;
            ChkExportImage.IsChecked = config.Procurement.ExportImage;

            // Tools
            var currentTolerance = config.ToolsConfig.PipeSlopeConfig.AcceptedTolerance;
            AllowedAngles = new List<double>(config.ToolsConfig.PipeSlopeConfig.AllowedAngles);
            Tolerance = currentTolerance;
            ImportExportCsvPath.Text = config.ToolsConfig.RenamingConfig?.CsvPath ?? "";
            RefreshList();
            ToleranceTextBox.Text = currentTolerance.ToString(CultureInfo.InvariantCulture);

            RefreshProcurementLogoPlaceholders();

            var pipeFilterConfig = config.ToolsConfig.PipeFilterConfig;
            MaxColor = ToMediaColor(pipeFilterConfig.MaxPipeColor);
            LongColor = ToMediaColor(pipeFilterConfig.LongPipeColor);
            ShortColor = ToMediaColor(pipeFilterConfig.ShortPipeColor);

            MaxLengthButton.Background = new SolidColorBrush(MaxColor);
            TooLongButton.Background = new SolidColorBrush(LongColor);
            TooShortButton.Background = new SolidColorBrush(ShortColor);//

            MaxLengthTextBox.Text = pipeFilterConfig.MaxPipeLength.ToString(CultureInfo.InvariantCulture);
            PipeTooLongTextbox.Text = pipeFilterConfig.LongPipeLength.ToString(CultureInfo.InvariantCulture);
            PipeTooShortTextbox.Text = pipeFilterConfig.ShortPipeLength.ToString(CultureInfo.InvariantCulture);

            var endPrepFilters = Helpers.EndPrepFilter.GetFilterConfigurations(PipeEndPreps
                .Select(rule => rule.Value).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().ToList());

            endPrepFilters = Helpers.EndPrepFilter.MatchMethod(endPrepFilters, config.ToolsConfig.EndPrepFilterConfigs);

            EndPrepFilters = new ObservableCollection<EndPrepFilterConfig>(endPrepFilters ?? new List<EndPrepFilterConfig>());

            EndPrepFilterGrid.ItemsSource = EndPrepFilters;

            FilterContains.Text = config.ToolsConfig.SheetCheckAndBomCheckConfig.FilterContains;
            ExcludeText.Text = config.ToolsConfig.SheetCheckAndBomCheckConfig.ExcludeText;
        }

        private void InitializeFabricationConfigurations()
        {
            _fabricationReferenceRows =
                AtlasFlangeReferenceCatalog.Load();

            FabricationTypeSelector.ItemsSource = new[]
            {
                "Flange"
            };
            FabricationTypeSelector.SelectedIndex = 0;

            FabricationSectionSelector.ItemsSource =
                _fabricationReferenceRows
                    .Select(x => x.Section)
                    .Distinct()
                    .ToList();
            FabricationSectionSelector.SelectedIndex = 0;

            RefreshFabricationSizeFilter();

            ApplyFabricationFilter();
        }

        private void FabricationType_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            ApplyFabricationFilter();
        }

        private void FabricationSection_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            RefreshFabricationSizeFilter();
            ApplyFabricationFilter();
        }

        private void FabricationFilter_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            ApplyFabricationFilter();
        }

        private void RefreshFabricationSizeFilter()
        {
            if (FabricationSizeFilter == null)
                return;

            string selectedSection =
                FabricationSectionSelector?.SelectedItem as string;

            List<string> sizes = new List<string>
            {
                "All sizes"
            };

            sizes.AddRange(
                _fabricationReferenceRows
                    .Where(x => string.IsNullOrWhiteSpace(selectedSection) ||
                        string.Equals(
                            x.Section,
                            selectedSection,
                            StringComparison.Ordinal))
                    .OrderBy(x => x.NominalSizeSort)
                    .Select(x => x.DN)
                    .Distinct()
                    .Select(x => x + " mm"));

            FabricationSizeFilter.ItemsSource = sizes;
            FabricationSizeFilter.SelectedIndex = 0;
        }

        private void ApplyFabricationFilter()
        {
            if (FabricationFlangeGrid == null)
                return;

            IEnumerable<AtlasFlangeReferenceRow> filtered =
                _fabricationReferenceRows ??
                new List<AtlasFlangeReferenceRow>();

            string selectedSection =
                FabricationSectionSelector?.SelectedItem as string;

            if (!string.IsNullOrWhiteSpace(selectedSection))
            {
                filtered = filtered.Where(x => string.Equals(
                    x.Section,
                    selectedSection,
                    StringComparison.Ordinal));
            }

            string selectedSize =
                FabricationSizeFilter?.SelectedItem as string;

            if (!string.IsNullOrWhiteSpace(selectedSize) &&
                !string.Equals(
                    selectedSize,
                    "All sizes",
                    StringComparison.Ordinal))
            {
                string sizeValue = selectedSize.Replace(
                    " mm",
                    string.Empty);

                filtered = filtered.Where(x => string.Equals(
                    x.DN,
                    sizeValue,
                    StringComparison.Ordinal));
            }

            List<AtlasFlangeReferenceRow> rows =
                filtered
                    .OrderBy(x => x.NominalSizeSort)
                    .ToList();

            ConfigureFabricationColumns(rows);
            UpdateFabricationReferencePanel(rows.FirstOrDefault());
            FabricationFlangeGrid.ItemsSource = rows;
            FabricationResultCountTextBlock.Text =
                rows.Count.ToString(CultureInfo.InvariantCulture) +
                (rows.Count == 1
                    ? " row"
                    : " rows");
        }

        private void ConfigureFabricationColumns(
            IList<AtlasFlangeReferenceRow> rows)
        {
            FabricationFlangeGrid.Columns.Clear();

            bool isAsme = rows.Count == 0 ||
                string.Equals(rows[0].Kind, "ASME", StringComparison.Ordinal);

            if (isAsme)
            {
                FabricationFlangeGrid.FrozenColumnCount = 2;
                AddFabricationColumn("DN", "DN", 55);
                AddFabricationColumn("NPS", "NPS", 65);
                AddFabricationColumn("Flange OD (mm)\nO", "O", 105);
                AddFabricationColumn("Thickness min (mm)\ntf", "Tf", 115);
                AddFabricationColumn("Hub diam. (mm)\nX", "X", 105);
                AddFabricationColumn("Hub diam. welding neck (mm)\nAh", "Ah", 155);
                AddFabricationColumn("Length thru hub - slip-on/socket (mm)\nY", "YSlip", 185);
                AddFabricationColumn("Length thru hub - welding neck (mm)\nY", "YWeldingNeck", 175);
                AddFabricationColumn("Bore - slip-on/socket min (mm)\nB", "BSlip", 175);
                AddFabricationColumn("Bore - welding neck/socket (mm)\nB", "BWeldingNeck", 190);
                AddFabricationColumn("Bolt circle diam. (mm)\nK", "K", 130);
                AddFabricationColumn("Bolt hole diam. (mm)\nH", "H", 125);
                AddFabricationColumn("Bolts\n(No.)", "Bolts", 75);
                AddFabricationColumn("RF stud bolt length (mm)", "RfStudLength", 145);

                if (rows.Any(x => !string.IsNullOrWhiteSpace(
                    x.RfMachineLength)))
                {
                    AddFabricationColumn(
                        "RF machine bolt length (mm)",
                        "RfMachineLength",
                        165);
                }
            }
            else
            {
                string kind = rows.Count == 0
                    ? "AS2129"
                    : rows[0].Kind;

                FabricationFlangeGrid.FrozenColumnCount = 1;
                AddFabricationColumn("DN", "DN", 65);
                AddFabricationColumn("OD (mm)\nA", "A", 100);

                if (string.Equals(
                    kind,
                    "AS4087",
                    StringComparison.Ordinal) ||
                    string.Equals(
                        kind,
                        "EN1092",
                        StringComparison.Ordinal))
                {
                    AddFabricationColumn(
                        "Raised face height (mm)",
                        "RaisedFaceHeight",
                        140);
                }

                AddFabricationColumn("Raised face diam. (mm)\nG", "G", 145);

                if (string.Equals(
                    kind,
                    "EN1092",
                    StringComparison.Ordinal))
                {
                    AddFabricationColumn(
                        "Thickness - blind (mm)",
                        "BlindThickness",
                        145);
                    AddFabricationColumn(
                        "Thickness - SOW (mm)",
                        "SlipOnWeldingThickness",
                        145);
                }
                else
                {
                    AddFabricationColumn(
                        "Thickness (mm)\nD",
                        "D",
                        115);
                }

                AddFabricationColumn("Bolt circle diam. (mm)\nK", "K", 145);
                AddFabricationColumn("Bolt hole diam. (mm)\nH", "H", 135);
                AddFabricationColumn("Number of holes", "Bolts", 110);
                AddFabricationColumn("Bolt size & thread", "BoltThread", 130);
            }
        }

        private void AddFabricationColumn(
            string header,
            string propertyName,
            double width)
        {
            FabricationFlangeGrid.Columns.Add(
                new DataGridTextColumn
                {
                    Header = header,
                    Binding = new Binding(propertyName),
                    Width = width
                });
        }

        private void UpdateFabricationReferencePanel(
            AtlasFlangeReferenceRow row)
        {
            string kind = row == null ? "ASME" : row.Kind;
            bool isAsme = string.Equals(
                kind,
                "ASME",
                StringComparison.Ordinal);

            if (isAsme)
            {
                FabricationReferenceCaptionTextBlock.Text =
                    "Stainless Steel ASME/ANSI Flanges";
                FabricationReferenceLegendTextBlock.Text =
                    "ASME/ANSI symbols: O = flange OD; tf = minimum thickness; X = hub diameter; Ah = welding-neck hub diameter; Y = length through hub; B = bore; K = bolt circle; H = bolt hole.";
                FabricationReferenceNoteTextBlock.Text =
                    "Showing nominal size and Dimensions columns from the selected Atlas ASME B16.5 table. Flange weights are intentionally omitted.";
            }
            else if (string.Equals(
                kind,
                "AS4087",
                StringComparison.Ordinal))
            {
                FabricationReferenceCaptionTextBlock.Text =
                    "PN16 Flanges to AS 4087";
                FabricationReferenceLegendTextBlock.Text =
                    "AS 4087 symbols: A = outside diameter; D = thickness; G = raised-face diameter; K = bolt circle; H = hole diameter.";
                FabricationReferenceNoteTextBlock.Text =
                    "Showing all nominal-size and Dimensions columns from the Atlas PN16 AS 4087 table.";
            }
            else if (string.Equals(
                kind,
                "EN1092",
                StringComparison.Ordinal))
            {
                FabricationReferenceCaptionTextBlock.Text =
                    "PN16 Flanges to EN 1092";
                FabricationReferenceLegendTextBlock.Text =
                    "EN 1092 symbols: A = outside diameter; G = raised-face diameter; K = bolt circle; H = hole diameter. Blind and SOW thicknesses are listed separately.";
                FabricationReferenceNoteTextBlock.Text =
                    "Showing all nominal-size and Dimensions columns from the Atlas PN16 EN 1092 table.";
            }
            else
            {
                FabricationReferenceCaptionTextBlock.Text =
                    "Types of Table Flanges specified in AS 2129";
                FabricationReferenceLegendTextBlock.Text =
                    "AS 2129 symbols: A = outside diameter; D = thickness; G = raised-face diameter; K = bolt circle; H = bolt hole.";
                FabricationReferenceNoteTextBlock.Text =
                    "Showing nominal size and Dimensions columns from the selected Atlas AS 2129 table. SOW and blind weights are intentionally omitted.";
            }

            string diagramFileName = isAsme
                ? AtlasFlangeReferenceCatalog.AsmeDiagramFileName
                : AtlasFlangeReferenceCatalog.TableDiagramFileName;
            FabricationReferenceImage.Source =
                LoadFabricationReferenceImage(diagramFileName);
        }

        private static BitmapImage LoadFabricationReferenceImage(
            string fileName)
        {
            string path = AtlasFlangeReferenceCatalog.ResolveReferenceFile(
                fileName);

            if (string.IsNullOrWhiteSpace(path))
                return null;

            using (FileStream stream = File.OpenRead(path))
            {
                BitmapImage image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        private void FabricationReferenceImage_Click(
            object sender,
            RoutedEventArgs e)
        {
            ImageSource source = FabricationReferenceImage.Source;
            if (source == null)
            {
                AppDialog.Show(
                    "Flange dimension diagram",
                    "The selected flange dimension diagram is unavailable.",
                    MessageDialogIcon.Warning,
                    MessageDialogButtons.OK,
                    _ownerHwnd);
                return;
            }

            Window viewer = new Window
            {
                Title = FabricationReferenceCaptionTextBlock.Text +
                    " - enlarged dimension diagram",
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = Math.Min(1400, SystemParameters.WorkArea.Width * 0.9),
                Height = Math.Min(950, SystemParameters.WorkArea.Height * 0.9),
                MinWidth = 640,
                MinHeight = 480,
                ResizeMode = ResizeMode.CanResize,
                ShowInTaskbar = false,
                Background = Brushes.White,
                Icon = Icon
            };

            Grid layout = new Grid();
            layout.RowDefinitions.Add(
                new RowDefinition
                {
                    Height = new GridLength(1, GridUnitType.Star)
                });
            layout.RowDefinitions.Add(
                new RowDefinition { Height = GridLength.Auto });

            Border imageFrame = new Border
            {
                Margin = new Thickness(16),
                Padding = new Thickness(8),
                Background = new SolidColorBrush(
                    Color.FromRgb(250, 250, 250)),
                BorderBrush = new SolidColorBrush(
                    Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(1),
                Child = new Image
                {
                    Source = source,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                }
            };
            Grid.SetRow(imageFrame, 0);
            layout.Children.Add(imageFrame);

            DockPanel footer = new DockPanel
            {
                Margin = new Thickness(16, 0, 16, 14),
                LastChildFill = true
            };
            Button closeButton = new Button
            {
                Content = "Close",
                MinWidth = 90,
                Padding = new Thickness(12, 5, 12, 5),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            closeButton.Click += delegate { viewer.Close(); };
            DockPanel.SetDock(closeButton, Dock.Right);
            footer.Children.Add(closeButton);
            footer.Children.Add(new TextBlock
            {
                Text = "Resize or maximise this window for a closer view. Press Esc to close.",
                Foreground = new SolidColorBrush(
                    Color.FromRgb(100, 116, 139)),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetRow(footer, 1);
            layout.Children.Add(footer);

            viewer.Content = layout;
            viewer.PreviewKeyDown +=
                delegate(object keySender, KeyEventArgs keyEvent)
                {
                    if (keyEvent.Key == Key.Escape)
                    {
                        viewer.Close();
                        keyEvent.Handled = true;
                    }
                };
            viewer.ShowDialog();
        }

        private void FabricationReferenceLink_RequestNavigate(
            object sender,
            RequestNavigateEventArgs e)
        {
            OpenFabricationReference(e.Uri.AbsoluteUri);
            e.Handled = true;
        }

        private void OpenOfflineFabricationReference_Click(
            object sender,
            RoutedEventArgs e)
        {
            string referencePath =
                AtlasFlangeReferenceCatalog.ResolveReferenceFile(
                    AtlasFlangeReferenceCatalog.PdfFileName);

            if (!File.Exists(referencePath))
            {
                AppDialog.Show(
                    "Atlas flange reference",
                    "The offline reference PDF could not be found. Reinstall the plugin to restore the packaged documentation.",
                    MessageDialogIcon.Warning,
                    MessageDialogButtons.OK,
                    _ownerHwnd);
                return;
            }

            OpenFabricationReference(referencePath);
        }

        private void OpenFabricationReference(string pathOrUrl)
        {
            try
            {
                Process.Start(new ProcessStartInfo(pathOrUrl)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AppDialog.Show(
                    "Atlas flange reference",
                    "The reference could not be opened.\n\n" + ex.Message,
                    MessageDialogIcon.Warning,
                    MessageDialogButtons.OK,
                    _ownerHwnd);
            }
        }

        private void RefreshProcurementLogoPlaceholders()
        {
            ProcCompanyLogoPlaceholder.Visibility = (ProcCompanyLogoImage.Source == null)
                ? System.Windows.Visibility.Visible
                : System.Windows.Visibility.Collapsed;

            ProcClientLogoPlaceholder.Visibility = (ProcClientLogoImage.Source == null)
                ? System.Windows.Visibility.Visible
                : System.Windows.Visibility.Collapsed;
        }

        private string FormatProcDate(DateTime date)
        {
            return date.ToString("dddd, dd MMMM yyyy", new CultureInfo("en-US"));
        }

        #endregion

        #region Logo hover + browse

        private void LogoBorder_MouseEnter(object sender, MouseEventArgs e)
        {
            ((Border)sender).BorderBrush = Brushes.DodgerBlue;
        }

        private void LogoBorder_MouseLeave(object sender, MouseEventArgs e)
        {
            ((Border)sender).BorderBrush = Brushes.LightGray;
        }

        private void BrowseCompanyLogo_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Company Logo",
                Filter = "Supported Images|*.png;*.jpg;*.jpeg;*.bmp"
            };

            SetDefaultLogoDirectory(dlg);

            if (dlg.ShowDialog() == true)
            {
                _companyLogoPath = dlg.FileName;
                ProcCompanyLogoImage.Source = new BitmapImage(new Uri(dlg.FileName));
            }

            RefreshProcurementLogoPlaceholders();
        }

        private void BrowseClientLogo_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Client Logo",
                Filter = "Supported Images|*.png;*.jpg;*.jpeg;*.bmp"
            };

            SetDefaultLogoDirectory(dlg);

            if (dlg.ShowDialog() == true)
            {
                _clientLogoPath = dlg.FileName;
                ProcClientLogoImage.Source = new BitmapImage(new Uri(dlg.FileName));
            }

            RefreshProcurementLogoPlaceholders();
        }

        private static void SetDefaultLogoDirectory(OpenFileDialog dialog)
        {
            if (dialog == null)
                return;

            string localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            string logoDirectory = Path.Combine(
                localAppData,
                "Parallel Systems",
                "Images");

            if (!Directory.Exists(logoDirectory))
            {
                string programData = Environment.GetFolderPath(
                    Environment.SpecialFolder.CommonApplicationData);
                logoDirectory = Path.Combine(programData, "Parallel Systems", "Images");
            }

            if (Directory.Exists(logoDirectory))
                dialog.InitialDirectory = logoDirectory;
        }

        #endregion

        #region Folder browse

        private void BrowseTargetFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "Select Target Folder";

                var current = ProcTargetFolderTextBox.Text;
                if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
                    dlg.SelectedPath = current;

                var result = dlg.ShowDialog();
                if (result == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                    ProcTargetFolderTextBox.Text = dlg.SelectedPath;
            }
        }

        private void BrowsePublishSite_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "Select Publish Site Folder (SharePoint synced directory or mapped drive)";

                var current = ProcPublishSiteTextBox.Text;
                if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
                    dlg.SelectedPath = current;

                var result = dlg.ShowDialog();
                if (result == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                    ProcPublishSiteTextBox.Text = dlg.SelectedPath;
            }
        }

        #endregion

        #region Grid context menus (Add/Delete)

        private void AddIgnoreComponentsRow_Click(object sender, RoutedEventArgs e)
        {
            var newItem = new IgnoreComponent { NameContains = "" };
            PipeIgnoreComponents.Add(newItem);

            PipeIgnoreComponentsGrid.SelectedItem = newItem;
            PipeIgnoreComponentsGrid.ScrollIntoView(newItem);
        }

        private void DeleteIgnoreComponentsRow_Click(object sender, RoutedEventArgs e)
        {
            var selectedItem = PipeIgnoreComponentsGrid.SelectedItem as IgnoreComponent;
            if (selectedItem == null)
            {
                AppDialog.Show("Delete Row", "Please select a row to delete.", MessageDialogIcon.Warning, MessageDialogButtons.OK, _ownerHwnd);
                return;
            }

            var res = AppDialog.Show("Confirm Delete",
                $"Are you sure you want to delete '{selectedItem.NameContains}'?",
                MessageDialogIcon.Question,
                MessageDialogButtons.YesNo,
                _ownerHwnd);

            if (res == MessageDialogResult.Yes)
                PipeIgnoreComponents.Remove(selectedItem);
        }

        private void AddPipeEndPrepRow_Click(object sender, RoutedEventArgs e)
        {
            var newItem = new EndPrep { NameContains = "", Value = "" };
            PipeEndPreps.Add(newItem);

            PipeEndPrepGrid.SelectedItem = newItem;
            PipeEndPrepGrid.ScrollIntoView(newItem);
        }

        private void DeletePipeEndPrepRow_Click(object sender, RoutedEventArgs e)
        {
            var selectedItem = PipeEndPrepGrid.SelectedItem as EndPrep;
            if (selectedItem == null)
            {
                AppDialog.Show("Delete Row", "Please select a row to delete.", MessageDialogIcon.Warning, MessageDialogButtons.OK, _ownerHwnd);
                return;
            }

            var res = AppDialog.Show("Confirm Delete",
                $"Are you sure you want to delete '{selectedItem.NameContains}'?",
                MessageDialogIcon.Question,
                MessageDialogButtons.YesNo,
                _ownerHwnd);

            if (res == MessageDialogResult.Yes)
                PipeEndPreps.Remove(selectedItem);
        }

        private void AddFittingsIgnoredComponentsRow_Click(object sender, RoutedEventArgs e)
        {
            var newItem = new IgnoreComponent { NameContains = "" };
            FittingsIgnoredComponents.Add(newItem);

            FittingsIgnoredComponentsGrid.SelectedItem = newItem;
            FittingsIgnoredComponentsGrid.ScrollIntoView(newItem);
        }

        private void DeleteFittingsIgnoreComponentsRow_Click(object sender, RoutedEventArgs e)
        {
            var selectedItem = FittingsIgnoredComponentsGrid.SelectedItem as IgnoreComponent;
            if (selectedItem == null)
            {
                AppDialog.Show("Delete Row", "Please select a row to delete.", MessageDialogIcon.Warning, MessageDialogButtons.OK, _ownerHwnd);
                return;
            }

            var res = AppDialog.Show("Confirm Delete",
                $"Are you sure you want to delete '{selectedItem.NameContains}'?",
                MessageDialogIcon.Question,
                MessageDialogButtons.YesNo,
                _ownerHwnd);

            if (res == MessageDialogResult.Yes)
                FittingsIgnoredComponents.Remove(selectedItem);
        }

        private void AddApplyMappingToRow_Click(object sender, RoutedEventArgs e)
        {
            var newItem = new AllowedMapFittingsElement { NameContains = "" };
            AllowedMappingElements.Add(newItem);

            AllowdMapFittingsElementsGrid.SelectedItem = newItem;
            AllowdMapFittingsElementsGrid.ScrollIntoView(newItem);
        }

        private void DeleteApplyMappingToRow_Click(object sender, RoutedEventArgs e)
        {
            var selectedItem = AllowdMapFittingsElementsGrid.SelectedItem as AllowedMapFittingsElement;
            if (selectedItem == null)
            {
                AppDialog.Show("Delete Row", "Please select a row to delete.", MessageDialogIcon.Warning, MessageDialogButtons.OK, _ownerHwnd);
                return;
            }

            var res = AppDialog.Show("Confirm Delete",
                $"Are you sure you want to delete '{selectedItem.NameContains}'?",
                MessageDialogIcon.Question,
                MessageDialogButtons.YesNo,
                _ownerHwnd);

            if (res == MessageDialogResult.Yes)
                AllowedMappingElements.Remove(selectedItem);
        }

        private void AddFittingsEndPrepRow_Click(object sender, RoutedEventArgs e)
        {
            var newItem = new EndPrep { NameContains = "", Value = "" };
            FittingsEndPreps.Add(newItem);

            FittingsEndPrepGrid.SelectedItem = newItem;
            FittingsEndPrepGrid.ScrollIntoView(newItem);
        }

        private void DeleteFittingsEndPrepRow_Click(object sender, RoutedEventArgs e)
        {
            var selectedItem = FittingsEndPrepGrid.SelectedItem as EndPrep;
            if (selectedItem == null)
            {
                AppDialog.Show("Delete Row", "Please select a row to delete.", MessageDialogIcon.Warning, MessageDialogButtons.OK, _ownerHwnd);
                return;
            }

            var res = AppDialog.Show("Confirm Delete",
                $"Are you sure you want to delete '{selectedItem.NameContains}'?",
                MessageDialogIcon.Question,
                MessageDialogButtons.YesNo,
                _ownerHwnd);

            if (res == MessageDialogResult.Yes)
                FittingsEndPreps.Remove(selectedItem);
        }

        private void AddPipeWeightElementsRow_Click(object sender, RoutedEventArgs e)
        {
            var newItem = new ElementsWeight { DryWeight = 0, Size = 0, PipeType = "", WetWeight = 0 };
            ElementsWeight.Add(newItem);

            ElementsGrid.SelectedItem = newItem;
            ElementsGrid.ScrollIntoView(newItem);
        }

        private void DeletePipeWeightElementsRow_Click(object sender, RoutedEventArgs e)
        {
            var selectedItem = ElementsGrid.SelectedItem as ElementsWeight;
            if (selectedItem == null)
            {
                AppDialog.Show("Delete Row", "Please select a row to delete.", MessageDialogIcon.Warning, MessageDialogButtons.OK, _ownerHwnd);
                return;
            }

            var res = AppDialog.Show("Confirm Delete",
                $"Are you sure you want to delete '{selectedItem.PipeType}'?",
                MessageDialogIcon.Question,
                MessageDialogButtons.YesNo,
                _ownerHwnd);

            if (res == MessageDialogResult.Yes)
                ElementsWeight.Remove(selectedItem);
        }

        private void AddSystemAbbreviationRow_Click(object sender, RoutedEventArgs e)
        {
            var newItem = new SystemAbbreviation { AbbreviationContains = "", Density = 0 };
            SystemAbbreviations.Add(newItem);

            SystemAbbreviationGrid.SelectedItem = newItem;
            SystemAbbreviationGrid.ScrollIntoView(newItem);
        }

        private void DeleteSystemAbbreviationRow_Click(object sender, RoutedEventArgs e)
        {
            var selectedItem = SystemAbbreviationGrid.SelectedItem as SystemAbbreviation;
            if (selectedItem == null)
            {
                AppDialog.Show("Delete Row", "Please select a row to delete.", MessageDialogIcon.Warning, MessageDialogButtons.OK, _ownerHwnd);
                return;
            }

            var res = AppDialog.Show("Confirm Delete",
                $"Are you sure you want to delete '{selectedItem.AbbreviationContains}'?",
                MessageDialogIcon.Question,
                MessageDialogButtons.YesNo,
                _ownerHwnd);

            if (res == MessageDialogResult.Yes)
                SystemAbbreviations.Remove(selectedItem);
        }

        #endregion

        #region Date + Numeric

        private void ProcDatePicker_SelectedDateChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ProcDatePicker.SelectedDate.HasValue)
                ProcDateTextBox.Text = FormatProcDate(ProcDatePicker.SelectedDate.Value);
        }

        private void NumericOnly(object sender, TextCompositionEventArgs e)
        {
            var regex = new System.Text.RegularExpressions.Regex("[^0-9.]+");
            e.Handled = regex.IsMatch(e.Text);
        }

        #endregion

        #region Save / Reset / Cancel

        private static ObservableCollection<EndPrep> CopyEndPrepRules(IEnumerable<EndPrep> rules)
        {
            return new ObservableCollection<EndPrep>((rules ?? Enumerable.Empty<EndPrep>())
                .Where(rule => rule != null)
                .Select(rule => new EndPrep { NameContains = rule.NameContains, Value = rule.Value }));
        }

        private static ObservableCollection<IgnoreComponent> CopyIgnoreRules(IEnumerable<IgnoreComponent> rules)
        {
            return new ObservableCollection<IgnoreComponent>((rules ?? Enumerable.Empty<IgnoreComponent>())
                .Where(rule => rule != null)
                .Select(rule => new IgnoreComponent { NameContains = rule.NameContains }));
        }

        private void LegacyFittingsEndPrepVisibilityChanged(object sender, RoutedEventArgs e)
        {
            FittingsEndPrepTab.Visibility = EnableLegacyFittingsEndPrepCheckBox.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var editableGrids = new[]
                {
                    PipeIgnoreComponentsGrid, PipeEndPrepGrid, FittingsIgnoredComponentsGrid,
                    AllowdMapFittingsElementsGrid, FittingsEndPrepGrid, SystemAbbreviationGrid,
                    ElementsGrid
                };
                foreach (var grid in editableGrids)
                {
                    if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) ||
                        !grid.CommitEdit(DataGridEditingUnit.Row, true))
                    {
                        throw new InvalidOperationException("Correct the invalid table entry before saving.");
                    }
                }

                var newConfig = new ApplicationConfig
                {
                    EnableLegacyFittingsEndPrep = EnableLegacyFittingsEndPrepCheckBox.IsChecked == true,
                    EndPrepDefaultsVersion = Configs.AppConfig.CurrentConfig.EndPrepDefaultsVersion
                };

                bool enableAutoConnect = AutoConnectEndPrepCheckBox.IsChecked == true;
                bool validGap = double.TryParse(AutoConnectEndPrepThresholdTextBox.Text, NumberStyles.Float,
                    CultureInfo.CurrentCulture, out double gapMillimetres) &&
                    AutoConnectEndPrepConfig.IsValidThreshold(gapMillimetres);
                if (enableAutoConnect && !validGap)
                    throw new InvalidOperationException("Enter a positive maximum connector gap in millimetres for Auto Connect End Prep.");

                newConfig.AutoConnectEndPrep = new AutoConnectEndPrepConfig
                {
                    Enabled = enableAutoConnect,
                    ThresholdMillimetres = validGap ? gapMillimetres : AutoConnectEndPrepConfig.DefaultThresholdMillimetres
                };

                // ===== Pipe =====
                newConfig.PipeMapParameters = new MapParameters
                {
                    // Blank End 1 / End 2 are valid. End Prep can be mapped independently.
                    End1 = (PipeEnd1TextBox.Text ?? string.Empty).Trim(),
                    End2 = (PipeEnd2TextBox.Text ?? string.Empty).Trim(),
                    EndPrep = (PipeEndPrepTextBox.Text ?? string.Empty).Trim(),
                    HeaderND = PipeHeaderNDTextBox.Text.Trim(),
                    Unconnected = (PipeUnconnectedTextBox.Text ?? string.Empty).Trim(),
                    EnableMapping = PipeEnableUnconnectedMappingCheckbox.IsChecked == true
                };

                newConfig.PipeIgnoreComponents = (PipeIgnoreComponents ?? new ObservableCollection<IgnoreComponent>())
                    .Where(x => !string.IsNullOrWhiteSpace(x.NameContains))
                    .ToList();

                newConfig.PipeEndPreps = (PipeEndPreps ?? new ObservableCollection<EndPrep>())
                    .Where(x => !string.IsNullOrWhiteSpace(x.NameContains) && !string.IsNullOrWhiteSpace(x.Value))
                    .ToList();

                // ===== Fittings =====
                newConfig.FittingsMapParameters = new MapParameters
                {
                    End1 = FittingsEnd1TextBox.Text,
                    End2 = FittingsEnd2TextBox.Text,
                    EndPrep = FittingsEndPrepTextBox.Text,
                    HeaderND = FittingsHeaderNDTextBox.Text,
                    Unconnected = FittingsUnconnectedTextBox.Text,
                    EnableMapping = FittingsEnableUnconnectedMappingCheckbox.IsChecked == true
                };

                newConfig.FittingsIgnoreComponents = (FittingsIgnoredComponents ?? new ObservableCollection<IgnoreComponent>())
                    .Where(x => !string.IsNullOrWhiteSpace(x.NameContains))
                    .ToList();

                newConfig.FittingsEndPreps = (FittingsEndPreps ?? new ObservableCollection<EndPrep>())
                    .Where(x => !string.IsNullOrWhiteSpace(x.NameContains) && !string.IsNullOrWhiteSpace(x.Value))
                    .ToList();

                newConfig.AllowedMapFittingsElements = (AllowedMappingElements ?? new ObservableCollection<AllowedMapFittingsElement>())
                    .Where(x => !string.IsNullOrWhiteSpace(x.NameContains))
                    .ToList();

                // Changed by Jhay: both dynamic DN-band values are required;
                // the configuration never returns to an unresolved blank.
                double setbackDn125AndBelow;
                double setbackDn150AndAbove;

                if (!TryParseUserDouble(
                        SlipOnSetbackDn125AndBelowTextBox.Text,
                        out setbackDn125AndBelow) ||
                    setbackDn125AndBelow <= 0.0)
                {
                    throw new InvalidOperationException(
                        "The DN125-and-below slip-on pipe-face setback must " +
                        "be greater than zero millimetres.");
                }

                if (!TryParseUserDouble(
                        SlipOnSetbackDn150AndAboveTextBox.Text,
                        out setbackDn150AndAbove) ||
                    setbackDn150AndAbove <= 0.0)
                {
                    throw new InvalidOperationException(
                        "The DN150-and-above slip-on pipe-face setback must " +
                        "be greater than zero millimetres.");
                }

                newConfig.Fabrication = new FabricationConfig
                {
                    SlipOnPipeFaceSetbackDn125AndBelowMillimetres =
                        setbackDn125AndBelow,
                    SlipOnPipeFaceSetbackDn150AndAboveMillimetres =
                        setbackDn150AndAbove
                };

                // ===== Pipe Weight =====
                newConfig.PipeWeightMapParameters = new MapParameters
                {
                    DryWeight = DryParameterTextBox.Text,
                    WetWeight = WetParameterTextBox.Text,
                    CladdingWeight = CladdingWeightTextBox.Text,
                    InsulationWeight = InsulationWeightTextBox.Text,
                    FluidWeight = FluidWeightTextBox.Text,
                    TotalWeight = TotalWeightTextBox.Text,
                    ComputedOverallSize = ComputedOverallSizeTextBox.Text,
                    NumOfDecimals = (short)ParseDoubleOrDefault(PipeWeightNumberDecimalsTextBox.Text, 0)
                };

                newConfig.ElementsWeight = (ElementsWeight ?? new ObservableCollection<ElementsWeight>())
                    .Where(x => !string.IsNullOrWhiteSpace(x.PipeType))
                    .ToList();

                string strCladdingThickness = string.IsNullOrWhiteSpace(PipeWeightCladdingThicknessTextBox.Text) ? "0" : PipeWeightCladdingThicknessTextBox.Text;
                string strCladdingDensity = string.IsNullOrWhiteSpace(PipeWeightCladdingDensityTextBox.Text) ? "0" : PipeWeightCladdingDensityTextBox.Text;
                string strInsulationDensity = string.IsNullOrWhiteSpace(PipeWeightInsulationDensityTextBox.Text) ? "0" : PipeWeightInsulationDensityTextBox.Text;

                newConfig.PipeWeightMaterialProperties = new MaterialProperties
                {
                    CladdingThickness = strCladdingThickness.StringToDouble(),
                    CladdingDensity = strCladdingDensity.StringToDouble(),
                    InsulationDensity = strInsulationDensity.StringToDouble()
                };

                newConfig.SystemAbbreviations = (SystemAbbreviations ?? new ObservableCollection<SystemAbbreviation>())
                    .Where(x => !string.IsNullOrWhiteSpace(x.AbbreviationContains))
                    .ToList();

                // ===== Procurement =====
                if (newConfig.Procurement == null)
                    newConfig.Procurement = new ProcurementConfig();

                newConfig.Procurement.CompanyLogoPath = _companyLogoPath;
                newConfig.Procurement.ClientLogoPath = _clientLogoPath;

                newConfig.Procurement.JobNumber = ProcJobNumberTextBox.Text?.Trim() ?? "";
                newConfig.Procurement.JobName = ProcJobNameTextBox.Text?.Trim() ?? "";
                //newConfig.Procurement.AutoDetect = ChkAutoDetect.IsChecked == true;

                newConfig.Procurement.TargetFolder = ProcTargetFolderTextBox.Text?.Trim() ?? "";
                newConfig.Procurement.PublishSite = ProcPublishSiteTextBox.Text?.Trim() ?? "";
                newConfig.Procurement.PublishFileName = ProcPublishFileNameTextBox.Text?.Trim() ?? "";

                newConfig.Procurement.Date = ProcDatePicker.SelectedDate ?? DateTime.Today;

                newConfig.Procurement.ExportPdf = ChkExportPdf.IsChecked == true;
                newConfig.Procurement.ExportImage = ChkExportImage.IsChecked == true;

                newConfig.Procurement.BomAssemblyRegister = ChkBomAssemblyRegister.IsChecked == true;
                newConfig.Procurement.BomCutList = ChkBomCutList.IsChecked == true;
                newConfig.Procurement.BomFittingReport = ChkBomFittingReport.IsChecked == true;
                bool includeWeld = ChkIncludeWeld.IsChecked == true;
                newConfig.Procurement.IncludeWeld = includeWeld;
                newConfig.Procurement.IncludeWeldInFittingReport = includeWeld;
                newConfig.Procurement.BomLoadingReport = ChkBomLoadingReport.IsChecked == true;
                newConfig.Procurement.BomPipeReport = ChkBomPipeReport.IsChecked == true;
                newConfig.Procurement.LabelReport = ChkLabelReport.IsChecked == true;
                newConfig.Procurement.BomFieldMaterialReport = ChkBomFieldMaterialReport.IsChecked == true;
                newConfig.Procurement.IncludeWeldInFieldMaterialReport = includeWeld;
                newConfig.Procurement.BomAccessoryReport = ChkBomAccessoryReport.IsChecked == true;
                newConfig.Procurement.IncludeSiteMeasure = ChkIncludeSiteMeasure.IsChecked == true;
                newConfig.Procurement.GroupByPackage = ChkGroupByPackage.IsChecked == true;
                newConfig.Procurement.CreatePackageWorksheets = ChkCreatePackageWorksheets.IsChecked == true;
                newConfig.Procurement.ExportReportsToExcel = RdoExportExcel.IsChecked == true;

                newConfig.Procurement.CutListMaximumLength = ParseDoubleOrDefault(ProcCutListMaximumLengthTextBox.Text, 6000);
                newConfig.Procurement.CutListBladeThickness = ParseDoubleOrDefault(ProcCutListBladeThicknessTextBox.Text, 2);
                newConfig.Procurement.CutListNegativeAllowance = ParseDoubleOrDefault(ProcCutListNegativeAllowanceTextBox.Text, 0);
                newConfig.Procurement.OffcutThreshold = ParseDoubleOrDefault(ProcOffcutThresholdTextBox.Text, ProcurementConfig.DefaultOffcutThreshold);
                if (newConfig.Procurement.OffcutThreshold < 0)
                    throw new InvalidOperationException("Offcut Threshold must be zero or greater.");

                newConfig.ToolsConfig = new ToolsConfig();
                newConfig.ToolsConfig.PipeSlopeConfig = new PipeSlopeConfig();
                newConfig.ToolsConfig.PipeSlopeConfig.AllowedAngles = AllowedAngles;
                newConfig.ToolsConfig.PipeSlopeConfig.AcceptedTolerance = GetTolerance();
                newConfig.ToolsConfig.RenamingConfig = new RenamingConfig();
                newConfig.ToolsConfig.RenamingConfig.CsvPath = ImportExportCsvPath.Text;

                var pipeFilterConfig = newConfig.ToolsConfig.PipeFilterConfig;
                pipeFilterConfig.MaxPipeColor = ToRgbColor(MaxColor);
                pipeFilterConfig.LongPipeColor = ToRgbColor(LongColor);
                pipeFilterConfig.ShortPipeColor = ToRgbColor(ShortColor);
                pipeFilterConfig.MaxPipeLength = ReadPipeFilterLength(MaxLengthTextBox.Text, "Max Length");
                pipeFilterConfig.LongPipeLength = ReadPipeFilterLength(PipeTooLongTextbox.Text, "Too Long");
                pipeFilterConfig.ShortPipeLength = ReadPipeFilterLength(PipeTooShortTextbox.Text, "Too Short");

                var endPrepFilters = Helpers.EndPrepFilter.GetFilterConfigurations(newConfig.PipeEndPreps
                    .Select(rule => rule.Value).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().ToList());

                newConfig.ToolsConfig.EndPrepFilterConfigs =
                    Helpers.EndPrepFilter.MatchMethod(endPrepFilters, EndPrepFilters.ToList());

                newConfig.ToolsConfig.SheetCheckAndBomCheckConfig.FilterContains = FilterContains.Text;
                newConfig.ToolsConfig.SheetCheckAndBomCheckConfig.ExcludeText = ExcludeText.Text;

                Helpers.Config.Save(newConfig);
                PropertyMappingMenu.RefreshEndPrepButtons();

                // IMPORTANT:
                // NO EXPORT HAPPENS HERE.
                // Export happens in ExportBomCommand -> PublishBomCommand when p.ExportPdf / p.ExportImage is true.

                AppDialog.Show("Configurations", "Your changes have been saved successfully.", MessageDialogIcon.Success, MessageDialogButtons.OK, _ownerHwnd);
                Close();
            }
            catch (Exception ex)
            {
                AppDialog.Show("Configurations", "Error saving changes.\n\n" + ex.Message, MessageDialogIcon.Error, MessageDialogButtons.OK, _ownerHwnd);
            }
        }

        private void ResetToDefault_Click(object sender, RoutedEventArgs e)
        {
            var res = AppDialog.Show(
                "Confirmation",
                "Are you sure you want to restore default configurations?",
                MessageDialogIcon.Question,
                MessageDialogButtons.YesNo,
                _ownerHwnd);

            if (res != MessageDialogResult.Yes)
                return;

            ProcCompanyLogoImage.Source = null;
            ProcClientLogoImage.Source = null;

            ProcCompanyLogoPlaceholder.Visibility = System.Windows.Visibility.Visible;
            ProcClientLogoPlaceholder.Visibility = System.Windows.Visibility.Visible;

            PipeEndPreps?.Clear();
            PipeIgnoreComponents?.Clear();
            FittingsEndPreps?.Clear();
            FittingsIgnoredComponents?.Clear();
            AllowedMappingElements?.Clear();
            ElementsWeight?.Clear();
            SystemAbbreviations?.Clear();

            ApplicationConfig defaultConfig = Helpers.Config.GetDefaultConfig();
            LoadConfigurationData(defaultConfig);

            AppDialog.Show("Success", "Default configurations successfully loaded.", MessageDialogIcon.Success, MessageDialogButtons.OK, _ownerHwnd);
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private static bool TryParseUserDouble(string text, out double value)
        {
            value = 0d;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return double.TryParse(text.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value)
                || double.TryParse(text.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value);
        }

        private static double ParseDoubleOrDefault(string text, double defaultValue)
        {
            if (string.IsNullOrWhiteSpace(text))
                return defaultValue;

            if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                return v;

            if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out v))
                return v;

            return defaultValue;
        }

        private static double ReadPipeFilterLength(string text, string label)
        {
            double length = ParseDoubleOrDefault(text, double.NaN);
            if (double.IsNaN(length) || double.IsInfinity(length) || length < 0)
                throw new InvalidOperationException($"Enter a valid non-negative pipe length for {label}.");

            return length;
        }

        #endregion

        #region Tools

        private void RefreshList()
        {
            AnglesListBox.ItemsSource = null;
            AnglesListBox.ItemsSource = AllowedAngles.OrderBy(x => x);
        }

        private void AddAngle_Click(object sender, RoutedEventArgs e)
        {
            if (TryParseUserDouble(AngleInputTextBox.Text, out double value))
            {
                if (!AllowedAngles.Contains(value))
                {
                    AllowedAngles.Add(value);
                    RefreshList();
                }
            }

            AngleInputTextBox.Clear();
        }

        private void RemoveAngle_Click(object sender, RoutedEventArgs e)
        {
            if (AnglesListBox.SelectedItem is double selected)
            {
                AllowedAngles.Remove(selected);
                RefreshList();
            }
        }

        private double GetTolerance()
        {
            double tolerance = 0;

            if (!TryParseUserDouble(ToleranceTextBox.Text, out double tol))
            {
                return tolerance;
            }

            tolerance = tol;

            return tolerance;
        }
        private void BrowseFile_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog();
            dialog.Filter = "CSV File (*.csv)|*.csv";

            if (dialog.ShowDialog() == true)
            {
                ImportExportCsvPath.Text = dialog.FileName;
            }
        }
        #endregion

        private static Color ToMediaColor(RgbColor color)
        {
            if (color == null) return Colors.Transparent;
            return Color.FromRgb(color.Red, color.Green, color.Blue);
        }

        private static RgbColor ToRgbColor(Color color)
        {
            return new RgbColor(color.R, color.G, color.B);
        }

        #region Pipe Length Check
        public Color MaxColor;
        public Color LongColor;
        public Color ShortColor;

        private void PickMaxColor_Click(object sender, RoutedEventArgs e)
        {
            var color = PickColor(MaxColor);

            if (color == MaxColor) return; // optional (no change)

            MaxColor = color;

            var button = sender as Button;
            button.Background = new SolidColorBrush(color);
        }

        private void PickTooLongColor_Click(object sender, RoutedEventArgs e)
        {
            var color = PickColor(LongColor);

            if (color == LongColor) return; // optional (no change)

            LongColor = color;

            var button = sender as Button;
            button.Background = new SolidColorBrush(color);
        }

        private void PickTooShortColor_Click(object sender, RoutedEventArgs e)
        {
            //var color = PickColor(ShortColor);
            //TooShortPreview.Background = new SolidColorBrush(color);
            //ShortColor = color;
            var color = PickColor(ShortColor);

            if (color == ShortColor) return; // optional (no change)

            ShortColor = color;

            var button = sender as Button;
            button.Background = new SolidColorBrush(color);
        }

        #endregion

        private Color PickColor(Color currentColor)
        {
            System.Windows.Forms.ColorDialog dialog = new System.Windows.Forms.ColorDialog();

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                return Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B);
            }

            return currentColor;
        }

        private void ColorButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as System.Windows.Controls.Button;
            if (button == null) return;

            // Get the bound item
            var config = button.DataContext as EndPrepFilterConfig;
            if (config == null) return;

            // Open WinForms color dialog
            var dialog = new System.Windows.Forms.ColorDialog
            {
                AllowFullOpen = true,
                FullOpen = true,
                Color = System.Drawing.Color.FromArgb(config.Color.Red, config.Color.Green, config.Color.Blue)
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                // Update Revit color
                config.Color = new RgbColor(dialog.Color.R, dialog.Color.G, dialog.Color.B);

                // Refresh the DataGrid to show new color
                EndPrepFilterGrid.Items.Refresh();
            }
        }

        private void BtnAutoDetect_Click(object sender, RoutedEventArgs e)
        {
            AutoDetectProjectDetails();
        }

        private void AutoDetectProjectDetails()
        {
            string jobNumberNew = GetProjectNumber(_doc)?.Trim() ?? "";
            string jobNameNew = GetProjectName(_doc)?.Trim() ?? "";

            // Update each field independently.
            if (!string.IsNullOrWhiteSpace(jobNumberNew))
            {
                ProcJobNumberTextBox.Text = jobNumberNew;
            }

            if (!string.IsNullOrWhiteSpace(jobNameNew))
            {
                ProcJobNameTextBox.Text = jobNameNew;
            }
        }
    }
}
