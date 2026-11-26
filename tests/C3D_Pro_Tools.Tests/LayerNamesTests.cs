using C3DProTools.Features.Standards;
using Xunit;

namespace C3DProTools.Tests
{
    public class LayerNamesTests
    {
        private const string Mv = "E-Ss_70_30_50-M-MvDss";

        [Theory]
        [InlineData(Mv, false, "E", "Ss_70_30_50", "M", "MvDss", "Ss_70")]
        [InlineData("XREF_C-Zz_70_30-T-ProfView", true, "C", "Zz_70_30", "T", "ProfView", "Zz_70")]
        [InlineData("IC-Ss_75_10_21_88-M-IctManhole_Type C", false, "IC", "Ss_75_10_21_88", "M", "IctManhole_Type C", "Ss_75")]
        public void ParseReadsEveryPart(string name, bool xref, string role, string code, string pres, string description, string group)
        {
            LayerNameParts p = LayerNames.Parse(name);
            Assert.True(p.IsKsia);
            Assert.Equal(xref, p.Xref);
            Assert.Equal(role, p.Role);
            Assert.Equal(code, p.Code);
            Assert.Equal(pres, p.Presentation);
            Assert.Equal(description, p.Description);
            Assert.Equal(group, p.Group);
        }

        [Theory]
        [InlineData("Layer1", "Layer1")]
        [InlineData(null, "")]
        [InlineData("", "")]
        public void ParseNonKsiaHasNoParts(string name, string description)
        {
            LayerNameParts p = LayerNames.Parse(name);
            Assert.False(p.IsKsia);
            Assert.False(p.Xref);
            Assert.Equal("", p.Role);
            Assert.Equal("", p.Code);
            Assert.Equal("", p.Presentation);
            Assert.Equal("", p.Group);
            Assert.Equal(description, p.Description);
        }

        [Fact]   // was a BUG skip (Codex 2026-11-26), fixed
        public void ParseRecognizesExistingStandardWithUnderscoreDescriptionSeparator()
        {
            // This real drawing layer is already accepted by LayerSuggestTests as KSIA.
            const string name = "C-Zz_20_10_45-T_Labels";
            Assert.True(LayerSuggest.IsStandard(name, Array.Empty<string>()));
            LayerNameParts p = LayerNames.Parse(name);
            Assert.True(p.IsKsia);
            Assert.Equal("C", p.Role);
            Assert.Equal("Zz_20_10_45", p.Code);
            Assert.Equal("T", p.Presentation);
            Assert.Equal("Labels", p.Description);
            Assert.Equal("IC-Zz_20_10_45-T-Labels", LayerNames.RenamePart(name, "IC", "", "", "", ""));
        }

        [Theory]
        [InlineData(Mv)]
        [InlineData("XREF_C-Zz_70_30-T-ProfView")]
        [InlineData("IC-Ss_75_10_21_88-M-IctManhole_Type C")]
        [InlineData("Layer1")]
        [InlineData("XREF_Layer1")]
        public void ComposeRoundTripsParsedNames(string name) => Assert.Equal(name, LayerNames.Compose(LayerNames.Parse(name)));

        [Fact]
        public void ComposeUsesSuppliedParts()
        {
            var p = new LayerNameParts { Xref = true, Role = "IC", Code = "Ss_75_10_21_88", Presentation = "M", Description = "IctManhole_Type C" };
            Assert.Equal("XREF_IC-Ss_75_10_21_88-M-IctManhole_Type C", LayerNames.Compose(p));
        }

        [Theory]
        [InlineData("mv", true)]
        [InlineData("Ss_70 MvDss", true)]
        [InlineData("Ss_70 Ict", false)]
        [InlineData("E-Ss_70*", true)]
        [InlineData("*-M-mv*", true)]
        [InlineData("Mv*", false)] // Wildcards match the whole name; plain words match anywhere.
        [InlineData("E-Ss_70_30_50-M-MvDs?", true)]
        [InlineData("E-Ss_70_30_50-M-MvD?", false)]
        [InlineData("Ss_70 -prof", true)]
        [InlineData("Ss_70 -mv", false)]
        [InlineData("-*-M-*", false)]
        [InlineData("-Ict", true)]
        [InlineData("Ict, Mv", true)]
        [InlineData("Ict, Ss_70 -prof", true)]
        [InlineData("Ict, Mv -Dss", false)]
        [InlineData("", true)]
        [InlineData("   ", true)]
        [InlineData(null, true)]
        public void MatchesSearchTerms(string query, bool expected) => Assert.Equal(expected, LayerNames.Matches(Mv, query));

        [Theory]
        [InlineData("E-Ss_70_30_50-M-A.B", "A.B", true)]
        [InlineData("E-Ss_70_30_50-M-AxB", "*A.B", false)]
        [InlineData(null, "Mv", false)]
        [InlineData(null, "", true)]
        public void MatchesTreatsOtherRegexCharactersLiterallyAndHandlesNullNames(string name, string query, bool expected) =>
            Assert.Equal(expected, LayerNames.Matches(name, query));

        [Theory]
        [InlineData(" ic ", "", "", "", "", "IC-Ss_70_30_50-M-MvDss")]
        [InlineData("", " Ss_75_10_21_88 ", "", "", "", "E-Ss_75_10_21_88-M-MvDss")]
        [InlineData("", "", " t ", "", "", "E-Ss_70_30_50-T-MvDss")]
        [InlineData("", "", "", "mVdSs", "IctDuct", "E-Ss_70_30_50-M-IctDuct")]
        [InlineData("IC", "Ss_75_10_21_88", "T", "DSS", "Cable", "IC-Ss_75_10_21_88-T-MvCable")]
        [InlineData("", "", "", "Mv", "$1${name}$$$&", "E-Ss_70_30_50-M-$1${name}$$$&Dss")]
        [InlineData("", "", "", "Dss", null, "E-Ss_70_30_50-M-Mv")]
        public void RenamePartChangesOnlyRequestedParts(string role, string code, string pres, string find, string replace, string expected) =>
            Assert.Equal(expected, LayerNames.RenamePart(Mv, role, code, pres, find, replace));

        [Fact]
        public void RenamePartKeepsXrefPrefixAndReplacesAllLiteralOccurrences()
        {
            Assert.Equal("XREF_IC-Ss_75_10_21_88-T-Type $1 Type $1",
                LayerNames.RenamePart("XREF_IC-Ss_75_10_21_88-M-Type C Type c", "", "", "T", "c", "$1"));
            Assert.Equal("E-Ss_70_30_50-M-A$B", LayerNames.RenamePart("E-Ss_70_30_50-M-A.B", "", "", "", ".", "$"));
        }

        [Theory]
        [InlineData("Layer1", "IC", "Ss_70_30_50", "T", "Layer", "Other")]
        [InlineData(Mv, "", "", "", "", "")]
        [InlineData(Mv, null, null, null, null, null)]
        [InlineData(Mv, " e ", "Ss_70_30_50", " m ", "missing", "Other")]
        [InlineData(Mv, "", "", "", "Mv", "Mv")]
        public void RenamePartReturnsNullForNonKsiaOrUnchangedNames(string name, string role, string code, string pres, string find, string replace) =>
            Assert.Null(LayerNames.RenamePart(name, role, code, pres, find, replace));

        [Fact]
        public void PlanRenamesRefusesBothLayersSharingATargetIgnoringCase()
        {
            var plan = LayerNames.PlanRenames(new[] { Mv, "IC-Ss_70_30_50-M-MvDss" }, new[] { Mv, "IC-Ss_70_30_50-M-MvDss" },
                n => n == Mv ? "C-Ss_70_30_50-M-MvDss" : "c-ss_70_30_50-m-mvdss");
            Assert.Equal(2, plan.Count);
            Assert.Equal(Mv, plan[0].from);
            Assert.Equal("C-Ss_70_30_50-M-MvDss", plan[0].to);
            Assert.All(plan, p => Assert.Contains("two layers", p.refused));
        }

        [Fact]
        public void PlanRenamesRefusesANameHeldOutsideTheSelectionIgnoringCase()
        {
            var plan = LayerNames.PlanRenames(new[] { "A" }, new[] { "A", "B" }, _ => "b");
            var p = Assert.Single(plan);
            Assert.Equal("A", p.from);
            Assert.Equal("b", p.to);
            Assert.Contains("exists", p.refused);
        }

        [Fact]
        public void PlanRenamesAllowsANameVacatedByAnotherRename()
        {
            var plan = LayerNames.PlanRenames(new[] { "A", "B" }, new[] { "A", "B" }, n => n == "A" ? "b" : "C");
            Assert.Equal(new[] { ("A", "b"), ("B", "C") }, plan.Select(p => (p.from, p.to)));
            Assert.All(plan, p => Assert.Null(p.refused));
        }

        [Fact]
        public void PlanRenamesAllowsSwappingNames()
        {
            var plan = LayerNames.PlanRenames(new[] { "A", "B" }, new[] { "A", "B" }, n => n == "A" ? "B" : "A");
            Assert.Equal(new[] { ("A", "B"), ("B", "A") }, plan.Select(p => (p.from, p.to)));
            Assert.All(plan, p => Assert.Null(p.refused));
        }

        [Fact]
        public void PlanRenamesOmitsUnchangedLayersButStillReservesTheirNames()
        {
            var plan = LayerNames.PlanRenames(new[] { "A", "B" }, new[] { "A", "B" }, n => n == "A" ? "B" : null);
            var p = Assert.Single(plan);
            Assert.Equal("A", p.from);
            Assert.Contains("exists", p.refused);
            Assert.Empty(LayerNames.PlanRenames(new[] { Mv }, new[] { Mv }, _ => null));
            Assert.Empty(LayerNames.PlanRenames(Array.Empty<string>(), Array.Empty<string>(), _ => "B"));
        }

        [Fact]   // was a BUG skip (Codex 2026-11-26), fixed
        public void PlanRenamesRefusesTargetsHeldByARefusedRename()
        {
            // The last two both want E-...-AAAA, so E-...-AA stays occupied.
            var names = new[] { "E-Ss_70_30_50-M-A", "E-Ss_70_30_50-M-AA", "C-Ss_70_30_50-M-AA" };
            var plan = LayerNames.PlanRenames(names, names, n => LayerNames.RenamePart(n, "E", "", "", "A", "AA"));
            Assert.Equal(3, plan.Count);
            Assert.All(plan, p => Assert.False(string.IsNullOrEmpty(p.refused)));
        }

        [Fact]
        public void CodeIssueReportsUnknownCodeExactly()
        {
            Assert.Equal("Ss_70_30_50 is not in the Uniclass tables",
                LayerNames.CodeIssue(LayerNames.Parse(Mv), new[] { "Ss_75_10_21_88" }));
        }

        [Fact]
        public void CodeIssueNeedsAKsiaNameAndKnownTables()
        {
            LayerNameParts p = LayerNames.Parse(Mv);
            Assert.Null(LayerNames.CodeIssue(p, new[] { "Ss_70_30_50" }));
            Assert.Null(LayerNames.CodeIssue(p, null));
            Assert.Null(LayerNames.CodeIssue(p, Array.Empty<string>()));
            Assert.Null(LayerNames.CodeIssue(LayerNames.Parse("Layer1"), new[] { "Ss_70_30_50" }));
        }

        [Fact]
        public void FiltersJsonRoundTripPreservesEveryFieldAndOrder()
        {
            var filters = new[]
            {
                new LayerFilter { Name = "MV \"ducts\" \\ plan", Show = 3, Find = "Ss_70 -prof, XREF_*", Role = "E", Group = "Ss_70", Presentation = "M" },
                new LayerFilter { Name = "ICT", Show = 1, Find = "Ict*", Role = "IC", Group = "Ss_75", Presentation = "T" },
                new LayerFilter { Name = "All" },
            };
            var read = LayerNames.ReadFilters(LayerNames.WriteFilters(filters));
            Assert.Equal(filters.Length, read.Count);
            for (int i = 0; i < filters.Length; i++)
            {
                Assert.Equal(filters[i].Name, read[i].Name);
                Assert.Equal(filters[i].Show, read[i].Show);
                Assert.Equal(filters[i].Find, read[i].Find);
                Assert.Equal(filters[i].Role, read[i].Role);
                Assert.Equal(filters[i].Group, read[i].Group);
                Assert.Equal(filters[i].Presentation, read[i].Presentation);
                Assert.Equal(filters[i].Name, read[i].ToString());
            }
            Assert.Empty(LayerNames.ReadFilters(LayerNames.WriteFilters(Array.Empty<LayerFilter>())));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("null")]
        [InlineData("[]")]
        [InlineData("not json")]
        [InlineData("[{\"Name\":\"MV\"")]
        [InlineData("{}")]
        [InlineData("[{\"Show\":\"invalid\"}]")]
        public void ReadFiltersReturnsEmptyForMissingOrBadJson(string json) => Assert.Empty(LayerNames.ReadFilters(json));
    }
}
