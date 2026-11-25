using System.IO;
using C3DProTools.Features.PropertySets;

namespace C3DProTools.Tests;

public class PsetLogicTests
{
    private const string Project = @"D:\Pinnacle Working Files\_General Files\00-KSIA Project Document\";
    private const string BoqPath = Project + @"BOQ\AF00020136002D-C00002-JCB-ZZ-BOQ-ZZ-000103-N3.xlsx";
    private const string ProgrammePath = Project + "Approved Baseline BL3.01.xlsx";
    private const string UniFolder = Project + @"UNICLASS-All_2026-10\";
    private const string Segment = "Construction > North > Landside > Phase 2 & 3 > MV Network > Along Txwy. L - 0300 to 0600";
    private const string EngineeringWbs = "Engineering > Engineering Center Airside > Engineering Shopdrawing Submission > NCR - ELECTRICAL > NCR - AIRFIELD UTILITIES (DRY)";

    // Missing project files deliberately return early, as allowed by the request; synthetic tests still run in CI.
    private static List<BoqItem> ProjectBoq() =>
        PsetLogic.ParseBoq(XlsxReader.Read(BoqPath).Single(s => s.sheet == "Part 6").rows);

    private static List<string[]> ProgrammeRows() => XlsxReader.Read(ProgrammePath).SelectMany(s => s.rows).ToList();

    // ParseProgramme documents ID/name as its first two cells. This explicitly aligned fixture lets downstream tests
    // run independently of the original workbook's leading blank column (covered separately below).
    private static List<Activity> AlignedProgramme()
    {
        var rows = ProgrammeRows();
        int column = rows.Select(r => Array.FindIndex(r, c => c?.Trim() == "Activity ID")).First(i => i >= 0);
        return PsetLogic.ParseProgramme(rows.Select(r => r.Skip(column).ToArray()));
    }

    private static BoqItem Item(string number, string text = "MV duct bank", string cesmm = "K545.1", string unit = "m") =>
        new() { Item = number, Description = text, Cesmm = cesmm, Unit = unit };

    private static void ItemNumbers(IEnumerable<BoqItem> actual, params string[] expected) =>
        Assert.Equal(expected.OrderBy(x => x), actual.Select(x => x.Item).OrderBy(x => x));

    private static void ActivityIds(IEnumerable<Activity> actual, params int[] suffixes) =>
        Assert.Equal(suffixes.OrderBy(x => x).Select(x => $"CR3.C.MV.P23.N.L.{x}"), actual.Select(x => x.Id).OrderBy(x => x));

    [Fact]
    public void Project_BOQ_manhole_keeps_description_CESMM_and_unit()
    {
        if (!File.Exists(BoqPath)) return;
        var item = Assert.Single(ProjectBoq(), b => b.Item == "6.2.13");
        Assert.StartsWith("Type-01(with 5x3 duct bank) - Manhole", item.Description);
        Assert.EndsWith("(For Aircraft Loading)", item.Description);
        Assert.Equal("K13*.1", item.Cesmm);
        Assert.Equal("nr", item.Unit);
    }

    [Theory]
    [InlineData("6.1.01", "K545.1", "Inside")]
    [InlineData("6.1.02", "K545.2", "Outside")]
    [InlineData("6.2.01", "L541.1", "Inside")]
    [InlineData("6.2.02", "L541.2", "Outside")]
    public void Project_BOQ_type_1_duct_and_concrete_twins_keep_the_boundary(string number, string cesmm, string boundary)
    {
        if (!File.Exists(BoqPath)) return;
        var item = Assert.Single(ProjectBoq(), b => b.Item == number);
        Assert.Equal(cesmm, item.Cesmm);
        Assert.Contains(boundary, item.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(boundary == "Inside" ? "NCRD plot boundary" : "Project boundary", item.Description);
        Assert.Contains("15-way", item.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Type 1", item.Description, StringComparison.OrdinalIgnoreCase);
        // The concrete bed/surround section repeats the duct description; its CESMM L541 ref distinguishes it.
        Assert.Contains("taxiway", item.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Project_BOQ_type_1_suggests_duct_and_surround_inside_and_outside()
    {
        if (!File.Exists(BoqPath)) return;
        var result = PsetLogic.SuggestBoq("pipe | MV 5X3 WAY DUCT BANK TYPE-1", ProjectBoq());
        ItemNumbers(result.inside, "6.1.01", "6.2.01");
        ItemNumbers(result.outside, "6.1.02", "6.2.02");
    }

    [Fact]
    public void Project_BOQ_type_2_suggests_its_duct_and_surround()
    {
        if (!File.Exists(BoqPath)) return;
        var result = PsetLogic.SuggestBoq("pipe | MV 5X3 WAY DUCT BANK TYPE-2", ProjectBoq());
        ItemNumbers(result.inside, "6.1.03", "6.2.03");
    }

    [Fact]
    public void Project_BOQ_type_04_suggests_5_way_duct_and_surround_inside_and_outside()
    {
        if (!File.Exists(BoqPath)) return;
        var result = PsetLogic.SuggestBoq("pipe | MV 5X1 WAY DUCT BANK TYPE-04", ProjectBoq());
        ItemNumbers(result.inside, "6.1.06", "6.2.06");
        ItemNumbers(result.outside, "6.1.07", "6.2.07");
    }

    [Theory]
    [InlineData("T1", "6.2.13")]
    [InlineData("T2", "6.2.14")]
    public void Project_BOQ_aircraft_manholes_match_their_type(string type, string number)
    {
        if (!File.Exists(BoqPath)) return;
        var result = PsetLogic.SuggestBoq($"structure | MV AIR CRAFT MANHOLE {type}", ProjectBoq());
        ItemNumbers(result.inside, number);
        ItemNumbers(result.outside, number);
    }

    [Fact]
    public void Project_BOQ_ordinary_parts_never_suggest_provisional_items()
    {
        if (!File.Exists(BoqPath)) return;
        var boq = ProjectBoq();
        Assert.Contains(boq, b => b.Item == "6.1.08");
        Assert.Contains(boq, b => b.Item == "6.2.16");
        foreach (string key in new[] { "pipe | MV 5X3 WAY DUCT BANK TYPE-1", "pipe | MV 5X3 WAY DUCT BANK TYPE-2", "pipe | MV 5X1 WAY DUCT BANK TYPE-04", "structure | MV AIR CRAFT MANHOLE T1", "structure | MV AIR CRAFT MANHOLE T2" })
        {
            var result = PsetLogic.SuggestBoq(key, boq);
            Assert.All(result.inside.Concat(result.outside), b =>
            {
                Assert.DoesNotContain("PROVISIONAL", b.Description.ToUpperInvariant());
                Assert.DoesNotContain(b.Item, new[] { "6.1.08", "6.2.16" });
            });
        }
    }

    [Fact]
    public void ParseBoq_skips_headings_empty_descriptions_and_duplicate_numbers()
    {
        var items = PsetLogic.ParseBoq(new[]
        {
            new[] { "Part 6", "MV works" }, new[] { "6.1", "Heading" },
            new[] { "", " 6.1.01 ", "  MV\n duct  bank ", " K545.1 ", " m " },
            new[] { "6.1.01", "duplicate", "other", "nr" }, new[] { "6.1.02", "" }
        });
        var item = Assert.Single(items);
        Assert.Equal(("6.1.01", "MV duct bank", "K545.1", "m"), (item.Item, item.Description, item.Cesmm, item.Unit));
    }

    [Fact]
    public void Follow_finds_renumbered_item_by_description_and_CESMM()
    {
        var old = Item("6.1.01");
        var moved = Item("7.1.03", " MV\n duct   BANK ");
        var result = PsetLogic.Follow(old, new[] { Item("6.1.01", "Different item"), Item("7.1.02", cesmm: "OTHER"), moved });
        Assert.Same(moved, result.now);
        Assert.Equal("6.1.01 renumbered to 7.1.03", result.change);
    }

    [Fact]
    public void Follow_reports_changed_text_instead_of_reusing_the_number()
    {
        var result = PsetLogic.Follow(Item("6.1.01"), new[] { Item("6.1.01", "LV duct bank") });
        Assert.Null(result.now);
        Assert.Equal("6.1.01 text changed to \"LV duct bank\": check it", result.change);
    }

    [Fact]
    public void Follow_reports_removed_item()
    {
        var result = PsetLogic.Follow(Item("6.1.01"), new[] { Item("6.2.01", "Concrete surround") });
        Assert.Null(result.now);
        Assert.Equal("6.1.01 is not in the new BOQ", result.change);
    }

    [Fact]
    public void Follow_keeps_unchanged_item_and_reports_changed_CESMM()
    {
        var old = Item("6.1.01");
        Assert.Null(PsetLogic.Follow(old, new[] { old }).change);
        var revised = Item("6.1.01", cesmm: "K545.2");
        var result = PsetLogic.Follow(old, new[] { revised });
        Assert.Same(revised, result.now);
        Assert.Equal("6.1.01: CESMM ref K545.1 -> K545.2", result.change);
    }

    [Fact]   // review finding 2026-11-25: the duct item moved, its bed-and-surround twin (same text) took its old number
    public void Follow_does_not_swap_a_duct_item_with_its_surround_twin()
    {
        BoqItem duct = Item("6.1.01", "Type 1 MV duct bank", "K545.1");
        var boq = new List<BoqItem> { Item("6.1.01", "Type 1 MV duct bank", "L541.1"), Item("6.9.01", "Type 1 MV duct bank", "K545.1") };
        (BoqItem now, string change) = PsetLogic.Follow(duct, boq);
        Assert.Equal("6.9.01", now.Item);
        Assert.Contains("renumbered", change);
    }

    [Fact]   // was a BUG skip (Codex, 2026-11-25): the Activity ID column is now found by its heading
    public void Original_programme_workbook_finds_the_Activity_ID_column()
    {
        if (!File.Exists(ProgrammePath)) return;
        Assert.Equal(11308, PsetLogic.ParseProgramme(ProgrammeRows()).Count);
    }

    [Fact]
    public void Aligned_project_programme_has_11308_CR3_activities_and_the_expected_duct_segment()
    {
        if (!File.Exists(ProgrammePath)) return;
        var acts = AlignedProgramme();
        Assert.Equal(11308, acts.Count);
        Assert.All(acts, a => Assert.StartsWith("CR3.", a.Id));
        var activity = Assert.Single(acts, a => a.Id == "CR3.C.MV.P2.N.L.1598");
        Assert.Equal("Excavation of Duct banks - MV Network - Txwy. G - 0450 to 0680", activity.Name);
        Assert.Equal("Construction > North > Landside > Phase 2 > MV Network > Txwy. G - 0450 to 0680 > Duct bank", activity.Wbs);
        Assert.Equal("Construction > North > Landside > Phase 2 > MV Network > Txwy. G - 0450 to 0680", activity.Segment);
        Assert.Equal("Duct bank", activity.Group);
    }

    [Fact]
    public void Project_segment_gives_structures_all_eight_steps_and_pipes_only_shared_finishes()
    {
        if (!File.Exists(ProgrammePath)) return;
        var segment = Assert.Single(PsetLogic.Segments(AlignedProgramme()), s => s.segment == Segment);
        // This segment also contains duct-bank steps 107..111. The requested sample is its manhole/shared steps 112..119.
        var sample = segment.activities.Where(a => Enumerable.Range(112, 8).Any(i => a.Id == $"CR3.C.MV.P23.N.L.{i}")).ToList();
        ActivityIds(sample, 112, 113, 114, 115, 116, 117, 118, 119);
        ActivityIds(segment.activities.Where(a => PsetLogic.TakesByDefault(a, true)), 112, 113, 114, 115, 116, 117, 118, 119);
        ActivityIds(sample.Where(a => PsetLogic.TakesByDefault(a, false)), 117, 119);   // 118 is the manhole cover
    }

    [Fact]
    public void Project_cable_installation_group_is_never_taken_by_pipes_or_structures()
    {
        if (!File.Exists(ProgrammePath)) return;
        var cable = AlignedProgramme().Where(a => a.Group == "Cable Installation").ToList();
        Assert.NotEmpty(cable);
        Assert.All(cable, a =>
        {
            Assert.False(PsetLogic.TakesByDefault(a, true));
            Assert.False(PsetLogic.TakesByDefault(a, false));
        });
    }

    [Theory]
    [InlineData("structure | MV AIR CRAFT MANHOLE T1", "CR3.D.SDS.1686", "Manhole - Aircraft Loading")]
    [InlineData("pipe | MV 5X3 WAY DUCT BANK TYPE-1", "CR3.D.SDS.1678", "Trench")]
    public void Project_engineering_uses_Center_Airside_and_the_correct_kind(string key, string id, string detail)
    {
        if (!File.Exists(ProgrammePath)) return;
        var acts = AlignedProgramme();
        var expected = Assert.Single(acts, a => a.Id == id);
        Assert.Equal(EngineeringWbs, expected.Wbs);
        var result = PsetLogic.SuggestEngineering(key, "Center Airside", acts);
        Assert.True(result != null, $"Area 'Center Airside' returned no activity; actual WBS: {expected.Wbs}");
        Assert.Equal(id, result.Id);
        Assert.Contains(detail, result.Name);
    }

    [Fact]
    public void ParseProgramme_keeps_indentation_and_replaces_sibling_WBS_levels()
    {
        var acts = PsetLogic.ParseProgramme(new[]
        {
            new[] { "Title", "Export" }, new[] { "Activity ID", "Activity Name" },
            new[] { "Project", "100" }, new[] { "  Construction", "90" }, new[] { "    North", "20" },
            new[] { "      Duct bank", "10" }, new[] { "        CR3.1", "Excavation" },
            new[] { "      Manholes", "10" }, new[] { "        CR3.2", "Manhole concrete" },
            new[] { "    South", "20" }, new[] { "      CR3.3", "South work" }
        });
        Assert.Equal(new[] { "CR3.1", "CR3.2", "CR3.3" }, acts.Select(a => a.Id));
        Assert.Equal(new[] { "Construction > North > Duct bank", "Construction > North > Manholes", "Construction > South" }, acts.Select(a => a.Wbs));
    }

    [Theory]
    [InlineData("Duct bank", "Excavation of duct banks", false, true)]
    [InlineData("Duct bank", "Excavation of duct banks", true, false)]
    [InlineData("Manholes", "Excavation of Manholes", true, true)]
    [InlineData("Manholes", "Excavation of Manholes", false, false)]
    [InlineData("Backfill/ Finishes/ Cover Slab", "Cover installation of Manholes", false, false)]   // a duct bank has no cover (2026-11-25)
    [InlineData("Backfill/ Finishes/ Cover Slab", "Cover installation of Manholes", true, true)]
    [InlineData("Backfill/ Finishes/ Cover Slab", "Backfilling of Manholes & duct banks", false, true)]
    [InlineData("Backfill/ Finishes/ Cover Slab", "Backfilling of Manholes & duct banks", true, true)]
    [InlineData("Cable Installation", "Excavation of duct banks", false, false)]
    [InlineData("Cable Installation", "Manhole work", true, false)]
    public void Default_activity_selection_respects_work_group(string group, string name, bool structure, bool expected) =>
        Assert.Equal(expected, PsetLogic.TakesByDefault(new Activity { Id = "CR3.1", Name = name, Wbs = "Construction > Segment > " + group }, structure));

    [Theory]
    [InlineData("Uniclass2015_EF_v1_16.xlsx", "EF_70_30_50", "Medium-voltage electricity distribution")]
    [InlineData("Uniclass2015_Ss_v1_44.xlsx", "Ss_70_30_50_55", "Medium-voltage distribution systems")]
    [InlineData("Uniclass2015_Pr_v1_44.xlsx", "Pr_65_70_11_25", "Duct banks")]
    public void Project_Uniclass_tables_have_the_verified_titles(string file, string code, string title)
    {
        string path = UniFolder + file;
        if (!File.Exists(path)) return;
        var table = PsetLogic.ParseUniclass(XlsxReader.Read(path).SelectMany(s => s.rows));
        Assert.True(table.ContainsKey(code), $"{file} did not parse {code}");
        Assert.Equal(title, table[code]);
        if (code.StartsWith("EF_")) Assert.Equal("EF_70_30_50", PsetLogic.EfFromSs("Ss_70_30_50", table));
    }

    [Fact]
    public void ParseUniclass_uses_the_Title_column_and_ignores_non_codes()
    {
        var table = PsetLogic.ParseUniclass(new[]
        {
            new[] { "Uniclass 2015" }, new[] { "Code", "Group", " Title " },
            new[] { "EF_70_30_50", "wrong title", " Medium-voltage\n electricity distribution " },
            new[] { "not a code", "", "Ignore" }, new[] { "EF_70_30" }
        });
        Assert.Single(table);
        Assert.Equal("Medium-voltage electricity distribution", table["ef_70_30_50"]);
    }

    [Fact]
    public void Layer_system_maps_to_the_longest_available_EF_prefix()
    {
        Assert.Equal("Ss_70_30_50", PsetLogic.SsFromLayer("E-Ss_70_30_50-M-MvDss"));
        var ef = new Dictionary<string, string> { ["EF_70"] = "Services", ["EF_70_30"] = "Distribution", ["EF_70_30_50"] = "MV" };
        Assert.Equal("EF_70_30_50", PsetLogic.EfFromSs("Ss_70_30_50_55", ef));
        ef.Remove("EF_70_30_50");
        Assert.Equal("EF_70_30", PsetLogic.EfFromSs("Ss_70_30_50", ef));
        Assert.Null(PsetLogic.SsFromLayer("0"));
        Assert.Null(PsetLogic.EfFromSs("Ss_75_10", ef));
    }

    [Theory]
    [InlineData("Ss_70_30_50", "8.7.2")]
    [InlineData("Ss_75_10_10", "8.7.6")]
    [InlineData("Ss_30_10", null)]
    [InlineData(null, null)]
    public void Nrm_follows_electricity_or_telecommunications_system(string ss, string expected) =>
        Assert.Equal(expected, PsetLogic.SuggestNrm(ss));

    [Fact]
    public void Duct_bank_product_suggestion_uses_the_verified_Pr_code() =>
        Assert.Equal("Pr_65_70_11_25", PsetLogic.SuggestPr("pipe | MV 5X3 WAY DUCT BANK TYPE-1"));

    [Theory]
    [InlineData(5, 5, true)]
    [InlineData(-1, 5, false)]
    [InlineData(11, 5, false)]
    [InlineData(5, 11, false)]
    public void Inside_square_handles_interior_and_exterior(double x, double y, bool expected)
    {
        var square = new List<(double, double)> { (0, 0), (10, 0), (10, 10), (0, 10) };
        Assert.Equal(expected, PsetLogic.Inside(square, x, y));
        square.Reverse();
        Assert.Equal(expected, PsetLogic.Inside(square, x, y));
    }

    [Theory]
    [InlineData(1, 4, true)]
    [InlineData(4, 1, true)]
    [InlineData(4, 4, false)]
    [InlineData(-1, 1, false)]
    public void Inside_concave_polygon_excludes_the_notch(double x, double y, bool expected)
    {
        var polygon = new List<(double, double)> { (0, 0), (6, 0), (6, 2), (2, 2), (2, 6), (0, 6) };
        Assert.Equal(expected, PsetLogic.Inside(polygon, x, y));
        polygon.Reverse();
        Assert.Equal(expected, PsetLogic.Inside(polygon, x, y));
    }

    [Fact]
    public void Settings_round_trip_preserves_paths_rules_and_both_BOQ_lists()
    {
        var original = new PsetSettings
        {
            TemplatePath = @"C:\Templates\KSIADC.dwg", BoqPath = BoqPath, ProgrammePath = ProgrammePath,
            UniclassFolder = UniFolder, BoundaryPath = @"D:\Project\NCRD.dwg", BoundaryLayer = "Plot boundary",
            EngineeringArea = "Center Airside", Networks = new() { "MV", "LV" }, DeleteSets = new() { "CHE_Old" },
            Rules = new()
            {
                new PsetRule
                {
                    Key = "pipe | MV 5X3 WAY DUCT BANK TYPE-1", Ef = "EF_70_30_50", Ss = "Ss_70_30_50", Pr = "Pr_65_70_11_25",
                    Nrm = "8.7.2", Engineering = "CR3.D.SDS.1678",
                    BoqInside = new() { Item("6.1.01", "Duct bank inside"), Item("6.2.01", "Concrete & surround", "L541.1", "m3") },
                    BoqOutside = new() { Item("6.1.02", "Duct bank outside", "K545.2") }
                },
                new PsetRule { Key = "structure | MV AIR CRAFT MANHOLE T1" }
            }
        };
        string json = original.Write();
        var result = PsetSettings.Read(json);
        Assert.Equal(json, result.Write());
        Assert.Equal(original.Networks, result.Networks);
        Assert.Equal(original.DeleteSets, result.DeleteSets);
        Assert.Equal(2, result.Rules.Count);
        var rule = result.RuleFor("PIPE | mv 5x3 way duct bank type-1");
        Assert.NotNull(rule);
        ItemNumbers(rule.BoqInside, "6.1.01", "6.2.01");
        ItemNumbers(rule.BoqOutside, "6.1.02");
        Assert.Equal("Concrete & surround", rule.BoqInside[1].Description);
        Assert.Equal("L541.1", rule.BoqInside[1].Cesmm);
        Assert.Equal("m3", rule.BoqInside[1].Unit);
        Assert.NotSame(original.Rules[0].BoqInside[0], rule.BoqInside[0]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{invalid")]
    [InlineData("null")]
    public void Empty_or_invalid_settings_return_usable_defaults(string json)
    {
        var settings = PsetSettings.Read(json);
        Assert.Empty(settings.Rules);
        Assert.Empty(settings.Networks);
        Assert.Empty(settings.TemplatePath);
    }
}
