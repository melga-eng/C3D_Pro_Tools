Branch feature/clash-grouper-search (merged to main 2026-11-26).
Changed: Clash Grouper window: search box over the clash tests (words, -exclude, * wildcard; ClashGrouping.TestMatches), "Only tests with clashes", ticks kept per test id while filtering, a shown/ticked count; cards no longer overflow (one-column layouts sized to the card, non-wrapping rows, min height 740).
Checked: 1309 unit tests (10 new for the search); window rendered off Navisworks at 900 and 1100 wide with the user's test names. Codex end review: 1 finding (same-name tests ticked together) fixed by ticking per test Guid.
Not done: not run inside Navisworks. Leftover test plugin C:\ProgramData\Autodesk\Navisworks Manage 2026\Plugins\C3DProGrouperTest (old window + Clash Dump) must be deleted with Navisworks closed.
