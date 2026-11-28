Branch: feature/clash-run-areas (Claude), merged to main.
Changed: Run Clash Tests area tick boxes (TestNames.AreaOf: trailing [North]/[Central]/[South], letters only so [CLR 300mm] is not an area); shown only with more than one area; remembered; set-up link refuses NWC Organizer NWFs; runtests Areas filter; clash-matrix-test -Areas, -ReadOriginalModels.
Checked: clash-matrix-test -NwfName KSIA-All-Areas-Clash-Matrix_20261128.nwf -Operation runtests -Networks '04 ICT' -Areas Central -ReadOriginalModels: 15 tests, 523 clashes, 0 errors; original NWF unchanged; unit tests for AreaOf/AreasInOrder.
Found: NWC Organizer sets search full model paths, so they find nothing once the project folder moves (noted in its README).
Not checked: the area row in the live window. Review: Claude's own (Codex out of usage): two tick-refresh bugs found and fixed.
