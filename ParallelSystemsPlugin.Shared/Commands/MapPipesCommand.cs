using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using ParallelSystemPlugin.UI; // <-- for ProgressWindow
using ParallelSystemsPlugin;
using ParallelSystemsPlugin.Compatibility;
using ParallelSystemsPlugin.Configs;
using ParallelSystemsPlugin.Helpers;
using ParallelSystemsPlugin.Models.Configs;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Xml.Linq;
namespace ParallelSystemPlugin.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class MapPipesCommand : IExternalCommand
    {
        private static readonly HashSet<string> RG_LIST =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "coupling" };
        private static readonly HashSet<string> SC_LIST =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "branch" };
        private static readonly Regex _reStubEnd =
            new Regex(@"\bstub end\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex _reEnd =
            new Regex(@"\bend\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);


        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {

            if (!App.IsUserAuthorized)
            {
                AppDialog.Warn(
                    "Access Denied",
                    "Your account is not authorized to use this function.");

                return Result.Cancelled;
            }

            UIApplication uiapp = data.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            View activeView = uidoc.ActiveView;

            var config = AppConfig.CurrentConfig;
            var pipeConfig = config.PipeMapParameters ?? new MapParameters();
            var pipes = CollectPipes(doc, activeView.Id);
            var branches = CollectBranches(doc, activeView.Id);

            if (pipes.Count == 0 && branches.Count == 0)
            {
                AppDialog.Info(uiapp, "Pipe End Prep", "No pipes or matching branch fittings found in the active view.");
                return Result.Succeeded;
            }

            string end1 = (pipeConfig.End1 ?? string.Empty).Trim();
            string end2 = (pipeConfig.End2 ?? string.Empty).Trim();
            string endPrep = (pipeConfig.EndPrep ?? string.Empty).Trim();
            string headerND = (pipeConfig.HeaderND ?? string.Empty).Trim();

            // End 1, End 2, and End Prep are independent output mappings.
            // Blank configuration fields are intentionally ignored.
            var configuredParameters = new List<(string Label, string Name)>();
            AddConfiguredParameter(configuredParameters, "End 1", end1);
            AddConfiguredParameter(configuredParameters, "End 2", end2);
            AddConfiguredParameter(configuredParameters, "End Prep", endPrep);

            bool writeHeader = branches.Count > 0 && headerND.Length > 0;
            if (configuredParameters.Count == 0 && !writeHeader)
                return Result.Succeeded;

            if (writeHeader && configuredParameters.Any(p => string.Equals(p.Name, headerND, StringComparison.OrdinalIgnoreCase)))
            {
                AppDialog.Info(uiapp, "Pipe End Prep", "Branch Header ND needs a different parameter name from End 1, End 2, and End Prep.");
                return Result.Cancelled;
            }

            if (!EnsureMappingParametersReady(
                    uiapp,
                    doc,
                    "Pipe End Prep",
                    "The mapping was cancelled. Adjust the parameter or the Configuration, then run Map Pipe End Prep again.",
                    configuredParameters,
                    ref pipes,
                    ref branches,
                    () => CollectPipes(doc, activeView.Id),
                    () => CollectBranches(doc, activeView.Id),
                    out Result preflightResult))
            {
                return preflightResult;
            }

            var targets = pipes.Select(pipe => (Element: pipe, IsBranch: false))
                .Concat(branches.Select(branch => (Element: branch, IsBranch: true)))
                .ToList();
            if (configuredParameters.Count == 0)
                targets.RemoveAll(target => !target.IsBranch);

            int processed = 0;
            var headerIssues = new List<string>();
            var nameCache = new Dictionary<ElementId, string>();
            var cmCache = new Dictionary<ElementId, ConnectorManager>();
            var diameterCache = new Dictionary<ElementId, double?>();
            string unconnected = ResolveUnconnectedValue(pipeConfig);

            var win = new ProgressWindow();
            try
            {
                var hwnd = Process.GetCurrentProcess().MainWindowHandle;
                new WindowInteropHelper(win).Owner = hwnd;

                win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                win.Initialize(targets.Count, "Mapping Pipe End Prep…", "Processing pipes and branch fittings…");
                win.Show();

                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

                var proximity = EndPrepProximity.Create(doc, activeView.Id, config.AutoConnectEndPrep);

                using (var tx = new Transaction(doc, "Map Pipe End Prep"))
                {
                    tx.Start();

                    foreach (var target in targets)
                    {
                        if (win.IsCanceled)
                            break;

                        var expected = ComputeExpectedEndPrep(
                            doc, target.Element, target.IsBranch, pipeConfig, unconnected,
                            nameCache, cmCache, proximity, out List<Element> neighbors);

                        WriteTextMapping(target.Element, end1, expected.End1);
                        WriteTextMapping(target.Element, end2, expected.End2);
                        WriteTextMapping(target.Element, endPrep, expected.EndPrep);

                        if (target.IsBranch && writeHeader)
                        {
                            Parameter destination = target.Element.LookupParameter(headerND);
                            double? diameter = MapFittingsCommand.GetLargestConnectedPipeDiameter(neighbors, diameterCache);
                            string issue = null;
                            if (destination == null)
                                issue = "parameter is missing";
                            else if (!diameter.HasValue)
                                issue = "no connected header pipe diameter was found";
                            else if (!MapFittingsCommand.TrySetHeaderND(destination, diameter.Value))
                            {
                                issue = destination.IsReadOnly
                                    ? "parameter is read-only and does not match the connected pipe; check the family formula or driving dimension"
                                    : "parameter could not be updated; check its type and constraints";
                            }
                            if (issue != null)
                                headerIssues.Add($"Branch {RevitApiCompatibility.GetElementIdValue(target.Element.Id)}: {issue}.");
                        }

                        processed++;
                        win.UpdateSmart(processed, targets.Count, $"Mapping… {processed} / {targets.Count}");
                    }

                    if (win.IsCanceled)
                    {
                        tx.RollBack();
                        win.Canceled("Mapping Cancelled", processed, "Mapping pipe end prep has been cancelled");
                        return Result.Cancelled;
                    }

                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit could not commit the end-prep mapping.");
                }

                string status = $"Processed {processed} pipes and branch fittings.";
                if (headerIssues.Count > 0)
                    status += $"\n\nCould not update \"{headerND}\" on {headerIssues.Count} branch fitting(s):\n"
                        + string.Join("\n", headerIssues);

                win.Done(status, targets.Count, headerIssues.Count > 0
                    ? "Pipe End Prep Completed with Warnings"
                    : "Mapping Pipe End Prep Completed");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                if (win.IsVisible) win.Close();
                message = ex.Message;
                return Result.Failed;
            }
            // no finally auto-close; user will click "Complete" or "Close" on the window
        }

        internal static IList<Element> CollectPipes(Document doc, ElementId viewId)
        {
            return new FilteredElementCollector(doc, viewId)
                .OfCategory(BuiltInCategory.OST_PipeCurves)
                .WhereElementIsNotElementType()
                .ToElements();
        }

        internal static IList<Element> CollectBranches(Document doc, ElementId viewId)
        {
            return new FilteredElementCollector(doc, viewId)
                .OfCategory(BuiltInCategory.OST_PipeFitting)
                .WhereElementIsNotElementType()
                .Where(element => element is FamilyInstance instance &&
                    $"{instance.Symbol?.Family?.Name} {instance.Name}"
                        .IndexOf("branch", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
        }

        internal static string ResolveUnconnectedValue(MapParameters pipeConfig)
        {
            return (pipeConfig?.Unconnected ?? string.Empty).Trim();
        }

        internal static (string End1, string End2, string EndPrep) ComputeExpectedEndPrep(
            Document doc,
            Element element,
            bool isBranch,
            MapParameters config,
            string unconnected,
            Dictionary<ElementId, string> nameCache,
            Dictionary<ElementId, ConnectorManager> cmCache,
            EndPrepProximity proximity,
            out List<Element> neighbors)
        {
            neighbors = null;
            var ordered = isBranch
                ? MapBranch(doc, element, config, unconnected, nameCache, cmCache, proximity, out neighbors)
                : MapPipe(doc, element, unconnected, nameCache, cmCache, proximity);

            return (
                ordered.c1Out ?? unconnected,
                ordered.c2Out ?? unconnected,
                ordered.prepOut ?? string.Empty);
        }

        private static (string c1Out, string c2Out, string prepOut) MapPipe(
            Document doc, Element pipe, string unconnected, Dictionary<ElementId, string> nameCache,
            Dictionary<ElementId, ConnectorManager> cmCache, EndPrepProximity proximity)
        {
            var pair = GetConnectedNames(doc, pipe, unconnected, nameCache, cmCache, proximity);
            return AlphabeticalReorder(pair.c1Name, pair.c2Name, pair.c1Element, pair.c2Element);
        }

        private static (string c1Out, string c2Out, string prepOut) MapBranch(
            Document doc, Element branch, MapParameters config, string unconnected,
            Dictionary<ElementId, string> nameCache, Dictionary<ElementId, ConnectorManager> cmCache,
            EndPrepProximity proximity, out List<Element> neighbors)
        {
            neighbors = MapFittingsCommand.GetConnectedMainEnds(branch, cmCache,
                owner => IsIgnoredConnection(owner, nameCache), proximity);
            Element first = neighbors.Count > 0 ? neighbors[0] : null;
            Element second = neighbors.Count > 1 ? neighbors[1] : null;
            string name1 = first == null ? unconnected : Elements.GetBestName(doc, first, nameCache);
            string name2 = second == null ? unconnected : Elements.GetBestName(doc, second, nameCache);
            string prep1 = first == null ? null : MapToEndPrep(name1, first);
            string prep2 = second == null ? null : MapToEndPrep(name2, second);

            string pipeCode = Elements.IsPipe(first) || Elements.IsPipe(second)
                ? Elements.Pipes.ConnectedPipeEndPrep
                : string.Empty;

            MapFittingsCommand.OrderEnds(pipeCode, ref name1, ref name2, ref prep1, ref prep2);
            if (config.EnableMapping)
            {
                prep1 = string.IsNullOrEmpty(prep1) ? config.Unconnected : prep1;
                prep2 = string.IsNullOrEmpty(prep2) ? config.Unconnected : prep2;
            }

            return (name1, name2, string.Join("-", new[] { prep1, prep2 }.Where(code => !string.IsNullOrEmpty(code))));
        }

        internal static bool EnsureMappingParametersReady(
            UIApplication uiapp,
            Document doc,
            string dialogTitle,
            string cancelDetail,
            IList<(string Label, string Name)> configuredParameters,
            ref IList<Element> pipes,
            ref IList<Element> fittings,
            Func<IList<Element>> recollectPipes,
            Func<IList<Element>> recollectFittings,
            out Result failureResult)
        {
            failureResult = Result.Succeeded;

            if (configuredParameters == null || configuredParameters.Count == 0)
                return true;

            var preflight = AnalyzeConfiguredParameters(doc, pipes, fittings, configuredParameters);

            var blockingProblems = preflight
                .Where(x => x.State != MappingParameterState.Usable && !CanAddBinding(x))
                .ToList();

            if (blockingProblems.Count > 0)
            {
                string blockingDetails = string.Join(
                    "\n",
                    blockingProblems.Select(FormatPreflightProblem));

                AppDialog.ShowDetailed(
                    uiapp,
                    dialogTitle,
                    "One or more configured mappings cannot be used safely.",
                    cancelDetail,
                    blockingDetails,
                    MessageDialogIcon.Warning);

                failureResult = Result.Cancelled;
                return false;
            }

            var missingParameters = preflight.Where(CanAddBinding).ToList();

            if (missingParameters.Count > 0)
            {
                string missingList = string.Join(
                    "\n",
                    missingParameters.Select(FormatPreflightProblem));

                int choice = AppDialog.Choose(
                    uiapp,
                    dialogTitle,
                    "Missing mapped parameter" + (missingParameters.Count == 1 ? string.Empty : "s"),
                    "The following Text instance mappings need project parameter bindings.\n\n" +
                    missingList +
                    "\n\nCreate or extend the bindings to the listed categories and continue, or cancel and adjust Configurations.",
                    new[]
                    {
                        "Create / assign missing parameter" +
                        (missingParameters.Count == 1 ? string.Empty : "s") +
                        " and continue"
                    },
                    0);

                if (choice != 0)
                {
                    failureResult = Result.Cancelled;
                    return false;
                }

                if (!TryEnsureMissingMappingParameters(uiapp, doc, missingParameters, out string createError))
                {
                    AppDialog.ShowDetailed(
                        uiapp,
                        dialogTitle,
                        "The missing mapping parameters could not be created or assigned.",
                        "No parameter values were changed.",
                        createError,
                        MessageDialogIcon.Error);

                    failureResult = Result.Failed;
                    return false;
                }

                pipes = recollectPipes();
                fittings = recollectFittings();
                preflight = AnalyzeConfiguredParameters(doc, pipes, fittings, configuredParameters);
                var remainingProblems = preflight
                    .Where(x => x.State != MappingParameterState.Usable)
                    .ToList();

                if (remainingProblems.Count > 0)
                {
                    AppDialog.ShowDetailed(
                        uiapp,
                        dialogTitle,
                        "The mapping parameters are still not ready.",
                        "No parameter values were changed.",
                        string.Join("\n", remainingProblems.Select(FormatPreflightProblem)),
                        MessageDialogIcon.Error);

                    failureResult = Result.Failed;
                    return false;
                }
            }

            return true;
        }

        internal static void AddConfiguredParameter(
            IList<(string Label, string Name)> parameters,
            string label,
            string name)
        {
            if (!string.IsNullOrWhiteSpace(name))
                parameters.Add((label, name.Trim()));
        }

        private static void WriteTextMapping(Element element, string parameterName, string value)
        {
            if (string.IsNullOrEmpty(parameterName))
                return;

            var parameter = element.LookupParameter(parameterName);
            if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.String)
                throw new InvalidOperationException($"The mapping for \"{parameterName}\" on element {element.Id} is unavailable or unwritable.");

            if (!string.Equals(parameter.AsString() ?? string.Empty, value, StringComparison.Ordinal) && !parameter.Set(value))
                throw new InvalidOperationException($"Revit could not write \"{parameterName}\" on element {element.Id}.");
        }


        private enum MappingParameterState
        {
            Usable,
            Missing,
            NeedsCategoryBinding,
            TypeBound,
            Partial,
            NonText,
            ReadOnly
        }

        private sealed class MappingParameterCheck
        {
            public string Label { get; set; }
            public string Name { get; set; }
            public BuiltInCategory Category { get; set; }
            public MappingParameterState State { get; set; }
            public string Detail { get; set; }
        }

        private static List<MappingParameterCheck> AnalyzeConfiguredParameters(
            Document doc,
            IList<Element> pipes,
            IList<Element> branches,
            IList<(string Label, string Name)> configuredParameters)
        {
            return AnalyzeCategoryParameters(doc, pipes, BuiltInCategory.OST_PipeCurves, configuredParameters)
                .Concat(AnalyzeCategoryParameters(doc, branches, BuiltInCategory.OST_PipeFitting, configuredParameters))
                .ToList();
        }

        private static List<MappingParameterCheck> AnalyzeCategoryParameters(
            Document doc,
            IList<Element> targets,
            BuiltInCategory category,
            IList<(string Label, string Name)> configuredParameters)
        {
            var results = new List<MappingParameterCheck>();
            if (targets.Count == 0)
                return results;

            foreach (var configured in configuredParameters)
            {
                var matchingParameters = targets
                    .Select(p => p.LookupParameter(configured.Name))
                    .ToList();

                int foundCount = matchingParameters.Count(p => p != null);

                if (foundCount == 0)
                {
                    Definition existingDefinition;
                    Binding existingBinding;

                    if (TryFindParameterBinding(
                            doc,
                            configured.Name,
                            out existingDefinition,
                            out existingBinding))
                    {
                        if (!IsTextDefinition(existingDefinition))
                        {
                            results.Add(new MappingParameterCheck
                            {
                                Label = configured.Label,
                                Name = configured.Name,
                                Category = category,
                                State = MappingParameterState.NonText,
                                Detail = "A project parameter with this name already exists, but it is not a Text parameter."
                            });
                            continue;
                        }

                        if (!(existingBinding is InstanceBinding))
                        {
                            results.Add(new MappingParameterCheck
                            {
                                Label = configured.Label,
                                Name = configured.Name,
                                Category = category,
                                State = MappingParameterState.TypeBound,
                                Detail = "A project parameter with this name already exists as a Type parameter. Pipe mapping requires an Instance parameter."
                            });
                            continue;
                        }

                        results.Add(new MappingParameterCheck
                        {
                            Label = configured.Label,
                            Name = configured.Name,
                            Category = category,
                            State = MappingParameterState.NeedsCategoryBinding,
                            Detail = "The Text instance project parameter is unavailable on the target elements."
                        });
                        continue;
                    }

                    results.Add(new MappingParameterCheck
                    {
                        Label = configured.Label,
                        Name = configured.Name,
                        Category = category,
                        State = MappingParameterState.Missing,
                        Detail = "The parameter is unavailable and no project binding exists."
                    });
                    continue;
                }

                if (foundCount != targets.Count)
                {
                    results.Add(new MappingParameterCheck
                    {
                        Label = configured.Label,
                        Name = configured.Name,
                        Category = category,
                        State = MappingParameterState.Partial,
                        Detail = $"The parameter exists on only {foundCount} of {targets.Count} targets in the active view. Automatic creation is blocked to avoid duplicate same-name parameters."
                    });
                    continue;
                }

                if (matchingParameters.Any(p => p.StorageType != StorageType.String))
                {
                    results.Add(new MappingParameterCheck
                    {
                        Label = configured.Label,
                        Name = configured.Name,
                        Category = category,
                        State = MappingParameterState.NonText,
                        Detail = "The parameter exists, but it is not a Text parameter."
                    });
                    continue;
                }

                if (matchingParameters.Any(p => p.IsReadOnly))
                {
                    results.Add(new MappingParameterCheck
                    {
                        Label = configured.Label,
                        Name = configured.Name,
                        Category = category,
                        State = MappingParameterState.ReadOnly,
                        Detail = "The parameter is read-only on at least one target."
                    });
                    continue;
                }

                results.Add(new MappingParameterCheck
                {
                    Label = configured.Label,
                    Name = configured.Name,
                    Category = category,
                    State = MappingParameterState.Usable,
                    Detail = "Writable Text parameter found on all targets."
                });
            }

            return results;
        }

        private static string FormatPreflightProblem(MappingParameterCheck item)
        {
            return $"• {GetCategoryLabel(item.Category)}: \"{item.Name}\" ({item.Label}). {item.Detail}";
        }

        private static string GetCategoryLabel(BuiltInCategory category)
        {
            return category == BuiltInCategory.OST_PipeCurves ? "Pipes" : "Pipe Fittings";
        }

        private static bool CanAddBinding(MappingParameterCheck check)
        {
            return check.State == MappingParameterState.Missing || check.State == MappingParameterState.NeedsCategoryBinding;
        }

        private static bool TryEnsureMissingMappingParameters(
            UIApplication uiapp,
            Document doc,
            IList<MappingParameterCheck> missingParameters,
            out string error)
        {
            error = string.Empty;

            if (uiapp == null || doc == null)
            {
                error = "Revit application or document is not available.";
                return false;
            }

            var requested = missingParameters
                .GroupBy(x => x.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (requested.Count == 0)
                return true;

            var revitApp = uiapp.Application;

            string previousSharedParameterFile = revitApp.SharedParametersFilename;
            string tempSharedParameterFile = null;

            try
            {
                using (var tx = new Transaction(doc, "Create Pipe Mapping Parameters"))
                {
                    tx.Start();

                    DefinitionFile temporaryDefinitionFile = null;
                    DefinitionGroup temporaryGroup = null;

                    foreach (var group in requested)
                    {
                        string parameterName = group.Key;
                        var requestedCategories = new List<Category>();
                        foreach (var categoryId in group.Select(check => check.Category).Distinct())
                        {
                            var category = doc.Settings.Categories.get_Item(categoryId);
                            if (category == null || !category.AllowsBoundParameters)
                                throw new InvalidOperationException(
                                    $"The {GetCategoryLabel(categoryId)} category does not allow bound project parameters in this document.");

                            requestedCategories.Add(category);
                        }

                        CategorySet categories = revitApp.Create.NewCategorySet();

                        Definition existingDefinition;
                        Binding existingBinding;

                        if (TryFindParameterBinding(
                                doc,
                                parameterName,
                                out existingDefinition,
                                out existingBinding))
                        {
                            if (!IsTextDefinition(existingDefinition))
                                throw new InvalidOperationException(
                                    $"\"{parameterName}\" already exists in the project, but it is not a Text parameter.");

                            var instanceBinding = existingBinding as InstanceBinding;
                            if (instanceBinding == null)
                                throw new InvalidOperationException(
                                    $"\"{parameterName}\" already exists as a Type parameter. " +
                                    "Pipe mapping requires a Text instance parameter, so the plugin will not create a duplicate parameter with the same name.");

                            CollectExistingCategories(doc, existingDefinition, instanceBinding, categories);
                            var additionalCategories = requestedCategories
                                .Where(category => !CategorySetContains(categories, category))
                                .ToList();
                            if (additionalCategories.Count == 0)
                                continue;

                            foreach (Category category in additionalCategories)
                                categories.Insert(category);

                            var newBinding = revitApp.Create.NewInstanceBinding(categories);
                            if (!ReInsertParameterBinding(doc, existingDefinition, newBinding))
                                throw new InvalidOperationException($"Revit could not extend the binding for \"{parameterName}\".");

                            continue;
                        }

                        if (temporaryDefinitionFile == null)
                        {
                            tempSharedParameterFile = CreateTemporarySharedParameterFile();
                            revitApp.SharedParametersFilename = tempSharedParameterFile;
                            temporaryDefinitionFile = revitApp.OpenSharedParameterFile();

                            if (temporaryDefinitionFile == null)
                                throw new InvalidOperationException(
                                    "Revit could not open the temporary shared parameter file used to create the mapping parameters.");

                            temporaryGroup = temporaryDefinitionFile.Groups.get_Item("Parallel Systems Pipe Mapping")
                                             ?? temporaryDefinitionFile.Groups.Create("Parallel Systems Pipe Mapping");
                        }

                        ExternalDefinition definition = CreateTextExternalDefinition(
                            temporaryGroup,
                            parameterName);

                        foreach (Category category in requestedCategories)
                            categories.Insert(category);
                        InstanceBinding binding = revitApp.Create.NewInstanceBinding(categories);

                        if (!InsertParameterBinding(doc, definition, binding))
                            throw new InvalidOperationException(
                                $"Revit could not create the Text instance parameter \"{parameterName}\".");
                    }

                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit could not commit the end-prep parameter bindings.");
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                bool sharedParameterPathRestored = false;

                try
                {
                    revitApp.SharedParametersFilename = previousSharedParameterFile ?? string.Empty;
                    sharedParameterPathRestored = true;
                }
                catch
                {
                    // If Revit refuses to restore the prior path, keep the temporary file
                    // rather than leave Revit pointing at a path that has already been deleted.
                }

                if (sharedParameterPathRestored &&
                    !string.IsNullOrWhiteSpace(tempSharedParameterFile))
                {
                    try
                    {
                        if (File.Exists(tempSharedParameterFile))
                            File.Delete(tempSharedParameterFile);
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static bool TryFindParameterBinding(
            Document doc,
            string parameterName,
            out Definition definition,
            out Binding binding)
        {
            definition = null;
            binding = null;

            if (doc == null || string.IsNullOrWhiteSpace(parameterName))
                return false;

            DefinitionBindingMapIterator iterator = doc.ParameterBindings.ForwardIterator();
            iterator.Reset();

            while (iterator.MoveNext())
            {
                Definition candidate = iterator.Key;
                if (candidate == null ||
                    !string.Equals(candidate.Name, parameterName.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                definition = candidate;
                binding = iterator.Current as Binding;
                return true;
            }

            return false;
        }

        private static void CollectExistingCategories(
            Document doc, Definition definition, InstanceBinding binding, CategorySet categories)
        {
            foreach (Category current in binding.Categories)
            {
                if (current != null && !CategorySetContains(categories, current))
                    categories.Insert(current);
            }

            // BindingMap can expose one entry per category for the same project definition.
            if (!(definition is InternalDefinition internalDefinition))
                return;

            var iterator = doc.ParameterBindings.ForwardIterator();
            iterator.Reset();
            while (iterator.MoveNext())
            {
                if (!(iterator.Key is InternalDefinition candidate) ||
                    !candidate.Id.Equals(internalDefinition.Id) ||
                    !(iterator.Current is InstanceBinding candidateBinding))
                    continue;

                foreach (Category current in candidateBinding.Categories)
                {
                    if (current != null && !CategorySetContains(categories, current))
                        categories.Insert(current);
                }
            }
        }

        private static bool CategorySetContains(CategorySet categories, Category category)
        {
            if (categories == null || category == null)
                return false;

            foreach (Category current in categories)
            {
                if (current != null && SameCategory(current, category))
                    return true;
            }

            return false;
        }

        private static bool SameCategory(Category left, Category right)
        {
            if (left == null || right == null)
                return false;

            return RevitApiCompatibility.GetElementIdValue(left.Id) ==
                   RevitApiCompatibility.GetElementIdValue(right.Id);
        }

        private static bool IsTextDefinition(Definition definition)
        {
            if (definition == null)
                return false;

#if REVIT2021
            return definition.ParameterType == ParameterType.Text;
#else
            ForgeTypeId dataType = definition.GetDataType();
            return dataType != null && dataType.Equals(SpecTypeId.String.Text);
#endif
        }

        private static ExternalDefinition CreateTextExternalDefinition(
            DefinitionGroup group,
            string parameterName)
        {
            if (group == null)
                throw new ArgumentNullException(nameof(group));

#if REVIT2021
            var options = new ExternalDefinitionCreationOptions(
                parameterName,
                ParameterType.Text);
#else
            var options = new ExternalDefinitionCreationOptions(
                parameterName,
                SpecTypeId.String.Text);
#endif

            options.GUID = GetStablePipeMappingParameterGuid(parameterName);
            options.Visible = true;
            options.UserModifiable = true;
            options.Description = "Parallel Systems pipe mapping parameter.";

            ExternalDefinition definition = group.Definitions.Create(options) as ExternalDefinition;
            if (definition == null)
                throw new InvalidOperationException(
                    $"Revit could not create the shared definition for \"{parameterName}\".");

            return definition;
        }

        private static bool InsertParameterBinding(
            Document doc,
            Definition definition,
            InstanceBinding binding)
        {
#if REVIT2024_OR_GREATER
            return doc.ParameterBindings.Insert(definition, binding, GroupTypeId.Data);
#else
            return doc.ParameterBindings.Insert(definition, binding, BuiltInParameterGroup.PG_DATA);
#endif
        }

        private static bool ReInsertParameterBinding(
            Document doc,
            Definition definition,
            InstanceBinding binding)
        {
#if REVIT2024_OR_GREATER
            return doc.ParameterBindings.ReInsert(
                definition,
                binding,
                definition.GetGroupTypeId());
#else
            return doc.ParameterBindings.ReInsert(
                definition,
                binding,
                definition.ParameterGroup);
#endif
        }

        private static string CreateTemporarySharedParameterFile()
        {
            string directory = Path.Combine(
                Path.GetTempPath(),
                "ParallelSystemsPlugin");

            Directory.CreateDirectory(directory);

            string path = Path.Combine(
                directory,
                "PipeMappingParameters_" + Guid.NewGuid().ToString("N") + ".txt");

            string content =
                "# This is a Revit shared parameter file.\r\n" +
                "# Do not edit manually.\r\n" +
                "*META\tVERSION\tMINVERSION\r\n" +
                "META\t2\t1\r\n" +
                "*GROUP\tID\tNAME\r\n" +
                "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\r\n";

            File.WriteAllText(path, content, new UTF8Encoding(false));
            return path;
        }

        private static Guid GetStablePipeMappingParameterGuid(string parameterName)
        {
            string seed =
                "ParallelSystemsPlugin|PipeMapping|" +
                (parameterName ?? string.Empty).Trim().ToUpperInvariant();

            byte[] hash;
            using (SHA256 sha = SHA256.Create())
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(seed));

            byte[] guidBytes = new byte[16];
            Array.Copy(hash, guidBytes, guidBytes.Length);

            // Mark the generated value as a name-based UUID-like identifier while keeping
            // it deterministic across projects and Revit versions for the same parameter name.
            guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x50);
            guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);

            return new Guid(guidBytes);
        }

        // ===== Mapping helpers (same logic as your Python) =====

        private static (string c1Name, string c2Name, Element c1Element, Element c2Element) GetConnectedNames(
            Document doc,
            Element pipe,
            string unconnected,
            Dictionary<ElementId, string> nameCache,
            Dictionary<ElementId, ConnectorManager> cmCache,
            EndPrepProximity proximity)
        {
            string startName = unconnected ?? string.Empty;
            string endName = unconnected ?? string.Empty;

            Element c1Element = null;
            Element c2Element = null;

            var lc = pipe.Location as LocationCurve;
            if (lc == null || lc.Curve == null)
                return (startName, endName, c1Element, c2Element);

            XYZ startPt = lc.Curve.GetEndPoint(0);
            XYZ endPt = lc.Curve.GetEndPoint(1);

            var cm = GetConnectorManager(pipe, cmCache);
            if (cm == null) return (startName, endName, c1Element, c2Element);

            foreach (Connector conn in cm.Connectors)
            {
                foreach (Connector aref in conn.AllRefs)
                {
                    if (proximity != null && aref.ConnectorType == ConnectorType.Logical)
                        continue;

                    Element owner = aref.Owner;
                    if (owner == null || owner.Id == pipe.Id) continue;


                    if (owner.Category != null &&
                        owner.Category.Name?.IndexOf("System", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;

                    var finalOwner = GetValidConnectedElement(doc, owner, pipe, nameCache, cmCache, new HashSet<long>());
                    if (finalOwner == null) continue;

                    string compName = Elements.GetBestName(doc, finalOwner, nameCache);

                    if (conn.Origin.IsAlmostEqualTo(startPt)) 
                    {
                        c1Element = finalOwner;
                        startName = compName; 
                    }
                    else if (conn.Origin.IsAlmostEqualTo(endPt)) 
                    {
                        c2Element = finalOwner;
                        endName = compName; 
                    }
                }
            }

            if (proximity != null && (c1Element == null || c2Element == null))
            {
                long pipeId = RevitApiCompatibility.GetElementIdValue(pipe.Id);
                foreach (Connector conn in cm.Connectors)
                {
                    Element candidate = proximity.GetNeighbor(conn);
                    if (candidate == null)
                        continue;

                    bool atStart = c1Element == null && conn.Origin.IsAlmostEqualTo(startPt);
                    bool atEnd = c2Element == null && conn.Origin.IsAlmostEqualTo(endPt);
                    if (!atStart && !atEnd)
                        continue;

                    var finalOwner = GetValidConnectedElement(doc, candidate, pipe, nameCache, cmCache,
                        new HashSet<long> { pipeId });
                    if (finalOwner == null)
                        continue;

                    string name = Elements.GetBestName(doc, finalOwner, nameCache);
                    if (atStart)
                    {
                        c1Element = finalOwner;
                        startName = name;
                    }
                    else
                    {
                        c2Element = finalOwner;
                        endName = name;
                    }
                }
            }

            return (startName, endName, c1Element, c2Element);
        }

        private static Element GetValidConnectedElement(
            Document doc,
            Element elem,
            Element comingFrom,
            Dictionary<ElementId, string> nameCache,
            Dictionary<ElementId, ConnectorManager> cmCache,
            HashSet<long> visited)
        {
            if (elem == null) return null;
            long id = RevitApiCompatibility.GetElementIdValue(elem.Id);
            if (visited.Contains(id)) return null;
            visited.Add(id);


            
            if (Elements.IsPipe(elem) || !IsIgnoredConnection(elem, nameCache))
                return elem;

            var cm = GetConnectorManager(elem, cmCache);
            if (cm == null) return null;

            foreach (Connector c in cm.Connectors)
            {
                foreach (Connector r in c.AllRefs)
                {
                    var owner = r.Owner;
                    if (owner == null || owner.Id == elem.Id || owner.Id == comingFrom.Id)
                        continue;

                    var result = GetValidConnectedElement(doc, owner, elem, nameCache, cmCache, visited);
                    if (result != null) return result;
                }
            }
            return null;
        }

        private static ConnectorManager GetConnectorManager(Element e, Dictionary<ElementId, ConnectorManager> cmCache)
        {
            if (e == null) return null;
            if (cmCache.TryGetValue(e.Id, out var cm)) return cm;

            ConnectorManager outCm = null;

            if (e is FamilyInstance fi)
                outCm = fi.MEPModel?.ConnectorManager;

            if (outCm == null && e is MEPCurve mc)
                outCm = mc.ConnectorManager;

            cmCache[e.Id] = outCm;
            return outCm;
        }

        private static string GetBestName(Document doc, Element e, Dictionary<ElementId, string> cache)
        {
            if (e == null) return "Unnamed";
            if (cache.TryGetValue(e.Id, out var cached)) return cached;

            string result = "Unnamed";

            try
            {
                var p = e.LookupParameter("Description BOM");
                if (p != null && p.HasValue)
                {
                    var s = p.AsString();
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        result = s;
                        cache[e.Id] = result;
                        return result;
                    }
                }
            }
            catch { }

            try
            {
                var typeElem = doc.GetElement(e.GetTypeId());
                if (typeElem != null)
                {
                    var nameParam = typeElem.get_Parameter(BuiltInParameter.SYMBOL_NAME_PARAM);
                    if (nameParam != null && nameParam.HasValue)
                    {
                        string tn = nameParam.AsString();
                        if (!string.IsNullOrWhiteSpace(tn))
                        {
                            result = tn;
                            cache[e.Id] = result;
                            return result;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(typeElem.Name))
                    {
                        result = typeElem.Name;
                        cache[e.Id] = result;
                        return result;
                    }
                }
            }
            catch { }

            if (!string.IsNullOrWhiteSpace(e.Name))
                result = e.Name;

            cache[e.Id] = result;
            return result;
        }

        private static bool IsWeld(Element e, Dictionary<ElementId, string> nameCache)
        {
            string nm = Elements.GetBestName(e.Document, e, nameCache).ToLowerInvariant();
            return nm.Contains("weld");
        }

        private static bool IsInsulation(Element e)
        {
            try
            {
                var cat = e.Category;
                return cat != null && cat.Name != null &&
                       cat.Name.IndexOf("insulations", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        private static bool IsNonConnector(Element e)
        {
            try
            {
                if (e is FamilyInstance fi && fi.Symbol?.Family != null)
                {
                    string fam = fi.Symbol.Family.Name ?? string.Empty;
                    return fam.IndexOf("non-connector", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { }
            return false;
        }

        private static bool IsIgnoredConnection(Element element, Dictionary<ElementId, string> nameCache)
        {
            return Elements.Pipes.IsIgnoreComponents(element, nameCache)
                || Elements.Pipes.IsIgnoreComponentsByCat(element)
                || Elements.Pipes.IsIgnoreComponentsByFamName(element);
        }

        private static string MapToEndPrep(string name, Element connectedElement)
        {
            if (Elements.IsPipe(connectedElement))
                return Elements.Pipes.ConnectedPipeEndPrep;

            if (connectedElement == null || string.IsNullOrWhiteSpace(name) || name == "Unconnected")
                return null;

            string code = Elements.Pipes.GetElementValue(name);
            if (!string.IsNullOrEmpty(code))
                return code;

            var family = (connectedElement as FamilyInstance)?.Symbol?.Family?.Name;
            return string.IsNullOrWhiteSpace(family) ? null : Elements.Pipes.GetElementValue(family);
        }

        private static (string c1Out, string c2Out, string prepOut) AlphabeticalReorder(string c1Name, string c2Name, Element c1Element, Element c2Element)
        {
            var pairs = new List<(string Code, string Name)>
            {
                (MapToEndPrep(c1Name, c1Element), c1Name),
                (MapToEndPrep(c2Name, c2Element), c2Name)
            };
            pairs.Sort((a, b) => string.CompareOrdinal(a.Code, b.Code));
            string prep = string.Join("-", pairs.Select(pair => pair.Code).Where(code => !string.IsNullOrEmpty(code)));
            return (pairs[0].Name, pairs[1].Name, prep);
        }

    }
}
