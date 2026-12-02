using System.Collections.Generic;
using System.Linq;
using C3DProTools.Features.Standards;
using Xunit;

namespace C3DProTools.Tests
{
    public class StyleNameRulesTests
    {
        private const string SampleDrawingNumber = "SW00650052000D-C00002-JCB-ZZ-DWG-EL-XX-462124";

        private static StyleNameEntry Entry(
            string name,
            string collection = "Pipe Styles",
            string category = "Pipe › Styles",
            string kind = "PipeStyle",
            int uses = 0,
            bool child = false,
            bool isProtected = false,
            string look = "look-a",
            string id = null) => new StyleNameEntry
        {
            Id = id ?? name + "@" + collection,
            Collection = collection,
            Category = category,
            Kind = kind,
            Name = name,
            Uses = uses,
            Child = child,
            Protected = isProtected,
            Look = look
        };

        private static StyleNameRule Rule(
            string newPrefix = "KSIA_",
            DifferentLook whenDifferent = DifferentLook.Merge,
            bool addToOthers = false,
            string suffix = "_1",
            params string[] remove) => new StyleNameRule
        {
            Remove = remove.ToList(),
            NewPrefix = newPrefix,
            AddToOthers = addToOthers,
            WhenDifferent = whenDifferent,
            Suffix = suffix
        };

        // ── Rule 1: Prefix detection & FindPrefixes ──────────────────────────────

        [Theory]
        [InlineData("JCB_Pipe", "JCB_")]
        [InlineData("FCC_Duct", "FCC_")]
        [InlineData("JAC-Line", "JAC-")]
        [InlineData("JCB Duct", "JCB ")]
        [InlineData("drawing$0$Pipe", StyleNameRules.BoundXref)]
        [InlineData("drawing$0$sub$1$Pipe", StyleNameRules.BoundXref)]
        [InlineData(SampleDrawingNumber + " Legend", StyleNameRules.DrawingNumber)]
        public void PrefixOfFindsCompanyCodesSpacesAndMarkers(string name, string expected) =>
            Assert.Equal(expected, StyleNameRules.PrefixOf(name));

        [Theory]
        [InlineData("Major Contours")]
        [InlineData("No Display")]
        [InlineData("Standard")]
        [InlineData("$Audit")]
        [InlineData("$0$JCB_Pipe")]
        [InlineData("")]
        [InlineData(null)]
        public void PrefixOfIgnoresLowerCaseWordsInternalDollarNamesAndEmpty(string name) =>
            Assert.Null(StyleNameRules.PrefixOf(name));

        [Fact]
        public void FindPrefixesSuggestsCompanyCodesAndMarkersAndMarksTargetNotSuggested()
        {
            var styles = new[]
            {
                Entry("JCB_A"),
                Entry("JCB_B"),
                Entry("FCC_A"),
                Entry("FCC_B"),
                Entry("JAC-A"),
                Entry("JAC-B"),
                Entry("JCB Duct"),
                Entry("JCB Conduit"),
                Entry("KSIA_Pipe"),
                Entry("xref$0$One"),
                Entry(SampleDrawingNumber + " Legend"),
                Entry("Major Contours"),
                Entry("No Display"),
                Entry("$Internal"),
                Entry("PRO_Protected", isProtected: true),
                Entry("PRO_Protected2", isProtected: true),
            };

            List<FoundPrefix> found = StyleNameRules.FindPrefixes(styles, target: "KSIA_", minStyles: 2);

            Assert.Contains(found, f => f.Prefix == "JCB_" && f.Suggested && !f.IsTarget && f.Styles == 2);
            Assert.Contains(found, f => f.Prefix == "FCC_" && f.Suggested && !f.IsTarget && f.Styles == 2);
            Assert.Contains(found, f => f.Prefix == "JAC-" && f.Suggested && !f.IsTarget && f.Styles == 2);
            // Listed, not ticked: a capital code before a space is also how Civil 3D's own names start (PI, EG, FG, LDT).
            Assert.Contains(found, f => f.Prefix == "JCB " && !f.Suggested && !f.IsTarget && f.Styles == 2);
            Assert.Contains(found, f => f.Prefix == StyleNameRules.BoundXref && f.Suggested && !f.IsTarget && f.Styles == 1);
            Assert.Contains(found, f => f.Prefix == StyleNameRules.DrawingNumber && f.Suggested && !f.IsTarget && f.Styles == 1);

            FoundPrefix targetRow = Assert.Single(found, f => f.Prefix == "KSIA_");
            Assert.True(targetRow.IsTarget);
            Assert.False(targetRow.Suggested);
            Assert.Equal(1, targetRow.Styles);

            Assert.DoesNotContain(found, f => f.Prefix == "PRO_");
            Assert.DoesNotContain(found, f => f.Prefix == "$");
        }

        [Fact]
        public void FindPrefixesDoesNotSuggestCivilDefaultNamesBeforeASpace()
        {
            var styles = new[] { Entry("PI Point"), Entry("PI Index-PI E.N.-Above"), Entry("EG Elevations"), Entry("EG Section Labels"),
                Entry("LDT Sections"), Entry("LDT EG Elevation") };
            List<FoundPrefix> found = StyleNameRules.FindPrefixes(styles, target: "KSIA_", minStyles: 2);
            Assert.Equal(3, found.Count);
            Assert.All(found, f => Assert.False(f.Suggested));
        }

        [Fact]
        public void FindPrefixesDoesNotSuggestNonCompanyLowercasePrefix()
        {
            var styles = new[] { Entry("abc_One"), Entry("abc_Two") };

            FoundPrefix row = Assert.Single(StyleNameRules.FindPrefixes(styles, target: "KSIA_", minStyles: 2));
            Assert.Equal("abc_", row.Prefix);
            Assert.False(row.Suggested);
            Assert.False(row.IsTarget);
        }

        [Fact]
        public void FindPrefixesOmitsBelowMinStylesExceptMarkersAndTarget()
        {
            var styles = new[]
            {
                Entry("ONE_Single"),
                Entry("TWO_First"),
                Entry("TWO_Second"),
                Entry("KSIA_TargetSingle"),
                Entry("xref$0$Single"),
                Entry(SampleDrawingNumber + " Single")
            };

            List<FoundPrefix> found = StyleNameRules.FindPrefixes(styles, target: "KSIA_", minStyles: 2);

            Assert.DoesNotContain(found, f => f.Prefix == "ONE_");
            Assert.Contains(found, f => f.Prefix == "TWO_" && f.Styles == 2);
            Assert.Contains(found, f => f.Prefix == "KSIA_" && f.IsTarget);
            Assert.Contains(found, f => f.Prefix == StyleNameRules.BoundXref);
            Assert.Contains(found, f => f.Prefix == StyleNameRules.DrawingNumber);
        }

        [Fact]
        public void FindPrefixesIgnoresProtectedStylesInCounts()
        {
            var styles = new[]
            {
                Entry("JCB_Live"),
                Entry("JCB_Prot1", isProtected: true),
                Entry("JCB_Prot2", isProtected: true)
            };

            // Only 1 non-protected style with JCB_, so below minStyles=2 it is omitted.
            Assert.Empty(StyleNameRules.FindPrefixes(styles, target: "KSIA_", minStyles: 2));

            // With minStyles=1, only the 1 non-protected style is counted.
            FoundPrefix row = Assert.Single(StyleNameRules.FindPrefixes(styles, target: "KSIA_", minStyles: 1));
            Assert.Equal(1, row.Styles);
        }

        [Fact]
        public void FindPrefixesAcrossDrawingsCountsDrawingsPerPrefix()
        {
            var drawing1 = new[] { Entry("JCB_A"), Entry("JCB_B"), Entry("FCC_A"), Entry("KSIA_A") };
            var drawing2 = new[] { Entry("jcb_C"), Entry("xref$0$X") };
            var drawing3 = new[] { Entry("JCB_D"), Entry("ONE_X") };

            var found = StyleNameRules.FindPrefixes(new[] { drawing1, drawing2, drawing3 }, target: "KSIA_", minStyles: 2);

            var jcb = Assert.Single(found, r => r.prefix.Prefix.Equals("JCB_", System.StringComparison.OrdinalIgnoreCase));
            Assert.Equal(3, jcb.drawings);
            Assert.Equal(4, jcb.prefix.Styles);

            var xref = Assert.Single(found, r => r.prefix.Prefix == StyleNameRules.BoundXref);
            Assert.Equal(1, xref.drawings);
            Assert.Equal(1, xref.prefix.Styles);

            var target = Assert.Single(found, r => r.prefix.IsTarget);
            Assert.Equal(1, target.drawings);

            Assert.DoesNotContain(found, r => r.prefix.Prefix == "FCC_");
            Assert.DoesNotContain(found, r => r.prefix.Prefix == "ONE_");
        }

        [Fact]
        public void FindPrefixesAcrossDrawingsListsButDoesNotTickOneOffNames()
        {
            // ISO-25 (a default dimension style) in every drawing is a name, not a company's prefix.
            var a = new[] { Entry("ISO-25"), Entry("FCC_A"), Entry("FCC_B") };
            var b = new[] { Entry("ISO-25"), Entry("FCC_C") };
            var found = StyleNameRules.FindPrefixes(new[] { a, b }, target: "KSIA_", minStyles: 2);
            var iso = Assert.Single(found, r => r.prefix.Prefix == "ISO-");
            Assert.False(iso.prefix.Suggested);
            Assert.Equal(2, iso.drawings);
            Assert.True(Assert.Single(found, r => r.prefix.Prefix == "FCC_").prefix.Suggested);
        }

        // ── Rule 2: NewName ───────────────────────────────────────────────────────

        [Theory]
        [InlineData("JCB_Pipe", "KSIA_Pipe")]
        [InlineData("jcb_Pipe", "KSIA_Pipe")]
        [InlineData("JCB_FCC_X", "KSIA_X")]
        [InlineData("JCB_JCB_X", "KSIA_X")]
        [InlineData("JCB_KSIA_X", "KSIA_X")]
        [InlineData("JCB Duct", "KSIA_Duct")]
        [InlineData("dwg$0$JCB_X", "KSIA_X")]
        [InlineData(SampleDrawingNumber + " JCB_Legend", "KSIA_Legend")]
        public void NewNameStripsPrefixesAndAddsNewPrefixWithoutDoubling(string input, string expected)
        {
            StyleNameRule rule = Rule(
                newPrefix: "KSIA_",
                remove: new[] { "JCB_", "FCC_", "JCB ", StyleNameRules.BoundXref, StyleNameRules.DrawingNumber });

            Assert.Equal(expected, StyleNameRules.NewName(input, rule));
        }

        [Fact]
        public void NewNameWithEmptyNewPrefixOnlyRemovesChosenPrefixes()
        {
            StyleNameRule rule = Rule(newPrefix: "", remove: new[] { "JCB_", "FCC_" });
            Assert.Equal("X", StyleNameRules.NewName("JCB_FCC_X", rule));
        }

        [Fact]
        public void NewNameLeavesUnmatchedNamesAloneUnlessAddToOthers()
        {
            StyleNameRule leave = Rule(newPrefix: "KSIA_", addToOthers: false, remove: "JCB_");
            Assert.Equal("Standard", StyleNameRules.NewName("Standard", leave));
            Assert.Equal("FCC_Pipe", StyleNameRules.NewName("FCC_Pipe", leave));

            StyleNameRule add = Rule(newPrefix: "KSIA_", addToOthers: true, remove: "JCB_");
            Assert.Equal("KSIA_Standard", StyleNameRules.NewName("Standard", add));
            Assert.Equal("KSIA_Pipe", StyleNameRules.NewName("KSIA_Pipe", add));
            Assert.Equal("$Internal", StyleNameRules.NewName("$Internal", add));
        }

        [Theory]
        [InlineData("JCB_")]
        [InlineData("JCB_---")]
        [InlineData("dwg$0$")]
        [InlineData(SampleDrawingNumber + " ")]
        public void NewNameKeepsOriginalWhenNothingWouldBeLeft(string input)
        {
            StyleNameRule rule = Rule(
                newPrefix: "KSIA_",
                remove: new[] { "JCB_", StyleNameRules.BoundXref, StyleNameRules.DrawingNumber });

            Assert.Equal(input, StyleNameRules.NewName(input, rule));
        }

        // ── Rule 3: Plan ──────────────────────────────────────────────────────────

        [Fact]
        public void PlanGroupsCaseInsensitivelyWithinSameCollection()
        {
            StyleNameEntry keeper = Entry("JCB_Pipe", uses: 5, look: "same");
            StyleNameEntry other = Entry("FCC_pipe", uses: 1, look: "same");
            StyleNameRule rule = Rule("KSIA_", remove: new[] { "JCB_", "FCC_" });

            List<StyleNameDecision> plan = StyleNameRules.Plan(new[] { keeper, other }, rule);

            Assert.Equal(2, plan.Count);
            StyleNameDecision merge = Assert.Single(plan, d => d.Act == StyleNameAct.Merge);
            StyleNameDecision rename = Assert.Single(plan, d => d.Act == StyleNameAct.Rename);
            Assert.Same(other, merge.Item);
            Assert.Same(keeper, merge.Into);
            Assert.Equal("KSIA_Pipe", merge.NewName);
            Assert.Same(keeper, rename.Item);
            Assert.True(rename.Keeper);
            Assert.Equal("KSIA_Pipe", rename.NewName);
            Assert.Equal(rename.Group, merge.Group);
            Assert.False(string.IsNullOrEmpty(rename.Group));
        }

        [Fact]
        public void PlanKeeperPrefersProtectedThenMostUsesThenTargetNameThenNewPrefix()
        {
            StyleNameRule rule = Rule("KSIA_", remove: new[] { "JCB_", "FCC_", "KSIA_" });

            // 1. Protected wins over higher Uses.
            StyleNameEntry prot = Entry("Standard", uses: 0, isProtected: true, look: "a");
            StyleNameEntry busy = Entry("JCB_Standard", uses: 50, look: "a");
            List<StyleNameDecision> protPlan = StyleNameRules.Plan(
                new[] { busy, prot },
                Rule(newPrefix: "", remove: "JCB_"));
            StyleNameDecision mergeIntoProt = Assert.Single(protPlan);
            Assert.Same(busy, mergeIntoProt.Item);
            Assert.Same(prot, mergeIntoProt.Into);

            // 2. Most Uses wins.
            StyleNameEntry low = Entry("KSIA_Valve", uses: 2, look: "a");
            StyleNameEntry high = Entry("JCB_Valve", uses: 10, look: "a");
            List<StyleNameDecision> usesPlan = StyleNameRules.Plan(
                new[] { low, high },
                Rule("KSIA_", remove: "JCB_"));
            Assert.Same(high, Assert.Single(usesPlan, d => d.Act == StyleNameAct.Merge).Into);

            // 3. Tie on Uses: already named target name wins, and unchanged keeper is not listed.
            StyleNameEntry hasTarget = Entry("KSIA_Manhole", uses: 5, look: "a");
            StyleNameEntry prefixed = Entry("JCB_Manhole", uses: 5, look: "a");
            List<StyleNameDecision> targetTiePlan = StyleNameRules.Plan(
                new[] { prefixed, hasTarget },
                Rule("KSIA_", remove: "JCB_"));
            StyleNameDecision onlyMerge = Assert.Single(targetTiePlan);
            Assert.Same(prefixed, onlyMerge.Item);
            Assert.Same(hasTarget, onlyMerge.Into);

            // 4. Tie on Uses and neither already named target: starts with NewPrefix wins.
            StyleNameEntry startsNew = Entry("KSIA_JCB_Gate", uses: 5, look: "a");
            StyleNameEntry otherPrefixed = Entry("FCC_Gate", uses: 5, look: "a");
            List<StyleNameDecision> prefixTiePlan = StyleNameRules.Plan(
                new[] { otherPrefixed, startsNew },
                rule);
            Assert.Same(startsNew, Assert.Single(prefixTiePlan, d => d.Act == StyleNameAct.Merge).Into);
        }

        [Fact]
        public void PlanLookComparisonDrivesLooksDifferentMergeAndUniqueSuffixes()
        {
            StyleNameEntry keeper = Entry("KSIA_Pipe", uses: 10, look: "L1");
            StyleNameEntry sameLook = Entry("JCB_Pipe", uses: 1, look: "L1");
            StyleNameEntry diffLook = Entry("FCC_Pipe", uses: 1, look: "L2");
            StyleNameEntry nullLook = Entry("JAC_Pipe", uses: 1, look: null);

            StyleNameRule mergeRule = Rule("KSIA_", DifferentLook.Merge, remove: new[] { "JCB_", "FCC_", "JAC_" });
            List<StyleNameDecision> mergePlan = StyleNameRules.Plan(new[] { keeper, sameLook, diffLook, nullLook }, mergeRule);

            Assert.Equal(3, mergePlan.Count);
            Assert.All(mergePlan, d => Assert.Equal(StyleNameAct.Merge, d.Act));
            Assert.False(Assert.Single(mergePlan, d => d.Item == sameLook).LooksDifferent);
            Assert.True(Assert.Single(mergePlan, d => d.Item == diffLook).LooksDifferent);
            Assert.True(Assert.Single(mergePlan, d => d.Item == nullLook).LooksDifferent);

            StyleNameRule suffixRule = Rule("KSIA_", DifferentLook.KeepWithSuffix, remove: new[] { "JCB_", "FCC_", "JAC_" });
            List<StyleNameDecision> suffixPlan = StyleNameRules.Plan(new[] { keeper, sameLook, diffLook, nullLook }, suffixRule);

            Assert.Equal(3, suffixPlan.Count);
            Assert.Equal(StyleNameAct.Merge, Assert.Single(suffixPlan, d => d.Item == sameLook).Act);
            StyleNameDecision s1 = Assert.Single(suffixPlan, d => d.Item == diffLook);
            StyleNameDecision s2 = Assert.Single(suffixPlan, d => d.Item == nullLook);
            Assert.Equal(StyleNameAct.Suffix, s1.Act);
            Assert.Equal(StyleNameAct.Suffix, s2.Act);
            Assert.True(s1.LooksDifferent);
            Assert.True(s2.LooksDifferent);
            Assert.Equal("KSIA_Pipe_1", s1.NewName);
            Assert.Equal("KSIA_Pipe_1_2", s2.NewName);

            // Existing "_1" in same collection forces first suffix to "_1_2".
            StyleNameEntry existingOne = Entry("KSIA_Pipe_1", uses: 1, look: "L9");
            List<StyleNameDecision> avoidPlan = StyleNameRules.Plan(
                new[] { keeper, diffLook, existingOne },
                suffixRule);
            Assert.Equal("KSIA_Pipe_1_2", Assert.Single(avoidPlan).NewName);
        }

        [Fact]
        public void PlanEmptyLookCountsAsNotComparedNotSame()
        {
            StyleNameEntry keeper = Entry("KSIA_Pipe", uses: 5, look: "");
            StyleNameEntry other = Entry("JCB_Pipe", uses: 1, look: "");

            StyleNameDecision decision = Assert.Single(StyleNameRules.Plan(
                new[] { keeper, other },
                Rule("KSIA_", DifferentLook.KeepWithSuffix, remove: "JCB_")));

            Assert.Equal(StyleNameAct.Suffix, decision.Act);
            Assert.True(decision.LooksDifferent);
        }

        [Fact]
        public void PlanNeverMergesChildDifferentKindOrProtectedOther()
        {
            StyleNameEntry keeper = Entry("KSIA_Label", uses: 10, kind: "PipeLabel", look: "same");
            StyleNameEntry childOther = Entry("JCB_Label", uses: 1, kind: "PipeLabel", child: true, look: "same");
            StyleNameEntry diffKindOther = Entry("FCC_Label", uses: 1, kind: "StructureLabel", look: "same");

            StyleNameRule rule = Rule("KSIA_", DifferentLook.Merge, remove: new[] { "JCB_", "FCC_" });
            List<StyleNameDecision> plan = StyleNameRules.Plan(new[] { keeper, childOther, diffKindOther }, rule);

            Assert.Equal(2, plan.Count);
            Assert.Equal(StyleNameAct.Suffix, Assert.Single(plan, d => d.Item == childOther).Act);
            Assert.Equal(StyleNameAct.Suffix, Assert.Single(plan, d => d.Item == diffKindOther).Act);

            // Protected other in a clash group is not listed at all.
            StyleNameEntry protKeeper = Entry("Standard", uses: 10, isProtected: true, look: "same");
            StyleNameEntry protOther = Entry("standard", uses: 1, isProtected: true, look: "same");
            Assert.Empty(StyleNameRules.Plan(new[] { protKeeper, protOther }, Rule("KSIA_", remove: "JCB_")));

            StyleNameEntry protUpper = Entry("Standard", uses: 10, isProtected: true, look: "same");
            StyleNameEntry normalOther = Entry("JCB_Standard", uses: 1, isProtected: false, look: "same");
            StyleNameEntry protSecond = Entry("STANDARD", uses: 2, isProtected: true, look: "same");
            List<StyleNameDecision> mixedProt = StyleNameRules.Plan(
                new[] { protUpper, protSecond, normalOther },
                Rule(newPrefix: "", remove: "JCB_"));
            StyleNameDecision onlyNormal = Assert.Single(mixedProt);
            Assert.Same(normalOther, onlyNormal.Item);

            // Child keeper also cannot absorb another style via Merge.
            StyleNameEntry childKeeper = Entry("KSIA_Child", uses: 10, kind: "PipeLabel", child: true, look: "same");
            StyleNameEntry childOther2 = Entry("JCB_Child", uses: 1, kind: "PipeLabel", child: false, look: "same");
            StyleNameDecision childKeeperDecision = Assert.Single(StyleNameRules.Plan(
                new[] { childKeeper, childOther2 },
                Rule("KSIA_", DifferentLook.Merge, remove: "JCB_")));
            Assert.Equal(StyleNameAct.Suffix, childKeeperDecision.Act);
        }

        [Fact]
        public void PlanKeepsDifferentCollectionsSeparate()
        {
            StyleNameEntry pipe = Entry("JCB_Std", collection: "Pipe Styles", uses: 1);
            StyleNameEntry structure = Entry("FCC_Std", collection: "Structure Styles", uses: 10);

            List<StyleNameDecision> plan = StyleNameRules.Plan(
                new[] { pipe, structure },
                Rule("KSIA_", remove: new[] { "JCB_", "FCC_" }));

            Assert.Equal(2, plan.Count);
            Assert.All(plan, d =>
            {
                Assert.Equal(StyleNameAct.Rename, d.Act);
                Assert.Equal("KSIA_Std", d.NewName);
                Assert.Null(d.Into);
                Assert.Equal("", d.Group);
            });
        }

        [Fact]
        public void PlanLeavesPreExistingCaseClashAndUnchangedStylesAlone()
        {
            StyleNameEntry upper = Entry("KSIA_Pipe", uses: 2);
            StyleNameEntry lower = Entry("ksia_pipe", uses: 1);
            StyleNameEntry untouched = Entry("Standard", uses: 3);

            List<StyleNameDecision> plan = StyleNameRules.Plan(
                new[] { upper, lower, untouched },
                Rule("KSIA_", addToOthers: false, remove: "JCB_"));

            Assert.Empty(plan);
        }

        [Fact]
        public void PlanOrdersMergesThenSuffixedThenRenames()
        {
            StyleNameEntry keeper = Entry("JCB_Pipe", uses: 10, kind: "Pipe", look: "L1");
            StyleNameEntry mergeable = Entry("FCC_Pipe", uses: 1, kind: "Pipe", look: "L1");
            StyleNameEntry suffixed = Entry("JAC_Pipe", uses: 1, kind: "Structure", look: "L1");
            StyleNameEntry soloRename = Entry("JCB_Valve", uses: 1, kind: "Pipe", look: "L1");
            StyleNameEntry unchanged = Entry("Standard", uses: 1, kind: "Pipe", look: "L1");

            List<StyleNameDecision> plan = StyleNameRules.Plan(
                new[] { soloRename, unchanged, suffixed, keeper, mergeable },
                Rule("KSIA_", DifferentLook.Merge, remove: new[] { "JCB_", "FCC_", "JAC_" }));

            Assert.Equal(4, plan.Count);
            Assert.Equal(StyleNameAct.Merge, plan[0].Act);
            Assert.Equal(StyleNameAct.Suffix, plan[1].Act);
            Assert.Equal(StyleNameAct.Rename, plan[2].Act);
            Assert.Equal(StyleNameAct.Rename, plan[3].Act);
            Assert.DoesNotContain(plan, d => d.Item == unchanged);
        }

        // ── Rule 4: SetAct ────────────────────────────────────────────────────────

        [Fact]
        public void SetActSwitchesBetweenMergeAndSuffixAndRespectsRestrictions()
        {
            StyleNameEntry keeper = Entry("JCB_Pipe", uses: 10, kind: "Pipe", look: "L1");
            StyleNameEntry mergeable = Entry("FCC_Pipe", uses: 1, kind: "Pipe", look: "L2");
            StyleNameEntry child = Entry("JAC_Pipe", uses: 1, kind: "Pipe", child: true, look: "L1");
            StyleNameEntry diffKind = Entry("ABC_Pipe", uses: 1, kind: "Other", look: "L1");
            StyleNameEntry solo = Entry("JCB_Solo", uses: 1, kind: "Pipe", look: "L1");
            StyleNameRule rule = Rule("KSIA_", DifferentLook.Merge, remove: new[] { "JCB_", "FCC_", "JAC_", "ABC_" });
            var styles = new[] { keeper, mergeable, child, diffKind, solo };

            List<StyleNameDecision> plan = StyleNameRules.Plan(styles, rule);
            StyleNameDecision keeperDecision = Assert.Single(plan, d => d.Item == keeper);
            StyleNameDecision mergeDecision = Assert.Single(plan, d => d.Item == mergeable);
            StyleNameDecision childDecision = Assert.Single(plan, d => d.Item == child);
            StyleNameDecision diffKindDecision = Assert.Single(plan, d => d.Item == diffKind);
            StyleNameDecision soloDecision = Assert.Single(plan, d => d.Item == solo);

            // Cannot switch keeper, non-group rename, or to Rename, or to same Act.
            Assert.False(StyleNameRules.SetAct(keeperDecision, StyleNameAct.Suffix, rule, styles, plan));
            Assert.False(StyleNameRules.SetAct(soloDecision, StyleNameAct.Suffix, rule, styles, plan));
            Assert.False(StyleNameRules.SetAct(mergeDecision, StyleNameAct.Rename, rule, styles, plan));
            Assert.False(StyleNameRules.SetAct(mergeDecision, StyleNameAct.Merge, rule, styles, plan));

            // Child and different-kind cannot switch to Merge.
            Assert.False(StyleNameRules.SetAct(childDecision, StyleNameAct.Merge, rule, styles, plan));
            Assert.Equal(StyleNameAct.Suffix, childDecision.Act);
            Assert.False(StyleNameRules.SetAct(diffKindDecision, StyleNameAct.Merge, rule, styles, plan));
            Assert.Equal(StyleNameAct.Suffix, diffKindDecision.Act);

            // Mergeable can switch Merge -> Suffix, staying unique against existing Suffixes ("_1", "_1_2") -> "_1_3".
            Assert.True(StyleNameRules.SetAct(mergeDecision, StyleNameAct.Suffix, rule, styles, plan));
            Assert.Equal(StyleNameAct.Suffix, mergeDecision.Act);
            Assert.Equal("KSIA_Pipe_1_3", mergeDecision.NewName);

            // And can switch back Suffix -> Merge.
            Assert.True(StyleNameRules.SetAct(mergeDecision, StyleNameAct.Merge, rule, styles, plan));
            Assert.Equal(StyleNameAct.Merge, mergeDecision.Act);
            Assert.Equal("KSIA_Pipe", mergeDecision.NewName);
        }

        [Fact]
        public void SetActSuffixAvoidsExistingAndPlannedNamesInSameCollection()
        {
            StyleNameEntry keeper = Entry("KSIA_Pipe", uses: 10, look: "L1");
            StyleNameEntry member = Entry("JCB_Pipe", uses: 1, look: "L2");
            StyleNameEntry existingUnchanged = Entry("KSIA_Pipe_1", uses: 1, look: "L3");
            StyleNameEntry plannedRename = Entry("JCB_Pipe_1_2", uses: 1, look: "L4");
            StyleNameRule rule = Rule("KSIA_", DifferentLook.Merge, remove: "JCB_");
            var styles = new[] { keeper, member, existingUnchanged, plannedRename };

            List<StyleNameDecision> plan = StyleNameRules.Plan(styles, rule);
            StyleNameDecision memberDecision = Assert.Single(plan, d => d.Item == member);

            Assert.True(StyleNameRules.SetAct(memberDecision, StyleNameAct.Suffix, rule, styles, plan));
            Assert.Equal("KSIA_Pipe_1_3", memberDecision.NewName);
        }
    
        // ── Review findings (Antigravity end review, 2026-12-02) ─────────────────────

        private static readonly StyleNameRule Ksia = new StyleNameRule { Remove = new List<string> { "JCB_" }, NewPrefix = "KSIA_" };

        [Fact]
        public void KeptStyleKeepsItsOwnSpellingOnATie()
        {
            // JCB_pipe first in the list, KSIA_Pipe kept (already named so): KSIA_Pipe is not re-cased to KSIA_pipe.
            var styles = new List<StyleNameEntry> { Entry("JCB_pipe", uses: 1, look: "a"), Entry("KSIA_Pipe", uses: 1, look: "a") };
            var plan = StyleNameRules.Plan(styles, Ksia);
            Assert.DoesNotContain(plan, d => d.Item.Name == "KSIA_Pipe");
            var merge = Assert.Single(plan, d => d.Act == StyleNameAct.Merge);
            Assert.Equal("KSIA_Pipe", merge.NewName);
        }

        [Fact]
        public void ProtectedKeeperIsNeverRenamed()
        {
            var rule = new StyleNameRule { Remove = new List<string> { "JCB_" }, NewPrefix = "" };
            var styles = new List<StyleNameEntry> { Entry("JCB_standard", uses: 5, look: "a"), Entry("Standard", isProtected: true, look: "a") };
            var plan = StyleNameRules.Plan(styles, rule);
            Assert.DoesNotContain(plan, d => d.Item.Name == "Standard");
            Assert.Equal("Standard", Assert.Single(plan).NewName);
        }

        [Fact]
        public void ParentWithUsedChildStylesIsNotMerged()
        {
            var parentJcb = Entry("JCB_Label", collection: "Labels", look: "a", id: "P1");
            var parentKsia = Entry("KSIA_Label", collection: "Labels", uses: 3, look: "a", id: "P2");
            var usedChild = Entry("Child", collection: "Labels/JCB_LABEL", child: true, uses: 2, id: "C1");
            usedChild.Parent = "P1";
            var plan = StyleNameRules.Plan(new List<StyleNameEntry> { parentJcb, parentKsia, usedChild }, Ksia);
            var d = Assert.Single(plan, x => x.Item == parentJcb);
            Assert.Equal(StyleNameAct.Suffix, d.Act);
            Assert.NotNull(d.NoMerge);
            Assert.False(StyleNameRules.SetAct(d, StyleNameAct.Merge, Ksia, new List<StyleNameEntry> { parentJcb, parentKsia, usedChild }, plan));
        }

        [Fact]
        public void ChildrenOfAMergedParentGoWithIt()
        {
            var parentJcb = Entry("JCB_Label", collection: "Labels", look: "a", id: "P1");
            var parentKsia = Entry("KSIA_Label", collection: "Labels", uses: 3, look: "a", id: "P2");
            var child = Entry("JCB_Child", collection: "Labels/JCB_LABEL", child: true, id: "C1");
            child.Parent = "P1";
            var styles = new List<StyleNameEntry> { parentJcb, parentKsia, child };
            var plan = StyleNameRules.Plan(styles, Ksia);
            Assert.Equal(StyleNameAct.Merge, Assert.Single(plan, x => x.Item == parentJcb).Act);
            Assert.DoesNotContain(plan, x => x.Item == child);
            Assert.Same(child, Assert.Single(StyleNameRules.GoneWithParent(styles, plan)));
        }
}
}
