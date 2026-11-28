# Batch Clean Up drawing test

Run from Claude's `C3D_Pro_Tools` checkout after bringing in the engine changes and building the product:

```powershell
dotnet build tests/drawing/CleanBatchFixture/CleanBatchFixture.csproj -c Debug
.\tools\drawing-test.ps1 -Drawing 'C:\Users\melga\Desktop\temp\IFC Tile 105 N4.dwg' -Script tests/drawing/clean-batch.scr -Settings tests/drawing/clean-batch.json -Expect CLEAN-BATCH-PASS -Reject 'CLEAN-BATCH-FAIL','Unhandled','Unknown command' -TimeoutSeconds 1200 -KeepResult
```

The script deliberately NETLOADs the test DLL from Claude's checkout. It is never compiled into the product DLL. The
manifest names four real project drawings, with TEST DRAWING last; Prepare copies all four into the isolated runner folder
and records SHA-256 hashes for both the originals and copies. Only these disposable copies enter the batch.

The actual registered C3DPROCLEANBATCH command reads `clean-batch\batch.json` relative to the runner drawing. Verify reads
its RunReport file, checks exactly one result per input and confirms open, read-only and exclusively locked inputs were
skipped. The next drawings must still succeed. Every saved copy is reopened to check bytes, sheets, zero model-space CAD
geometry, and unchanged gravity and pressure network/part counts. An independent unsaved cleanup replay checks Deleted,
Purged and NotDeleted against the command report and surviving model handles against the reopened output. All original
and input-copy hashes must remain unchanged. Corrupt input and an exclusively locked existing output check failure
continuation, zero saved-change counts, restoration of WorkingDatabase, staging cleanup, and preservation of prior output.
A stop-before-start check confirms no results are produced. Results are retained as `clean-batch/results.json`.

Pass marker: `CLEAN-BATCH-PASS`. Failure marker: `CLEAN-BATCH-FAIL: <reason>`. The explicit Reject list permits the deliberate
failed-input regression while still rejecting the fixture's failure marker.

Codex verification: full Debug build and 1,408 unit tests passed (14 new batch cases). The fixture was compiled using the
installed SDK's Roslyn compiler against .NET 10 and Autodesk 2026 reference assemblies; its normal MSBuild attempt was
blocked by sandbox access to AppData SDK/NuGet configuration. No drawing test was run by Codex. The graphify update was
attempted but failed loading its native `_binding` module with access denied; this checkout has no graph.json to query.

Self-review, the two project questions:

- Can this damage the drawing? No remaining issue found in source review: inputs are opened only for reading, every target
  is checked against every source, saving uses a closed staging DWG, and WorkingDatabase restoration is in finally. Runtime
  proof remains the source-hash and failed-promotion drawing checks above.
- Can it give a wrong result? No remaining issue found in source review: options map through the actual pure helper,
  unknown enum names are refused, counters are populated only after promotion, and the command class is registered. The
  actual Civil 3D cleanup, reopened counts and skip behavior remain unverified until Claude runs this fixture.
