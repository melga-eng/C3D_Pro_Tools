Branch: feature/sets-edit-files (Claude), merged to main.
Changed: Search sets tab reads NWC Organizer's whole-model-file sets (LcOaPartitionFilename, one OR group per file) as "Model file" with editable file names; kept names keep every exact original value, new names match "\name"; live count and Save use MatrixEngine.SearchFor.
Checked: clash-matrix-test -NwfName KSIA-All-Areas-Clash-Matrix_20261128-B.nwf -Operation editfileset -ReadOriginalModels: all 7 checks pass (460203 removed from Central MV, 460204 value unchanged, Guid kept, 16 tests ran, 51 clashes); unit tests for FileSetText / FileSetValues.
Review: Codex, one finding (same-named files in two folders: only one kept) fixed and tested.
Not checked: the tab clicked by the user.
