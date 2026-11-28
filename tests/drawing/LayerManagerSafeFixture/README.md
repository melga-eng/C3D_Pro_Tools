# Layer Manager safety drawing test

Build the full dev plugin, then this separate fixture. The fixture is never referenced by the product or installer.

```powershell
.\build.ps1 -Configuration Debug
dotnet build tests/drawing/LayerManagerSafeFixture/LayerManagerSafeFixture.csproj -c Debug
.\tools\drawing-test.ps1 -Drawing '<path to TEST DRAWING.dwg>' -Script tests/drawing/layer-manager-safe.scr -TimeoutSeconds 1200 -Expect 'LAYER-SAFE-PASS' -Reject 'LAYER-SAFE-FAIL','Unhandled','failed:','Unknown command' -KeepResult
```

The `.scr` NETLOAD path points to this Codex checkout. Run its harness here, so the copied product DLL is also this checkout's build. The fixture refuses to seed anything except the harness's disposable `c3dpro-test-*\test.dwg` copy. Never NETLOAD/run it in the working drawing.

Prepare adds 13 reference cases: surface plan/model/section (including an invisible component), profile view, marker property, group plot's `GetDisplayPlan(enum)`, label and child label, band display and embedded title label, table property, pressure pipe, and object-layer settings. It records the drawing's complete Civil layer inventory and each original layer id, prints each reason, and checks the seeded cases were found. An unrelated unused layer proves Purge actually erases eligible layers.

The script runs the registered **C3DPROLAYERMGR Report/Purge commands**, with no window, then REGENALL and ZOOM E. It logs layer counts and milliseconds for Report before/after and Purge first/second runs. The second Purge is a repeat on the cleaned drawing, not a comparison with the previous product. Claude's 500 s baseline was an entire older run, not a per-command timing.

The fixture checks that every recorded Civil layer retains its original id and every re-read Civil layer exists; checks a zero-object style-only Names row and report; applies Names both to an existing target and a missing target; and calls Delete directly on protected layers to exercise the write-time guard independently of Report's filtering. It verifies the references again after REGENALL and after the repeat Purge. Any assertion prevents a final PASS.

The drawing inventory is supplied by the new reader; the independently seeded reference cases test its coverage. This is not an independent inventory of every API object in the original drawing.

Builder checks (2026-11-28): product DLL and fixture compiled using cached restore assets and SDK path environment overrides; 158 related unit tests passed. The full unit run before the added guard regression had 1,381 passes and one failure in `C3DProLoggerTests.Log_WritesUnderLocalAppData_AndNeverThrows` (the sandbox denies LocalAppData). The requested `build.ps1` was attempted; SDK/NuGet user configuration access prevented a full build. `graphify update .` was attempted; its native `_binding` import was denied. No Civil 3D process or working session was used.

Self-review, limited to the two project questions:

- **Can this damage the drawing?** No remaining identified code failure in the changed paths: Delete and Names re-read Civil references while locked; unreadable references refuse erasure; only AutoCAD's batched purge survivors can be erased; style-only Names rows preserve their original names. The transaction/UNDO behavior and native crash outcome still require the drawing and window checks.
- **Can this give a wrong result?** No remaining identified reporting failure in the changed paths: Names totals advance after nested commits and return only after the outer commit; aborted imports do not produce success log lines; Civil reasons appear even with zero entities; closed-document reads rebind before accessing the database. Timing improvements are unmeasured until Claude runs the script.

Window checks still needed after the drawing test passes: delete unused with each page open, confirm unopened pages load only when opened; change colour/linetype/weight/on/off and confirm one redraw; rename/delete/lock/plot without extra redraw; close drawing A, activate B, use Read again and the blocks checkbox; confirm B is shown and A is never accessed; check one UNDO reverses each operation. These cannot be established by accoreconsole.
