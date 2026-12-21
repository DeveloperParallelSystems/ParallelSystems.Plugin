# Parallel Systems Revit Plugin - User Manual

## Current Build

- Version: **1.19.3**
- Release: **Internal / Unreleased**
- Supported Revit adapters in this solution: **2021 through 2026**
- Native Fabrication STEP export: **Revit 2025 and 2026**
- Monitoring architecture generation: **V2**
- Monitoring flow: **Revit Plugin -> HTTPS API -> PostgreSQL -> React Web Application**

The public plugin version is 1.19.3. The V2 label used in monitoring and deployment documentation describes the monitoring architecture generation; it is not the Revit plugin release number.

## Project Launch — 01.1 Project Setup

The first ParallelSystems ribbon panel is **Project Launch**. Its modeless window remains open while you use Revit and guides the active project through project information, the client naming convention, worksharing and worksets, Autodesk Docs cloud saving, Revit links, Grid/Level Copy/Monitor, and final validation. Sections 01.2 through 01.6 are visible as Coming Soon and are not implemented.

Use **Save Setup Information** to write Project Name and Project Number to Revit Project Information and save the remaining setup profile in project-specific Extensible Storage. The profile resumes when the model is reopened. **Refresh** never changes the model; it reloads the active document, worksets, links, cloud state, and monitoring evidence. Switching active documents also refreshes the window.

For a local project, configure the two initial worksets and any additional worksets before enabling worksharing. Revit clears Undo history when worksharing is enabled, so the command requires confirmation. Cloud saving, Manage Links, and Copy/Monitor remain native Revit workflows. Revit 2022–2026 can launch all three workflows from Project Launch. Revit 2021 launches Manage Links directly and provides manual menu instructions for Save As Cloud Model and Copy/Monitor. In every version, status is based on the actual model after Refresh/Recheck—not on whether a launcher button was selected.

**Complete 01.1** is available only when the active project, required information, naming confirmation, worksharing, configured worksets, cloud worksharing, links, and Grid/Level coordination pass validation. Copy/Monitor may be marked not required only with an explicit reason. Completion records the Revit user, UTC time, and plugin version, but does not hide later compliance failures.

## What Is New in 1.19.3

- **Duplicate Assemblies Overhaul:** Rebuilt the Duplicate Assemblies dialog and batch workflow for active model views, with find/replace naming rules, destination level selection, optional sheet revision assignment (`NO REVISION` or a selected revision), live preview, progress/cancellation, and downloadable batch log archives.
- **Improved Sheet & View Duplication:** Duplicated assembly sheets now omit BOM detail groups and QR code images, preserve view names and 2D crop/clipping planes, relocate section markers accurately, and resolve plan/elevation dimensions reliably.
- **Preserved Local Settings:** Deploying plugin updates preserves existing local `Config\` and `Logs\` folders.

## What Is New in 1.19.2

- **Elevation Check Tolerance:** Default slope tolerance is now `0.01` degrees (including after **Reset to Defaults**).
- **Pipe Weight:** Moved **Number of Decimals** to the bottom of **Map Parameters**, and **Pipe Weight** now offers to create or assign missing Text instance parameters automatically before mapping.
- **Pipe End Prep:** Leaving **Unconnected** blank with **Enable Mapping** unchecked now keeps unconnected pipe ends blank instead of writing `"Unconnected"`.
- **Dialog Branding:** All plugin popup windows now display the Parallel Systems logo.

## What Is New in 1.19.1

### BOM PDF export with ProSheets

In Revit 2025 and 2026, you can keep DiRoots ProSheets enabled when exporting the Assembly Register and other BOM reports. Parallel Systems generates PDFs independently and no longer treats ProSheets' copy of PDFsharp as a conflict.

### End Prep Check & Alignment QA

- **Default & Unique Colors:** End Prep Check filters now automatically receive unique, non-white default colors. Adding a new Pipe End Prep rule assigns a new non-colliding color and saves it immediately.
- **Check End Prep Mapping:** Added a new command under **Tools > End Prep Check** that checks active-view pipes and matching branch fittings against Pipe End Prep Mapping (without modifying parameters) and temporarily isolates any misaligned elements in the view.

### Configurations & Renaming

- **Pipe End Prep UI:** **Auto Connect End Prep** (`Auto Connect Gap (mm)` and `Enable Auto Connect`) is now integrated inside the **Map Parameters** section.
- **Renaming Folder Path:** `Configurations > Tools > Renaming` now selects a folder path instead of a `.csv` file. **Export CSV** creates `<ProjectName>.csv` inside that folder; **Import CSV** continues to let you choose which `.csv` file to upload.

### Procurement Reports

- **BOM Pipe Report:** Adds `"Please include additional lengths for offcuts when procuring pipe material."` to the report note when any reusable offcut's used length is below the saved **Offcut Threshold (mm)** setting, and checks `BOM Description`, `Description BOM`, `Procurement Description`, `Segment Description`, and `Description` in priority order.
- **BOM Accessory Report:** Displays the procurement/model description directly without repeating the family name when the description already contains it.
- **Label Report:** Leaves the **Project Phase** column empty.

## What Is New in 1.18.7

### BOM Fitting Report

- Select **Include Weld Items** to show WELD as the final category in each package. With package grouping off, WELD appears at the end of the combined list. Clear the option to omit welds.
- Clear **Include Site-Measure Items** to exclude site-measured spools and branches. A bold red warning appears at the bottom of the main Excel sheet, each package sheet and in the PDF footer. Selecting the option removes the warning.

### Label Report

Excel and PDF sort **Mark Item** by number. The plain number comes first, followed by its suffixes in alphabetical order, such as `1177`, `1177B`, `1177C`, `1178`, `1178A`, `1178B`. With package grouping on, each package follows this order. Duplicate marks are retained.

## What Is New in 1.18.6

- Generate STEP has an output configuration window with live file counts and optional fit-up match-mark settings. The window opens centered on the screen and uses rounded outline buttons consistent with the custom message dialog.
- The mark count defaults to four and requested length defaults to 20 mm.
- Optional visual-only reference curves are placed near supported perpendicular shaped-branch connections; two or four references, default four, and a 20 mm default length. Original solids remain unchanged. Unsupported connections and reference-writing failures are reported separately from the solid export.
- The user confirmed the local visual marking implementation is satisfactory. This remains a visual CAD proof of concept; the marked outputs have not been validated for CAM or fabrication.

## What Is New in 1.18.3

- Assembly Register adds a final SUM row for Qty in Excel and PDF, including package worksheet totals.
- Procurement reports use model descriptions and material specifications, with fixed fitting and label specification replacements removed.
- Field Material uses the model Description without the family/type prefix. Identified Victaulic couplings use the approved short descriptions VIC RIGID COUPLING and VIC FLEXIBLE COUPLING; other items keep their model descriptions.

## What Is New in 1.17.10

- Added a read-only Atlas Steels Section 3 flange reference under `Configurations > Fabrication`, covering six ASME B16.5 classes, AS 2129 Tables D, E, F, and H, PN16 AS 4087, and PN16 EN 1092.
- Added configuration-type, reference-table, and nominal-size selectors. The table shows only the applicable nominal-size and dimension columns and swaps between the ASME/ANSI and common table-flange diagrams. Website and packaged offline copies of the Section 3 source manual are available in the same view.
- Fabrication STEP now detects selected flanges and asks whether to export their original model geometry or apply the Atlas Steels configuration. The original option makes no bore, chamfer, or bolt-hole alteration to a flange. The Atlas option identifies the reference table from the flange family/type name and the nominal diameter from its physical piping connectors, then rebuilds supported flange bodies from the matched dimensions.
- Atlas bolt holes use the matched row's count, diameter, and pitch-circle diameter and are evenly spaced while straddling the flange centreline axes. Supported non-blind flanges receive a continuous central opening through the complete generated body. Missing or ambiguous table matches block unverified generation.
- Atlas table/plate slip-on STEP geometry uses populated pipe-face setback defaults under `Configurations > Fabrication`: 6 mm for DN125 and below, and 10 mm for DN150 and above. Each selected flange uses its own nominal diameter, so mixed-size spools resolve dynamically. Both values can be adjusted for the approved project/WPS requirements and cannot be saved blank.

The current build also includes the following 1.17.9 changes:

- Multi-package Excel reports use a consolidated main worksheet. Optional package worksheets contain only that package's rows and package-specific totals, with `NO PACKAGE ASSIGNED` last. Terminal `F` and `R` flow/return suffixes are removed from package names so both sides share one package grouping.
- The main Excel BOM-CUT LIST always includes package details, pipe IDs, and waste for each stock pipe. With `GROUP SUMMARY BY PACKAGE` off, cuts of the same material and size share one cutting plan across packages, with one sequence of pipe IDs and a combined waste total. Enabling it separates the cutting plans by package. `CREATE PACKAGE WORKSHEETS` independently controls additional tabs, each with its own package-only cutting plan and total.
- Excel report columns automatically adjust to their visible content, including every package worksheet, so users do not need to resize columns manually after export.
- An optional modern branded installer provides a larger, cleaner setup wizard while retaining automatic Revit detection, configuration preservation, shared-image deployment, and the existing upgrade identity.

The current build also includes the following 1.17.8 changes:

- Added password-protected Development Mode for controlled troubleshooting sessions.
- Development Mode is enabled through `PARALLEL_SYSTEMS_DEVELOPMENT_MODE=1`, bypasses authorization and protected-command checks, and prevents timesheet tracker startup for that Revit process.
- Added a topmost retrying password prompt, an explicit opt-out action, and a persistent `DEVELOPMENT MODE ACTIVE / NO TRACKING` ribbon indicator.
- Added Development Mode enable/disable commands and an internal Word guide.
- A successful normal-mode Reconnect now starts timesheet tracking and flushes the local Outbox just like successful startup authorization.
- Procurement configuration now auto-detects Project Number and Project Name when both saved values are empty and uses a larger resizable report-settings layout.
- Procurement settings include a shared `Include Weld` option for reports where weld filtering applies.
- Fitting Report PDF and Excel output now use Package instead of Material Grade, place `NO PACKAGE ASSIGNED` after every named package, and use `Description BOM` for an equal-size tee when available.
- Loading Report sorts assembly lengths from smallest to largest within each package.
- Company and client logo selection starts in `%ProgramData%\Parallel Systems\Images` when that folder exists. The installer places the bundled logo images there.

The current build also includes the following 1.17.7 procurement and fabrication changes:

- Added `Filter Items` to the Export BOM split button. It groups BOM components visible in the active view and temporarily hides unchecked family/type groups so report scope can be reviewed before export.
- Added an explicit Excel or PDF report-output choice. New configurations default to Excel and exclude site-measured spools and branches.
- Added a reusable-offcut threshold. Pipe Report now separates reusable partial stock into an `OFFCUT` column and subtracts those partial pieces from the full-stock quantity.
- Improved Cut List assembly marks, package grouping, site-measure exclusion, column order, and total-waste reporting.
- Improved Fitting Report Excel grouping and formatting by resolved package and fitting category. Components without a package are shown under `NO PACKAGE ASSIGNED`.
- Improved package lookup for assembly, member, type, readable, and numeric-reference values. Field Material Report uses the Assembly Register naming rule; loose field material can traverse Victaulic rigid/flex couplings to reach a connected pipe's owning assembly.
- Added deeper developer diagnostics for shaped-branch topology, continuous-top capability, geometry fallback, and validation analysis.
- Expanded Fabrication STEP handling for current complex shaped-branch, connection, selection, and topology cases.

The current build also includes the following 1.17.6 Fabrication STEP performance changes:

- Added a command-scoped Fabrication STEP cache for repeated family classification, type lookup, pipe dimensions, a bounded source-solid cache, element bounds, element centres, display names, and transparent-connection traversal.
- Restricted the bounded document pipe fallback so full ID/OD resolution runs only for nominal sizes requested by connectors in the selected assembly.
- Reused straight-pipe axes and shaped-branch connector directions during spatial header resolution instead of recalculating them for every pipe/branch comparison.
- Reused recently extracted family solids and calculated extents during branch, flange, reducer, and fitting processing without changing the resulting geometry.
- Removed the separate Fabrication STEP validation CSV; STEP export now saves only the verified STEP file.
- Kept Revit API processing single-threaded because Autodesk Revit document and geometry APIs are not safe to run in parallel.
- Preserved the verified SET-ON branch, side-coupling, flange, reducer, worksharing, inspection-view, and delayed-save outputs from 1.17.5.

The current build also includes the following 1.17.5 fabrication reliability changes:

- SET-ON shaped branches can now resolve a selected large header even when the family header connector is omitted or left unconnected.
- Header openings are limited to the near-side wall and retain the circular or elliptical shape required by the branch axis.
- The shaped branch is trimmed flush to the header outside surface, so no vertical sleeve remains inside the main pipe.
- A final post-trim bore cleanup removes thin saddle lips and keeps the branch-side opening circular.
- Explicit `STD WT-CS` and Schedule 10 stainless-steel adjustable branches can use their controlled pipe-dimension tables when no branch pipe is included. This is recorded as Information rather than a Warning after valid OD, ID, and wall thickness are confirmed.
- Carbon flanges connected to a resolved shaped branch can inherit the verified branch bore dimensions.
- Existing worksharing freshness, custom-dialog, selected-scope, inspection-view, validation, and verified STEP-save controls remain active.

## Revit Plugin User Functions

The ParallelSystems ribbon is created when Revit starts. Protected commands become available after the current Revit username is authorized.

### Property Mapping Panel

**Map Pipe End Prep**

- Processes pipes and branch fittings in the active view. The command includes pipe fittings whose family or type name contains `branch`.
- Reads the connected elements at each end. A connected Revit Pipe gets `SC` based on its element type. Other connections use the same mapping table for pipes and branch fittings. The default `ferrule` rule maps ferrules to `BE`.
- Writes whichever End 1, End 2, and Pipe End Prep parameters are configured. Each output is optional and works independently; blank fields are ignored.
- Uses the configured mapping table, ignored-component rules, and unconnected value.
- Checks that the configured End 1, End 2, and End Prep outputs are writable Text instance parameters on the applicable targets. If a parameter is missing, you can confirm creation or extension of its binding to Pipes or Pipe Fittings. The command rechecks updated bindings before writing.
- Writes the largest resolved connected pipe diameter to the configured Branch Header ND parameter on each matching branch. Leave the destination blank to skip it.
- When Auto Connect End Prep is enabled, an open piping end in the active view can use the closest open end on another element within the configured gap. The match must be the closest in both directions, with ties left unresolved. Inferred connections are used for end-prep mapping only.

**Clear Pipe End Prep**

- Clears the configured End 1, End 2, and End Prep values from pipes and matching branch fittings in the active view. It also clears the configured Branch Header ND on matching branches after confirmation.

**Map Fittings End Prep**

- This legacy split button is hidden by default. To show it and the Fittings End Prep settings tab, enable it under Configurations > Experimental and save.
- Processes fitting families allowed by Configurations > Fittings End Prep.
- Uses the same type-based `SC` code for connected Revit Pipes. Other connected elements use the fittings rules.
- Applies the allowed-family list, ignored-component list, end-prep mapping table, and unconnected value.

**Clear Fittings End Prep**

- Clears the configured fitting mapping parameters from eligible fittings in the active view.

**Pipe Weight**

- Uses the configured pipe type, size, length, system abbreviation, fluid density, insulation, cladding, and weight tables.
- Writes the configured dry, wet, cladding, insulation, fluid, total, and computed overall-size values.
- Processes supported visible elements according to the current mapping configuration.

**Clear Pipe Weight**

- Clears the configured pipe-weight output parameters from supported elements in the active view.

The Header ND command classes remain in the source, but the Header ND split button is commented out and is not an active ribbon command in this build.

### Procurement Panel

**Export BOM**

- Runs the report types enabled under Configurations > Procurement > Reports.
- Current report options are Assembly Register, Cut List, Fitting Report, Loading Report, Pipe Report, Label Report, and Field Material Report.
- Uses active-view or project content according to the individual report implementation.
- Writes output to the configured target folder.
- Uses the Excel/PDF output selection in Configurations. Only the selected report format is generated.
- Uses the configured stock length, blade thickness, negative allowance, and reusable-offcut threshold for Cut List and Pipe Report calculations.
- Skips an enabled report when no qualifying data exists without cancelling the other selected reports.

**Filter Items**

- Opens from the Export BOM split button.
- Groups BOM components visible in the active view by component family/type and shows their quantities.
- Temporarily hides every matching instance for unchecked groups, allowing report scope to be reviewed before export.
- Changes temporary view visibility only; it does not delete or modify the BOM components.

**Publish BOM**

- Creates the configured drawing-register CSV in the Publish Site location.
- Applies the current sheet publishing rules.
- Can export eligible sheets to PDF and image output when enabled.
- Uses revision and checksum information to avoid unnecessary repeated publishing.
- Supports the existing background cloud-model publishing workflow.

### Fabrication Panel

The Fabrication panel is implemented as one split button with three commands.

**Fabrication STEP**

- Requires authorization.
- Native STEP export is available only in Revit 2025 or newer.
- Accepts one selected Revit assembly or explicitly selected pipe, pipe fitting, and pipe accessory elements.
- Rejects selections containing more than one assembly so separate spools are not combined accidentally.
- Exports only supported members of the selected assembly or the explicitly selected supported elements. Connected elements may be read to resolve dimensions and connection intent, but they are not added to the STEP unless they are part of the selection.
- Runs a worksharing preflight before geometry processing. Elements that are newer or deleted in Central block export until Reload Latest or Synchronize with Central is completed.
- Uses the custom Parallel Systems dialog for preflight blocking details and for confirmation when selected source elements are owned by another user. The command never automatically synchronizes, reloads, or checks out those source elements.
- Reads pipe nominal diameter, outside diameter, inside diameter, and wall thickness from built-in values, supported parameters, directly connected pipes, and family geometry when a family-specific rule permits it.
- Limits final model-size fallback searches to a padded area around the selected fabrication scope instead of resolving every pipe in a large Revit project.
- Creates hollow pipe and fitting geometry and blocks unresolved or unsafe geometry instead of guessing.
- Applies the approved butt-weld rule where applicable: a 30-degree bevel measured from the end face with a 1 mm root face.
- Keeps flange joints, tap-half coupling joints, and copper capillary reducer joints plain-ended.
- Supports flange-to-flange through bores, SET-ON shaped branches, tap-half side couplings, concentric butt-weld reducers, and plain-end copper capillary concentric reducers. A selected tap-half coupling on a selected header can use validated physical outlet dimensions from its family when the outlet pipe is outside the selected assembly.
- When the selection contains a flange, lists each detected name, nominal diameter, and Atlas table match, then asks for `Original model geometry` or `Atlas Steels configuration`.
- Original mode exports each flange source solid one-to-one without generated bores, chamfers, or bolt drilling. Atlas mode procedurally rebuilds supported bodies, creates a continuous central opening, and cuts the matched row's bolt-hole quantity and diameter on its pitch-circle diameter.
- ASME slip-on and welding-neck bodies use the applicable `O`, `tf`, `X`, `Ah`, `Y`, and `B` dimensions. Table plate/SOW bodies use `A` and the applicable `D` thickness; AS 4087 and EN 1092 raised-face dimensions are included where supplied. The plate/SOW opening uses the verified connected pipe OD plus the Atlas-permitted maximum 4 mm diametral clearance. AS 2129 standard stock remains flat-faced as stated by the manual.
- Atlas mode blocks table welding-neck/boss and ASME threaded/socket/lapped generation when the manual omits subtype details required for an exact body. Use Original mode for those cases rather than generating guessed geometry.
- For a positively identified Atlas table/plate SOW flange included with its connected pipe, the Revit connector remains the design datum while the generated physical pipe extends into the flange bore by `flange thickness - DN-based configured pipe-face setback`. The flange mating face stays fixed and the pipe and flange remain separate STEP solids. An invalid or non-entering setback blocks generation.
- Atlas lookup recognizes Class 150/300/600/900/1500/2500, Table D/E/F/H, AS 4087 PN16, or EN 1092 PN16 in the family/type name and uses the physical connector nominal diameter. Missing names, disagreeing connector sizes, incomplete dimensions, or a non-unique row block Atlas generation. Both modes retain the normal centred STEP placement.
- For SET-ON shaped branches, the physical branch outlet axis is intersected with the selected header cylinder. This supports adjustable families whose header connector is unconnected or omitted.
- Cuts the required branch opening through the near-side header wall only; the opposite wall is preserved. The opening remains circular or elliptical according to the branch angle and curved header surface.
- Trims the shaped branch flush to the header outside surface, then performs a final coaxial bore cleanup so no sleeve, saddle lip, or thin membrane blocks either flow path.
- When no branch pipe supplies outlet dimensions, an explicitly classified `STD WT-CS` or Schedule 10 stainless-steel family can use its controlled dimension table. A successful controlled lookup is reported as Information and does not count as a warning.
- Allows a connected carbon flange to inherit verified outlet dimensions from the shaped branch when the flange family does not expose an independent inside diameter.
- Skips weld-gap and non-connector helper families from the STEP while traversing through them to the actual connected component.
- Creates a dedicated Fine-detail Revit 3D inspection view and one Generic Model DirectShape per generated source element.
- Configures the inspection view from the generated fabrication geometry, not oversized source-family reference geometry.
- Exports only the visible generated DirectShapes in the bounded inspection view.
- Rolls back the inspection model when generation or STEP verification fails.
- Retains and automatically opens the inspection view only after the STEP has been generated and verified successfully.
- Automatically frames and zooms to the generated fabrication elements.
- Shows the final Save dialog only after there are no blocking issues and the temporary STEP exists and is non-empty.
- Saves only the verified STEP file. Validation issues remain available in the custom detailed result dialog.

Typical required data is:

```text
Outside Diameter
Inside Diameter
```

or:

```text
Outside Diameter
Wall Thickness
```

When the required information cannot be resolved, the command reports the affected element and missing value through the custom detailed dialog. Do not release an exported file for fabrication until the retained inspection view and downstream STEP geometry have been sectioned and checked against the approved pipe and fitting specification.


**Export Diagnostics**

- Developer-use command for investigating fabrication families, dimensions, connectors, physical geometry, and connection rules.
- Accepts preselected components or Revit assemblies and expands assembly members into the diagnostic scope.
- Adds direct connector context up to three connection hops without modifying or checking out model elements.
- Exports one compact JSON file containing document and sheet context, source identity, instance and type parameters, connector coordinate systems and references, worksharing state, locations, transforms, materials, bounding boxes, cylindrical-face candidates, edge loops, and triangulated selected-element geometry.
- Uses the opened sheet number and name for the default JSON filename. If the active view is not placed on a sheet, the active-view name is used.
- Is read-only and available in Revit 2021 through 2026.

**Show Ready**

- Uses the current active graphical model view.
- Finds source pipes, fittings, and accessories recorded as successfully exported on the current workstation.
- Stores processed-source status outside the Revit model under `%LOCALAPPDATA%\Parallel Systems\FabricationStep\Processed`.
- Reads retained or legacy Fabrication STEP DirectShape source metadata for compatibility.
- Runs a worksharing preflight against the active view before applying temporary isolation.
- Blocks stale or other-user-owned active views before Revit attempts to modify temporary visibility.
- Restricts the search to supported source elements visible in the active view.
- Replaces any existing temporary isolate and temporarily isolates the processed source elements.
- Does not create or switch to another status view.
- Use Revit's built-in Reset Temporary Hide/Isolate command to restore the full view.
- Sheets, schedules, templates, and non-graphical views are not valid for this command.

### Settings Panel

**Configurations**

**Pipe End Prep**

- Map Parameters: End 1, End 2, Pipe End Prep, unconnected value, and Enable Mapping.
- End 1, End 2, and Pipe End Prep are independent optional mappings. Leading and trailing spaces are removed when the configuration is saved.
- Ignore Components: name-contains rules.
- Pipe and Branch End Prep Rules: Name Contains assigns an end-prep code to matching connected components. Every rule applies when mapping either a pipe or a branch fitting.
- Branch Header ND: the destination parameter for the largest resolved connected pipe diameter.
- Auto Connect End Prep: enabled by default with a maximum connector gap of 3 mm. The setting also applies to the experimental Map Fittings End Prep command when enabled.

**Experimental**

- Enable 'Map Fittings End Prep' (Obselete): reveals the legacy Fittings End Prep tab and shows the legacy ribbon split button when you save.

**Fittings End Prep (when enabled)**

- Map Parameters for the supported fitting outputs, including the configured Header ND field used by fitting logic.
- Ignore Components.
- Apply Mappings To: allowed fitting family/name rules.
- Fittings End Prep: name-contains to end-prep value mapping.

**Pipe Weight**

- Map Parameters for dry, wet, cladding, insulation, fluid, total, and computed overall-size values.
- Decimal precision.
- Material Properties for cladding thickness, cladding density, and insulation density.
- System Abbreviation and fluid-density mappings.
- Pipe Category table containing size, pipe type, dry weight, and wet weight.

**Procurement**

- Project Details: company logo, client logo, job number, and job name.
- When both job fields are empty as the window opens, Project Details reads the Revit Project Number and Project Name automatically. The Auto Detect button remains available for manual refresh.
- Company and client logo selection starts in `%ProgramData%\Parallel Systems\Images` when that directory exists; otherwise the standard Windows file-picker location is used.
- Publish Details: Publish Site, file name, PDF option, and image option.
- Output Details: target folder, report date, cut-list maximum length, blade thickness, negative allowance, and reusable-offcut threshold.
- Reports: Assembly Register, Cut List, Fitting Report, Loading Report, Pipe Report, Label Report, Field Material Report, and Accessory Report. Select Excel or PDF under Output Format.
- The shared options appear in this order: `Include Site-Measure Items`, `Include Weld Items`, `Group Summary by Package`, and `Create Package Worksheets`.
- Field Material Report includes active-view items marked `Vic_Field Material` regardless of `Include Site-Measure Items`, including items in or connected to site-measured assemblies. Do Not Schedule and Include Weld rules still apply.
- `Group Summary by Package` affects only the main worksheet of package-based Excel reports and is disabled by default. When enabled, applicable summary rows remain separated by package. When disabled, matching component rows are combined across packages and the summary omits the Package column where the report layout supports aggregation.
- `Create Package Worksheets` is disabled by default. When disabled, every Excel workbook contains only its main report worksheet. When enabled and multiple packages are represented, one worksheet per package is appended after the main worksheet.
- `Include Weld Items` is one shared setting for every report where weld filtering applies, currently Fitting Report and Field Material Report. When disabled, weld rows are omitted from those reports.
- Elements or element types marked `DNS - DO NOT SCHEDULE` in their name or parameter values are excluded from every procurement report.
- Fitting Report groups PDF and Excel results by resolved package. Named packages are ordered first and `NO PACKAGE ASSIGNED` is always last. Equal-size tees use their `Description BOM` value when populated.
- Loading Report orders rows within each package by length from smallest to largest.
- When `Create Package Worksheets` is enabled, Fitting Report, Accessory Report, Loading Report, Cut List, Field Material Report, Label Report, Pipe Report, and Assembly Register append one worksheet per represented package after the main worksheet. Frame-grouped Assembly Registers follow the same setting.
- Excel client logos are right-aligned inside the report-title span with a small inset so the logo edge stays visually aligned with the title block.
- Pipe Report follows the same optional package-worksheet setting. Its offcut column is labeled `REQUIRED OFFCUT`.
- Package names become worksheet names. Names are adjusted only when Excel requires invalid-character replacement, the 31-character limit, or a uniqueness suffix. `NO PACKAGE ASSIGNED` is the final package worksheet.

**Fabrication**

- Displays Class 150, 300, 600, 900, 1500, and 2500 flanges to ASME B16.5; Table D, E, F, and H flanges to AS 2129; PN16 flanges to AS 4087; and PN16 flanges to EN 1092.
- Filters the reference by configuration type (currently Flange), reference table, and nominal size.
- Shows only nominal-size and dimension fields. The PN16 tables retain raised-face height, and EN 1092 retains its separate blind and SOW thickness columns. Weight columns are intentionally omitted.
- Switches the adjacent diagram to match the selected table family. Select the diagram to open a large, resizable view. The panel also provides both a website link and a packaged offline PDF.
- Is read-only in version 1.18.3. The displayed values cannot currently be edited or overridden from the Configurations window.

**Tools**

- Elevation Check: allowed slope angles and tolerance.
- Sheet Check and BOM Check: include and exclude text.
- Renaming: CSV file path.
- Pipe Length Check: maximum, too-long, and too-short thresholds.
- End Prep Check: filter values and display colours.

Configuration is stored by the existing plugin configuration module. Restart Revit when a ribbon tooltip must be rebuilt using newly changed parameter names.

### Tools Panel

**Elevation Check**

- Checks pipe slope conditions against the configured allowed angles and tolerance.
- Reports or highlights pipe elements that do not satisfy the configured rules.

**Renaming > Export CSV**

- Exports the supported assembly naming data to the configured CSV workflow.

**Renaming > Import CSV**

- Reads the reviewed CSV and applies the supported assembly naming changes.

**Sheet Number Check**

- Checks sheet numbering using the configured include and exclude text rules.
- Opens the controlled correction workflow for detected sheet-number issues.

**Pipe Length Check > Apply Pipe Filter**

- Creates or applies active-view filters for maximum-length, too-long, and too-short pipe conditions.

**Pipe Length Check > Clear Pipe Filter**

- Removes the plugin-generated pipe-length filters from the active view.

**End Prep Check > Apply End Prep Filter**

- Applies the configured active-view colour filters for end-prep values.

**End Prep Check > Clear End Prep Filter**

- Removes the plugin-generated end-prep filters from the active view.

**BOM Check**

- Checks current project data for duplicate or invalid BOM-related entries using the configured rules.

The Detailing command class remains in the source, but no Detailing panel is created by App.BuildRibbon in this build.

### About Panel

**About & Manual**

- User Manual displays this installed guide.
- What's New displays the installed CHANGELOG.md.
- About displays the product description, Version 1.18.6, Internal / Unreleased status, and assembly build timestamp.
- Open Full Manual opens the installed UserManual.md.
- Open Change Log opens the installed CHANGELOG.md.
- Developer Notes opens the installed DEVELOPERS.md.
- The displayed version removes any generated +GitRevision suffix defensively.

**About Us**

- Opens the Parallel Systems website in the default browser.

## Startup and Authorization

Authorization is separate from timesheet checkpoint delivery. Startup and Reconnect normally use the configured authorization server. If the `PARALLEL_SYSTEMS_DEVELOPMENT_MODE` environment variable is set to `1` when Revit starts, the plugin asks for the development password. An incorrect password keeps the prompt open for another attempt. Choosing `Do not enable development mode` or closing the prompt continues with normal authorization. A successful entry enables protected commands without server authorization and prevents the timesheet tracker from starting for that Revit session. Closing Revit clears the result, so the password is required again the next time development mode is requested. Tracker settings cannot enable development mode.

When development mode is active, the ParallelSystems ribbon displays a disabled `DEVELOPMENT MODE ACTIVE / NO TRACKING` indicator so the session state remains visible.

The normal startup flow is:

1. Revit starts and creates the ribbon.
2. The plugin loads the authorization BaseUrl from:

```text
%PROGRAMDATA%\Parallel Systems\Timesheet\tracker.settings.json
```

3. Authorization begins from Revit Idling.
4. The HTTP request runs asynchronously so a slow or sleeping server does not block the Revit user interface.
5. The current Revit username is checked through the configured authorization endpoint.
6. A successful allow response starts protected commands and the timesheet service.
7. An explicit allow=false response denies access.
8. Temporary timeout, network, or retryable server failures are scheduled for another authorization attempt.
9. Authorization diagnostics are written to:

```text
%APPDATA%\Autodesk\Revit\Addins\<RevitYear>\ParallelSystemPlugin\Logs\Authorization.log
```

The current source uses a 75-second request timeout and schedules another authorization cycle after a temporary failure. If Revit starts completely offline, tracking cannot start until authorization succeeds. Checkpoints created after authorization are protected by the local Outbox when later connectivity is interrupted.

## Silent Timesheet Tracking

### No Drafter Timesheet Form

Drafters do not manually enter Area, Level, Zone, System, Task Category, Status, client, or timesheet details. The tracker collects available Revit evidence automatically. Missing or unclear values remain uncategorized for administrator review.

### Session and Checkpoint Behaviour

A work session starts or changes when the authorized tracker initializes with an open document, a document is opened, the active document changes, or the active view changes.

A meaningful checkpoint is created only after tracked duration or model-change evidence exists. The default checkpoint interval is 60 seconds. Opening a model and immediately checking the web application may not create a row yet.

The production Revit tracker sends:

```text
Tracker schema version: 3
Plugin version: 1.18.6
```

The backend accepts tracker schema versions 2 and 3 for deployment compatibility.

### Time Definitions

- Measured Active Time: Revit is the foreground application and recent user input is within the active threshold. Default: 90 seconds.
- Engaged Project Time: Revit remains in the foreground and activity is within the engaged grace period. Default: 300 seconds.
- Foreground Time: Revit is the foreground Windows application.
- Inactive Time: sampled time that does not qualify as measured active or engaged.

These are monitoring measurements. They are not automatically payroll time and are not automatically approved client invoice hours.

### Automatically Captured Evidence

The tracker can send compact summarized evidence such as:

- installation identity, machine name, Windows username, Revit username, Revit version, and plugin version
- project key, project name, project number, document title, cloud model identity, and hashed document-path evidence
- view ID, view name, view type, sheet number, view template, discipline, and sub-discipline
- detected Area, Level, Zone, System, Activity, Scope, and Status when available
- summarized counts by modified category, Level, System, Area, Zone, Workset, and Revit transaction name
- created, modified, deleted, and uninspected element counts

The tracker does not intentionally upload screenshots, keystroke contents, unrelated application contents, or a permanent list of individual modified element IDs.

### Local Outbox and Offline Behaviour

Every checkpoint is written to a local JSON file before upload.

Default root:

```text
%LOCALAPPDATA%\Parallel Systems\Timesheet
```

Contents:

- Outbox: pending valid checkpoints.
- Failed: permanently rejected, unauthorized, forbidden, not-found, conflict, or malformed requests requiring review.
- Overflow: oldest pending files moved aside when MaxPendingMessages is exceeded.
- tracker.log: synchronization diagnostics.
- installation.id: stable local installation identity.

When connectivity fails after authorization:

- Revit work continues.
- Pending messages stay in Outbox.
- The sender retries pending files oldest-first on later flushes and future Revit starts.
- Accepted and duplicate acknowledgements remove the local message.
- Backend MessageId idempotency and cumulative session values prevent normal retries from duplicating duration.
- A schema-version rejection remains queued because it can be caused by backend/plugin deployment order.
- Failed and Overflow files require deliberate review or recovery; they are not silently deleted.

The Outbox improves offline reliability, but it cannot guarantee recovery from every possible disk failure, profile deletion, file corruption, or workstation loss.

Tracker connection settings are stored at:

```text
C:\ProgramData\Parallel Systems\Timesheet\tracker.settings.json
```

Supported environment overrides:

```text
PARALLEL_TIMESHEET_API_URL
```

## Administrator Web Functions

The React application currently exposes Dashboard, Timesheets, and Task Mapping in the main sidebar. Documents, Forms, and Staff Information routes exist only as placeholder pages and are not current operational modules.

### Dashboard

- Shows project, user, duration, synchronization, and mapping summary information.
- Shows recently synchronized Revit sessions.
- Refreshes periodically while the page is open.
- Highlights sessions that still need Task Mapping.

### Task Mapping

1. Select the project and date range.
2. Filter synchronized Revit evidence.
3. Assign a Task Category manually or create a reusable rule.
4. Rules assign Task Category only.
5. Select categorized sessions.
6. Assign the correct client manually.
7. Clear or change client assignment when required.

Current evidence filters and rule inputs can use source fields supported by the web form and backend, including project/document/view information, view template, discipline, sub-discipline, Area, Level, Zone, System, Activity, Scope, Status, category, Workset, transaction evidence, mapping state, Task Category, and client assignment.

Task Category must never automatically assign a client. The same Task Category can be billed to different clients. Manual classification and manual client assignment remain separate administrator decisions.

### Timesheets

- Requires a project and date range for the intended billing workset.
- Shows client-assigned Engaged Project Time.
- Breaks client totals down by Task Category.
- Shows unassigned Engaged Project Time requiring client assignment.
- Provides billing-session details and additional evidence filters.
- Keeps Time by Person as an internal monitoring view instead of the primary client-facing summary.

## Deployment and Developer Information

The source solution is separated into:

- RevitPlugin: Revit 2021-2026 adapters, ribbon tools, reports, configuration, Fabrication STEP, authorization, and silent tracker.
- Shared: tracker request and response contracts.
- Backend: ASP.NET Core API, authorization, tracker ingestion, PostgreSQL access, Task Mapping, billing, and Timesheets endpoints.
- Frontend: React monitoring application.
- scripts: local start/stop, tracker configuration, test checkpoint, and failed-message recovery.
- docs: architecture, mapping, policy, deployment, validation, migration, and test guidance.

The monitoring architecture is V2, while the Revit plugin release is 1.18.6.

No MSMQ, old Activity Queue Service, or central workstation SQLite database is part of the active architecture.

## Troubleshooting

### Commands Show Authorization Pending or Access Denied

- Confirm tracker.settings.json contains the correct ApiBaseUrl.
- Confirm the URL is reachable from the workstation.
- Allow a sleeping cloud service time to wake.
- Check Authorization.log for URL, timeout, HTTP status, or response errors.
- Confirm the exact Revit username is allowed by the server.
- An explicit server denial is different from a temporary connectivity failure.

### Project Does Not Appear in Task Mapping

- Confirm authorization succeeded.
- Confirm tracking is enabled in tracker.settings.json.
- Work in Revit beyond one checkpoint interval.
- Keep Revit in the foreground during part of the test.
- Change view or save the document to trigger meaningful session activity.
- Confirm the API health endpoint is available.
- Check tracker.log, Outbox, Failed, and Overflow.
- Confirm the backend accepts schema version 3.

### Outbox Keeps Growing

- Test API health and workstation internet access.
- Verify ApiBaseUrl.
- Check tracker.log for the response status.
- Do not delete Outbox files until the corresponding data is confirmed in PostgreSQL.
- Review Failed and Overflow separately.
- Use the recovery script only after the backend compatibility problem has been corrected.

### Fabrication STEP Is Blocked

- Use Revit 2025 or 2026.
- In a workshared model, run Reload Latest or Synchronize with Central when the preflight reports that a selected source element is updated or deleted in central.
- When another user owns a selected element, continue only when exporting the current local snapshot is acceptable.
- Select one assembly only, or select supported pipes/fittings/accessories directly.
- Review the blocking and warning details in the custom Fabrication STEP result dialog.
- Confirm actual outside diameter and either inside diameter or wall thickness can be resolved.
- Connect fitting-only selections to pipework with an unambiguous pipe specification, or provide approved fitting dimensions.
- Inspect reducers, tees, crosses, elbows, chamfers, flange joints, and internal bores in section before release.
- `Information` entries document a deterministic resolver or family-specific path and do not block export.
- A validated `STD WT-CS` or Schedule 10 stainless-steel shaped-branch lookup is informational. It becomes blocking only when the classification, nominal size, or resulting dimensions cannot be resolved safely.
- Do not bypass a blocking geometry message by inventing a value.

### Show Ready Finds Nothing

- Open a graphical view containing the original processed source elements.
- Confirm a Fabrication STEP was generated and saved successfully on the current workstation.
- Confirm `%LOCALAPPDATA%\Parallel Systems\FabricationStep\Processed` is writable.
- Legacy DirectShape metadata is still recognised. Successful current exports retain the dedicated inspection view and generated DirectShapes; failed exports roll them back.
- Source elements outside the current view are intentionally ignored.

### About Shows the Wrong Version

- Confirm Revit was closed before deployment.
- Rebuild the adapter matching the installed Revit year.
- Replace both the deployed DLL and PDB.
- Confirm Directory.Build.props contains Version and InformationalVersion 1.18.6.
- Confirm the installed Docs folder was copied beside the DLL.
- Restart Revit.

## Support

Website: [parallelsystems.com.au](https://www.parallelsystems.com.au/)
