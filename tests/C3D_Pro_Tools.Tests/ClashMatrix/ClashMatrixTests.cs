using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using C3DProTools.Navis.ClashMatrix;

namespace C3DProTools.Tests;

public sealed class ClashMatrixTests : IDisposable
{
    readonly string temp = Path.Combine(AppContext.BaseDirectory, "ClashMatrixCases", Guid.NewGuid().ToString("N"));
    const string Navaids = "AF00020136002C-C00110-FCC-ZZ-MOD-NV-XX-008106";
    const string Ict = "SW00670060000C-C00110-FCC-ZZ-MOD-IC-XX-000503";
    MatrixDefinition Default() => MatrixDefinition.ReadSeed(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ClashMatrix", "KSIA-Central.tsv")));
    string FileAt(string relative, string content = "model", int day = 1)
    {
        string path = Path.Combine(temp, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, content); File.SetLastWriteTime(path, new DateTime(2026, 11, day, 12, 0, 0)); return path;
    }
    public void Dispose() { if (Directory.Exists(temp)) Directory.Delete(temp, true); }

    [Fact]
    public void InitialDefinitionExactlyMatchesTestedConfiguration()
    {
        var m = Default(); var tests = m.Generate(); Assert.Equal(32, m.Sets.Count); Assert.Equal(162, tests.Count);
        var baseline = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "ClashMatrix", "baseline.tsv")).Select(l => l.Split('\t')).ToList();
        foreach (var f in baseline.Where(f => f[0] == "SET"))
        {
            var s = Assert.Single(m.Sets, s => s.Folder == f[1] && s.Name == f[2]); Assert.Equal(f[3], s.Property); Assert.Equal(f[4], s.Patterns);
        }
        foreach (var f in baseline.Where(f => f[0] == "TEST"))
        {
            var t = Assert.Single(tests, t => t.Name == f[2]); Assert.Equal(f[5] == "clearance", t.Clearance); Assert.Equal(double.Parse(f[6]), t.ValueMm);
            Assert.Equal(f[3], string.Join(";", t.SideA.Select(k => m.Sets.Single(s => s.Key == k)).Select(s => s.Folder + "/" + s.Name)));
            Assert.Equal(f[4], string.Join(";", t.SideB.Select(k => m.Sets.Single(s => s.Key == k)).Select(s => s.Folder + "/" + s.Name)));
        }
        Assert.Equal(27, tests.Count(t => t.Network == "04 ICT"));
        Assert.Equal(5, tests.Count(t => t.Network == "01 MV" && !t.Clearance && t.Priority == "A"));
    }
    [Fact]
    public void OverrideChangesOnlyOneTestAndKeepsItsIdentityWhenToleranceChanges()
    {
        var m = Default(); var before = m.Generate(); var chosen = before.First(t => t.Clearance);
        m.Overrides.Add(new MatrixOverride { TestId = chosen.Id, ValueMm = 450 }); var after = m.Generate();
        Assert.Single(after, t => t.Name != before.Single(b => b.Id == t.Id).Name || t.ValueMm != before.Single(b => b.Id == t.Id).ValueMm);
        Assert.Equal(450, after.Single(t => t.Id == chosen.Id).ValueMm); Assert.EndsWith("[CLR 450mm]", after.Single(t => t.Id == chosen.Id).Name);
        Assert.Equal(MatrixDefinition.TestStem(chosen.Name), MatrixDefinition.TestStem(after.Single(t => t.Id == chosen.Id).Name));
    }
    [Fact]
    public void DisabledDefinitionIsExcludedButInvalidOverrideIsRejected()
    {
        var m = Default(); string id = m.Generate()[0].Id; m.Overrides.Add(new MatrixOverride { TestId = id, Enabled = false });
        Assert.Equal(161, m.Generate().Count); Assert.DoesNotContain(m.Generate(), t => t.Id == id);
        m.Overrides[0].TestId = "not a real test"; Assert.Throws<InvalidDataException>(() => m.Generate());
    }
    [Fact]
    public void DifferentPriorityCannotMakeTwoDefinitionsAdoptOneExistingTest()
    {
        var m = Default(); var old = m.Targets.First();
        m.Targets.Add(new MatrixTarget { Key = "NEW", Name = old.Name, SetKeys = "FF", Flexibility = "B" });
        Assert.Contains("logical test name", Assert.Throws<InvalidDataException>(() => m.Generate()).Message);
    }
    [Fact]
    public void ExportUsesNumbersForCountsAndTolerancesAndTextForNetworkNumbers()
    {
        string path = Path.Combine(temp, "matrix.xlsx"); MatrixWorkbook.Write(path, Default());
        using var zip = ZipFile.OpenRead(path); XNamespace n = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument Load(string part) { using var stream = zip.GetEntry(part).Open(); return XDocument.Load(stream); }
        var tolerance = Load("xl/worksheets/sheet7.xml").Descendants(n + "c").Single(c => (string)c.Attribute("r") == "C2");
        Assert.Null(tolerance.Attribute("t")); Assert.Equal("5", tolerance.Element(n + "v").Value);
        var number = Load("xl/worksheets/sheet5.xml").Descendants(n + "c").Single(c => (string)c.Attribute("r") == "B2");
        Assert.Equal("inlineStr", (string)number.Attribute("t")); Assert.Equal("01", number.Descendants(n + "t").Single().Value);
    }
    [Fact]
    public void WorkbookRoundTripPreservesRulesPatternsAndProvisionalStatus()
    {
        var m = Default(); m.Overrides.Add(new MatrixOverride { TestId = m.Generate()[0].Id, ValueMm = 7.5, Note = "Engineer’s note, with \"quotes\"" });
        string path = Path.Combine(temp, "matrix.xlsx"); MatrixWorkbook.Write(path, m); var read = MatrixWorkbook.Read(path);
        Assert.Equal(m.Generate().Select(t => (t.Id, t.Name, t.ValueMm)), read.Generate().Select(t => (t.Id, t.Name, t.ValueMm)));
        Assert.Contains(read.Sets, s => s.Patterns.Contains("|!SwdrPipe")); Assert.Equal("Provisional", read.PowerTelecomStatus); Assert.Equal(m.Overrides[0].Note, read.Overrides[0].Note);
        MatrixWorkbook.Write(path, read); Assert.Single(Directory.GetFiles(temp, "*.backup-*"));
    }
    [Fact]
    public void InputFormulaCannotUseAnOutOfDateCachedValue()
    {
        string path = Path.Combine(temp, "matrix.xlsx"); MatrixWorkbook.Write(path, Default());
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var e = zip.GetEntry("xl/worksheets/sheet7.xml"); XDocument xml; using (var s = e.Open()) xml = XDocument.Load(s); e.Delete();
            XNamespace n = "http://schemas.openxmlformats.org/spreadsheetml/2006/main"; xml.Descendants(n + "c").First(c => (string)c.Attribute("r") == "C2").AddFirst(new XElement(n + "f", "1+1"));
            using (var s = zip.CreateEntry("xl/worksheets/sheet7.xml").Open()) xml.Save(s);
        }
        Assert.Contains("cached formulas", Assert.Throws<InvalidDataException>(() => MatrixWorkbook.Read(path)).Message);
    }
    [Theory]
    [InlineData("FCC-ZZ-MOD-EL-XX-048491|!SwdrPipe", 1, 1)]
    [InlineData("one;two|!exclude1;exclude2", 2, 2)]
    public void SearchPatternKeepsOrIncludesAndLayerExclusions(string value, int includes, int excludes)
    { var p = SearchPatterns.Parse(value); Assert.Equal(includes, p.Includes.Length); Assert.Equal(excludes, p.ExcludedLayers.Length); }
    [Theory]
    [InlineData("|!bad")]
    [InlineData("one|bad")]
    [InlineData("one|!two|!three")]
    public void InvalidSearchPatternIsRejected(string value) => Assert.Throws<InvalidDataException>(() => SearchPatterns.Parse(value));
    [Fact]
    public void RunFiltersUseWholeNetworkWordsAndPriority()
    {
        var o = new MatrixRunOptions { Networks = new List<string> { "MV" }, Clearance = false, Priorities = "A" };
        Assert.True(o.Matches("01 MV | A_MV vs Storm", false)); Assert.False(o.Matches("01 MVDB | A_MV vs Storm", false));
        Assert.False(o.Matches("01 MV | B_MV vs Storm", false)); Assert.False(o.Matches("01 MV | A_MV vs Storm [CLR 300mm]", true));
    }
    [Theory]
    [InlineData("SW00670060000C-C00110-FCC-ZZ-MOD-IC-XX-000503_19-Nov (1).nwc", "FCC-IC-000503")]
    [InlineData("SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-MVDB.nwc", "FCC-EL-MVDB")]
    public void ModelKeyStripsRevisionDownloadAndLegacySuffixes(string file, string key) => Assert.Equal(key, ModelScanner.Key(file));
    [Fact]
    public void ScanExcludesClashProjectAndArchiveFlagsStaleNavaidsAndSameContentCopies()
    {
        string project = Path.Combine(temp, "clash"), current = FileAt("clash/01-Dry/" + Navaids + ".nwc", "same", 11);
        RegisterEntry.Write(project, new[] { new RegisterEntry { Folder = "01-Dry", File = Path.GetFileName(current), SourceDate = "2026-11-11 12:00:00" } });
        FileAt("sources/a/" + Navaids + ".nwc", "same", 11); FileAt("sources/copy/" + Navaids + "_1.nwc", "same", 11);
        FileAt("sources/" + Navaids + ".dwg", "drawing", 20); FileAt("sources/_Archive/" + Navaids + ".nwc", "wrong", 25);
        var scan = ModelScanner.Scan(temp, project); Assert.Equal(2, scan.Candidates.Count); Assert.All(scan.Candidates, c => Assert.Equal("Same content", c.Decision));
        Assert.Contains(scan.Issues, s => s.Contains("Re-export needed")); Assert.All(scan.Candidates, c => Assert.Contains("Identical file content", c.Note));
    }
    [Fact]
    public void SameDownloadDateWithDifferentContentIsExplicitlyFlagged()
    {
        string project = Path.Combine(temp, "clash"), current = FileAt("clash/models/" + Ict + ".nwc", "current", 20);
        RegisterEntry.Write(project, new[] { new RegisterEntry { Folder = "models", File = Path.GetFileName(current), SourceDate = "2026-11-20 12:00:00" } });
        FileAt("sources/a/" + Ict + ".nwc", "different", 20); FileAt("sources/b/" + Ict + "_1.nwc", "another", 20);
        var scan = ModelScanner.Scan(Path.Combine(temp, "sources"), project); Assert.All(scan.Candidates, c => { Assert.Equal("Same date, different content", c.Decision); Assert.False(c.Use); });
    }
    [Fact]
    public void ScanFollowsRenumberedSourceAfterItReplacedAnExistingFixedSlot()
    {
        string project = Path.Combine(temp, "clash"), oldName = Ict.Replace("000503", "000501") + ".nwc";
        FileAt("clash/models/" + oldName, "new model", 20); string source = FileAt("sources/" + Ict + ".nwc", "new model", 20);
        RegisterEntry.Write(project, new[] { new RegisterEntry { Folder = "models", File = oldName, Source = source } });
        var scan = ModelScanner.Scan(Path.Combine(temp, "sources"), project); var row = Assert.Single(scan.Candidates);
        Assert.Equal("Same content", row.Decision); Assert.Equal("FCC-IC-000503", row.Document); Assert.EndsWith(oldName, row.Current);
    }
    [Fact]
    public void MisnamedFireModelIsIdentifiedByInternalSource()
    {
        var scan = new ScanResult(); scan.Candidates.Add(new ModelCandidate { Candidate = Path.Combine(temp, "JCB.nwc"), Document = "JCB-IF-250001" });
        ModelScanner.ApplyProfiles(scan, new[] { new ModelProfile { Path = scan.Candidates[0].Candidate, Geometry = 50, Sources = new List<string> { "SW00660053001C-C00110-FCC-ZZ-MOD-FL-XX-250001.dwg" } } }, Array.Empty<ModelProfile>());
        Assert.True(scan.Candidates[0].Inspected); Assert.True(scan.Candidates[0].Blocked); Assert.Equal("Misnamed model — review", scan.Candidates[0].Decision); Assert.Contains("FCC-FL-250001", scan.Candidates[0].Note);
    }
    [Fact]
    public void ScanRecognizesFormerCombinedMvModelAgainstItsTwoCurrentExports()
    {
        var scan = new ScanResult(); string prefix = "SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-";
        scan.Candidates.Add(new ModelCandidate { Candidate = Path.Combine(temp, prefix + "460201.nwc"), Document = "FCC-EL-460201" });
        var original = new ModelProfile { Path = scan.Candidates[0].Candidate, Geometry = 417, Layers = new List<string> { "Ducts", "Pits", "Cables" } };
        var current = new[] { new ModelProfile { Path = Path.Combine(temp, prefix + "460203.nwc"), Geometry = 119, Layers = new List<string> { "Ducts", "Pits" } }, new ModelProfile { Path = Path.Combine(temp, prefix + "MVDB.nwc"), Geometry = 283, Layers = new List<string> { "Cables", "Stray storm manhole" } } };
        ModelScanner.ApplyProfiles(scan, new[] { original }, current);
        Assert.Contains("combined / split relationship", scan.Candidates[0].Note); Assert.Contains("MVDB", scan.Candidates[0].Note); Assert.Contains("460203", scan.Candidates[0].Note);
    }
    [Fact]
    public void SyncRequiresInspectionAndArchivesOldFileWithoutChangingSource()
    {
        string project = Path.Combine(temp, "clash"), dest = FileAt("clash/models/" + Ict + ".nwc", "old"), source = FileAt("source/" + Ict + ".nwc", "new", 20);
        var row = new ModelCandidate { Use = true, Candidate = source, CandidateHash = ProjectFiles.Hash(source), Destination = Path.Combine("models", Path.GetFileName(dest)) };
        Assert.Throws<InvalidDataException>(() => ModelSync.Apply(project, new[] { row })); Assert.Equal("old", File.ReadAllText(dest));
        row.Inspected = true; ModelSync.Apply(project, new[] { row });
        Assert.Equal("new", File.ReadAllText(dest)); Assert.Equal("new", File.ReadAllText(source)); Assert.Equal("old", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(project, "_Archive"), "*.nwc", SearchOption.AllDirectories))));
        Assert.Equal(source, Assert.Single(RegisterEntry.Read(project)).Source);
    }
    [Fact]
    public void SyncRejectsChangedCandidateDuplicateDestinationsAndTraversal()
    {
        string project = Path.Combine(temp, "clash"), source = FileAt("source/" + Ict + ".nwc", "new");
        var row = new ModelCandidate { Use = true, Inspected = true, Candidate = source, CandidateHash = "old hash", Destination = "models/" + Ict + ".nwc" };
        Assert.Throws<IOException>(() => ModelSync.Apply(project, new[] { row })); row.CandidateHash = ProjectFiles.Hash(source);
        Assert.Throws<InvalidDataException>(() => ModelSync.Apply(project, new[] { row, row }));
        Assert.Throws<InvalidDataException>(() => ProjectFiles.SafeDestination(project, "../outside.nwc"));
    }
    [Fact]
    public void SyncReportsCompletedReplacementWhenTheNextFileIsLocked()
    {
        string project = Path.Combine(temp, "clash"), source = FileAt("source/" + Ict + ".nwc", "new");
        FileAt("clash/models/" + Ict + ".nwc", "old"); string locked = FileAt("clash/models/" + Navaids + ".nwc", "locked old");
        var rows = new[] { new ModelCandidate { Use = true, Inspected = true, Candidate = source, CandidateHash = ProjectFiles.Hash(source), Destination = "models/" + Ict + ".nwc" }, new ModelCandidate { Use = true, Inspected = true, Candidate = source, CandidateHash = ProjectFiles.Hash(source), Destination = "models/" + Navaids + ".nwc" } };
        using (var stream = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        { var failure = Assert.Throws<ModelSyncFailure>(() => ModelSync.Apply(project, rows)); Assert.Single(failure.Completed); Assert.Contains(Navaids, failure.Failed); Assert.Contains(Ict, failure.Message); }
        Assert.Equal("new", File.ReadAllText(Path.Combine(project, "models", Ict + ".nwc"))); Assert.Equal("locked old", File.ReadAllText(locked));
    }
    [Fact]
    public void HistoryUsesResultIdentitiesRatherThanNewStatusCountAndKeepsUniqueRuns()
    {
        string folder = Path.Combine(temp, "reports");
        var first = new MatrixRunRow { TestId = "ICT|HARD|T01", Test = "test", Network = "04 ICT", Type = "Hard", ToleranceMm = 5, PresentResultIds = "a;b", New = 2, Total = 2 };
        string a = RunHistory.Write(folder, new[] { first }); Assert.Null(first.NewSincePrevious);
        var second = new MatrixRunRow { TestId = first.TestId, Test = "test", Network = "04 ICT", Type = "Hard", ToleranceMm = 5, PresentResultIds = "a;b", Active = 2, Total = 2 };
        string b = RunHistory.Write(folder, new[] { second }); Assert.NotEqual(a, b); Assert.Equal(0, second.NewSincePrevious); Assert.Equal(0, second.ResolvedSincePrevious);
        var third = new MatrixRunRow { TestId = first.TestId, Test = "test", Network = "04 ICT", Type = "Hard", ToleranceMm = 5, PresentResultIds = "a;c", Total = 2 };
        RunHistory.Write(folder, new[] { third }); Assert.Equal(1, third.NewSincePrevious); Assert.Equal(1, third.ResolvedSincePrevious);
        RunHistory.Export(Path.Combine(temp, "report.xlsx"), new[] { third }); Assert.Equal(2, WorkbookTables.Read(Path.Combine(temp, "report.xlsx")).Count);
    }
    [Fact]
    public void HistoryDoesNotCompareDifferentToleranceOrFailedRun()
    {
        string folder = Path.Combine(temp, "reports"); RunHistory.Write(folder, new[] { new MatrixRunRow { TestId = "one", Type = "Hard", ToleranceMm = 5, PresentResultIds = "a" } });
        var changed = new MatrixRunRow { TestId = "one", Type = "Hard", ToleranceMm = 10, PresentResultIds = "b" }; RunHistory.Write(folder, new[] { changed });
        Assert.Null(changed.NewSincePrevious); Assert.Equal("Settings changed — no comparison", changed.Comparison);
        var failed = new MatrixRunRow { TestId = "one", Error = "empty side" }; RunHistory.Write(folder, new[] { failed }); Assert.Null(failed.NewSincePrevious);
    }
    [Fact]
    public void CsvPreservesQuotesCommasAndMultilineErrors()
    {
        string path = Path.Combine(temp, "table.csv"); var cells = new[] { "a,b", "he said \"hello\"", "line one\nline two", "" };
        CsvTable.Write(path, new[] { cells }); Assert.Equal(cells, Assert.Single(CsvTable.Read(path)));
    }

    [Theory]
    [InlineData("04 ICT | A_ICT vs PR-Storm Drainage", "04 ICT")]
    [InlineData("01 MV | B_MV vs DRY-LV [CLR 300mm]", "01 MV")]
    [InlineData("My own test", "Other tests")]
    [InlineData("", "Other tests")]
    public void A_tests_network_comes_from_its_name(string name, string network) =>
        Assert.Equal(network, TestNames.NetworkOf(name));

    // NWC Organizer (2026-11-28) ends test names with the project area; the Central matrix's "[CLR 300mm]" is not an area.
    [Theory]
    [InlineData("04 ICT | B_ICT vs MV [North]", "North")]
    [InlineData("01 MV | C_MV vs Fence Light [Central]", "Central")]
    [InlineData("06 MET | A_MET vs LV [South]  ", "South")]
    [InlineData("01 MV | B_MV vs DRY-LV [CLR 300mm]", "No area")]
    [InlineData("04 ICT | A_ICT vs PR-Storm Drainage", "No area")]
    [InlineData("My own test []", "No area")]
    [InlineData("", "No area")]
    public void A_tests_area_comes_from_its_name(string name, string area) =>
        Assert.Equal(area, TestNames.AreaOf(name));

    // Latest / IFC models (2026-11-30): an [IFC] copy sits before the area tag, so the area and network still read the same.
    [Fact]
    public void An_ifc_copy_keeps_its_network_and_area()
    {
        const string n = "01 MV | B_MV vs PR-AGL Secondary [CLR 300mm] [IFC] [Central]";
        Assert.True(TestNames.IsIfc(n));
        Assert.Equal("Central", TestNames.AreaOf(n));
        Assert.Equal("01 MV", TestNames.NetworkOf(n));
        Assert.False(TestNames.IsIfc("01 MV | B_MV vs PR-AGL Secondary [Central]"));
    }

    [Fact]
    public void Latest_runs_no_ifc_copy_and_ifc_swaps_only_the_copied_tests()
    {
        var names = new[] { "01 MV | B_MV vs PR-AGL Secondary [Central]", "01 MV | B_MV vs PR-AGL Secondary [IFC] [Central]",
                            "01 MV | B_MV vs LV [Central]", "01 MV | B_MV vs PR-AGL Secondary [North]" };
        Assert.Equal(new[] { names[0], names[2], names[3] }, TestNames.ForModels(names, s => s, ifc: false));
        // IFC: the copy replaces its latest test; tests without a copy (no JCB model) run as they are.
        Assert.Equal(new[] { names[1], names[2], names[3] }, TestNames.ForModels(names, s => s, ifc: true));
    }

    // Model check (2026-11-30): copies of a network's tests with the chosen models in its place.
    [Theory]
    [InlineData("07 AGL Primary | B_AGL Primary vs PR-Storm Drainage [IFC] [North]", "010001-AGL", "Model check | B_010001-AGL vs PR-Storm Drainage [IFC] [North]")]
    [InlineData("04 ICT | A_ICT vs PR-Storm Drainage [CLR 300mm]", "x", "Model check | A_x vs PR-Storm Drainage [CLR 300mm]")]
    [InlineData("My test", "x", "Model check | x vs My test")]
    public void A_check_test_is_named_after_its_template(string template, string label, string expected)
    {
        string name = ModelCheck.Name(template, label);
        Assert.Equal(expected, name);
        Assert.True(ModelCheck.IsCheck(name));
        Assert.Equal(TestNames.AreaOf(template), TestNames.AreaOf(name));
        Assert.Equal(TestNames.IsIfc(template), TestNames.IsIfc(name));
    }

    [Fact]
    public void A_check_label_is_short()
    {
        Assert.Equal("010001-AGL", ModelCheck.Label(new[] { @"D:\x\AF00020136002D-C00122-JCB-ZZ-MOD-EL-XX-010001-AGL.nwc" }));
        Assert.Equal("010001-AGL +1", ModelCheck.Label(new[] { "AF00020136002D-C00122-JCB-ZZ-MOD-EL-XX-010001-AGL.nwc", "temp model.nwd" }));
    }

    [Fact]
    public void Areas_are_listed_north_central_south_then_no_area() =>
        Assert.Equal(new[] { "North", "Central", "South", "Other", "No area" },
            TestNames.AreasInOrder(new[] { "No area", "South", "Other", "central", "North", "Central" }).Select(a => a == "central" ? "Central" : a));
}

public sealed class RunClashTestsModelFileTests
{
    // The LV model the user added on 2026-11-27 without appending it (all LV tests found nothing).
    [Fact]
    public void A_model_in_the_folder_but_not_in_the_nwf_is_missing()
    {
        var disk = new[] { @"01-Dry Networks (Central)\01-MV\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460204.nwc", @"01-Dry Networks (Central)\02-LV\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-450303.nwc" };
        var loaded = new[] { @"D:\P\01-Dry Networks (Central)\01-MV\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460204.nwc" };
        Assert.Equal(new[] { disk[1] }, ModelFiles.Missing(@"D:\P", disk, loaded));
    }

    [Fact]
    public void A_dwg_loaded_in_the_nwf_covers_its_nwc_cache() =>
        Assert.Empty(ModelFiles.Missing(@"D:\P", new[] { @"03-Existing\Demolish_Clouds.nwc" }, new[] { @"D:\P\03-Existing\Demolish_Clouds.dwg" }));

    [Fact]   // review finding: an older revision loaded from another folder does not hide the current file
    public void A_same_named_model_in_another_folder_does_not_count() =>
        Assert.Single(ModelFiles.Missing(@"D:\P", new[] { @"02-LV\A-450303.nwc" }, new[] { @"D:\P\_Old\A-450303.nwc" }));

    [Theory]
    [InlineData(@"02-LV\A-450303.nwc", true)]
    [InlineData(@"05-Civil\A-008756.nwd", true)]
    [InlineData(@"02-LV\A-450303.dwg", false)]
    [InlineData(@"_Archive\20261126\A-450303.nwc", false)]
    [InlineData(@"00-Clash Matrix\State\x.nwc", false)]
    [InlineData(@"KSIA-Clash Matrix_backup_20261126-0959.nwd", false)]
    public void Only_live_model_files_count(string path, bool expected) => Assert.Equal(expected, ModelFiles.IsModelFile(path));

    [Fact]
    public void Set_text_lists_includes_then_excluded_layers()
    {
        Assert.Equal("FCC-ZZ-MOD-EL-XX-4602;FCC-ZZ-MOD-EL-XX-MVDB", ModelFiles.SetText(new[] { "FCC-ZZ-MOD-EL-XX-4602", "FCC-ZZ-MOD-EL-XX-MVDB" }, new string[0]));
        Assert.Equal("FCC-ZZ-MOD-EL-XX-048491|!SwdrPipe", ModelFiles.SetText(new[] { "FCC-ZZ-MOD-EL-XX-048491" }, new[] { "SwdrPipe", "SwdrPipe" }));
        // The text round-trips through the matrix's own pattern reader.
        var p = SearchPatterns.Parse(ModelFiles.SetText(new[] { "A", "B" }, new[] { "L1" }));
        Assert.Equal(new[] { "A", "B" }, p.Includes); Assert.Equal(new[] { "L1" }, p.ExcludedLayers);
    }

    [Fact]
    public void Short_names_keep_the_document_number() =>
        Assert.Equal("XX-460204", ModelFiles.Short(@"C:\a\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460204.nwc"));

    // 2026-11-28: the user wants MV 460204 only in the Central MV set (NWC Organizer's whole-file sets).
    const string Mv203 = @"D:\Pinnacle Working Files\_General Files\01-Clash Matrix Models\01-Dry Networks (Central)\01-MV\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460203.nwc";
    const string Mv204 = @"D:\Pinnacle Working Files\_General Files\01-Clash Matrix Models\01-Dry Networks (Central)\01-MV\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460204.nwc";

    [Fact]
    public void A_file_set_shows_only_the_file_names() =>
        Assert.Equal("SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460203.nwc;SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460204.nwc",
            ModelFiles.FileSetText(new[] { Mv203, @"\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460204.nwc" }));

    [Fact]
    public void Removing_a_name_keeps_the_other_files_value_exactly() =>
        Assert.Equal(new[] { Mv204 }, ModelFiles.FileSetValues(" sw00650052000c-c00110-fcc-zz-mod-el-xx-460204.nwc ; ", new[] { Mv203, Mv204 }));

    [Fact]
    public void A_new_name_is_found_by_file_name() =>
        Assert.Equal(new[] { Mv204, @"\AF00020136002D-C00002-JCB-ZZ-MOD-EL-XX-048491-N4.nwc" },
            ModelFiles.FileSetValues("SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460204.nwc;AF00020136002D-C00002-JCB-ZZ-MOD-EL-XX-048491-N4.nwc", new[] { Mv203, Mv204 }));

    [Fact]
    public void Same_named_files_in_two_folders_are_both_kept() =>
        Assert.Equal(new[] { @"D:\P\North\utilities.nwc", @"D:\P\Central\utilities.nwc" },
            ModelFiles.FileSetValues("utilities.nwc", new[] { @"D:\P\North\utilities.nwc", @"D:\P\Central\utilities.nwc", @"D:\P\other.nwc" }));

    [Theory]
    [InlineData("")]
    [InlineData(" ; ")]
    [InlineData(@"01-MV\x.nwc")]
    [InlineData("x.nwc|!Layer")]
    public void An_empty_list_or_a_folder_is_refused(string text) =>
        Assert.Throws<ArgumentException>(() => ModelFiles.FileSetValues(text, new[] { Mv203 }));
}
