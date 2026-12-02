# Roadmap

Goal: as many tools as possible working and worth using, as fast as possible. The code exists; the work is to prove each tool
on real drawings, fix what fails, cut the steps, and give everything one new look. Replaces `redesign-roadmap.md`.

**No new tools until release 4 is out.** New ideas go to "Later" at the bottom.

## How a tool gets released

For each tool, in this order, and nothing more:

1. **Run without the form.** The tool's operation runs from a settings file (this is also the preset you reuse later).
2. **Drawing test.** It runs in the background on a copy of a project drawing and its result is checked.
3. **Fix what the test shows.** Wrong results, errors, crashes.
4. **Cut the steps.** Last settings remembered, presets, select first, sensible defaults from `C3DPro.project.json`.
5. **You try it once** with the dev build, on your work. Your yes makes it Released.

A release is a new installer with every tool that reached step 5. You get one about every two working days and use whatever
is in it, even while the rest is still being fixed.

## Releases

Days are working days and are targets: what the drawing tests find decides the real pace.

| Release | Days | Tools | Accepted when |
|---|---|---|---|
| **0. Foundation** | 1–2 | Background test bench (done), new agent rules (done), product map (done), new visual design chosen (Direction 2, Drafting Vellum, 2026-11-11) | You picked a design; a test runs without you |
| **1. Profile views** (C3DPROPV: your yes on sheet 434132 and the pavement labels, 2026-11-12; Split step built from your 124-1 example, 2026-11-12: same stations, levels differ by 1 m; profile labels still to be arranged, release 3) | 3–4 | Profile Manager, TOP Fit, Match, Split, Profile DIMs, and one run that chains them for selected alignments | Tile 124 profile sheet 434132 matches your submitted PDF |
| **2. Networks** (C3DPRONET: Repair, Rims, Fit, Duplicates released 2026-11-12, your yes; Cover check with pavement zones, taxiway edge band 16.5 m excepted and max cover 6 m, 2026-11-12: 1 type B duct left under taxiway. Split, Swap, Networks from Feature Lines and Cover Designer ship as they are in their forms, your call) | 5–6 | Network Editor (split, merge, swap, fit, conduits, rim to surface), Organizer, Repair, Networks from Feature Lines, Cover Designer | Each passes on the ICT network copy with your rules (cover 0.60, dry/dry 0.30, slope 7 %) |
| **3. Labels** (released 2026-11-14 for use: C3DPROLBL Report / Add / Arrange / Reset and Annotation Studio Arrange place labels by pattern, measured as the sheet shows them. 102054 drawing copy: 31 of 33 placed, plot close to the submitted sheet; 2 junction labels left for hand placement. Rename (C3DPROLBL reName, Annotation Studio templates, all or nothing) and profile label rules (C3DPROLBL Add) added 2026-11-14: tile 124 copy 128 renamed, re-run 0; profile rules on 434132 found 45 labels already by hand, added 4 (short pipes without a name label), re-run 0. C3D Pro Run window and settings saved in each drawing (no file beside it), 2026-11-14, your request. Not yet tried by the user) | 7–8 | Add labels, Arrange, Reset, Rename | A tile 124 plan sheet: no overlaps, every label inside its viewport |
| **4. Sheets and standards** (released 2026-11-17: CAD Sheets (your yes after your run), Build Sheets with the Workspace Palette, Sheet Manager, Label Style Values, Style Manager and Navisworks Importer (closed by you), Drawing Cleaner (fixed after your run: a saved drawing is copied exactly; tile 124 copy passes). Not yet tried by you: the new Drawing Cleaner and the palette sheet names) | 9–10 | Sheet Manager, Build Sheets with the palette, CAD sheet export, Style tools, Drawing Cleaner, Navisworks Importer | Tile 124 sheets built in one run; cleaned copy opens correctly |

## Who works on what, in parallel

| | Claude | Codex | Antigravity |
|---|---|---|---|
| Release 0 | Foundation, form-free entry points for release 1 | Drawing tests for release 2 tools (so problems are known early) | Three design directions, then the chosen one in the shared style files |
| Release 1 | Profile tools | End review of release 1; drawing tests for release 3 | New look on the profile screens; ribbon regrouped |
| Release 2 | Network tools | End review; drawing tests for release 4 | New look on network screens |
| Release 3 | Label tools | End review | New look on label screens |
| Release 4 | Sheets, standards | End review | Palette |

## New visual design

The current look is generic (default blue on white, Segoe UI). The new one is defined once in `StyleUi.cs`, `ToolUi.cs` and
`WpfStyle.cs`, which 28 screens already use, so one change restyles the whole plugin. Layout problems of single forms
(too many steps, cramped fields) are fixed tool by tool in that tool's release.

## Test drawings

| Drawing | Used for |
|---|---|
| `C:\Users\melga\Desktop\temp\Test.dwg` (1 network, 93 pipes, 35 structures) | Fast network tests |
| `C:\Users\melga\Desktop\temp\TEST DRAWING.dwg` (ICT, tile 124) | Profile, label and sheet tests |

Tests always run on copies.

## Now (your order, 2026-12-02)

1. **Style Names** (your request 2026-12-02, styles only; batch Drawing Standards not needed): prefixes found and ticked by you,
   your prefix, one style per name (the more used one kept), merge or suffix when looks differ, one drawing or many (copies).
   **Built** on `feature/style-names`: drawing tests pass (single and batch); needs the end review and your try.
2. **Split pipe**: fix the failures and make it a command (pick the pipe, pick the split points). **Built** on `feature/split-pipe`
   (2026-12-02): `C3DPROSPLIT` and a ribbon button; ducts with no family, curved pipes and the moving neighbour pipe fixed; drawing test
   passes on a TEST DRAWING copy. Needs the end review and your try.
3. **Property Sets**: the window (Files / Rules / Construction IDs / Check) already runs every typed option through the same
   tested operations; re-checked 2026-12-02 on the current MV 460203 copy (`psets-mv.scr`: 132 parts filled, IDs written, Check 0).
   IFC export skipped (your call 2026-12-02: the background Civil 3D has no IFC export). Needs your try of the window.

Sheet Manager (your reports 2026-12-02): key map hatch over only part of the tile fixed (merged); sheet part from what its viewport
covers most and match lines from the parts beside it (`feature/sheet-part-from-view`, drawing test passes on the AGL 048499 copy).

NWC Organizer: in use, you report what shows up. Public release 1.1 (tasks 2 to 6) on hold until the tool's direction is
clearer. Team (2026-12-02): Antigravity takes the end reviews and builds/tests on its own; Codex until its subscription ends
(about 2026-12-06); Copilot CLI for small second opinions.

## After release 4 (2026-11-17)

- Straighten routes (your request 2026-11-29): command `C3DPROSTRAIGHTEN`, select the manholes; ducts between them straight in plan (Z kept), structures between moved onto the line, alignments straightened (optional). Merged 2026-11-29; drawing test passes on a Test.dwg copy; Codex review (5 findings) fixed; needs your try.

- Latest / IFC models (Navisworks, your request 2026-11-30): proposed utilities come as FCC (shop drawings, latest) and JCB (IFC). Per area, an FCC model replaces the JCB model with the same document number; JCB fills only areas without FCC and is hidden when FCC replaces it everywhere. NWC Organizer adds `[IFC]` copies of the tests whose models differ; Run Clash Tests gets a Latest / IFC choice (IFC uses FCC where no JCB exists). Branches `feature/clash-ifc-models` (here and in NwcOrganizer). **In progress.**

- NWC Organizer rebuilt from scratch (your decision 2026-11-30: the old one is unclear, Codex's work dropped). Its jobs:
  organize the NWCs, keep them up to date, follow the clash matrix, customize NWFs and tests, show that every test ran and
  nothing is missed. Design (your yes 2026-12-01): https://claude.ai/artifact/BP1ME75U8enmef6veKWEM3. **Building** on
  `feature/nwc-organizer` (C3DProTools.Organizer + C3DProTools.NavisOrganizer): one window, 1 Update models, 2 Check,
  3 Build NWF (saved setups, models and tests per setup), 4 Results; All models, Tests, Clash matrix editor, Settings.
  Your old decisions are taken over on first start. On a copy of the clash folder: reading inside the models makes 726 of
  the matrix's 749 tests (the old NWF had 473; existing utilities, enabling works and pavement are now found inside their
  combined models); only MET Systems JCB (23 tests) has no model.

- Split pipe (your report 2026-11-30): fails sometimes, you suspect pipes whose part list is not in the drawing. And you want it as
  a command: run it, pick the pipe, pick the split points, done. Built 2026-12-02 (see Now, item 2).

- Missing tests in NWC Organizer NWFs (found 2026-11-30, before the model check): 252 of 725 tests per build are skipped because NWC Organizer only puts whole model files in tests, matched by file name. Existing utilities (wet, dry, fuel, unknown), enabling works, pavement and MET Systems JCB sit inside combined models (Enabling Works As-Built.nwd, GEO 000066.nwd) or are not in the NWF, so nothing is clashed against them. Fixed by the NWC Organizer rebuild (2026-12-01): sets search inside the models (source file), so on the copy 726 of 749 tests are made; only MET Systems JCB (no model) is missing.

- Model check (Navisworks, your request 2026-11-30, next after Latest / IFC): Run Clash Tests "Check a model…": browse to any file (also outside the project folders) or pick a model in the NWF; it is clashed against everything else in the NWF (hard + 300 mm clearance, one test per network / utility) in a "Model check" folder, kept until "Remove check". Built 2026-11-30 (Check models… in Run Clash Tests): your 010001 model checked like 07 AGL Primary on the real-model NWF copy, 45 tests, 467 clashes, removed again; needs your try.

- Clash Matrix (Navisworks, your request 2026-11-26): handoff R1–R6 implemented in the existing C3D Pro tab. Editable Excel matrix (32 sets / 162 tests), updates preserving review data, inspected Scan & Sync, model-name matching, health and run history/Excel report. Your clarification: no live replacement needed; Sync saves/backups/closes NWF, archives/replaces exports, then reopens. 300 mm provisional; original network-level flexibility rules retained. Branch `feature/clash-matrix`; **dev built, needs your try**. Debug build/MSIs and 1,209 unit tests pass. Native core, targeted Sync/window and edit-case checks pass on copies of `KSIA-Central Dry Networks-Clash Matrix.nwf`: ICT 27, MV hard/A 5, reviewed statuses/comments/groups retained across edits and save/reopen. Details/evidence: `docs/testing/clash-matrix-2026-11-26.md`. No production installation or live-session tests.

- Navisworks Importer: pressure pipes import as pipes, Import as Pipe sticks (your report). Merged.
- Rebuild Network (window `RebuildNetwork`, command line `C3DPROREBUILD`): dead data-shortcut networks rebuilt as ordinary ones (your request). Window, parts scope and pick added; works on your 000004 drawing (2026-11-17).
- New size: Method A no longer crashes; the reason is named (a drawing on the US Imperial catalog cannot make metric sizes).

- Network Layers (Uniclass / KSIA layers, your request 2026-11-18): stages 1 and 2 merged (ICT, then every network with KSIA template suggestions); needs your try. Stage 3, Drawing Standards (the other KSIA CAD rules), merged 2026-11-18; needs your try.

- Surface from Solids (your request 2026-11-18): TIN from the top or bottom of 3D solids and meshes. Merged; needs your try.

- Clash Grouper (Navisworks, your request 2026-11-20): groups by status, connected main-side elements (1 m) and span (25 m); Send to Civil 3D imports the other side's items with a revision cloud per area. Merged 2026-11-22; needs your try of the duct-into-manhole fix and Send.

- TOP profile and encasement (your request 2026-11-22): follow the encasement with a vertical step at each end of a run, or the cable inside it (a setting). Merged 2026-11-22; needs your try.

- Property Sets (your request 2026-11-25): KSIADC property sets imported, attached and filled from the BOQ, programme, Uniclass tables and plot boundary; Construction IDs by programme segment on chosen parts. Command line passes on the MV 460203 copy; window and IFC check next.

## Public release 1 (started 2026-11-19)

First package for people outside the project, shared on LinkedIn: **Navisworks Import, Surface from Solids, Rebuild Network**.
Civil 3D 2026.2.2 and later (.NET 10), metric only. Download link on a free host that counts downloads; feedback by Google Form.

| # | Task | State |
|---|---|---|
| 1 | Navisworks Import: destination (Auto into matching drawing networks, one chosen network, or new), parts already drawn left out, connect to existing structures, sizes into that network's parts list | **Merged** 2026-11-19; drawing test passes; Codex review (5 findings) fixed; waiting for your try in the window |
| 2 | Navisworks Import: styles (keep default / one for all pipes and one for all structures / per part) | To do |
| 3 | Navisworks Import: solids made interactive (import as surface, layer per Navisworks layer) | To do |
| 4 | Surface from Solids: a small window (side, name, style from a list, remembered) | To do |
| 5 | Rebuild Network: report as a table per network, shorter text | To do |
| 6 | One look for the three windows (Antigravity designs, Claude wires) | To do |
| 7 | Public build: same code, own installer (`C3DProInstaller.Public`, v1.0.0), ribbon with the three tools, Send Feedback / About, Method B never used; the two installers refuse each other | **Merged** 2026-11-21; public DLL passes the three drawing tests; MSIs not yet installed by anyone |
| 8 | Google Form for feedback; its link goes into `Edition.FeedbackUrl` | **Done** 2026-11-21; form made with `docs/public/create-feedback-form.gs`, link in Send Feedback; both MSIs rebuilt |

Tasks 2 to 6 come after the 1.0 release, as 1.1.

## Later (not before release 4)

- NEXT after the Layer Manager / names work (your priority 2026-11-26): batch runs across drawings: Style Manager first, then Clean Up and Drawing Standards.
- Drawing doctor (2026-11-26): what makes a drawing slow to open or work in, dead objects inside it, what causes problems; deeper than PURGE / AUDIT.

- Annotation layers by kind (2026-11-25, when it shows up in use): revision clouds to Z-Zz_10_70_20-A-CloudsAndNotationsN2, MText to Z-Zz_20_10_90-T-GenText, notes to Z-Zz_20_10_55-T-GenNote (dimensions already checked); leaders / MLeaders: text layer or the utility's annotation layer, to decide. Plain AutoCAD geometry rule left as is (Layer Manager suggestions).

- C3D object naming check (client guideline draft §3, EIR §9.6, e.g. INF-ALI-PRO-...): from the Infrastructure Modelling Construction Guideline draft, 2026-11-25.

- Crossings engine and model health checks
- Issues list
- Other networks' rule sets (MV, LV, fence lighting, navaids, MET)
- Quantities

Ideas from civil3dfactory (github.com/hellojessieluo-svg/civil3dfactory, Apache-2.0; read 2026-11-22, none of its code run):

1. **Drawing tests check numbers, not log text.** Each `C3DPRO*` run writes a small JSON report (per item: ok / changed /
   failed, with counts), rewritten after each step so a crash still leaves it. `drawing-test.ps1` checks values in it
   (rims set = 48, re-run finds 0) instead of `-Expect` text.
2. **Network issues check** (the Issues list above). Read-only, one list of `{level, code, object, message}`: pipe ends
   not connected, rim off the surface, cover below the project rule, network without a parts list, reference surface
   missing (guarded read), dead data-shortcut networks, parts on the wrong layer.
3. **Generated window for no-window commands.** Built from the tool's settings object: dropdowns of the drawing's own
   names, units, last values remembered. For small tools first (public release task 4, Surface from Solids window);
   polished tools keep their designed windows.
4. **Command list with help.** One list of the `C3DPRO*` commands, their steps, settings and whether they write the
   drawing; `GUIDE.md` and agent help generated from it.
5. **Smaller extras.** An audit line per drawing test with the DLL version; a resident background Civil 3D that keeps the
   drawing open between steps (only once tests run many steps on big drawings); their `create_plan_frames_from_alignment`,
   `restyle_profile_view_bands` and `set_block_attributes` as references when we need them.


- ICT and MV as templates (your request 2026-11-23): Rename name-pattern presets (ICT, MV) and numbering per name / across the network / per sheet, MV type codes T1-T4 and ALMH/VLMH; cover check with any duct types and ICT/MV presets; Split view From - To (one part, long view kept). Merged 2026-11-23; needs your try.

- Drawing Standards > Layer names (your request 2026-11-23): each non-KSIA layer and the objects on layer 0 / Defpoints to a KSIA layer; frozen-in-viewport layers and block contents left; choices remembered. TEST DRAWING copy: 69 objects moved, a layer merged, one renamed, a frozen layer skipped. Merged; needs your try.

- Drawing Standards (your rules 2026-11-24): Civil 3D objects on the base layer of their kind from the drawing's own object-layer settings (one layer per kind; settings to no suffix); KSIA_ prefix for blocks and styles; bound xref layers to XREF_[layer]; revision N# for IFC, C# for SDR; north arrow and scale bar per sheet (CRS). TEST DRAWING copy: 3,454 objects moved; IFC 462124 copy: 280 names renamed. Merged; needs your try.
