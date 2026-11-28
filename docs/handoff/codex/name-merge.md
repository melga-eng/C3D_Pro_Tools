Branch: codex/name-merge at eddfe8c; no commit or merge.
Added NameMergeRulesTests.cs and one linked Compile Include; production sources unchanged.
Checked: NameMerge 22 passed, 1 BUG skip (cached restore / SDK properties); build.ps1 Debug passed, full suite 1201 passed, 1 skipped.
Review 1393c8e..eddfe8c: NameMerge.cs:89 different line geometry hashes equally; :115 omits dimension unit suffixes; :105 omits complex linetype offsets, allowing destructive merges.
Not done: drawing validation (name-merge.scr on TEST DRAWING.dwg copy stopped reading SheetManager settings); graphify update failed loading its native DLL; BUG skip: Valve-531101 returns KSIA_XREF_531101, expected null.
