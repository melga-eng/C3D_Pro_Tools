Branch: feature/style-batch (built by Codex, reviewed and drawing-tested by Claude), merged to main.
Changed: batch Style Manager runs without a window (C3DPROSTYLEBATCH + settings JSON, relative paths from the drawing's folder); window remembers settings and adds folders; every Civil 3D style reference checked before save; template styles kept on purge; staged save + .bak.
Checked: tests/drawing/style-batch.scr (StyleBatchFixture) on copies of IFC Tile 105 N4, REF_BLOCK, AF...000004, TEST DRAWING: PASS (366 s, run d9b64d7a); read-only and locked files skipped; originals unchanged; 1,343 unit tests.
Not checked: the Batch window clicked through by the user; batch with rename or mapping on real drawings (mapping only on a seeded case).
Build the fixture before the test: dotnet build tests\drawing\StyleBatchFixture\StyleBatchFixture.csproj -c Debug.
