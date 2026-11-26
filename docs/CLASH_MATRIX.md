# Clash Matrix in Navisworks

Open the project NWF, then **C3D Pro → Clash Matrix**. The tool is part of `C3DProTools.Navis`, alongside Clash Grouper. It uses Navisworks Manage 2026 and the existing full installer. Building does not install it or replace a running add-in.

## First use

1. In **Matrix**, choose **Create editable matrix**. Save `ClashMatrix.xlsx` in the project's `00-Clash Matrix` folder. The previous `KSIA-Central Dry Networks-Clash Matrix.xlsx` is kept. That previous workbook was a generated report; the new workbook has explicit editable input tables.
2. **Load / Preview** compares the workbook with the open NWF. **Apply updates** adds missing items and edits changed settings. Existing results, statuses, comments and result groups are retained. Tests no longer defined are listed as retained orphans, not deleted.
3. In **Run tests**, tick the network(s), test types and priorities, then **Run selected**. If an external utility model changed, choose **All networks**. Use Clash Detective to review the results, and **Save NWF** to keep them. Save creates a timestamped backup first.

The initial definition reproduces the tested prototype: six networks, 32 sets, 162 tests; ICT has 27 tests, MV hard/A has five. The test name contract is retained: `04 ICT | A_ICT vs PR-Storm Drainage`, with `[CLR 300mm]` on clearance tests. Existing Clash Detective folders are traversed recursively. The tool adds tests at the root; it does not create Clash Detective folders.

## Editing the rules

| Input sheet | What to edit |
|---|---|
| Search Sets | Key, folder/name, SRC/LAYER/NAME property, include patterns and excluded layers, flexibility, description |
| Networks | Set key, two-digit number, display name, Power/Telecom family |
| Targets | Stable key, display name, set keys, flexibility, optional clearance in mm and its approval status |
| Priority Rules | Flexibility pair, resulting priority, hard tolerance in mm |
| Separation | Power/Telecom clearance in mm and approval status |
| Test Overrides | A Test ID copied from Test List, TRUE/FALSE, optional priority/value and a note |

Keep existing keys when renaming an item. They identify the same search set or test across updates. Save Excel before **Load / Preview**. Use explicit input values; formulas with potentially stale caches are rejected. **Export fresh matrix** writes the current inputs and refreshed Matrix/Test List views. Existing output files get a backup.

The prototype's **300 mm clearances are provisional**, pending the approved project separation table. The initial flexibility classification applies to whole networks/targets, as in the handoff; it does not separately classify every duct, pit and cable. Pavement/Subgrade exclusions and stray storm geometry are not silently changed.

## Scan and Sync

In **Models**, choose the source folder and **Scan**. The clash project and `_Archive` folders are excluded. The scan compares document numbers, export dates and SHA-256 file contents; an identical download is not a newer model just because its timestamp changed. Unregistered exports remain unchecked and are presented for review.

Check or select candidate rows, then **Inspect checked / selected**. A separate hidden Navisworks process reads internal Source File values, layer lists and geometry counts. Notes flag misleading filenames, repeated internal sources and possible renumbering/splits. These are suggestions for review, not automatic replacement decisions.

Check the rows to copy and review their **Destination** paths. For a renamed or renumbered export, select its row and use **Match to existing model** to choose the fixed model slot it replaces. The NWF link stays stable and future scans follow the new source document number. For a genuinely new split model, provide a new relative destination with its document-number filename. Only one checked row may target a destination.

**Save, close & Sync checked** validates the checked rows, backs up and saves the current NWF, closes the document to release Navisworks file locks, copies the exports, archives overwritten files under `_Archive/<timestamp>`, updates `Model Register (source of each copy).csv`, and reopens the saved NWF. New model paths are then appended. Original source files are kept. If copying fails, the tool still reopens the saved NWF; completed copies and register entries remain and the error is shown. Save the NWF again to retain newly appended paths. Preview the matrix and check health before running.

## Health and reports

**Health & history → Check health** checks empty/missing sets, empty test sides, missing registered files, models not covered by any set, repeated internal sources, duplicate file content and provisional rules. Scan first to include DWGs newer than the current model export. The handoff's `_Cleaned.dwg` copies under Electrical & Earthing Details are excluded from stale-export checks.

Every run writes a uniquely named CSV under `00-Clash Matrix/Run Reports/<NWF name>/`. Comparison is per test against its most recent successful run. Added/resolved counts compare present clash GUIDs, so a clash changing from New to Active is not counted as a new occurrence. A changed type/tolerance starts a new comparison baseline. Failed tests have no delta. Excel export contains By Network and By Test sheets; partial comparisons are labelled unavailable at network level.

Settings and GUID bindings are kept per NWF in `00-Clash Matrix/State`. Applying settings does not run tests or save the NWF. Closing the window does not save clash results. Cancellation occurs between tests, using the Navisworks progress dialog.

## Developer checks

`tools/clash-matrix-test.ps1 -Configuration Debug` copies the complete real clash project and starts its own Navisworks process. A test-only file resolver redirects absolute references to copied model files. The fixture uses a unique plugin ID, avoiding a second load of the installed C3D Pro add-in. Evidence is written under ignored `tests/.runs/clash-matrix/<timestamp>/`.

The fixture checks configuration parity, repeat-apply no-op, nonempty selections, MV and ICT filters, a one-test tolerance edit, result GUID/status/comment/group retention, a search-set rename, save/reopen and run-history deltas. Pure regression tests cover workbook roundtripping, exact prototype parity, overrides, scan exclusions, stale exports, misleading filenames, archived replacement and CSV/history edge cases.

For dialog-free operations, use `ClashMatrix.Automation.exe run <copy.nwf> <plugin.dll|-> <plugin-id> <request.xml> <report.xml> [output-copy.nwf]`. `-` uses the installed bundle. Request attributes: `Operation` (`create`, `preview`, `update`, `run`, `health`), `Project`, `Workbook`, and for runs `Networks` (semicolon-separated), `Hard`, `Clearance`, `Priorities`. Health may supply `SourceRoot`. Automation never saves over its input NWF. `inspect <files.xml> <plugin.dll|-> <plugin-id> <profiles.xml>` inspects the candidate `<File>` entries without saving models. The production plugin ID is `C3DProTools.ClashMatrix.C3DPro`.
