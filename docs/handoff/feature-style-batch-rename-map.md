Branch: feature/style-batch-rename-map (built by Codex until its usage limit; Claude finished, tested and merged).
Changed: Batch window has its own rename fields (RenameRuleEditor, shared with the Rename tab rule) and a Make mapping... button (StyleBatchMapping reads the ticked drawings without opening them, lists non-standard styles, opens the mapping window); hint under the Mapping row.
Checked: tests/drawing/style-batch.scr on copies of IFC Tile 105 N4, REF_BLOCK, AF...000004, TEST DRAWING: PASS (597 s): rename counts and mapping merge reopened in every drawing, no Civil 3D object lost its style; earlier checks unchanged.
Not checked: the window itself (layout, clicks, the live example); Make mapping with a real KSIA template.
Review: Claude's own (Codex unavailable): no findings.
