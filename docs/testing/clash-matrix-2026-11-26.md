# Clash Matrix development checks — 26 November 2026

The full Debug build and both installer packages build successfully. The full offline suite passes: **1,209 tests**, including 26 Clash Matrix regressions. The installed plugin was not replaced. Both reviews' findings were fixed: first-use GUID adoption, one-to-one logical test identity, numeric Excel cell types, excluding misleading document identities from Sync, and reporting partial Sync batches.

## Native Navisworks checks

The test host starts a separate Navisworks process and only edits copied projects. A fixture-only resolver redirects absolute NWF references to model copies. It verifies all 27 top-level model paths point inside the copied project. Source models and the working Navisworks session were not modified.

Evidence is under ignored `tests/.runs/clash-matrix/` in this worktree:

| Evidence | What passed |
|---|---|
| `20261126-121024/acceptance.xml` | Initial 23-check native acceptance: 32 sets, 162 tests, repeat-apply no-op, nonempty sides, MV hard/A 5, ICT 27 twice, unchanged run deltas 0, one tolerance edit changes one test, GUID/status/comment/group preservation, search-set rename, health, save/reopen |
| `20261126-122858/acceptance.xml` | The core checks repeat successfully after the initial end-review fixes, including first-use GUI Preview adoption. This run then exposed the loaded-NWC lock at Sync; its overall status is therefore false. The lock was fixed with the user-approved close/reopen workflow and checked separately below |
| `20261126-122858/finish.xml` | Final close/Sync/reopen, old export archived, reviewed status/comment retained; all four window tabs rendered at 1220 and 980 client widths |
| `20261126-122858/edit.xml` | Renamed target edits the original 12 tests and keeps review data; missing set and six tests added; removed definitions reported/retained; disabling retains history and excludes the test from runs; recursive folder traversal |
| `20261126-122858/ClashMatrix-window-*.png` | Rendered real-project window, visually inspected; header Save NWF button and result counts visible at minimum width |
| `20261126-121024/source-scan.xml`, `candidate-profiles.xml`, `inspected-findings.csv` | Read-only scan of D:\Pinnacle Working Files: 119 candidates; stale NAVAIDS, old/identical Qussai copies; seven real exports inspected. JCB-named fire contains FCC fire DWG; ICT 000501/000503 resemblance; old MV 417 items resembles 460203 + MVDB combined 402, with 80% layer overlap including the stray storm layer |

The source NWF was saved again during testing. Repeat preservation tests were pinned to the earlier verified snapshot (`20261126-121024/project`), then copied afresh to `20261126-122858/project`. `tools/clash-matrix-test.ps1 -Project <snapshot-project>` runs the whole fixture; `ClashMatrix.Automation.exe` with the fixture's `finish` and `editcases` request operations runs the targeted cases above. The final complete combined fixture was not repeated after the Sync redesign; its core and changed operations were checked separately to avoid repeating the expensive full geometry scan and already-passing clash runs.

## Not checked / retained limits

- MSI installation, installed ribbon loading, live mouse/keyboard use, higher DPI and an actual user-created Clash Detective folder were not exercised. Folder traversal was checked on a detached native folder containing a real test copy.
- Close/reopen Sync was exercised with a real identical ICT export, including archive creation and review retention. Changed geometry's clashes were not assessed; those are determined by the subsequent clash run.
- Partial-batch failure is covered offline with a locked second destination; the completed replacement and failing path are reported. Source and internal document-number mismatches are blocked from copying.
- 300 mm clearances remain provisional; no change to component classification or pavement exclusions. Optional R7 assignees/location grouping and optional report images are not implemented.
