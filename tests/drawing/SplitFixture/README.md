# Split pipe drawing fixture

Test only, never packaged. SETUP picks real pipes in the drawing copy: a straight duct with no part family, a straight pipe with a
family, a curved pipe (each in a network with structures), a family-less duct split with structures at the split points (a parts list structure) and a family-less pipe in a network with no structure. APPLY splits each
in three through `SplitCommand.SplitAt` (what `C3DPROSPLIT` runs after its prompts); VERIFY checks the committed drawing (end to end
on the old line, joints exactly at the picks, size/style/layer, connections, nothing else in the network moved or disconnected);
the no-structure pipe must be refused. Then UNDO is checked, and the real command runs with typed answers (Handle, a point).
The handle and point in `split.scr` are for TEST DRAWING.dwg (SETUP prints them as SPLIT-COMMAND-PIPE).

```powershell
.\build.ps1 -Configuration Debug
dotnet build .\tests\drawing\SplitFixture\SplitFixture.csproj -c Debug
.\tools\drawing-test.ps1 -Drawing "C:\Users\melga\Desktop\temp\TEST DRAWING.dwg" -Script tests\drawing\split.scr -Expect "SPLIT-VERIFY-no-family-PASS","SPLIT-VERIFY-family-PASS","SPLIT-VERIFY-curved-PASS","SPLIT-VERIFY-with-structures-PASS","SPLIT-REFUSED-PASS","SPLIT-UNDO-PASS","SPLIT-COMMAND-PASS","IC-PIP-TDB-NCRD-139 (63.12 m)" -Reject "SPLIT-FAIL","Unhandled","Unknown command"
```
