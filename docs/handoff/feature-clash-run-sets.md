Branch feature/clash-run-sets.
Changed: Run Clash Tests gets a missing-models warning (ModelFiles.IsModelFile/Missing, MatrixEngine.MissingModels/AppendModels, "Append them", a question before a run while any are missing) and a Search sets tab (MatrixEngine.ReadSets/EditSets: text, items and models found, edit + live count + Save as one undo step); set-up now adds only (Apply addOnly).
Checked: 1327 unit tests (10 new); `tools/clash-matrix-test.ps1 -Operation runwindow` on project copies (02 LV, 03 Fence Light with a planted un-appended model): warning, append, sets page, LV set edit saved, runs.
Review: 4 findings fixed (a set is editable only when rebuilding gives the identical search, ValueEquals; Sets table tied to its model; missing check by folder + name). Rerun 06 MET: all 32 sets editable, edit saved.
Not done: not clicked by the user; sets made by hand in Find Items show read-only.
