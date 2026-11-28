Branch: feature/revcloud-layer (+ feature/layer-manager-safe by Codex, feature/sheet-columns), merged to main 2026-11-28.
Changed: Layer Manager never deletes a layer a Civil 3D style uses (CivilStyleLayers; "no such part" errors ignored), one purge per batch, faster refresh; revision clouds on layer 0 are their own row (RevisionClouds shape check) to the template's clouds layer; Sheet Manager title block columns movable, paste follows shown order.
Checked: layer-manager-safe.scr on TEST DRAWING copy (273 protected, 343 deleted, Report 9 s / delete 15 s, was ~500 s); layer-revcloud.scr on IFC Tile 105 copy; 1,394 unit tests.
Review: cross-review (Claude on Codex's half: 2 reader faults fixed; Codex on Claude's half: paste order and circle-as-cloud fixed, then no findings).
Not checked: the Layer Manager and Sheet Manager windows by the user; the user's 11:21 crash was not reproduced headless.
