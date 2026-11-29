# Straighten routes drawing fixture

Test only, never packaged. It finds a real route A - B - C in the drawing copy (B with exactly two ducts; straight ducts with plain
joints), draws an alignment through the manholes and joints, moves A and B as a user would, then runs the product's
`StraightenOperation` (what `C3DPROSTRAIGHTEN` runs after its prompts) and checks the committed drawing: every duct end on the
line, Z unchanged, connections and joints kept, ends at manholes at their old distance from the centre, the alignment's vertices
and start station, UNDO, alignments off, and A and C chosen alone (B moves onto the line). The script ends with the real command's
prompts (Names, Alignments, Report).

```powershell
.\build.ps1 -Configuration Debug
dotnet build .\tests\drawing\StraightenFixture\StraightenFixture.csproj -c Debug
.\tools\drawing-test.ps1 -Drawing "C:\Users\melga\Desktop\temp\Test.dwg" -Script tests\drawing\straighten.scr -Expect "STRAIGHTEN-PASS1","STRAIGHTEN-UNDO-PASS","STRAIGHTEN-NOALIGN-PASS","STRAIGHTEN-PASS2","already straight","alignments left as they are" -Reject "STRAIGHTEN-FAIL","Unhandled","Unknown command"
```
