Branch: feature/style-batch; uncommitted working tree, Claude commits.
Changed: purge keeps template-standard keys and reports their count; informational purge/import skips stay notes, real skips remain problems; fixture verifies imported standard survives purge.
Checked: product build + 1,343 unit tests and separate fixture build; result classification regressions, self-review and diff check; graphify update failed (_binding access denied).
Drawing test: Claude's 58e69af6 run passed on all four copies including TEST DRAWING (473 s); these two review corrections await rerun. Rebuild main product AND fixture after transferring changes.
Not done: native drawing rerun of review corrections or host UI check; no commit. Exact build/run instructions in docs/testing/style-batch.md.
