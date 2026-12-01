using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using C3DProTools.Navis.ClashMatrix;
using C3DProTools.Organizer;
using C3DProTools.Organizer.Protocol;
using Xunit;

namespace C3DProTools.Tests
{
    /// <summary>NWC Organizer (2026-12-01 rebuild): document names, FCC over JCB, updates, the test plan and step 4.</summary>
    public class OrganizerTests
    {
        const string FccPrimarySouth = @"02-Proposed Utilities\03-AGL\South\AF00020136002C-C00110-FCC-ZZ-MOD-EL-XX-048498.nwc";
        const string FccPrimaryNorth = @"02-Proposed Utilities\03-AGL\North\AF00020136002C-C00110-FCC-ZZ-MOD-EL-XX-048491.nwc";
        const string JcbPrimary = @"02-Proposed Utilities\03-AGL\AF00020136002D-C00002-JCB-ZZ-MOD-EL-XX-048491-N4.nwc";

        [Fact]
        public void DocumentNames()
        {
            Assert.Equal("AF00020136002D-C00002-JCB-ZZ-MOD-EL-XX-048491", Docs.Key(JcbPrimary));
            Assert.Equal("JCB", Docs.Issuer(JcbPrimary));
            Assert.Equal("048491", Docs.Number(JcbPrimary));
            Assert.Equal("JCB … EL-XX-048491-N4", Docs.Short(JcbPrimary));
            // An area copy is the same document; a name without a document number is its own key.
            Assert.Equal(Docs.Key("SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-350401.nwc"), Docs.Key("SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-350401_North.nwc"));
            Assert.Equal("North", Docs.Area("x-350401_North.nwc"));
            Assert.Equal("DEMOLISH_CLOUDS.NWC", Docs.Key(@"03-Existing\Demolish_Clouds.nwc"));
            Assert.Equal("", Docs.Issuer("Pond-Works-3D-Solids.nwc"));
            Assert.Equal(new[] { "South" }, Docs.AreasInPath(@"C:\DC\ICT\South\NWC\x.nwc"));
            Assert.Equal(new[] { "North" }, Docs.AreasInPath(@"04-Dry Networks (North)\01-MV\x.nwc"));
            Assert.Empty(Docs.AreasInPath(@"02-Proposed Utilities\Southern\x.nwc"));
        }

        static ProjectState Agl() => new ProjectState
        {
            Models =
            {
                new ModelEntry { Path = FccPrimarySouth, Areas = { "South" } },
                new ModelEntry { Path = FccPrimaryNorth, Areas = { "North" } },
                new ModelEntry { Path = JcbPrimary, Areas = { "North", "Central", "South" } },
            }
        };

        [Fact]
        public void ShopDrawingsReplaceIfcPerArea()
        {
            var s = Agl();
            string[] Paths(string area, bool ifc) => Planner.Scope(s, area, ifc).Select(m => m.Path).ToArray();
            // Latest: FCC where it exists (048498 is the same AGL primary as 048491), the JCB model fills Central.
            Assert.Equal(new[] { FccPrimaryNorth }, Paths("North", false));
            Assert.Equal(new[] { JcbPrimary }, Paths("Central", false));
            Assert.Equal(new[] { FccPrimarySouth }, Paths("South", false));
            // IFC: the JCB model everywhere it covers.
            Assert.Equal(new[] { JcbPrimary }, Paths("North", true));
            Assert.Equal(new[] { JcbPrimary }, Paths("South", true));
            // A model left out of the setup is not used.
            Assert.Equal(new[] { JcbPrimary }, Planner.Scope(s, "North", false, new[] { FccPrimaryNorth }).Select(m => m.Path).ToArray());
        }

        static MatrixDefinition Matrix()
        {
            var m = new MatrixDefinition();
            m.Sets.Add(new MatrixSet { Key = "ICT", Folder = "01", Name = "DRY-04 ICT", Property = "SRC", Patterns = "IC-XX-0005", Flexibility = "B" });
            m.Sets.Add(new MatrixSet { Key = "AGL1", Folder = "01", Name = "DRY-07 AGL Primary", Property = "SRC", Patterns = "EL-XX-048491;EL-XX-048498", Flexibility = "B" });
            m.Sets.Add(new MatrixSet { Key = "XSEW", Folder = "03", Name = "EX-SEW", Property = "SRC", Patterns = "Sewerage.dwg", Flexibility = "A" });
            m.Networks.Add(new MatrixNetwork { SetKey = "ICT", Number = "04", Name = "ICT", Family = "Telecom" });
            m.Networks.Add(new MatrixNetwork { SetKey = "AGL1", Number = "07", Name = "AGL Primary", Family = "Power" });
            m.Targets.Add(new MatrixTarget { Key = "T10", Name = "EX-Wet Gravity", SetKeys = "XSEW", Flexibility = "A", ClearanceMm = 300, ClearanceStatus = "Provisional" });
            foreach (string pair in new[] { "AA", "AB", "AC", "BB", "BC", "CC", "A*" }) m.Rules.Add(new MatrixRule { Pair = pair, Priority = pair.Contains('A') ? "A" : "B", ToleranceMm = 0 });
            return m;
        }

        const string Ict = @"04-Dry Networks (North)\04-ICT\SW00670060000C-C00110-FCC-ZZ-MOD-IC-XX-000501.nwc";
        const string Geo = @"03-Existing\SC00080022001D-C00006-GEO-XX-MOD-BM-XX-000066.nwd";

        [Fact]
        public void PlanFindsPartnersInsideCombinedModels()
        {
            var s = Agl();
            s.Models.Add(new ModelEntry { Path = Ict, Areas = { "North" } });
            s.Models.Add(new ModelEntry { Path = Geo, Areas = { "North", "Central", "South" }, Transparent = true });
            var setup = new Setup { Areas = { } };
            setup.Areas.Clear(); setup.Areas.Add("North");
            var plan = Planner.Make(Matrix(), s, setup);
            var sew = plan.Tests.Where(t => t.Partner == "EX-Wet Gravity" && t.Network == "04 ICT").ToList();
            Assert.All(sew, t => Assert.StartsWith("No model for EX-Wet Gravity", t.Missing));

            // Once Navisworks has read GEO 000066 and found Sewerage.dwg inside, the tests are made.
            s.Facts.Add(new ModelFacts { Path = Geo, Sources = { @"C:\GIS\Sewerage.dwg" } });
            plan = Planner.Make(Matrix(), s, setup);
            sew = plan.Tests.Where(t => t.Partner == "EX-Wet Gravity" && t.Network == "04 ICT" && !t.Ifc).ToList();
            Assert.Equal(2, sew.Count); // hard and 300 mm clearance
            Assert.All(sew, t => Assert.True(t.InNwf));
            Assert.Equal(new[] { Geo }, sew[0].ModelsB);
            Assert.Contains(Geo, plan.Transparent);
            // ICT vs AGL Primary: [IFC] copy only because North's AGL primary model differs (JCB instead of FCC).
            var agl = plan.Tests.Where(t => t.Network == "04 ICT" && t.Partner == "DRY-AGL Primary" && !t.Clearance).ToList();
            Assert.Equal(2, agl.Count);
            Assert.Equal("04 ICT | B_ICT vs DRY-AGL Primary [IFC] [North]", agl[1].Name);
            Assert.Equal(new[] { JcbPrimary }, agl[1].ModelsB);
            // ICT vs sewers has the same models in both: no [IFC] copy.
            Assert.DoesNotContain(plan.Tests, t => t.Ifc && t.Network == "04 ICT" && t.Partner == "EX-Wet Gravity");
            Assert.Contains(plan.Tests, t => t.Ifc && t.Network == "07 AGL Primary" && t.Partner == "EX-Wet Gravity");
            // The JCB model replaced by FCC in North (the only chosen area) is hidden.
            Assert.Contains(JcbPrimary, plan.Hide);
        }

        [Fact]
        public void SetupChangesClearanceAndTurnsTestsOff()
        {
            var s = Agl();
            s.Models.Add(new ModelEntry { Path = Ict, Areas = { "North" } });
            s.Models.Add(new ModelEntry { Path = Geo, Areas = { "North" } });
            s.Facts.Add(new ModelFacts { Path = Geo, Sources = { "Sewerage.dwg" } });
            var setup = new Setup();
            setup.Areas.Clear(); setup.Areas.Add("North");
            setup.Clearances["ICT|CLR|TARGET:T10"] = 500;
            setup.TestsOff.Add(PlannedTest.PlanKey("ICT|HARD|TARGET:T10", "North", false));
            var plan = Planner.Make(Matrix(), s, setup);
            var clr = plan.Tests.Single(t => t.MatrixId == "ICT|CLR|TARGET:T10" && !t.Ifc);
            Assert.Equal("04 ICT | A_ICT vs EX-Wet Gravity [CLR 500mm] [North]", clr.Name);
            Assert.True(clr.Changed); Assert.Equal(300, clr.MatrixValueMm);
            var hard = plan.Tests.Single(t => t.MatrixId == "ICT|HARD|TARGET:T10" && !t.Ifc);
            Assert.True(hard.Off); Assert.False(hard.InNwf);
            // A test turned off makes no test-side sets of its own.
            var req = new BuildPlan();
            Assert.DoesNotContain(plan.InNwf, t => t.Key == hard.Key);
        }

        static string Temp()
        {
            string dir = Path.Combine(Path.GetTempPath(), "organizer-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir); return dir;
        }
        static string Write(string path, string text, DateTime utc)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, text); File.SetLastWriteTimeUtc(path, utc); return path;
        }

        [Fact]
        public void UpdatesNewModelsArchiveAndUndo()
        {
            string root = Temp(), downloads = Temp();
            var old = new DateTime(2026, 11, 22, 8, 0, 0, DateTimeKind.Utc);
            Write(Path.Combine(root, Ict), "ict v1", old);
            string meta = @"06-MET\AF00020136002C-C00110-FCC-ZZ-MOD-MT-XX-008004.nwc";
            Write(Path.Combine(root, meta), "met", old);
            string newerIct = Write(Path.Combine(downloads, @"ICT\North\NWC\SW00670060000C-C00110-FCC-ZZ-MOD-IC-XX-000501.nwc"), "ict v2", old.AddDays(7));
            string sameMet = Write(Path.Combine(downloads, @"MET\AF00020136002C-C00110-FCC-ZZ-MOD-MT-XX-008004.nwc"), "met", old.AddDays(6));
            string fresh = Write(Path.Combine(downloads, @"AGL\Central\AF00020136002C-C00110-FCC-ZZ-MOD-EL-XX-048499.nwc"), "agl", old.AddDays(8));
            string temp = Write(Path.Combine(downloads, @"Temp\AIRSIDE ROADS.nwc"), "x", old.AddDays(8));
            var state = new ProjectState { Components = { ["048499"] = "AGL primary" } };
            state.Models.Add(new ModelEntry { Path = Ict, Areas = { "North" }, Source = newerIct });
            state.Models.Add(new ModelEntry { Path = meta, Areas = { "Central" } });
            state.Models.Add(new ModelEntry { Path = JcbPrimary, Areas = { "North", "Central", "South" } });
            Write(Path.Combine(root, JcbPrimary), "jcb", old);
            state.LeftOut.Add(new LeftOut { Key = "AIRSIDE ROADS.NWC", Reason = "Temp & Working NWC" });

            var scan = Updates.Find(root, state, Inventory.Managed(root), Inventory.Scan(new[] { downloads }), Inventory.SameContent, f => f.Contains("048499") ? "07 AGL Primary" : "");
            var u = Assert.Single(scan.Updates);
            Assert.Equal(Ict, u.Model.Path);
            Assert.Equal(1, scan.SameContent); // MET: newer date, same bytes
            var n = Assert.Single(scan.New);    // AIRSIDE ROADS is left out
            Assert.Equal(fresh, n.File.Path);
            Assert.Equal(new[] { "Central" }, n.Areas);
            Assert.Contains("JCB … EL-XX-048491-N4 in Central", n.Note);

            var record = Updates.Apply(root, state, u, new DateTime(2026, 12, 1, 14, 12, 0));
            Assert.Equal("ict v2", File.ReadAllText(Path.Combine(root, Ict)));
            Assert.Equal("ict v1", File.ReadAllText(Path.Combine(root, record.Archive)));
            Assert.Empty(Updates.Find(root, state, Inventory.Managed(root), Inventory.Scan(new[] { downloads }), Inventory.SameContent, f => "").Updates);
            Updates.Undo(root, state, record, new DateTime(2026, 12, 1, 14, 20, 0));
            Assert.Equal("ict v1", File.ReadAllText(Path.Combine(root, Ict)));

            var added = Updates.Add(root, state, n, @"02-Proposed Utilities\03-AGL\Central", new List<string> { "Central" });
            Assert.True(File.Exists(Path.Combine(root, added.Path)));
            Assert.Throws<IOException>(() => Updates.Add(root, state, n, @"02-Proposed Utilities\03-AGL\Central", new List<string> { "Central" }));
            Assert.Throws<IOException>(() => Updates.Add(root, state, n, @"..\outside", new List<string> { "Central" }));
        }

        [Fact]
        public void ResultsFindWhatIsNotDone()
        {
            var ran = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);
            var report = new Report
            {
                Ok = true,
                ModelFiles = { @"C:\p\ict.nwc", @"C:\p\mv.nwc", @"C:\p\pond.nwc", @"C:\p\grade.nwc" },
                Results =
                {
                    new TestResult { Name = "04 ICT | B_ICT vs DRY-MV [Central]", LastRunUtc = ran, New = 3, Active = 1, ModelsA = { "ict.nwc" }, ModelsB = { "mv.nwc" } },
                    new TestResult { Name = "01 MV | B_MV vs DRY-ICT [Central]", LastRunUtc = ran.AddDays(2), Reviewed = 4, ModelsA = { "mv.nwc" }, ModelsB = { "ict.nwc" } },
                    new TestResult { Name = "07 AGL Primary | B_AGL Primary vs DRY-MV [North]", ModelsA = { "mv.nwc" }, ModelsB = { "mv.nwc" } },
                }
            };
            var manifest = new BuildManifest { Tests = { new PlannedTest { Name = "x", Missing = "No model for EX-Fuel in North" }, new PlannedTest { Name = "04 ICT | B_ICT vs DRY-MV [Central]" } } };
            var changed = new Dictionary<string, DateTime> { ["ict.nwc"] = ran.AddDays(1) };
            var check = ResultsCheck.Make(report, manifest, f => changed.TryGetValue(f, out var d) ? d : (DateTime?)null, new[] { "grade.nwc" });
            Assert.Equal(2, check.NotRun.Count);
            Assert.Contains(check.NotRun, n => n.Never && n.Name.StartsWith("07"));
            Assert.Contains(check.NotRun, n => n.Name.StartsWith("04 ICT") && n.Why.StartsWith("ict updated"));
            Assert.Single(check.NotMade);
            Assert.Equal(new[] { "pond.nwc" }, check.InNoTest);
            Assert.Equal(new[] { "grade.nwc" }, check.LookOnly);
            Assert.Equal(4, check.Unreviewed);
            Assert.Equal(1, check.TestsWithUnreviewed);
        }

        [Fact]
        public void ProtocolRoundTrips()
        {
            string dir = Temp();
            var req = new BuildRequest { Output = @"C:\b\x.nwf", Models = { @"C:\m\a.nwc" } };
            req.Sets.Add(new SetSpec { Id = "ICT|North", Folder = "99 Test sides/North", Name = "DRY-04 ICT [North]", Patterns = "IC-XX-0005", Models = { @"C:\m\a.nwc" } });
            req.Tests.Add(new TestSpec { Name = "t", Clearance = true, ValueMm = 300, SetsA = { "ICT|North" }, SetsB = { "ICT|North" } });
            req.Save(Path.Combine(dir, "r.xml"));
            var back = BuildRequest.Load(Path.Combine(dir, "r.xml"));
            Assert.Equal("DRY-04 ICT [North]", back.Sets[0].Name);
            Assert.Equal(300, back.Tests[0].ValueMm);
            var rep = new Report { Ok = true, Results = { new TestResult { Name = "t", LastRunUtc = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc), New = 2, ModelsA = { "a.nwc" } } } };
            rep.Save(Path.Combine(dir, "p.xml"));
            var r2 = Report.Load(Path.Combine(dir, "p.xml"));
            Assert.Equal(new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc), r2.Results[0].LastRunUtc);
            Assert.Equal(2, r2.Results[0].New);
        }

        [Fact]
        public void PartnersAreWetDryOrOther()
        {
            Assert.Equal("Wet", C3DProTools.Shared.PartnerKind.Of("04 ICT | A_ICT vs PR-Storm Drainage [CLR 300mm] [IFC] [Central]"));
            Assert.Equal("PR-Storm Drainage", C3DProTools.Shared.PartnerKind.PartnerOf("04 ICT | A_ICT vs PR-Storm Drainage [CLR 300mm] [Central]"));
            foreach (string wet in new[] { "PR-Fire Fighting", "EX-Wet Gravity (SEW, DRN)", "EX-Wet Pressure (HYD, POT, IRR)", "EX-Fuel" }) Assert.Equal("Wet", C3DProTools.Shared.PartnerKind.Of(wet));
            foreach (string dry in new[] { "DRY-MV", "DRY-AGL Primary", "PR-AGL Secondary", "PR-MET Systems JCB", "EX-Dry (Electric, Telecom)" }) Assert.Equal("Dry", C3DProTools.Shared.PartnerKind.Of(dry));
            foreach (string other in new[] { "PR-Pavement", "EW-Roads", "EW-Networks", "EX-Unknown & Suspected", "Model check 010001" }) Assert.Equal("Other", C3DProTools.Shared.PartnerKind.Of(other));
        }

        static FoundFile Cloud(string path) { var f = FoundFile.Of(path); f.OnlineOnly = true; return f; }

        [Fact]
        public void CloudCopiesAreDownloadedOnUpdate()
        {
            string root = Temp(), downloads = Temp();
            var old = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
            string a = @"01-MV\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460204.nwc", b = @"04-ICT\SW00670060000C-C00110-FCC-ZZ-MOD-IC-XX-000503.nwc", c = @"06-MET\AF00020136002C-C00110-FCC-ZZ-MOD-MT-XX-008004.nwc";
            foreach (string m in new[] { a, b, c }) Write(Path.Combine(root, m), "old " + m, old);
            var state = new ProjectState();
            foreach (string m in new[] { a, b, c }) state.Models.Add(new ModelEntry { Path = m, Areas = { "Central" } });
            var items = new List<UpdateItem>
            {
                // In the cloud, different content: downloaded and copied.
                new UpdateItem { Model = state.Models[0], Current = FoundFile.Of(Path.Combine(root, a)), Newer = Cloud(Write(Path.Combine(downloads, Path.GetFileName(a)), "new", old.AddDays(9))) },
                // In the cloud, same content once downloaded: left.
                new UpdateItem { Model = state.Models[1], Current = FoundFile.Of(Path.Combine(root, b)), Newer = Cloud(Write(Path.Combine(downloads, Path.GetFileName(b)), "old " + b, old.AddDays(9))) },
                // Cannot be read (Desktop Connector closed): reported, the others go on.
                new UpdateItem { Model = state.Models[2], Current = FoundFile.Of(Path.Combine(root, c)), Newer = new FoundFile { Path = Path.Combine(downloads, "gone.nwc"), ModifiedUtc = old.AddDays(9), OnlineOnly = true } },
            };
            var o = Updates.ApplyAll(root, state, items, new DateTime(2026, 12, 1, 15, 0, 0), Inventory.SameContent, null, null);
            Assert.Equal(1, o.Updated); Assert.Equal(1, o.Same); Assert.Single(o.Failed);
            Assert.Equal("new", File.ReadAllText(Path.Combine(root, a)));
            Assert.Equal("old " + c, File.ReadAllText(Path.Combine(root, c)));
        }

        [Fact]
        public void ReadOnlyCopiesCanBeUpdatedAndUndone()
        {
            // 2026-12-01: Undo failed with "Access denied" because the updated copy kept the download's read-only flag.
            string root = Temp(), downloads = Temp();
            var old = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
            string m = @"01-MV\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-460202.nwc";
            string current = Write(Path.Combine(root, m), "v1", old);
            new FileInfo(current).IsReadOnly = true; // an old copy made read-only earlier
            string newer = Write(Path.Combine(downloads, Path.GetFileName(m)), "v2", old.AddDays(5));
            new FileInfo(newer).IsReadOnly = true;   // Desktop Connector downloads are read-only
            var state = new ProjectState();
            state.Models.Add(new ModelEntry { Path = m, Areas = { "South" }, Source = newer });
            var item = new UpdateItem { Model = state.Models[0], Current = FoundFile.Of(current), Newer = FoundFile.Of(newer) };
            var record = Updates.Apply(root, state, item, new DateTime(2026, 12, 1, 15, 0, 0));
            Assert.Equal("v2", File.ReadAllText(current));
            Assert.False(new FileInfo(current).IsReadOnly);
            new FileInfo(current).IsReadOnly = true;
            Updates.Undo(root, state, record, new DateTime(2026, 12, 1, 15, 5, 0));
            Assert.Equal("v1", File.ReadAllText(current));
            Assert.False(new FileInfo(current).IsReadOnly);
            new FileInfo(newer).IsReadOnly = false;
        }

        [Fact]
        public void AnNwcNeverUpdatesAnNwd()
        {
            // 2026-12-01: the pavement 008756.nwd was "updated" with 008756.nwc of the same document; Navisworks could not open it.
            string root = Temp(), downloads = Temp();
            var old = new DateTime(2026, 9, 16, 8, 0, 0, DateTimeKind.Utc);
            string nwd = @"05-Civil & Pavement\AF00020136002C-C00110-FCC-ZZ-MOD-CE-XX-008756.nwd";
            Write(Path.Combine(root, nwd), "nwd", old);
            var state = new ProjectState();
            state.Models.Add(new ModelEntry { Path = nwd, Areas = { "North", "Central", "South" } });
            Write(Path.Combine(downloads, @"PAVEMENT NWC\AF00020136002C-C00110-FCC-ZZ-MOD-CE-XX-008756.nwc"), "nwc", old.AddDays(69));
            var scan = Updates.Find(root, state, Inventory.Managed(root), Inventory.Scan(new[] { downloads }), Inventory.SameContent, f => "");
            Assert.Empty(scan.Updates);
            string newer = Write(Path.Combine(downloads, @"PAVEMENT NWD\AF00020136002C-C00110-FCC-ZZ-MOD-CE-XX-008756.nwd"), "nwd 2", old.AddDays(70));
            scan = Updates.Find(root, state, Inventory.Managed(root), Inventory.Scan(new[] { downloads }), Inventory.SameContent, f => "");
            Assert.Equal(newer, Assert.Single(scan.Updates).Newer.Path);
        }

        [Fact]
        public void ReviewFindingsTwoWetDryAndIfcPairs()
        {
            // No partner in the name: Other, whatever else it says.
            Assert.Equal("Other", C3DProTools.Shared.PartnerKind.Of("04 ICT | Internal checks [North]"));
            // An IFC copy with another clearance still replaces its latest test when IFC models are chosen.
            var names = new[] { "04 ICT | A_ICT vs PR-Storm Drainage [CLR 300mm] [North]", "04 ICT | A_ICT vs PR-Storm Drainage [CLR 500mm] [IFC] [North]", "04 ICT | B_ICT vs DRY-MV [North]" };
            var ifc = TestNames.ForModels(names, n => n, true);
            Assert.Equal(new[] { names[1], names[2] }, ifc);
            Assert.Equal(new[] { names[0], names[2] }, TestNames.ForModels(names, n => n, false));
        }

        [Fact]
        public void SetupRaisesSomeClearancesAndAddsClearanceTests()
        {
            var s = Agl();
            s.Models.Add(new ModelEntry { Path = Ict, Areas = { "North", "Central" } });
            s.Models.Add(new ModelEntry { Path = Geo, Areas = { "North", "Central" } });
            s.Facts.Add(new ModelFacts { Path = Geo, Sources = { "Sewerage.dwg" } });
            var setup = new Setup();
            setup.Areas.Clear(); setup.Areas.Add("North"); setup.Areas.Add("Central");
            // 500 mm for the North wet clearance only; Central keeps the matrix 300.
            setup.Clearances[PlannedTest.PlanKey("ICT|CLR|TARGET:T10", "North", false)] = 500;
            // A clearance test beside the hard-only ICT vs AGL Primary in Central.
            var m = Matrix();
            m.Targets.Add(new MatrixTarget { Key = "T12", Name = "EX-Dry (Electric, Telecom)", SetKeys = "XSEW", Flexibility = "B" });
            setup.AddedClearances[PlannedTest.PlanKey("ICT|HARD|TARGET:T12", "Central", false)] = 1000;
            // None added where the matrix already has a clearance test (ICT vs AGL Primary: power / telecom).
            setup.AddedClearances[PlannedTest.PlanKey("ICT|HARD|DRY:AGL1", "Central", false)] = 1000;
            var plan = Planner.Make(m, s, setup);
            Assert.Equal(500, plan.Tests.Single(t => t.MatrixId == "ICT|CLR|TARGET:T10" && t.Area == "North" && !t.Ifc).ValueMm);
            Assert.Equal(300, plan.Tests.Single(t => t.MatrixId == "ICT|CLR|TARGET:T10" && t.Area == "Central" && !t.Ifc).ValueMm);
            var added = plan.Tests.Single(t => t.Added);
            Assert.Equal("04 ICT | B_ICT vs EX-Dry (Electric, Telecom) [CLR 1000mm] [Central]", added.Name);
            Assert.True(added.Clearance); Assert.True(added.InNwf); Assert.Equal("Dry", added.Kind);
            Assert.Equal(plan.Tests.Single(t => t.MatrixId == "ICT|HARD|TARGET:T12" && t.Area == "Central" && !t.Ifc).SetsB, added.SetsB);
        }

        [Fact]
        public void ReviewFindingsUpdatesStayInTheirArea()
        {
            // A North model with a plain name and no recorded download is never replaced by a South download.
            string root = Temp(), downloads = Temp();
            var old = new DateTime(2026, 10, 17, 8, 0, 0, DateTimeKind.Utc);
            string north = @"04-Dry Networks (North)\03-Fence Light\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-350401.nwc";
            string central = @"01-Dry Networks (Central)\03-Fence Light\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-350401.nwc";
            Write(Path.Combine(root, north), "n1", old); Write(Path.Combine(root, central), "c1", old);
            var state = new ProjectState();
            state.Models.Add(new ModelEntry { Path = north, Areas = { "North" } });
            state.Models.Add(new ModelEntry { Path = central, Areas = { "Central" } });
            Write(Path.Combine(downloads, @"FENCE\South\NWC\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-350401.nwc"), "s2", old.AddDays(20));
            Write(Path.Combine(downloads, @"Temp\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-350401.nwc"), "x2", old.AddDays(21));
            var scan = Updates.Find(root, state, Inventory.Managed(root), Inventory.Scan(new[] { downloads }), Inventory.SameContent, f => "");
            Assert.Empty(scan.Updates); // South folder: no North / Central model; no area named: two area copies, so not taken
            string fromNorth = Write(Path.Combine(downloads, @"FENCE\North\NWC\SW00650052000C-C00110-FCC-ZZ-MOD-EL-XX-350401.nwc"), "n2", old.AddDays(22));
            scan = Updates.Find(root, state, Inventory.Managed(root), Inventory.Scan(new[] { downloads }), Inventory.SameContent, f => "");
            var u = Assert.Single(scan.Updates);
            Assert.Equal(north, u.Model.Path); Assert.Equal(fromNorth, u.Newer.Path);
        }

        [Fact]
        public void ReviewFindingsDeletedTestsAreReported()
        {
            var report = new Report { Ok = true, Results = { new TestResult { Name = "a", LastRunUtc = DateTime.UtcNow } } };
            var manifest = new BuildManifest { Tests = { new PlannedTest { Name = "a" }, new PlannedTest { Name = "b" }, new PlannedTest { Name = "c", Off = true } } };
            var check = ResultsCheck.Make(report, manifest, f => null, new string[0]);
            var gone = Assert.Single(check.NotMade);
            Assert.Equal("b", gone.Name); Assert.StartsWith("No longer in the NWF", gone.Missing);
            Assert.False(ResultsCheck.Make(report, null, f => null, new string[0]).FromOrganizer);
        }

        [Fact]
        public void ReviewFindingsMatrixSaveKeepsYourSheets()
        {
            string dir = Temp(), path = Path.Combine(dir, "m.xlsx");
            MatrixWorkbook.Write(path, Matrix());
            var (same, none) = MatrixSave.Save(path, Matrix(), new DateTime(2026, 12, 1, 14, 0, 0));
            Assert.Equal(path, same); Assert.Empty(none);
            // Your own sheet: saving writes a new workbook and leaves yours as it is.
            var tables = WorkbookTables.Read(path).Select(kv => new WorkbookTable(kv.Key, kv.Value[0], kv.Value.Skip(1), null)).ToList();
            tables.Add(new WorkbookTable("My notes", new[] { "Note" }, new[] { new[] { "keep me" } }, null));
            WorkbookTables.Write(path, tables);
            var (fresh, lost) = MatrixSave.Save(path, Matrix(), new DateTime(2026, 12, 1, 14, 5, 0));
            Assert.NotEqual(path, fresh);
            Assert.Contains("the sheet \"My notes\"", lost);
            Assert.True(WorkbookTables.Read(path).ContainsKey("My notes"));
        }
    }
}
