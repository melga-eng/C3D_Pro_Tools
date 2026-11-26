Branch feature/split-gap-insertion.
Changed: split gap can be measured insertion point to insertion point (new choice beside the gap in Profile View Tools and Pro Run; `splitGapFromInsertion` in settings); placement math moved to ProfileViewMath.SplitOrigins (unit tested); the split report lists each part's insertion point and step; an insertion gap smaller than a view is reported as overlap.
Checked: 1313 unit tests; `pv-split-gap.scr` with `pv-split-gap-insertion.json` / `-edge.json` on TEST DRAWING copy: 13 parts, insertion steps all 100 m; edge mode 90-120 m (unchanged behaviour).
Not done: windows not clicked through; overlap warning not hit on a drawing (unit test only). Seen, not changed: parts' X steps right by the part length in both modes (pre-existing).
