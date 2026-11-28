Branch: feature/profile-manage (built by Codex; Claude ran the drawing tests, fixed crashes, merged).
Changed: Profile Manager lists every profile; inline rename/description, batch rename, style/label set/layer, layout + surface copy (verified or refused), delete with uses listed, search and filters.
Checked: tests/drawing/profile-manager.scr (ProfileManagerFixture) on a TEST DRAWING copy: PASS 2026-11-28 (rename, pattern, clash/occupied/invalid skips, swap, style/labels/layer, description, layout copy with symmetric/asymmetric/circular curves, surface copy, delete, two undo steps).
Fixed on the way: DataSourceId throws on layout profiles; SetUndoMark crashes .NET in accoreconsole (removed, one transaction = one undo); StaggerLabel throws on line labels; label range needs from-feature off; surface copy clamped to the alignment.
Not checked: the window itself (layout at 1100x760, clicks); data-reference profiles read-only (TEST DRAWING has none).
