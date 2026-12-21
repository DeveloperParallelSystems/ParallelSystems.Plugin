# Changelog

## 1.19.3 - Duplicate Assemblies Overhaul & Deploy Config Preservation (Internal / Unreleased, 2026-12-20)

- **Duplicate Assemblies UI & Summary:** Rebuilt `DuplicateAssembliesDialog` and added `DuplicateAssembliesSummaryDialog` with active-view assembly group discovery, find/replace naming rules (`AssemblyNameReplacementRule`), destination level selection, optional `Revision` assignment (including `"NO REVISION"` and Per-Sheet numbering fallback), live target preview, progress/cancellation reporting, and downloadable ZIP batch logs (`ExportLogsArchive`).
- **Duplicate Assemblies Geometry & Placement Engine:** Overhauled `AssemblyGroupPlanningService`, `AssemblyBatchDuplicationService`, `AssemblyDestinationLevelService`, and `AssemblyDuplicationEngine` to execute per-instance isolated transactions, reuse assembly group markers (`PreexistingAssemblyTypeIds`), support `PipeAccessory` and `MechanicalEquipment` elements as well as mixed-source-level datums, fall back through 3-stage rollback-isolated `SubTransaction` copy strategies, and detect/correct MEP placement drift within tolerance.
- **Duplicate Assemblies Sheets, Views & Annotations:** Updated `AssemblyDocumentationDiscoveryService`, `AssemblyDocumentationValidationService`, and `AssemblyDocumentationDuplicationService` to omit BOM detail groups and lower-right QR `ImageInstance` elements on duplicated sheets, apply optional sheet revisions, copy view names and relative 2D crop/clipping planes (`ApplyRelative2DClippingPlanes`), relocate and sync `OST_Viewers` section markers (`SyncSectionMarkersAndVisibility`), resolve `:0:INSTANCE:` `PlanarFace` and `LinearCurve` references for accurate plan/elevation dimensions, and record recoverable annotation repairs with `SilentFailuresPreprocessor`.
- **Deploy Config & Log Preservation:** Updated `DeployParallelSystemsPluginToRevit` in `Build/RevitAdapter.Common.targets` to preserve existing `Config\` and `Logs\` directories during local build deployment.

## 1.19.2 - Pipe Weight Parameters, End Prep Blank Handling & Dialog Branding (Internal / Unreleased, 2026-12-17)

- **Elevation Check Default Tolerance:** Updated the default `AcceptedTolerance` in `PipeSlopeConfig`, `Config.GetDefaultConfig()`, and `PipeSlopeCheckCommand` from `0` to `0.01` degrees (also applies when using **Reset to Defaults**).
- **Pipe Weight Parameters & UI:** Moved **Number of Decimals** to the bottom of **Configurations > Pipe Weight > Map Parameters**, and updated `PipeWeightCommand` to prompt and automatically create/extend missing Text instance parameter bindings on `Pipes` and `Pipe Fittings` (sharing the `MapPipesCommand` preflight and creation flow).
- **Pipe End Prep Unconnected Handling:** Updated `MapPipesCommand` and `CheckEndPrepMappingCommand` so when **Unconnected** is blank and **Enable Mapping** is unchecked, unconnected pipe ends remain blank (`""`) instead of falling back to `"Unconnected"`.
- **Dialog Branding:** Applied the Parallel Systems logo (`AppDialog.LoadWindowIcon()`) to `AboutDialog`, `ConfirmApplyRenameSheetDialog`, `ProgressWindow`, and `StartupSplashWindow` so all plugin dialogs display the Parallel Systems icon.

## 1.19.1 - Procurement, Renaming, End Prep UI & Alignment QA (Internal / Unreleased, 2026-12-16)

- **BOM PDF export in Revit 2025 and 2026** — Fixed a false conflict that could block the Assembly Register and other PDF reports when DiRoots ProSheets had already loaded `PdfSharp.dll`. Parallel Systems uses `PdfSharp-gdi.dll` and still checks its own PDF dependencies.
- **End Prep Check (Default & Unique Colors):** Assigned unique, non-white default colors to End Prep Check filters (`EP-*`), automatically upgraded unassigned white filters, and ensured newly added End Prep rules receive a new non-colliding color. Fixed `Configurations > Save` so newly created filters and their colors persist immediately.
- **Check End Prep Mapping (New QA Command):** Added **Check End Prep Mapping** under **Tools > End Prep Check**. It compares active-view pipes and matching branch fittings against the current Pipe End Prep Mapping rules (without modifying parameters) and temporarily isolates any misaligned elements in the view.
- **Pipe End Prep UI:** Moved **Auto Connect End Prep** (`Auto Connect Gap (mm)` and `Enable Auto Connect`) into the **Map Parameters** group in `Configurations > Pipe End Prep` to match the existing parameter layout.
- **Renaming Folder & Project-Named Export:** Changed `Configurations > Tools > Renaming` from a `.csv` file picker to a folder path picker. **Export CSV** now creates `<ProjectName>.csv` inside that folder; **Import CSV** continues to prompt the user to select the `.csv` file to upload (starting in the configured folder when available).
- **BOM Pipe Report:** Added the conditional offcut note (`"Please include additional lengths for offcuts when procuring pipe material."`) when any reusable offcut's used length is below the saved **Offcut Threshold (mm)** setting, and aligned `GetPipeDescription` parameter lookup priority (`BOM Description`, `Description BOM`, `Procurement Description`, `Segment Description`, `Description`).
- **BOM Accessory Report:** Updated `BuildDescription` to return the detail text directly without repeating the family name when the detail already contains the family/identity name.
- **Label Report:** Made the **Project Phase** column always empty in Excel and left `LabelData.ProjectPhase` empty.

## 1.18.7 - BOM Fitting and Label Report fixes (Internal / Unreleased, 2026-12-14)

- BOM Fitting Report places WELD last in each package or combined list when weld items are included.
- When site-measured items are excluded, the fitting report shows a bold red warning at the bottom of each Excel worksheet and in the PDF footer.
- Label Report sorts Mark Item by number, then by letter suffix. Marks such as `1178A` and `1178B` now appear between `1177` and `1181` in Excel and PDF.

## 1.18.6 - Visual Fit-Up Reference Geometry (Internal / Visual UAT accepted; 2026-11-25)

- Integrates the standalone STEP curve representation accepted in the supplied Fusion diagnostic sample.
- Reuses resolved perpendicular radial shaped-branch connections; dynamically places two or four matching reference curves near the branch saddle and corresponding header footprint. Default length is 20 mm; provisional setback is 1 mm.
- Validates proposed reference samples against the generated exterior cylindrical faces, converts project coordinates using the existing component-centred STEP origin, and checks the native AP242 units, identity placements and matching cylinder before appending standalone reference geometry to a separate staged copy.
- Requires matching reference plans for both selected sides of a connection; rejected reference batches retain unmarked solids. Reports actual embedded curve counts and unsupported contexts separately.
- Keeps welding and marking-disabled output paths, filenames, original solid entities, overwrite protection and temporary model cleanup.
- The user confirmed the local visual marking implementation is satisfactory. Full cross-version regression testing remains outstanding.
- Polished the Generate STEP configuration window: removed the explanatory paragraph, matched the rounded outline buttons of the existing custom message dialog, and centered the window on the screen. The CAM/fabrication limitation remains in the export summary and documentation.
- This is a visual-only proof of concept, not approved for CAM or fabrication. Root Directory.Build.props is not supplied and must be verified locally.

## 1.18.5 - Fit-Up Match Mark Configuration (Internal / Unreleased; partial, 2026-11-25)

- Replaced the Generate STEP output choice with a configuration window showing the actual selection and dynamic file counts.
- Added optional fit-up match-mark settings for cutting modes: two or four requested references, default four, and a validated positive finite length defaulting to 20 mm.
- Marking is a visual proof-of-concept configuration only. Standalone reference-curve export is unverified; no marks are generated or embedded. The dialog and result summary explicitly report this limitation.
- Corrected literal escaped newline sequences in the selection header, dynamic export preview and export result summary; marking geometry remains outstanding.
- Kept the existing solid generation, assembly folder, naming, overwrite protection, manual welding workflow and cutting cleanup paths unchanged.
- Local Revit build/export and separate-curve verification remain outstanding. Proposed patch version assumes the supplied x64 build metadata (1.18.4) reflects the current centralized release.

## 1.18.4 - GENERATE STEP Enhancement (retrospective entry)

- Renamed SPOOL STEP to GENERATE STEP.
- Added welding-only, cutting-only and combined output modes.
- Added individual rigid pipe and shaped-branch STEP exports using the existing assembly calculation context.
- Added sequential assembly-based cutting filenames and consolidated files in one assembly folder.
- Preserved manual single-component export, protected batch output against overwrites, and reported export failures.
- Version attribution is based on supplied x64 Debug/Release generated assembly metadata; the root version props were not included in this source archive.

## 1.18.3 - Procurement Report Corrections (2026-11-20)

- Field Material Report includes active-view field material even when the item or its connections are site-measured and Include Site-Measure Items is disabled. Package lookup no longer excludes these items.
- Procurement Company Logo defaults to the bundled Parallel Systems image, including when a saved logo path is blank or missing. The image is available locally for Excel and PDF exports without browsing for a file.
- Added a final SUM row to Assembly Register Excel and PDF exports, including package worksheet totals.
- Removed fixed fitting descriptions and material/specification substitutions. Report descriptions use model values, including the Description BOM parameter, while retaining existing placeholder exclusions.
- Shortened Field Material descriptions to the model Description parameter. Identified Victaulic rigid and flexible couplings use the requested VIC RIGID COUPLING and VIC FLEXIBLE COUPLING names; other descriptions remain unchanged.
- Removed generic Accessory and Field Material description fallbacks and forced Label Report branch specifications. Label pipes prefer their own material values before assembly fallbacks.
- Verified model description/material text across Accessory, Assembly Register, Cut List, Field Material, Fitting, Loading, Pipe and Label reports with regression checks.
- Centralized Revit 2021–2026 release metadata at version 1.18.3, including assembly/file versions 1.18.3.0 and splash/tracker version fallbacks.

## 1.17.10 - Flange Configuration and STEP Bolt Holes (Internal / Unreleased)

- Separated Excel cut-list export from PDF initialization and rendering so PDFsharp assemblies loaded by other add-ins, including ProSheets, do not block the XLSX output. PDF export retains its dependency validation.
- Fixed the main Excel BOM-CUT LIST to retain package details, stock-pipe IDs, and individual waste for every package count. With `GROUP SUMMARY BY PACKAGE` off, compatible cuts share stock pipes across packages and the waste total follows that combined plan; enabling it keeps packages separate. Extra package worksheets remain optional and package-specific.
- Added the modeless Project Launch ribbon panel and complete 01.1 Project Setup workflow for Revit 2021–2026, including active-project safety checks, Project Information, client naming confirmation, worksharing/worksets, cloud-state verification, required-link validation, Grid/Level monitoring evidence, and completion audit data.
- Added project-specific, versioned Extensible Storage on Project Information so setup can resume without using global user configuration. Final validation remains read-only and distinguishes historical completion from current compliance.
- Added native Revit handoffs for Save As Cloud Model, Manage Links, and Copy/Monitor where postable commands exist. Revit 2021 uses branded manual handoffs for the two unavailable postable commands while validating the same actual cloud and monitoring state as every other adapter.
- Added populated, dynamic pipe-face setback configuration for Atlas table/plate slip-on flange fabrication: 6 mm for DN125 and below, and 10 mm for DN150 and above. Each flange resolves its own DN band, including mixed-size spools, while both values remain editable under `Configurations > Fabrication`.
- The STEP pipe extends through the flange bore to `mating face - DN-based setback` while the flange mating face and Atlas dimensions stay fixed. Invalid values or a setback that does not leave positive insertion remain blocking.
- Applied the same DN-based slip-on fit-up to a shaped-branch outlet connected directly to an Atlas plate flange, for both individual Spool STEP and combined Module STEP generation. DN125 and below now finishes 6 mm behind the mating face instead of retaining the family-model gap.
- Tightened shaped-branch saddle and bevel approximation from 0.10 mm to 0.01 mm and prefers the successful 16-span C2 B-spline layout while keeping pipe bores, flange openings, and bolt holes analytic.
- Changed flat Atlas plate/SOW flange bodies from a revolved annulus to a direct annular extrusion so each end exports as one continuous planar surface instead of two coplanar half-faces divided by a revolution seam.
- Resolved tap-half couplings with one selected header pipe and no selected outlet pipe by validating the coupling's outlet nominal size, physical bore, and outside-diameter family parameters. The header opening and coupling bore remain generated from that verified outlet size.
- Added controlled ASME B36.19M Schedule 10S stainless-steel outlet dimensions for explicitly classified adjustable shaped branches such as `SCH10-316/L-SS` when no physical branch pipe is selected.
- Added a read-only `Configurations > Fabrication` Atlas Steels Section 3 flange reference covering Class 150, 300, 600, 900, 1500, and 2500 ASME B16.5 flanges; Tables D, E, F, and H to AS 2129; PN16 AS 4087; and PN16 EN 1092.
- Added a component-type selector (currently Flange), reference-table and nominal-size filters, table-specific nominal-size/dimension columns, separate ASME/ANSI and table-flange diagrams, and updated online/offline Section 3 source-manual links.
- Added exact PN16 AS 4087 and EN 1092 drilling rows to the core flange catalog and enabled explicit EN 1092 classification for STEP bolt-hole lookup.
- Made the flange dimension diagram selectable so it opens in a large, resizable reference window with keyboard close support.
- Added a flange choice to Fabrication STEP. `Original model geometry` exports each flange source solid one-to-one with no generated bore, chamfer, or drilling alteration. `Atlas Steels configuration` procedurally rebuilds supported flange bodies and openings from table dimensions and applies table-driven bolt drilling; both paths keep the existing centred STEP placement.
- Atlas STEP lookup identifies Class 150/300/600/900/1500/2500, Table D/E/F/H, AS 4087 PN16, or EN 1092 PN16 from the flange family/type name, then selects one exact row from the physical connector nominal diameter. The confirmation lists each detected match before generation.
- Bolt-hole cutters use the matched Section 3 row's hole count, diameter, and pitch-circle diameter, with evenly spaced holes straddling the flange centreline axes. Invalid, ambiguous, incomplete, or non-intersecting configurations remain blocking rather than producing unverified geometry.
- Corrected Atlas plate/SOW generation so `A`, the applicable `D` thickness, optional raised-face dimensions, and the connected pipe OD are used instead of retaining mismatched family solids. Non-blind bodies now contain a continuous full-depth central opening using the manual's maximum 4 mm diametral pipe clearance, and every bolt-hole cutter spans the complete generated body.
- Updated Pipe End Prep mapping so End 1, End 2, and End Prep are independent optional outputs; blank configuration fields are ignored and saved mapping names are trimmed.
- Added a preflight that blocks partial, non-Text, read-only, or type-bound pipe mappings before any values are changed.
- Added a confirmation flow that creates missing Text instance parameters for Pipes or adds Pipes to a compatible existing project-parameter binding, then verifies the mappings again before continuing.
- Updated Clear Pipe End Prep and ribbon tooltips to act on and describe only the configured pipe mappings.
- Updated the Fabrication documentation and iterated product, assembly, file, informational, splash, tracker fallback, User Manual, developer notes, and changelog versions to 1.17.10.

## 1.17.9 - Package-Specific Excel Worksheets (Internal / Unreleased)

- Normalized terminal flow/return package suffixes so package names ending in `F` or `R` share one Excel grouping and worksheet. Attached separators are also removed; for example, `S4-ROOF-PR-HEX-01-CHWF` / `...-CHWR` become `S4-ROOF-PR-HEX-01-CHW`, and `OSI-L3-CHW-F` / `OSI-L3-CHW-R` become `OSI-L3-CHW`.
- Multi-package Excel reports now use a flat, ungrouped master list as the first worksheet and add one package-specific worksheet per resolved package. Single-package reports do not add a redundant package sheet. Package names are used for worksheet tabs, `NO PACKAGE ASSIGNED` is last, and Excel-invalid, duplicate, or overlength names are handled safely.
- All generated Excel reports now auto-fit column widths from their visible headers, metadata, and table values while retaining practical sizing for image and description columns.
- Added an optional modern branded plugin installer with a larger wizard, refreshed typography and colors, a clearer welcome experience, and the existing detected-Revit and configuration-preservation safeguards.
- Iterated product, assembly, file, informational, splash, tracker fallback, User Manual, developer notes, and changelog versions to 1.17.9.

## 1.17.8 - Controlled Development Mode (Internal / Unreleased)

- Added password-protected Development Mode gated by the per-user `PARALLEL_SYSTEMS_DEVELOPMENT_MODE=1` environment variable.
- Development Mode bypasses server authorization and protected-command checks, deliberately leaves timesheet tracking disabled, and resets when Revit closes.
- Added a topmost password prompt with retry handling, an explicit `Do not enable development mode` action, Parallel Systems branding, and a persistent `DEVELOPMENT MODE ACTIVE / NO TRACKING` ribbon indicator.
- Added enable and disable command files plus an internal Word guide under `Development Tools`.
- Successful normal-mode Reconnect authorization now starts the same authorized services as startup, including timesheet tracking and Outbox flushing.
- Updated Procurement configuration to auto-detect the Revit Project Number and Project Name when both saved fields are empty, use a larger resizable layout, and reveal report-specific settings when a report is clicked.
- Added the Fitting Report `Include Weld` option. Fitting Report PDF and Excel output now group by resolved package instead of material grade, place `NO PACKAGE ASSIGNED` last, and use `Description BOM` for equal-size tees when the parameter is populated.
- Updated Loading Report rows to sort by length from smallest to largest within each package.
- Logo selection now opens `%ProgramData%\Parallel Systems\Images` by default when the directory exists. The installers deploy the bundled Parallel Systems, Climatech, and Brown Moodie images to that shared location.
- Iterated product, assembly, file, informational, splash, tracker fallback, User Manual, developer notes, and changelog versions to 1.17.8.

## 1.17.7 - Procurement Reporting and Fabrication Diagnostics (Internal / Unreleased)

- Added `Filter Items` beside Export BOM so users can review active-view BOM components by family/type and temporarily hide unchecked groups before validating or exporting reports.
- Reworked Procurement configuration into a larger resizable layout, added an explicit Excel/PDF output choice, made Excel and exclusion of site-measured work the new defaults, and added a configurable reusable-offcut threshold.
- Updated Cut List output ordering, package grouping, assembly-mark resolution, total-waste calculation, site-measure matching, and Excel layout.
- Updated Pipe Report stock quantities to separate reusable partial lengths into an `OFFCUT` column and label the configured stock length in the quantity heading.
- Updated Fitting Report Excel output to group by resolved package and fitting category, apply category-specific formatting, and show unassigned packages explicitly.
- Improved package-name resolution across assemblies, types, members, and numeric `Vic_Package` references. Field Material Report now uses the same assembly-name package rule as Assembly Register; a loose field-material fitting follows either connector through bounded chains of Victaulic rigid/flex couplings to a connected pipe and uses that pipe's owning assembly.
- Standardized procurement Excel headers, group bands, project-phase display, red exclusion notes, widths, and report-specific PDF/Excel generation.
- Added continuous-top capability diagnostics and expanded fabrication JSON/STEP diagnostics for complex shaped-branch topology, surface continuity, validation, and fallback analysis.
- Expanded Fabrication STEP branch geometry and topology handling, connection resolution, selection support, preflight behavior, and generation diagnostics for current family cases.
- Iterated product, assembly, file, informational, splash, tracker fallback, User Manual, developer notes, and changelog versions to 1.17.7.

## 1.17.6 - Fabrication STEP Large-Package Performance Optimisation (Internal / Unreleased)

- Added a developer-only `Export Diagnostics` command under the Fabrication split button. It exports one compact JSON file containing selected components, bounded connector context, all instance/type parameters, connectors, worksharing state, transforms, physical geometry, edge loops, meshes, and cylindrical-face candidates.
- Based the default diagnostics filename on the opened sheet number/name, with active-view and document fallbacks.
- Kept the diagnostics command read-only and available across Revit 2021-2026.
- Removed the separate validation CSV from Fabrication STEP output; successful generation now saves only the verified STEP file while validation remains in the custom detailed dialog.
- Added a command-scoped cache for repeated fabrication classification, family/type lookup, pipe dimensions, a bounded extracted-solid cache, element bounds, centres, extents, display names, and transparent-connection traversal.
- Reused source geometry only within the current generation command and cleared it before returning, preventing stale Revit data from leaking into later exports.
- Filtered the bounded nearby-pipe fallback by the nominal connector sizes actually required by the selected assembly before performing full ID/OD resolution.
- Cached straight-pipe axes and precomputed shaped-branch connector axes so packages with many selected pipes do not repeatedly read and normalize the same Revit locations for every branch candidate.
- Avoided the first validation-report write on successful runs; successful exports now write the final CSV once.
- Preserved generated STEP geometry, selected scope, worksharing preflight, custom dialogs, retained inspection view, and verified save behaviour.
- Kept all Revit API and geometry work single-threaded because Revit document and geometry APIs are not thread-safe.
- Corrected the release-source mismatch where documentation identified 1.17.5 while assembly, splash, and tracker fallback values still reported 1.17.4.
- Iterated product, assembly, file, informational, splash, tracker fallback, User Manual, developer notes, changelog, and fabrication documentation to 1.17.6.

## 1.17.5 - SET-ON Shaped-Branch Bore Reliability and Validation Cleanup (Internal / Unreleased)

- Fixed SET-ON shaped branches whose header connector is unconnected or omitted by resolving the selected header from the physical branch-axis intersection.
- Added controlled outlet-dimension resolution for explicitly classified `STD WT-CS` adjustable branches when no branch pipe is present in the selected assembly.
- Allowed connected carbon flanges to inherit verified shaped-branch outlet dimensions instead of failing with unresolved inside-diameter messages.
- Restricted the header opening to the near-side wall while preserving the full circular or elliptical opening required by the branch connection.
- Trimmed shaped-branch material flush to the header outside surface so no branch sleeve protrudes into the main pipe bore.
- Added a post-trim coaxial bore cleanup pass to remove saddle lips or thin membranes exposed by adjustable multi-solid branch families.
- Kept the main header bore smooth end to end and kept the shaped-branch outlet bore circular when viewed from the branch side.
- Changed the validated `STD WT-CS` table fallback from Warning to Information because it is deterministic and does not require corrective action; blocking behaviour remains unchanged for unresolved or unsafe dimensions.
- Preserved worksharing freshness checks: elements newer or deleted in Central still require Reload Latest or Synchronize with Central before export.
- Iterated product, assembly, splash, tracker fallback, User Manual, developer documentation, and fabrication documentation to version 1.17.5.

## 1.17.4 - Fabrication STEP Geometry, Worksharing Safety, Architecture, and Performance (Internal / Unreleased)

- Split Fabrication STEP into focused partial files for selection, preflight, status, generation, dimensions, connections, pipe geometry, fitting geometry, reducers, chamfers, branches, classification, and shared geometry utilities.
- Added worksharing preflight checks for stale central-model elements, deleted-in-central elements, read-only documents, source ownership, and active-view ownership before temporary isolation.
- Routed Fabrication STEP, Show Ready, preflight, warning, confirmation, success, and failure messages through the custom `AppDialog`; native Revit `TaskDialog` and standard message boxes are not used by the fabrication workflow.
- Restricted generated STEP geometry to the selected assembly members or explicitly selected supported pipes, fittings, and accessories.
- Replaced the project-wide pipe-dimension fallback scan with a bounded search around the selected fabrication scope while retaining direct connected-network resolution.
- Built inspection-view section boxes from the generated DirectShapes instead of source-family reference geometry, then automatically framed and zoomed to the exported fabrication elements.
- Limited Generic Model filtering to the new inspection view and its active section box instead of scanning all Generic Models across a large project.
- Retained and opened the dedicated Revit inspection view only after a verified successful STEP export; failed exports roll back their temporary geometry and view.
- Added verified geometry rules for weld skipping, flange-to-flange through bores, SET-ON shaped branches, tap-half side couplings, concentric butt-weld reducers, and plain-end copper capillary reducers.
- Added complete bore continuity through shaped-branch and side-coupling saddles so no thin internal diaphragm remains.
- Preserved delayed saving: the destination Save dialog is shown only after generation succeeds without blocking issues and the temporary STEP file is verified as non-empty.
- Iterated the Revit plugin, About, splash screen, tracker fallback, User Manual, developer notes, and documentation version to 1.17.4.

## 1.17.3 - Stability, Compatibility, Offline Reliability, Fabrication Documentation, and Versioning (Internal / Unreleased)

- Set the Revit plugin product version, assembly version, file version, and informational version to 1.17.3.
- Prevented the SDK-generated Git source-revision suffix from appearing in the user-facing About version.
- Added a defensive About version formatter that removes a +revision suffix and a trailing .0 assembly field.
- Added Internal / Unreleased status to the About screen.
- Added server-side authorization checks before protected commands and tracking services start.
- Moved authorization HTTP work off the Revit UI thread and added retry behaviour for temporary service, timeout, and network failures.
- Added authorization diagnostics under the installed add-in Logs folder.
- Added tracker schema version 3 while preserving backend compatibility with schema version 2.
- Fixed rejected compatible Revit checkpoints not reaching PostgreSQL.
- Preserved schema-version deployment-order failures in Outbox instead of treating them as permanently corrupt.
- Added recovery tooling for previously rejected Outbox messages.
- Documented Outbox, Failed, Overflow, tracker.log, retry order, duplicate acknowledgements, and reliability limitations.
- Added and documented the current Fabrication ribbon panel from the authoritative source.
- Added a worksharing preflight that blocks stale central-model elements and uses the custom application dialog to confirm read-only export of elements owned by another user.
- Split the Fabrication STEP subsystem into selection, status, generation, dimensions, connections, pipe, fitting, reducer, chamfer, branch, classification, and geometry partial files.
- Changed STEP generation to use a temporary transaction-group model that is rolled back after verified export, preventing mass view checkout and persistent DirectShape/view pollution.
- Added local processed-source status storage for Show Ready while retaining compatibility with legacy DirectShape metadata.
- Documented Fabrication STEP selection, hollow-geometry generation, 30-degree bevel with 1 mm root face, plain flange joints, validation CSV, Revit 2025+ STEP export, and Show Ready temporary isolation.
- Rebased About, User Manual, What's New, Developer Notes, architecture, test, and package documentation onto the latest source without replacing newer authorization or fabrication code.
- Aligned the manual test-checkpoint plugin version with 1.17.3.

## 1.17.2 - Task Mapping and Client Billing Corrections

- Added Task Mapping based on automatically detected Revit evidence.
- Added evidence for project, document, view, view template, discipline, sub-discipline, Area, Level, Zone, System, Scope, Status, modified categories, worksets, and transaction names.
- Added reusable mapping rules that assign Task Category only.
- Removed invalid automatic Task Category-to-client mapping.
- Kept client assignment as a separate manual administrator action.
- Added manual bulk client assignment for categorized sessions.
- Added project and date-range selection.
- Added client billable-duration summaries by Task Category.
- Kept Time by Person as an internal monitoring view instead of the primary client view.
- Removed hardcoded sample clients and billing categories such as B&M and CLIMATECH from automatic seeding.
- Compacted Task Mapping filters into a responsive layout.

## 1.17.1 - Cloud Deployment and Web Application Fixes

- Fixed backend and frontend Docker and Render deployment issues.
- Added the missing DateRangePicker implementation and corrected frontend build imports.
- Fixed TimesheetsController query binding to use the complete project/date-range query.
- Registered BillingRepository correctly.
- Fixed the billing catalog HTTP 500 error.
- Added or corrected PostgreSQL schema initialization.
- Added project/date-range filtering and compact filter layouts.
- Added Render-compatible Docker deployment, health checks, environment-based secrets, and React hosting through the API service.

## 1.17.0 - Timesheet Monitoring and Solution Restructure

- Added silent Revit timesheet tracking.
- Restructured the solution into RevitPlugin, Backend, Frontend, Shared contracts, scripts, and deployment configuration.
- Connected the tracker to an ASP.NET Core API.
- Moved centralized storage to PostgreSQL.
- Added Render deployment support.
- Removed MSMQ and the old Activity Queue Service from the active architecture.
- Replaced workstation SQLite queuing with a lightweight local JSON Outbox.
- Added Measured Active Time, Engaged Project Time, Foreground Time, Inactive Time, and grace-period logic.
- Added automatic Revit evidence collection without drafter input.
- Added compact cumulative work sessions instead of permanent element-level activity rows.
- Added idempotent checkpoint processing so normal retries do not duplicate duration.
- Added data minimization: no screenshots, keystroke contents, or permanent individual-element activity list.

## 1.16.0 - Export BOM Excel Support

- Added support for exporting BOM data to Excel.
- Fixed BOM export data inconsistencies.

## 1.15.0 - .NET 8 Support

- Added .NET 8 support for current Revit releases.

## 1.14.0 - Tools - Sheet Number Check and BOM Check

- Added Sheet Number Check.
- Added BOM Check for duplicate or invalid BOM entries.

## 1.13.0 - Tools - End Prep Check

- Added active-view end-prep colour filters controlled by Configurations > Tools.

## 1.12.0 - Tools - Pipe Length Check

- Added active-view pipe-length filters controlled by Configurations > Tools.

## 1.11.0 - Tools

- Added Assembly Type renaming through CSV export/import.
- Added Elevation Check.
- Added tool configuration through Configurations > Tools.

## 1.10.0 - Procurement - Export BOM

- Added configurable PDF generation for BOM export.

## 1.9.0 - Pipe Weight

- Added pipe-weight configuration.
- Added dry, wet, cladding, insulation, fluid, total, and computed overall-size mappings.

## 1.8.0 - Settings

- Added the Configurations window.
- Added dynamic configuration for pipe mapping, fitting mapping, Pipe Weight, Procurement, and Tools.

## 1.7.0 - About and Manual

- Added the About and Manual dialog with User Manual, What's New, and About tabs.
- Added in-app version and build date.
- Added installed documentation links and the company website.

## 1.6.0 - Custom Dialogs

- Added styled WPF information, warning, error, confirmation, and progress dialogs.
- Added Revit owner-window handling.

## 1.5.0 - Header ND Tools

- Added Header ND mapping and clearing command classes.
- The Header ND ribbon split button is not active in the current authoritative source.

## 1.4.0 - Fittings End Prep

- Added Map Fittings End Prep.
- Added Clear Fittings End Prep.

## 1.3.0 - Pipe End Prep

- Added pipe End 1, End 2, and Pipe End Prep mapping.
- Added Clear Pipe End Prep.

## 1.2.0 - About Us Link

- Added the Parallel Systems website command.

## 1.1.0 - Initial Plugin

- First functional build of the Parallel Systems Revit add-in.
