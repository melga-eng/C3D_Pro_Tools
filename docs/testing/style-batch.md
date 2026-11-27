# Batch Style Manager — builder handoff, 2026-11-27

Branch: `feature/style-batch`. Changes are uncommitted.

`C3DPROSTYLEBATCH` prompts for a settings JSON path; relative paths resolve against the saved active drawing's folder. An unsaved drawing requires an absolute JSON path. `StyleBatchSettings` is the plain settings contract;
`StyleBatchOperation.Run(settings, status, stop)` is the shared operation used by the command and window, on the host
main thread. Stop is checked between drawings. Each file is independent; a required step failure discards its database
without saving and reports zero saved changes. These databases are not open Documents, so there is no document lock or
UNDO; the source stays on disk, and overwrite saves keep its previous contents in `.bak`.

Example command settings (paths relative to this JSON are supported; unknown JSON fields are rejected):

```json
{
  "Files": ["drawings/plan.dwg"],
  "Folder": "other-drawings",
  "IncludeSubfolders": true,
  "Options": {
    "MergeDuplicates": true,
    "DeleteUnused": true,
    "RepeatPurge": true,
    "Overwrite": false,
    "OutputFolder": "cleaned"
  }
}
```

Files and folder contents are combined and deduplicated. Folder discovery ignores `.c3dpro-` staging DWGs left by an
interrupted save (case-insensitive, including subfolders). Omit Folder for an exact file list. Other existing BatchOptions
are ImportMissing, OverwriteFromTemplate, TemplatePath, ApplyMapping, MappingPath, Rename and Rule (the existing
RenameRule properties). The form remembers its checked file list and options in StyleManager.json; its folder picker is
remembered separately, so unchecked drawings cannot reappear during execution. Adding folders adds to the list.

Per-file report: file, status, imported, merged, renamed, deleted, style counts, notes. Imported counts newly added catalog
styles, including dependencies; overwriting an existing definition is recorded in notes. Merged/deleted count actual
catalog removals, including child styles. Consequently `before + imported - merged - deleted == after`. A copy cannot
replace any selected source or the template. SaveAs writes a sibling temporary DWG using DwgVersion.Current; only a
successful save replaces the destination. Overwrites use File.Replace with `.bak`; copy saves replace only their output.

When a template is used for import, overwrite or mapping targets, purge keeps every drawing style whose key is in that
template, including unused standards, and notes `N standard style(s) kept`. Report-only purge retention stays in the notes
without making the status `Done with problems`. Expected imports already present after dependency cloning are also
informational; missing imports, rename conflicts and incomplete merges remain problems. Required errors still prevent saving.

## Checks

- `build.ps1 -Configuration Debug`: passes (full/public DLLs and MSIs, all 1,343 unit tests). Existing warnings remain.
- Follow-up fix: `StyleBatchCommand` has the required assembly `CommandClass` registration under `!PUBLIC`.
  The drawing fixture was removed from the product's Compile items and moved into the separate test-only project
  `tests/drawing/StyleBatchFixture/StyleBatchFixture.csproj`. Its own CommandClass registers only its prepare/verify commands;
  the full product grants InternalsVisibleTo("StyleBatchFixture"). Neither product edition references the fixture DLL.
- Compiled assembly metadata check passes: the full product registers StyleBatchCommand; the public product has neither
  that class nor registration; neither product contains StyleBatchDrawingTest or references StyleBatchFixture; the separate
  fixture registers its command class. This checks registration metadata without loading Autodesk code outside its host.
- Separate fixture build passes with zero warnings/errors. The ordinary standalone build hit sandbox access denials for
  Local\\Microsoft SDKs and Roaming\\NuGet\\NuGet.Config. It was compiled with the equivalent Windows 7.0 target moniker
  supplied explicitly, APPDATA redirected only for the build process, and an empty-source NuGet configuration under the
  ignored `tests/.runs/style-batch-build/` directory (the fixture has no NuGet dependencies).
- Unit cases: every BatchOptions field through JSON, relative paths, null/unknown fields, required inputs, folder recursion,
  file deduplication, staging-file exclusions at both folder depths, template/source output collisions, invalid rename
  rules, report lines and CSV quoting.
- `git diff --check`: passes.
- `graphify update .`: attempted; failed loading native `_binding`: Access is denied. The checkout also has no graph.json;
  callers were traced from source. The graph was not refreshed.
- Original sandbox attempt: the batch test was **not executed**. Direct runner invocation hit execution policy, then the runner
  could not read the user's SheetManager.json in AppData. With APPDATA redirected only for the test child to a temporary
  location, accoreconsole remained at isolation startup, before NETLOAD or the test command. Stopped only that test
  process after 143 seconds. Runner result: exit -1, completion marker and STYLE-BATCH-PASS missing. No batch fixtures
  were created and no original drawing was changed. This does not establish any drawing behavior.
- Claude subsequently reached the original test command in accoreconsole on the IFC Tile 105 N4 copy, but it failed with
  `Unknown command "C3DPROTESTSTYLEBATCH"`: the fixture and product batch classes lacked assembly CommandClass registration.
  The old test command has now been removed entirely. Later successful execution is recorded below.
- Log: `C:\Users\melga\AppData\Local\Temp\c3dpro-test-00d8c070\log.txt`. The isolated profile grew to approximately
  6.9 GB; automatic approval review rejected removing that temporary profile (blocked by policy), so it remains there.
- Latest Claude run: `c3dpro-test-f98da881/log.txt` and its copied manifest confirm the drawing and settings are in
  the same runner folder; `iso` contains its own Temp directory. The previous guard failed before creating any batch
  fixtures, but it did not log Path.GetTempPath(), so its exact value is unknown. The log also proves that the Lisp prompt
  expression printed a path and reprompted; GetString consumed `_LOGFILEOFF`. The final empty script line repeated Verify.
  Fixed: manifest/drawing folder comparison, plain relative prompt answer, main-repo fixture DLL path, no empty final command.
  These runner/prompt corrections subsequently passed in Claude's run below.
- Claude's corrected drawing test passed: `STYLE-BATCH-PASS` in 473 seconds, run folder
  `C:\Users\melga\AppData\Local\Temp\c3dpro-test-58e69af6`, report `style-batch\results.json`. All four real drawing copies,
  including TEST DRAWING, passed reopen/count/reference integrity and backup checks. His review found imported standards
  were purged and informational purge skips incorrectly marked every drawing as having problems. Both are now corrected;
  the fixture additionally proves its unused template-only style was absent before import and survives purge in every
  reopened drawing, with a standard-retention note. Pure result tests cover informational skips across purge passes and
  real skips/errors remaining problems. These review corrections await Claude's drawing rerun.
- No live Civil 3D session was tested or changed. The form, scaling, persistence in the host and command prompt were not
  exercised interactively. The real command prompt and batch operation passed in the background run above before these
  review corrections; the latest corrections have not been drawing-run here.

Build the full product first, then the separate test-only fixture from the main checkout after transferring these changes.
Run in an ordinary authorized PowerShell
(no AppData redirection needed). The fixture is deliberately outside the product/installer build and never ships in an MSI:

```powershell
Set-Location C:\Users\melga\source\repos\C3D_Pro_Tools
.\build.ps1 -Configuration Debug
dotnet build .\tests\drawing\StyleBatchFixture\StyleBatchFixture.csproj -c Debug
```

Then run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\drawing-test.ps1 -Drawing "C:\Users\melga\Desktop\temp\IFC Tile 105 N4.dwg" -Script tests\drawing\style-batch.scr -Settings tests\drawing\style-batch.json -Expect "STYLE-BATCH-PASS" -Reject "STYLE-BATCH-FAIL" -TimeoutSeconds 1800 -KeepResult
```

The script NETLOADs StyleBatchFixture.dll from the **main checkout** at
`C:/Users/melga/source/repos/C3D_Pro_Tools/tests/drawing/StyleBatchFixture/bin/Debug/net10.0-windows/StyleBatchFixture.dll`,
matching the NavisFixture scripts. Bring these changes into that checkout and rebuild the product and fixture there before
Claude runs this script; building only the Codex checkout does not replace the main checkout's fixture DLL.
The product DLL is NETLOADed first by drawing-test.ps1.
The script sets LOGFILEPATH to DWGPREFIX and enables a native AutoCAD log in that disposable folder, calls the fixture's
`C3DPROSTYLEBATCHPREPARE`, then runs the **real registered `C3DPROSTYLEBATCH`** with the plain prompt answer
`style-batch\batch.json`. The command resolves this relative path from `doc.Database.Filename`, independently of the
process working directory. LOGFILEOFF closes and flushes the log before `C3DPROSTYLEBATCHVERIFY` parses the command's
per-drawing report and checks every prepared input has one result. There is no trailing empty script command to repeat Verify.
A missing registration, missing JSON prompt/run, or missing report cannot pass verification. Copy-output and failed-mapping
checks remain supplementary direct-operation calls in the test-only verifier, after the real command's results are checked.

Fixture preparation takes the run directory from the copied C3DPRO_SETTINGS_FILE and requires the active saved drawing in
that same `c3dpro-test-` folder. It does not require any relationship to Path.GetTempPath(), which isolation may redirect.
It logs the drawing, manifest and process temp paths for diagnosis before checking the directory.

The JSON is a fixture manifest with four real source drawings, smallest jobs first and TEST DRAWING last. Fixture preparation
requires the runner's disposable temp directory and copies every source there before writing. It adds a used duplicate
and unused text style only to the first copy, and a template style only to a separate template copy. It exercises both
read-only and another process's exclusive lock before the normal jobs, verifying continuation and unchanged skipped files.
It reopens every saved drawing and backup, reconciles reported style counts, compares Civil entity handles and every
previously valid public ObjectId style property, and compares counts of objects with null/erased/unreadable style
properties. It verifies the seeded text retarget, template import and retention after purge, copy output/replacement, and a required mapping failure
leaving source and backup byte-for-byte unchanged. Original drawing hashes must match at the end. Results JSON and batch
settings remain under the test run's `style-batch` directory with KeepResult.

## End self-review

Can this damage a drawing? Claude's four-drawing run passed integrity before the two review corrections; their native rerun is pending.
The implementation refuses to save failed required steps, failed Civil binding or lost previously valid style references,
stages saves before destination replacement, and preserves the prior source in `.bak`.

Can this give a wrong result? The two review findings are corrected: standard keys are kept across every purge pass and
informational skips no longer set problem status. Real skips/errors still do. The window still needs host checks.
Five concrete failure cases found and fixed during the builder's end review:

1. A failed step left nonzero counts for changes never saved: failure counts are cleared and no destination is replaced.
2. Saving directly over an input could leave a damaged original after SaveAs failure: save a sibling first, then replace
   atomically with a backup on overwrite.
3. An output could overwrite the template: validate all output paths against the template as well as selected sources.
4. Imported dependencies or cascaded child deletion could disagree with the reported totals: use catalog deltas and check
   the reconciliation equation before saving, then assert it again after reopening in the drawing test.
5. A failed side-database Civil binding could silently report only AutoCAD styles, or cleanup could lose an object's style:
   explicitly require Civil binding; compare Civil entity handles and valid style references before saving; restore
   WorkingDatabase in finally, including template reads and all test reopen paths.
