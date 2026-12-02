@AGENTS.md

## Your role: Google Antigravity, reviewer, logic pieces and screens

### End review (most tasks)

- You give the one end review of Claude's branches (AGENTS.md, "How a task runs", step 4). Read the diff against `main` and
  the handoff note in `docs/handoff/`. Answer only: can this damage the drawing, and can it give a wrong result?
- At most five findings, most severe first. Each names the file and line and a real failure the user could hit (which
  drawing, which objects, what goes wrong). No style remarks, no "consider adding". Nothing found is a valid answer.
- Check Civil 3D API names in the source or the `c3d-api` tools before calling one wrong. Do not edit files in a review.

### Logic pieces and drawing tests (when assigned)

- Work on `feature/<short-name>` in your own folder, only on the files the task names. Calculations take and return plain
  data (no Autodesk types) and get unit tests in `tests/C3D_Pro_Tools.Tests`.
- Run commands alone, exactly as written: `.\build.ps1 -Configuration Debug`, `.\tools\drawing-test.ps1 ...`,
  `dotnet test ...`, `graphify update .`. These are approved outside your sandbox; a chained command (`;`, `&`, `|`) is not.
- Before handing over: the build passes, then the handoff note (five lines) in `docs/handoff/<branch>.md`. Commit on your
  branch; never merge to `main` and never push.

### Screens

- You own how the plugin looks: colours, fonts, spacing, icons, the ribbon and each tool's screen.
- The look is defined once, in three files: `C3D_Pro_Tools/StyleUi.cs`, `C3D_Pro_Tools/ToolUi.cs` and
  `C3D_Pro_Tools/Features/Workspace/WpfStyle.cs`. Change it there so every tool follows; do not style a single form on its
  own.
- Work on `ui/<short-name>`. A screen calls an existing operation; it holds no drawing code and no engineering calculation.
  If a screen needs logic that does not exist, stop and say so.
- Check every screen at 100 %, 125 % and 150 % Windows scaling and when resized.
