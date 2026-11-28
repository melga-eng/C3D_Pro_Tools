# Profile Manager drawing fixture

Run from the main `C3D_Pro_Tools` folder after bringing over the uncommitted `feature/profile-manage` changes. The `.scr` deliberately NETLOADs this fixture from that main folder, as the task requires. It is never compiled into or packaged with the product DLL.

```powershell
.\build.ps1 -Configuration Debug
dotnet build .\tests\drawing\ProfileManagerFixture\ProfileManagerFixture.csproj -c Debug
.\tools\drawing-test.ps1 -Drawing "C:\Users\melga\Desktop\temp\TEST DRAWING.dwg" -Script tests\drawing\profile-manager.scr -Expect "PROFILE-MGR-PASS" -Reject "PROFILE-MGR-FAIL", "Unhandled", "Unknown command" -TimeoutSeconds 600 -KeepResult
```

The runner copies the drawing and product DLL first. The fixture seeds three curved layout profiles under a native alignment in that copy, with separate source/target styles and layers and a nonempty label set. It runs the actual operations, then reopens objects to check a single rename, pattern batch, conflicts against selected/untouched profiles, invalid characters, name swaps, style/labels/layer changes, descriptions, a TOP copy with its PVIs/style/labels, deletion without deleting the alignment, and locked-layer refusal. It compares the scanner's count with the alignment API's profile count. It tests reference refusal only against an actual reference; absence prints `NOT CHECKED`. An available native EG is also tried; a refusal is printed, not counted as an EG-copy pass. The final commands test two separate runs followed by one `U` each. Only their successful verification prints `PROFILE-MGR-PASS`; any assertion prints `PROFILE-MGR-FAIL: <reason>`.

The drawing needs a native alignment longer than 40 drawing units with a profile view and a profile line-label style. The fixture does not alter the original drawing, install the product or run in the working Civil 3D session. Do not run its commands by hand in a project drawing.

## Drawing-test follow-up: optional profile properties

Claude's first run on a TEST DRAWING copy (`C:\Users\melga\AppData\Local\Temp\c3dpro-test-d20ad3bf`, UTF-16 `log.txt`) failed in the initial scan: `Profile.DataSourceId` threw `eNullObjectId`. No manager operation had applied. `ProfileRead.DataSourceId` is now the only raw source-ID getter in product/fixture code and maps Autodesk runtime exceptions to `ObjectId.Null`. Offset, update mode, station endpoints, entity/PVI counts, surface segments and layout design settings have guarded reads as well. Inapplicable optional getters return an unavailable value for Autodesk runtime, invalid-operation, unsupported or unimplemented API exceptions. The scanner keeps profiles listed when optional metadata is unavailable; duplicate cleanup requires known geometry/mode/offset/range, and copy refuses unknown required metadata instead of guessing values. Copy verification rejects missing EG source IDs even if both helper calls return null.

The [UpdateMode API documentation](https://help.autodesk.com/cloudhelp/2026/ENU/Civil3D-API/files/html/2ef5d7ca-82e1-2c37-720a-442eedc81fab.htm) limits the getter to EG, superimposed and corridor-feature profiles. Layout copy no longer reads or requires an inapplicable FG update mode; only EG copy validates and restores surface mode. Offset reads are restricted to EG profiles.

Before scanning, the fixture now reads optional metadata across every profile and checks that the seeded no-source layout safely returns null. Successful completion prints `PROFILE-MGR-METADATA-CHECKED`. The rebuilt fix has not been rerun in Civil 3D here; the first failure is not a passing drawing result.

## Drawing-test follow-up: layout copy

Claude's latest TEST DRAWING copies passed inline rename, pattern rename, collision/occupied/invalid skips, swaps, style/label-set/layer for three profiles and descriptions. Copy then failed at CreateStaticFGFromProfile and rolled back. Claude's fixes to optional reads, read-only transaction commits, height-only stagger access, command undo markers and trail.txt logging are preserved.

Layout copy now creates a new layout and reconstructs tangents from every raw-station PVI, then reattaches each symmetric parabola (length), asymmetric parabola (both lengths) or circular curve (radius) at its source PVI. The existing final geometry checks remain, with additional type/parameter checks and curve-specific failure messages. A source curve that is not PVI-attached, unsupported geometry, a gap/constraint arrangement that cannot be reproduced this way, or any resulting difference rejects/rolls back the run; it is not approximated by tangent chords. EG creation is unchanged.

The fixture retains Trail() and adds independent reread checks of a tangent-only copy and a mixed-curve copy containing all three curve types. The rebuilt reconstruction code has not been run in Civil 3D here. After the baseline TOP copy passes, these extra cases run before the reference/EG/undo checks.

## Operation contract

`ProfileOperations.Manage(Document, ProfileManageSettings, bool apply = true)` accepts drawing name, profile handles, edits and options as plain data. `apply: false` reads and returns the same per-profile plan/report without writes. Apply resolves live handles from the drawing's profile list, validates the entire rename batch and rechecks conflicts after skips, then locks the document and commits one transaction. No internal undo-mark APIs are called: SetUndoMark caused a native coreclr crash in accoreconsole. Expected invalid/read-only/unsupported items are skipped. Any host mutation or postcondition failure rolls back the **whole run**, with earlier successes reported as rolled back. No temporary names or incomplete copies are committed. The fixture tests operations directly; no new product command was needed. The fixture's UNDO1/UNDO2 commands each use a normal command undo marker; the read-only verify commands use NoUndoMarker. The two U checks establish command-level undo behavior; modal multi-Apply behavior still needs checking.

Supported faithful copies: static layout profiles without design-criteria dependencies, and EG profiles with a real surface link, preserving offset/range/update mode. The operation compares entity types/boundaries/interior elevations and PVIs before committing. Dynamic offset, curb-return, superimposed, corridor-feature and file profiles are listed and editable when native, but copying them is refused because the verified copy API would change their type/dependencies. Empty geometry or an unavailable empty label set is also an explicit copy refusal. Existing view visibility/override styles and label definitions are copied per view. Manual label dragging/text overrides are not a copied label-set definition.

Civil 3D has no `Profile.LabelSetId` or `Profile.ImportLabelSet`. The column identifies drawing label sets whose definitions match actual per-view groups, and says custom/mixed/no views when applicable. Equivalent templates are all listed; the originating template cannot be uniquely recovered. Applying a set replaces that profile's label groups in every alignment view, including hidden profiles. Major/minor station, line, grade-break/PVI, crest, sag and horizontal-geometry groups are supported with increments, anchors, staggering, weeding and point selections. Unsupported kinds are refused. A profile with no view cannot have view labels reapplied. Label-group placement is reset when reapplying a set.

## API evidence

The requested `C:\Users\melga\source\repos\C3D_Pro_Tools\data\api_combined_2026.db` was absent. New API names/signatures were checked in installed Civil 3D/AutoCAD 2026 assembly metadata (without loading Civil 3D) and existing source. Runtime behavior still needs this fixture.

- [Profile.DataSourceId](https://help.autodesk.com/cloudhelp/2026/ENU/Civil3D-API/files/html/00103bb7-55cc-561d-50f2-e3640d1290de.htm): actual surface/superimposed source/corridor ID.
- FG copy uses `CreateByLayout`, `ProfilePVI.RawStation`/`AddPVI` and PVI-attached curve reconstruction, checked against the readable SQLite API database at `C:\Users\melga\.codex\.tmp\marketplaces\c3d-api-plugin\data\api_combined_2026.db` (types/members/parameters/enum_values). The prior CreateStaticFGFromProfile call failed on the real layout fixture and was removed.
- Curve APIs: [symmetric PVI and length](https://help.autodesk.com/cloudhelp/2026/ENU/Civil3D-API/files/html/4b25bac3-ddbf-8971-e241-bc7f7aeca0c4.htm), [asymmetric PVI and in/out lengths](https://help.autodesk.com/cloudhelp/2026/ENU/Civil3D-API/files/html/8c195e4f-d92f-0829-bf0a-b6038ec4b1b1.htm), [circular PVI and radius](https://help.autodesk.com/cloudhelp/2026/ENU/Civil3D-API/files/html/fee99593-3c87-5093-dec2-464e116b603f.htm). Typed PVI station/elevation, length(s)/radius, grades and crest/sag are compared in addition to the existing entity/PVI/elevation checks.
- [CreateFromSurface with offset/range](https://help.autodesk.com/cloudhelp/2026/ENU/Civil3D-API/files/html/01afe6a9-6c97-630f-4ea0-c4221f7bd0b2.htm): EG creation API reference; despite its stated uniqueness restriction, Claude's drawing probe found Civil allows duplicate names. The manager's whole-batch planner enforces uniqueness itself.
- [Profile line-label groups](https://help.autodesk.com/cloudhelp/2026/ENU/Civil3D-API/files/html/a3e3539a-b95f-0c90-6d18-6f5b86cd5891.htm) and [station groups](https://help.autodesk.com/cloudhelp/2026/ENU/Civil3D-API/files/html/c2bfede6-e2d4-a214-a2d3-cbf37732860d.htm): labels belong to the profile in a particular view.
- [Civil object naming constraints](https://help.autodesk.com/cloudhelp/2021/ENU/Civil3D-UserGuide/files/GUID-8904502C-64B1-4FAA-BBA5-8659287F3686.htm): reserved characters, including plus and apostrophe; host symbol-name validation is also performed before writes.

Name-based consumers were traced in source: `TopProfileCivil.Scan`/PVMGR use a substring (default TOP); `ProfileViewsSettings.TopPattern` feeds Pro Run; `ProfileViewsRun.ProposedProfileOf` chooses EG profiles by proposed-profile/surface words; `ProfileViewMatch.IsTopName` uses saved whole words (TOP/TOD); Match's named bands resolve those roles, and sheet readers use the same roles. Renames show the generic dependency warning plus specific loss of the saved TOP role/default PVMGR pattern. These consumers were not changed.

## End self-review

**Can this damage the drawing?**

1. A name vacated by a later-skipped item could make an earlier rename fail after partial changes: replan after validation and warning skips; two-phase swaps remain in one transaction; host failures abort it.
2. Same-surface EG profiles with useful offsets/ranges could be auto-ticked as duplicates: cleanup now requires equal actual source, offset, update mode, range and sampled segments.
3. An internal undo API crashed the native runtime: UndoGroup/SetUndoMark were removed; undo tests use normal command markers. Deletion could omit dependencies from confirmation: scrollable confirmation includes view/band/main-and-offset-corridor-baseline/superimposed uses. Only handles resolved as Profiles can be erased.

**Can it give a wrong result?**

4. The static-FG API refused an FG source: replaced by same-alignment layout creation, every raw-station PVI and typed PVI-attached curve reconstruction; unsupported types/settings are refused; supported copies verify source/type/mode/range/PVIs/entities/elevations/style/layer/description and per-view label definitions/overrides before commit.
5. Label definitions could be falsely unequal when the API enumerates minor station groups last, or equal templates could imply a unique original set: comparison resolves the actual parent major definition and selected geometry points; the column lists all matching templates. Mutation failures are propagated and roll back rather than leaving partially reapplied labels.

Offline builds/tests do not establish these drawing behaviors. The drawing fixture, modal window at 1100x760 and 100/125/150% DPI, corridor/superimposed deletion refusal/cascades, and actual reference handling remain unrun here. `graphify update .` was attempted but failed loading `_binding` with access denied (the checkout also had no existing graph).
