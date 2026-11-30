Branch: fix/clash-grouper-speed, merged to main.
Changed: Clash Grouper froze on thousands of clashes (your report 2026-11-30). Grouping keeps only clash pairs within the span in a queue (same groups as before, checked against the old method on random sets); element connection sorted by X; nearby pieces found through a grid; Navisworks progress bar with Cancel (test left as it was), window disabled while grouping.
Checked: clash-matrix-test -Operation group, AGL Primary North IFC on the real-model NWF copy: 18,531 clashes grouped in 3 s (1,371 groups), 2,027 in 0.7 s; unit tests (old vs new on 5 random sets, 18,531 synthetic clashes, cancel, connected sets).
Not checked: the window in your own Navisworks session; the Cancel button pressed by hand.
