# AutoSheet marker preparation

Layout now sets each candidate drawing scale, prepares the original markers and
commits their crop changes before measuring footprints or placing viewports.
The outer transaction group still makes the whole operation one Undo action;
failed fit attempts and previews roll back marker edits as well as placements.

Scaled Layout measures the model from solids, meshes and curves visible in each
drawing view at the trial scale. It falls back to the element bounds when Revit
cannot provide measurable geometry. The assembly footprint comes from the
geometry of its individual members.

AutoSheet determines Front orientation from the source crop relative to the
section origin, projected onto the Plan Detail horizontal axis. The assembly
sheet convention places the original crop to the right of the origin and the
mirrored crop to its left. Layout mirrors an original Front marker and preserves
an already-mirrored one, including legacy and manual mirrors. Left keeps its
orientation. When a crop crosses the origin beyond the strict tolerance,
AutoSheet uses the saved correction record when available. Without a record,
it accepts an overhang of up to 15% of the crop width when the visible model
lies entirely on the dominant side. Marker preparation rolls back when neither
check establishes the orientation.

The correction record is stored on the Front marker using Extensible Storage.
Undo, preview and failed transactions roll back both the changes and the record.
When mirroring shifts the Front view origin, layout restores its view-owned
detail curves to their original position relative to the model. Curves with
the same displacement move together. Revit can still enlarge an angular
dimension arc when its references include both a detail curve and model geometry.
Layout restores the arc and text to their original positions relative to the
model and checks their placement and measured angle before committing.

Both source crops are shortened against their visible content at every candidate
scale, before crossing tails are extended and before fitting. The minimum crop
width is 20 paper mm, without a percentage floor inherited from an oversized
previous crop. Optional crop shortening rolls back if source content changes.
Detached, manually adjusted 2D marker grips may not follow source crop changes;
actual marker bounds remain part of fitting and visual review is still required.

For the printable bottom edge, the vertical Plan Detail marker uses the head
end's measured overhang to calculate the tail anchor, then includes the visible
tail cap. The correction applies when the two ends have symmetric overhangs
and the cap can be measured. Collision checks use the full marker bounds.

Plan Detail normally reserves at least 0.9 paper mm between the original markers and the
model, visible tags (including leaders), and dimensions. Placement normally
targets 0.93 paper mm to allow 0.03 mm for numerical settling. For tags safely
between the horizontal marker's end symbols, layout uses 80% of the usual
distance from the tag to the cut line. Layout uses the full marker graphics
clearance for tags near either horizontal end. The vertical marker targets a quarter
of the standard cut-line gap to the nearer edge of the model or dimensions.
Layout aligns the visible upper line end with the higher of
the model geometry and the highest visible Plan Detail dimension. It offsets the
head anchor by the section-head family's inward reach to align the point where
the line meets the head. The horizontal head extends half a head width
past the rightmost edge of the model or visible dimensions. The horizontal
tail targets 8 paper mm past the crossing, with a 7 paper mm minimum.
Geometry and annotations alongside an end symbol still constrain placement.
Bounds are remeasured after crop shortening and checked after transaction
commits and final placement. This clearance rule does not apply to the hidden X
marker in Elevation Left or other view graphics.

The hidden Plan Detail/X marker in Elevation Left is prepared on every attempt,
before Plan Detail markers and viewport fitting. Its existing target remains
30 paper mm above the assembly, with hidden/category visibility preserved. The
origin fallback accepts previously corrected heights across the automatic
scales (1:5, 1:10, 1:20, 1:25, 1:50, and 1:100). Verify it using Reveal Hidden
Elements after the first run, a repeat run, and a scale change from 1:100.
The marker should remain hidden in the normal view.

## Revit 2025 checks

Build with deployment disabled, then load the new add-in after restarting Revit.
Use a disposable copy of the restored original sheet
`ATSYD3-B310-HL-RR01-TCSF-292`.

1. Run Layout at 1:25. Confirm Front is
   mirrored, Left is preserved, and source content remains visible. Confirm
   marker heads and crossing tails visually, including any detached 2D grips.
   The crop tails target 16 paper mm past the crossing, with a 15 mm minimum.
   The vertical tail extends farther as needed to clear the bottom of the Plan
   Detail title by at least 3 paper mm.
2. Run again at 1:25; Front must not flip back and marker lengths must not grow.
3. Switch to 1:20 and back to 1:25; confirm content, tails and paper clearances
   remain valid and the fit uses the prepared marker footprints.
4. Undo to the original sheet and rerun; correction must apply again. Save and
   reopen a corrected sheet, rerun, and confirm no second mirror.
5. On a separately restored sheet, mirror Front manually and run. Confirm it is
   preserved on this and subsequent runs. Mirror it back manually and rerun to
   confirm the current orientation takes precedence over the saved correction.
6. Test `Run(sheet, scale, preview: true)` and an impossible fit. Confirm marker
   correction history, crop sizes, scales and viewport locations all roll back.
7. Test oversized source crops with model and annotation content near the ends;
   shortening must preserve that content and subsequent runs must remain stable.
8. On a disposable sheet, choose **Layout (1:100)** from the dropdown under
   **Layout (Auto)** and confirm all four views use that scale. Run **Layout
   (Auto)** on a sheet where 1:20 and 1:10 fit with the full 15 mm dimensioning
   allowance and 1:5 fits with less. Confirm Auto selects 1:10 and one Undo
   restores the original layout. The hidden X marker should stay hidden and
   end up 30 paper mm above the assembly.

The console AutoSheet tests exercise scale ranking, packing and collision
detection. Verify marker graphics and Extensible Storage transactions in Revit.

## Fix View Names and Marker Visibility

The ribbon repair updates the active assembly sheet. The dock repair updates
checked sheets. Both set Title on Sheet and the view name to Plan Detail,
Elevation Left, Elevation Front and 3D Ortho,
removing numeric suffixes such as Elevation Left8. Ambiguous or missing views,
or view names rejected by Revit, fail that sheet without applying partial repairs.

It reveals individually hidden Elevation Left and Elevation Front markers in
Plan Detail when the corresponding visible marker is missing. It reuses marker
preparation at the existing Plan Detail scale and hidden X preparation at the
existing Elevation Left scale. It preserves other visibility settings, all four
scales, the sheet positions of previously visible geometry, other title anchors
and title line lengths. Correcting the Plan Detail cut can reveal additional
model elements and annotations. The repair checks the resulting visible content
through the remaining marker and title adjustments. Crop-induced projection shifts are
compensated before anchoring only the Plan Detail label. Each successful sheet
is one Undo action; a failed sheet rolls back while the batch continues.

In Revit, check the following on disposable sheets:

1. Give all four views numeric suffixes and incorrect Title on Sheet values.
   Check two sheets, leaving another unchecked. Run **Fix View Names and Marker
   Visibility** from the dock. Verify the four displayed titles and view names
   on the checked sheets. Compare the unchecked sheet against its original state.
   Repeat the repair to confirm already-correct names are accepted.
2. Record scales, model positions on the sheet, non-Plan title anchors and title
   line lengths beforehand. Verify they are preserved, including when the four
   views have different scales. Confirm the Plan title stays below the
   horizontal marker and the vertical tail ends at least 3 paper mm below the
   title, as in Layout.
3. Inspect Plan Detail marker gaps/tails and the hidden X in Elevation Left using
   Reveal Hidden Elements. Run again and after save/reopen; correction must not
   mirror Front a second time. Repeat on a manually mirrored sheet with no
   correction record.
4. Include a sheet with missing or ambiguous targets, a pinned marker, or a
   read-only incorrect title. Verify it reports failure, retains its original
   state, and does not prevent other selected sheets from completing.
5. Hide both elevation markers individually in Plan Detail, then run **Fix View
   Names and Marker Visibility** from the ribbon. Verify that both markers are
   visible. Undo the repair and verify
   that their visibility, labels, crops and correction history are restored
   together. Confirm Layout Sheets still performs its existing full layout
   operation.
6. On an unmirrored sheet with a Front angular dimension between two detail
   lines, record the arc and text positions. Run the repair and confirm the
   original dimension, value, arc and text placement are preserved.
7. On separate copies, hide one elevation marker, change a title or add a
   numeric suffix to a view name, and then combine those changes. Run **Layout
   (Auto)**, a fixed-scale Layout option, and **Layout without Scaling** from
   its own ribbon button. Confirm each command corrects the visibility and labels
   and completes the requested layout. Check that a single Undo restores the
   previous layout and repair state. For **Layout without Scaling**, compare the
   drawing positions and scales against the baseline.

These are host integration checks; the console tests cannot exercise the Revit
API, modeless dock events or the resulting rendered drawings.

## Sheet 2253 far-clip regression (2026-12-03)

A rollback diagnostic on `ATSYD3-B420-HL-RR02-TCSR-2253` reproduced the reported
Elevation Left11 content failure immediately after aligning its Plan marker.
The source section moved 2.853808467946294 feet toward the viewer while its far
clip offset stayed at 18.806779834773494 feet. That shifted the far clipping
plane and removed pipe fitting IDs 12455572 (flange) and 12455576 (weld) from the
visible set. Increasing the offset by the signed section-origin displacement
restored both IDs and allowed marker preparation to complete.

Marker alignment now preserves the original model-space far clipping plane
when far clipping is enabled. Existing content-ID checks remain strict and
report separate added/removed model and annotation IDs on failure. The repair
also relies on transaction commit for regeneration before final validation,
and accepts an already-correct hidden marker at the view's existing scale,
including 1:50.

The updated service was loaded in a separate diagnostic assembly and the full
repair ran twice on sheet 2253 inside a rollback group. Both runs passed the
service's drawing-bound, title-anchor, scale and visible-content checks. Names
were canonical, Plan/Front/Left retained 1:50, and 3D retained 1:35. The final
validation reported successful rollback and restoration of its baseline content,
names and scales (Live Session run f03cd583-ef02-408d-a1c1-f933e3746af2).

## Sheet 2247 near-clip regression (2026-12-03)

The reported loss of 17 model IDs and three annotations in Elevation Left5 was
reproduced immediately after marker alignment. Its crop had a nonzero near
boundary (Max.Z = -3.9370078740157055 feet). Moving the marker 2.88713119575655
feet into the view preserved the far plane but moved the near plane through the
assembly. Setting the near crop depth to -1.049876678259153 feet held that plane
in its original model-space position and restored every missing ID. Marker
preparation then passed, and this single-transaction diagnostic fully restored
its baseline on rollback.

Alignment now records the near crop plane in model coordinates and transforms
it into the moved source crop before setting Max.Z. It verifies that Revit
retained that plane; strict model/annotation and sheet-position checks remain.
The complete repair passed twice on 2247 in the live session. However, an outer
Dynamo transaction-group rollback reported success while retaining those full
repair changes. Do not rely on that diagnostic approach as a preview sandbox.
The reusable InspectMarkerRepair.py therefore runs marker preparation only in
one transaction, rolls it back, and compares the resulting state to its baseline.

## Sheet 2245 verification (2026-12-03)

On `ATSYD3-B420-HL-RR01-TCSF-2245`, the running older plugin moved Elevation
Left3's origin from X=197.23436764376183 to X=200.49867369882512 feet while
leaving CropBox.Max.Z at -3.9370078740157624 feet. All measurable model content
and annotations disappeared, causing the generic "No measurable drawing
content" error. This is the same near-plane issue addressed for sheet 2247.

Using the updated standalone diagnostic assembly, both MoveHiddenPlanCut and
PrepareMarkers passed on 2245. The single-transaction diagnostic reported
transactionRolledBack=true and restored=true, including names, scales, crop
bounds, origins, and visible model/annotation IDs. No further algorithm change
was needed. The loaded plugin must be replaced with the updated build and Revit
restarted before the dock uses the near-plane fix.
