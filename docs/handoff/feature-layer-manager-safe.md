Branch: feature/layer-manager-safe; no commit or merge.
Changed: Civil style/object-layer guard and reasons, post-commit Names counts, active-document/lazy-page reads, selective Editor.Regen, batched purge, cached template meanings; command path retained.
Checked: product DLL and separate LayerManagerSafeFixture compile with cached restore assets; 158 related tests pass; full build blocked by sandbox SDK/NuGet access, full suite has one LocalAppData logger failure; graphify update blocked by native import denial.
Drawing: Claude to run tools/drawing-test.ps1 on TEST DRAWING with tests/drawing/layer-manager-safe.scr, -TimeoutSeconds 1200 -Expect LAYER-SAFE-PASS -Reject LAYER-SAFE-FAIL,Unhandled,failed:,"Unknown command"; fixture build/run details and two-question self-review in tests/drawing/LayerManagerSafeFixture/README.md.
Not checked: real drawing test, native crash resolution, window refresh/rebind/redraw/UNDO, actual before/after timings; no live Civil 3D session used.
