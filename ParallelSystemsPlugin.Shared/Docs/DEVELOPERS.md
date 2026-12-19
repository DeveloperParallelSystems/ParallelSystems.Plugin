# Developer Notes

## Current Internal Build

- Revit plugin version: **1.19.3**
- Release: **Internal / Unreleased**
- Monitoring architecture generation: **V2**
- Production tracker schema: **3**
- Backend tracker compatibility: **2 and 3**
- Supported Revit adapters: **2021 through 2026**
- Native STEP export: **Revit 2025 and 2026**

The monitoring architecture V2 label is not the Revit plugin release number. Backend and Frontend package metadata can remain 2.0.0 as architecture/application metadata. The user-facing Revit product, Revit assemblies, About screen, and production tracker pluginVersion must identify the plugin as 1.19.3.

## Authoritative Version Sources

`ParallelSystems.Plugin/Directory.Build.props` sets:

```text
Version                 1.19.3
AssemblyVersion         1.19.3.0
FileVersion             1.19.3.0
InformationalVersion    1.19.3
```

`IncludeSourceRevisionInInformationalVersion` is false.

`AboutDialog.xaml.cs` reads AssemblyInformationalVersion first, falls back to file/assembly version, removes any +sourceRevision suffix, and trims a final .0 field.

`TimesheetTracker.cs` uses the same assembly informational version, strips a +suffix, trims .0, and sends 1.19.3 in TrackerCheckpointRequest.PluginVersion. It sends SchemaVersion 3 when the tracker is enabled.

## Project Launch Architecture

`ProjectLaunchCommand` owns one modeless `ProjectLaunchWindow`, one `ExternalEvent`, and one `ProjectSetupExternalEventHandler` per Revit process. The window queues a request containing simple UI state; the handler resolves `UIApplication.ActiveUIDocument` at execution time and delegates all Revit API access to `ProjectSetupService`. No live `Document` or `Element` wrapper is retained by the window. View activation silently refreshes an open Project Launch window so switching projects cannot leave stale project data displayed.

`ProjectSetupStorage` stores schema-versioned 01.1 data on `Document.ProjectInformation` using the stable schema GUID `9bca1054-8655-4c43-9af8-d7607fd2a111`. Project Name and Project Number use their built-in Project Information parameters. Manager and Overseer mirror matching writable string parameters when present and otherwise remain in Extensible Storage. Storage and parameter writes use transactions; `EnableWorksharing`, `EnableCloudWorksharing`, and native command posting run with no transaction open.

`ProjectSetupValidator` is read-only and version-independent. It evaluates actual worksharing/cloud flags, workset names, loaded required link types, host Grid/Level monitoring evidence, confirmations, and explicit not-applicable reasons. Historical completion metadata is separate from current compliance.

All native-command differences are confined to `Compatibility/RevitApiCompatibility.cs`. Revit 2022–2026 compile the `SaveAsCloudModel`, `ManageLinks`, and `CopyMonitorSelectLink` postable commands. The Revit 2021 compile excludes the unavailable enum members and reports a manual handoff for cloud saving and Copy/Monitor; it still posts Manage Links. No undocumented command identifiers, keyboard automation, OAuth credentials, or APS project/folder IDs are used.

## Release Focus in 1.19.3

- `DuplicateAssembliesCommand`, `DuplicateAssembliesDialog`, and `DuplicateAssembliesSummaryDialog` discover assembly groups in the active model view, apply `AssemblyNameReplacementRule` find/replace substitutions outside the final number, and run `AssemblyBatchDuplicationService.ExecuteGroupBatch` with per-instance `TransactionGroup` isolation and ZIP log export.
- `AssemblyDuplicationEngine` and `AssemblyDestinationLevelService` support group marker reuse (`PreexistingAssemblyTypeIds`), `PipeAccessory` and `MechanicalEquipment` elements, mixed-source-level datums, 3-stage `SubTransaction` copy fallbacks, and tolerance-aware MEP drift correction.
- `AssemblyDocumentationDuplicationService` omits BOM detail groups and lower-right QR `ImageInstance` elements, applies optional sheet `Revision` assignments (with Per-Sheet numbering handled in `AssemblyGroupPlanningService.CollectRevisionOptions`), copies relative 2D crop/clipping planes (`ApplyRelative2DClippingPlanes`), syncs `OST_Viewers` section markers (`SyncSectionMarkersAndVisibility`), and resolves `:0:INSTANCE:` `PlanarFace` and `LinearCurve` dimension references.
- `Build/RevitAdapter.Common.targets` (`DeployParallelSystemsPluginToRevit`) preserves `Config\` and `Logs\` folders across deployments.

## Release Focus in 1.19.2

- `PipeSlopeConfig.AcceptedTolerance`, `Config.GetDefaultConfig()`, and `PipeSlopeCheckCommand` default to `0.01` degrees.
- `Configurations.xaml` places `Number of Decimals:` at the bottom of `Pipe Weight > Map Parameters`.
- `PipeWeightCommand` reuses `MapPipesCommand.EnsureMappingParametersReady` to preflight, prompt, and create/extend missing Text instance parameter bindings on `Pipes` and `Pipe Fittings`.
- `MapPipesCommand.ResolveUnconnectedValue` preserves a blank `Unconnected` string (`""`) when `EnableMapping` is unchecked instead of substituting `"Unconnected"`.
- `AboutDialog`, `ConfirmApplyRenameSheetDialog`, `ProgressWindow`, and `StartupSplashWindow` set `Icon = AppDialog.LoadWindowIcon()`.

## Release Focus in 1.19.1

- In Revit 2025 and 2026, `PdfRuntime` looks up loaded dependencies in `AssemblyLoadContext.Default` and limits PDF conflict checks to names in `PreferredLoadOrder`. This excludes the unsigned `PdfSharp` reported with DiRoots ProSheets 2.5.0.0 and ignores assemblies in isolated contexts. Signature and location checks still apply to `PdfSharp-gdi` and the other expected PDF libraries. Run `--pdf-compatibility` and `--pdf-conflict` in separate LayoutTests processes to test rendering and rejection of an unsigned same-name assembly.
- `EndPrepFilter` assigns unique non-white colors from `DefaultPalette` (with a golden-angle HSV fallback) to generated filters and upgrades unassigned white `(255, 255, 255)` entries without colliding with existing colors. `Configurations.xaml.cs` writes the matched list back to `ToolsConfig.EndPrepFilterConfigs` on Save.
- `CheckEndPrepMappingCommand` (registered under `Tools > End Prep Check`) reuses `MapPipesCommand.ComputeExpectedEndPrep` in read-only mode across active-view pipes and matching branch fittings, calling `IsolateElementsTemporary` on any misaligned elements.
- `Configurations.xaml` places `AutoConnectEndPrepThresholdTextBox` and `AutoConnectEndPrepCheckBox` inside `Map Parameters` on the `Pipe End Prep` tab.
- `RenamingConfig.CsvPath` is selected as a folder path in `Configurations`; `AssemblyCSVHelpers.ResolveProjectCsvPath` names exported CSVs after the Revit project (`ProjectInformation.Name` fallback to `doc.Title`), while `RenameImportCommand` prompts the user with `OpenFileDialog` starting in that folder.
- `BomPipeReport.GetPipeDescription` checks `BOM Description`, `Description BOM`, `Procurement Description`, `Segment Description`, and `Description` (matching `BomAccessoryReport` parameter priority), and `BomPipeReport.BuildReportNote` appends `"Please include additional lengths for offcuts when procuring pipe material."` when any reusable offcut's `UsedMm` is lower than `cfg.OffcutThreshold`.
- `BomAccessoryReport.BuildDescription` returns `detail` directly when it already contains `identity` or `familyName`.
- `LabelReport` keeps the `Project Phase` column empty.

## Release Focus in 1.18.7

- `BomFittingReport.TypeSortOrder` gives WELD the highest sort key so it follows OTHER and unmapped categories. `PrepareSections` applies this order within each package or the combined list.
- `SiteMeasureNote` returns an empty string when `IncludeSiteMeasure` is enabled. Otherwise Excel uses `RowKind.RedNote` on every sheet and PDF uses the red and bold options on `PdfLayoutHelpers.AddFooter`. Bold defaults to false for other callers.
- `LabelReport.SortLabels` sorts before Excel and PDF export. Package takes priority when grouping is enabled. `GetMarkSortKey` separates the numeric part from trailing letters. Suffix comparison ignores case and spool number breaks ties. Unparseable marks sort last. The original mark text stays unchanged.
- `FittingReportTests` covers all eight combinations of package grouping, weld inclusion and site-measure inclusion on master and package sheets. `LabelDescriptionTests` covers numeric order, duplicate marks and single- and multi-letter suffixes in both grouping modes.
- Run `dotnet run --project ParallelSystemsPlugin.LayoutTests -- --fitting` from the repository root for both sets of checks. The full suite also reports a Cut List layout mismatch for multiple packages with grouping and extra worksheets disabled. Verify live Revit exports and PDF footer rendering before release.

## Release Focus in 1.18.6

- Generate STEP configuration uses actual cutting eligibility, preserves existing export paths, and validates requested fit-up settings. The configuration window is screen-centered and uses rounded outline action buttons matching the custom message dialog. The visual-only limitation is retained in export reporting rather than repeated in the configuration panel.
- The visual-only fit-up pass reuses resolved perpendicular radial SET-ON connections, validates the proposed references against the existing generated exterior cylinder, and uses the same project-to-export centre translation as the solid. Two or four references are supported; the provisional setback is 1 mm. The AP242 postprocessor appends separate labelled trimmed curves only after verifying the expected single-solid representation, millimetre units, identity assembly placement and cylinder frame.
- Both sides of a selected connection must have valid plans; an unsuccessful staged STEP marking batch retains unmarked solids. The user confirmed the local visual marking implementation is satisfactory; complete cross-version regression testing is not established. Marking is not validated for CAM or fabrication.
- Verify centralized Directory.Build.props locally before building; the supplied archive did not include it. The proposed version increments the preceding 1.18.5 internal configuration build; verify the local root version props.

## Release Focus in 1.18.3

- Revit 2021–2026 adapters inherit version metadata from Directory.Build.props; adapter projects do not override Version.
- Assembly Register totals Qty on the main sheet, package sheets and PDF. Procurement descriptions retain model material/specification text instead of synthesized fitting or label values.
- Field Material intentionally uses Description only, with the approved Victaulic rigid/flexible short-name exceptions. Family/type names are classification evidence and are not printed in that report's description.
- Run `dotnet run --project ParallelSystemsPlugin.LayoutTests -p:DeployToRevitOnBuild=false -- --description-audit` to verify the report description and total regressions.

## Release Focus in 1.17.10

- Configuration: a read-only Fabrication tab presents six Atlas ASME B16.5 class tables, four AS 2129 tables, PN16 AS 4087, and PN16 EN 1092 from the Section 3 manual. It builds the correct nominal-size and dimension columns for the selected table, including the distinct PN16 thickness fields, swaps between the ASME/ANSI and common table-flange diagrams, and resolves the packaged data, diagrams, and offline PDF beside the executing add-in before checking the shared ProgramData installer location.
- Fabrication STEP: when selected source elements contain flanges, the command prompts for original or Atlas-configured flange geometry. Original mode returns Fine-detail source solids before all bore/chamfer/drilling rules. Atlas mode resolves one exact Section 3 table from the family/type name and physical-connector nominal diameter, procedurally rebuilds supported bodies, guarantees a full-depth central opening for non-blind flanges, and applies the row's hole count, diameter, and pitch-circle diameter. Hole axes use a half-pitch angular offset and full-body cutters so they straddle the flange centreline axes and pass through the complete generated thickness.
- Slip-on fit-up: Atlas table/plate SOW joints treat the Revit connector as the design connection datum. `FabricationStepService.FlangeFitUp.cs` resolves the populated DN-band setback (6 mm through DN125; 10 mm from DN150), then validates the pipe OD, generated bore, axis, setback, and positive insertion before `PipeGeometry` extends only the physical pipe endpoint. The flange body/mating face is not translated. Both band values are editable project/WPS configuration.
- Validation: missing metadata, disagreeing physical connector sizes, ambiguous catalog rows, unusable dimensions, or Boolean cutters that do not remove material remain blocking conditions rather than guessed geometry.
- Pipe End Prep: End 1, End 2, and End Prep are optional independent outputs. Mapping preflight validates complete writable Text instance coverage, offers to create or extend compatible project-parameter bindings for Pipes, and revalidates before modifying elements.

## Release Focus in 1.17.9

- Cut-list output dispatch is separated from `ExportPdfReport`, which cannot be inlined. Excel cut-list generation must not call `PdfRuntime.EnsureInitialized`, register a PDF resolver, or load PDF rendering assemblies. PDF initialization runs only before the PDF renderer. This keeps the Excel path independent of other add-ins' PDFsharp/MigraDoc libraries without modifying those add-ins or relaxing PDF validation.
- Multi-package Procurement Excel reports generally use a flat, ungrouped master list as the first worksheet. BOM-CUT LIST always retains the detailed cutting plan with stock-pipe IDs and per-pipe waste. Its main Excel plan groups by material and size, adding package boundaries only when `GroupByPackage` is enabled; total waste uses the same grouping. Combined Excel groups retain each cut's source package in its data row. PDF retains its package sections and package-separated packing/totals. Package-specific worksheets are added only when `CreatePackageWorksheets` is enabled, with package-only packing/totals and safe unique worksheet names. Single-package reports retain only the first worksheet.

## Release Focus in 1.17.8

- Development Mode: environment-variable gating, a per-process password challenge, explicit opt-out behavior, no timesheet tracker startup, and a persistent ribbon indicator.
- Development tools: enable/disable command files and an internal Word operating guide.
- Reconnect: successful normal authorization now enters the same `StartAuthorizedServices` path as startup, creating the tracker and requesting an Outbox flush.

## Release Focus in 1.17.7

- Procurement: active-view `Filter Items`, Excel/PDF selection, reusable-offcut threshold, corrected Cut List and Pipe Report calculations, package-aware Fitting and Field Material output, bounded Victaulic coupling traversal to a pipe assembly using the Assembly Register naming rule, and standardized workbook layout.
- Fabrication: continuous-top capability diagnostics, expanded minified JSON diagnostics, branch topology/surface validation, additional geometry fallbacks, and current shaped-branch connection and selection handling.

## Fabrication STEP Performance in 1.17.6

`FabricationStepService.Performance.cs` owns a run-scoped cache that exists only during one STEP generation command. It caches Revit data that is repeatedly requested by independent rules:

- normalized source classification inputs and classification results;
- family/type elements;
- a bounded cache of extracted source solids;
- source bounding boxes, centres, and extents;
- element display names;
- successful and failed pipe-dimension resolution;
- straight-pipe axis data used by pipe generation and spatial branch resolution;
- resolved connections across transparent weld/non-connector helpers.

The cache is thread-local and document-scoped. It is disposed before the command returns, so no geometry, element wrappers, or parameter values are reused after document changes.

`BuildDocumentNominalDimensionMap` still uses the selected-scope bounding envelope, but now performs full dimension resolution only for pipe nominal sizes requested by selected fitting connectors. Do not remove the selected-scope or nominal-size filters.

Do not parallelize Revit collectors, connector access, geometry extraction, Boolean operations, DirectShape creation, or STEP export. Revit API objects are document-bound and must remain on the Revit API thread.

The largest remaining cost for large valid packages is expected to be actual solid generation, Boolean subtraction, DirectShape creation, Revit regeneration, and native STEP export. Those stages cannot be safely cached across runs without risking stale or incorrect fabrication output.

## Solution Layout

- `RevitPlugin/` - Revit adapters, shared ribbon commands, reports, configuration, Fabrication STEP, authorization, and silent timesheet tracking.
- `ParallelSystemsPlugin.Shared/Timesheets/TrackerCheckpointModels.cs` - plugin-owned checkpoint transport models. The server maintains its own matching API models.
- `Backend/` - ASP.NET Core API, authorization, ingestion, PostgreSQL access, Task Mapping, billing, and Timesheets.
- `Frontend/` - React monitoring application.
- `scripts/` - local stack, tracker configuration, test checkpoint, and failed-message recovery.
- `docs/` - architecture, mapping, policy, deployment, validation, migration, and tests.

Do not reintroduce MSMQ, the old Activity Queue Service, or SQLite as the central database.

## Active Revit Ribbon

`App.BuildRibbon` creates these panels:

- Property Mapping
- Procurement
- Fabrication
- Settings
- Tools
- About

Active commands are:

```text
Property Mapping
- Map Pipe End Prep
- Clear Pipe End Prep
- Map Fittings End Prep
- Clear Fittings End Prep
- Pipe Weight
- Clear Pipe Weight

Procurement
- Export BOM
- Filter Items
- Publish BOM

Fabrication
- Fabrication STEP
- Export Diagnostics
- Show Ready

Settings
- Configurations

Tools
- Elevation Check
- Renaming / Import CSV
- Renaming / Export CSV
- Sheet Number Check
- Pipe Length Check / Apply Pipe Filter
- Pipe Length Check / Clear Pipe Filter
- End Prep Check / Apply End Prep Filter
- End Prep Check / Clear End Prep Filter
- End Prep Check / Check End Prep Mapping
- BOM Check

About
- About and Manual
- About Us
```

Header ND and Detailing command classes remain in source but are not built onto the active ribbon. Documentation must not present them as available commands.

## Configuration UI

`UI/Dialogs/Configurations.xaml` contains six active TabItems:

- Pipe End Prep
- Fittings End Prep
- Pipe Weight
- Procurement
- Fabrication
- Tools

The Procurement tab provides an Excel/PDF radio choice plus stock length, blade thickness, negative allowance, and offcut-threshold inputs. New configuration defaults select Excel, exclude site-measured work, and use a 3500 mm reusable-offcut threshold.

The Fabrication tab and Atlas STEP lookup both load the packaged `Atlas-Flange-Dimensions.psv` through `AtlasFlangeReferenceCatalog`. The read-only view covers six ASME B16.5 classes, AS 2129 Tables D/E/F/H, PN16 AS 4087, and PN16 EN 1092. Its component type, reference-table, and nominal-size selectors filter the in-memory view only; version 1.18.3 does not persist user edits or overrides. During STEP generation, `FabricationStepService.FlangeGeometry.cs` matches the same immutable data by a supported table token in the flange family/type name plus the nominal diameter of its round physical connectors.

The Pipe End Prep tab trims saved output names and treats blank End 1, End 2, or End Prep fields as intentionally unmapped. `MapPipesCommand` preflights each non-blank name across the active-view pipes. Partial presence, non-Text storage, read-only parameters, and type bindings block the command before its mapping transaction. Missing definitions are created through a temporary shared-parameter file with a deterministic name-derived GUID and bound as Text instance parameters to Pipes; compatible existing instance bindings are extended to include Pipes. The prior shared-parameter-file path is restored, the temporary file is removed when safe, and fresh pipe wrappers are collected for a second preflight before mapping.

Any documentation update should be checked against this XAML and its code-behind rather than copied from an older manual.

## Authorization Flow

### Optional development bypass

`App.IsDevelopmentServerBypassEnabled()` first checks whether the `PARALLEL_SYSTEMS_DEVELOPMENT_MODE` environment variable is exactly `1`. When it is, the plugin prompts for the password embedded in `App.cs` and caches the result only for the current Revit process. An incorrect password leaves the prompt open for another attempt. Choosing `Do not enable development mode` or closing the prompt disables development mode for the remainder of that Revit session. A successful entry skips authorization, enables protected-command checks through `IsUserAuthorized`, and deliberately leaves `_timesheetTracker` null. Closing and reopening Revit clears the cached result and requires the password again. Tracker settings cannot enable this mode.

After development mode is unlocked, `App.BuildRibbon` adds a disabled `DEVELOPMENT MODE ACTIVE / NO TRACKING` indicator panel using the Parallel Systems logo. The indicator is informational and cannot toggle the mode during the session.

Use `Development Tools/Enable-DevelopmentMode.cmd` and `Development Tools/Disable-DevelopmentMode.cmd` to add or remove the per-user environment variable. The disable command first broadcasts an empty value before removing the registry entry so Windows Explorer refreshes its inherited environment. Restart Revit and any IDE or terminal used to launch it after running either command.

- Ribbon creation occurs during `OnStartup`.
- tracker.settings.json is loaded from the shared Parallel Systems Timesheet folder under ProgramData.
- Authorization begins from Idling.
- HTTP work is asynchronous and HttpClient has no global timeout.
- Each authorization request uses a 75-second linked cancellation timeout.
- Temporary failures schedule another authorization cycle.
- Explicit `Allowed=false` denies access.
- `StartAuthorizedServices` starts TimesheetTracker only after successful authorization.
- Protected commands check `App.IsUserAuthorized`.
- Diagnostics are appended to the installed add-in `Logs/Authorization.log`.

Authorization and tracker ingestion use different configuration files and different endpoints. Do not treat a successful API health check as proof that the workstation authorization BaseUrl and Revit username are correct.

## Timesheet Flow

1. Authorized Revit events reach `TimesheetTracker`.
2. `AutomaticContextResolver` derives project and view context.
3. `EvidenceAccumulator` stores compact summarized evidence.
4. `WindowsActivityDetector` reports foreground process and last-input age.
5. Tracker time totals are cumulative for a session.
6. A schema-version 3 checkpoint is written locally first.
7. `LocalOutboxClient` sends pending files oldest-first.
8. Backend MessageId idempotency and cumulative upsert logic prevent normal retry duplication.
9. PostgreSQL stores compact work sessions.
10. Task Mapping assigns Task Category through a rule or manual review.
11. Client assignment remains a separate manual administrator action.
12. Timesheets summarizes client-assigned Engaged Project Time by Task Category.

Drafters do not enter Area, Level, Zone, System, Task Category, Status, client, or timesheet information.

## Tracker Defaults

```text
SamplingIntervalSeconds          5
CheckpointIntervalSeconds       60
ActiveInputThresholdSeconds     90
EngagedGraceSeconds            300
MaxElementsInspectedPerChange  250
MaxPendingMessages            5000
```

Tracker settings:

```text
C:\ProgramData\Parallel Systems\Timesheet\tracker.settings.json
```

Environment overrides:

```text
PARALLEL_TIMESHEET_API_URL
```

## Local Outbox

Default root:

```text
%LOCALAPPDATA%\Parallel Systems\Timesheet
```

- `Outbox/` contains pending JSON checkpoints.
- `Failed/` contains permanent failures and malformed files.
- `Overflow/` receives oldest pending files after the configured queue limit is exceeded.
- `tracker.log` contains sender diagnostics.
- `installation.id` is the stable workstation installation identity.

Schema-version rejection remains queued because it can be caused by backend/plugin deployment order. Unauthorized, forbidden, not-found, conflict, and malformed payloads are quarantined.

The local Outbox improves resilience but is not guaranteed lossless under disk, profile, corruption, or workstation failure.

## Task Mapping and Client Billing Rules

Mapping rules assign Task Category only.

Never infer or seed a client from a Task Category. The same Task Category can belong to different clients. Manual classification and manual client assignment must remain independent and administrator-controlled.

Do not add hardcoded sample clients or sample billing categories to production schema initialization.

## Fabrication Diagnostics

`Export Diagnostics` is intentionally separate from STEP generation and must remain read-only.

- Command: `Commands/ExportFabricationDiagnosticsCommand.cs`
- Exporter: `Fabrication/FabricationDiagnosticsExporter.cs`
- UI registration: `UI/FabricationMenu.cs`
- Output: one minified JSON file named from the opened sheet where available
- Scope: selected components/assembly members plus connector context to depth 3, capped at 2,000 additional context elements
- Geometry: full face/edge/mesh data for selected elements and summary geometry for connection-context elements
- Safety: no transactions, no element modification, no checkout, no Reload Latest requirement

Use the JSON when a family-specific fabrication rule cannot be solved reliably from screenshots. Do not add diagnostic-only geometry assumptions to the production STEP builders.

## Fabrication STEP Architecture

The fabrication implementation is split by responsibility instead of keeping the entire subsystem in one 8,000-line class.

```text
Commands/GenerateFabricationStepCommand.cs
Commands/FabricationStatusCommands.cs
Fabrication/FabricationPreflightModels.cs
Fabrication/FabricationPreflightService.cs
Fabrication/FabricationProcessedRegistry.cs
Fabrication/FabricationStepModels.cs
Fabrication/FabricationStepService.cs
Fabrication/FabricationStepService.Selection.cs
Fabrication/FabricationStepService.Status.cs
Fabrication/FabricationStepService.Generation.cs
Fabrication/FabricationStepService.Performance.cs
Fabrication/FabricationStepService.Dimensions.cs
Fabrication/FabricationStepService.Connections.cs
Fabrication/FabricationStepService.StepTopology.cs
Fabrication/FabricationStepService.PipeGeometry.cs
Fabrication/FabricationStepService.FittingGeometry.cs
Fabrication/FabricationStepService.FlangeGeometry.cs
Fabrication/FabricationStepService.ReducerGeometry.cs
Fabrication/FabricationStepService.ChamferGeometry.cs
Fabrication/FabricationStepService.BranchGeometry.cs
Fabrication/FabricationStepService.Classification.cs
Fabrication/FabricationStepService.GeometryUtilities.cs
Fabrication/FabricationStepService.Diagnostics.cs
Fabrication/ContinuousTopCapabilityDiagnostic.cs
UI/AppDialog.cs
UI/FabricationMenu.cs
```

`FabricationStepService` remains a partial static class so existing private geometry helpers and fitting rules can be separated without changing their calling semantics. New geometry rules belong in the matching domain file rather than being added to the core file.

### Worksharing preflight

Before generation, `FabricationPreflightService` checks only the selected source elements:

- `UpdatedInCentral` and `DeletedInCentral` are blocking. The user must Reload Latest or Synchronize with Central.
- `OwnedByOtherUser` is shown through the custom `AppDialog.ConfirmDetailed` dialog. Continuing is read-only and exports the current local snapshot.
- A read-only document or an inability to verify central status/ownership is blocking.
- The command never automatically checks out source elements or starts a synchronization.

Show Ready separately checks the active view. If that view is stale or owned by another user, temporary isolation is blocked before Revit attempts to borrow the view.

### Inspection and export transaction model

The generator:

1. resolves and validates only the selected source scope without modifying source elements;
2. creates DirectShapes and a dedicated Fine-detail 3D inspection view inside a `TransactionGroup`;
3. builds the section box from the generated DirectShapes;
4. hides non-fabrication categories and only nearby existing Generic Models in that new view;
5. exports STEP to a private staging directory;
6. verifies that the STEP exists and is non-empty;
7. rolls back the transaction group on any generation/export failure; and
8. assimilates the group only after verified success, opens the retained inspection view, and frames the generated DirectShapes.

Do not restore the old `HideGeneratedElementsInOtherViews` loop. It attempted to edit nearly every project view and caused Revit to request checkout of thousands of view worksets in workshared models.

The retained DirectShapes are generated only from `FabricationSelection.SourceElementIds`. Connected elements may be traversed for dimensions and relationship classification, but they are not generated unless selected.

### SET-ON shaped-branch geometry contract

The final shaped-branch workflow is intentionally split between connection resolution, header opening, fitting trimming, and fitting bore cleanup:

1. `FabricationStepService.Connections.cs` resolves the physical branch outlet axis and finds the selected header through axis-to-cylinder intersection when the family header connector is missing or unconnected.
2. Outlet dimensions come from a selected/connected branch pipe first. Explicit `STD WT-CS` and Schedule 10 stainless-steel adjustable families may use their controlled pipe-dimension tables only after classification and nominal-size validation.
3. Connected carbon flanges may inherit the resolved branch outlet bore when the flange family does not provide its own ID.
4. `FabricationStepService.BranchGeometry.cs` creates the full branch opening and limits its depth so only the near-side header wall is removed. Do not restore a rectangular clipping slab that collapses the opening into a slit.
5. `FabricationStepService.FittingGeometry.cs` removes shaped-branch material inside the analytical header outside cylinder so the branch terminates flush and does not protrude into the main bore.
6. A final coaxial post-trim cleanup cutter removes saddle lips exposed by multi-solid adjustable families and preserves a circular branch-side bore.

A successful controlled `STD WT-CS` or Schedule 10 stainless-steel lookup is an `Information` issue, not a `Warning`. It remains visible in the validation audit but does not require corrective action. Missing classification, nominal size, ID/OD, wall thickness, or a safe header intersection remains blocking.

### Large-model performance

- `BuildDocumentNominalDimensionMap` is bounded to a 1 m padded outline around the selected source scope instead of resolving every pipe in the document.
- Directly connected network traversal remains the primary dimension resolver.
- Inspection-view Generic Model filtering uses `FilteredElementCollector(doc, view.Id)` after the generated section box is active.
- The inspection view is framed with `UIDocument.ShowElements` and `UIView.ZoomToFit`.
- Do not replace these scoped operations with document-wide collectors unless a measured requirement proves they are necessary.

After the user saves the verified STEP, `FabricationProcessedRegistry` records the source `UniqueId` values under:

```text
%LOCALAPPDATA%\Parallel Systems\FabricationStep\Processed
```

Show Ready reads this local registry and also recognises legacy DirectShape metadata for backward compatibility. The local registry is intentionally outside the Revit model; it avoids source-element ownership and central-model writes.

Fabrication geometry is safety-sensitive. Do not replace blocking validation with guessed dimensions. Reducers, tees, crosses, reducing elbows, custom fittings, chamfers, flange joints, shaped branches, side couplings, and capillary fittings require downstream section and dimension testing.

## About and Documentation Packaging

`AboutDialog.xaml.cs` resolves documentation beside the loaded Revit assembly:

```text
Docs/UserManual.md
Docs/CHANGELOG.md
Docs/DEVELOPERS.md
```

`ParallelSystemsPlugin.Shared.projitems` includes `Docs/**/*` as Content with CopyToOutputDirectory=PreserveNewest.

The in-dialog Markdown renderer supports headings beginning with `#`, `##`, and `###`; bullet lists; numbered lists; fenced code; bold text; backtick emphasis; and links. Avoid level-four headings because the current renderer treats them as ordinary paragraphs.

## Deployment

- Backend and Frontend can be built and deployed independently from the Revit plugin.
- Deploy backend schema compatibility before rolling out a newer Revit tracker producer.
- Keep secrets in Render or local secure configuration, not source control.
- Build only the Revit adapter matching the installed Revit year for a local test.
- Revit 2021-2024 cannot perform the native Fabrication STEP export.

## Validation Requirements

Before release:

- Build the target Revit adapter on Windows with the installed Revit API assemblies.
- Open About and confirm `Version: 1.19.3` with no Git suffix.
- Confirm installed Docs files load.
- Exercise every active ribbon panel.
- Test Pipe End Prep with each output configured independently, all outputs blank, a missing parameter, an existing compatible parameter not bound to Pipes, and partial, non-Text, read-only, and type-bound parameters. Confirm blocking cases do not partially update pipe values.
- Verify authorization allow, deny, slow-server, and temporary-failure behaviour.
- Test schema 2 and 3 ingestion.
- Test offline Outbox retry, Failed, and Overflow handling.
- Run the Fabrication STEP geometry test in Revit 2025 and inspect the STEP downstream.
- Test at least the 200 mm and 250 mm SET-ON header cases, including an 80 mm branch where applicable. Inspect the header from both ends and the branch from its outlet.
- Confirm the header opening does not reach the opposite wall, the main bore is smooth end to end, the branch terminates flush, and the branch-side bore is circular without saddle lips.
- Confirm valid `STD WT-CS` and Schedule 10 stainless-steel fallbacks report Information with zero warnings and that an unresolved family still blocks export.
- Build the Frontend production bundle.
- Build Backend and run API/PostgreSQL tests.
- For Atlas table/plate SOW regression coverage, test a pipe with a flange at each end, a one-flange selection boundary, reversed connector orientation, and a rotated flange. Confirm the configured setback is reported independently per end, both pipe ends enter their bores, flange mating faces remain at the design datums, and pipe/flange solids remain separate.

## Coding Boundaries

- Preserve existing non-timesheet plugin behaviour unless a change is explicitly requested.
- Tracking and authorization exceptions must not crash Revit.
- Use Revit owner handles for modal WPF dialogs.
- Keep shared source compatible with all six adapters.
- Keep Task Category mapping independent from client assignment.
- Do not upload screenshots, keystroke contents, unrelated application contents, or permanent element-level activity logs.
- Do not claim the local Outbox is lossless under every failure mode.
