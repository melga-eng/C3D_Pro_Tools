using C3DProTools.Features.Standards;
using Xunit;

namespace C3DProTools.Tests
{
    public class NameMergeRulesTests
    {
        private const string Drawing = "AF00020136002D-C00002-JCB-ZZ-MOA-CE-XX-531101";
        private const string Target = "KSIA_Legend";

        [Theory]
        [InlineData(Drawing, "KSIA_XREF_531101")]
        [InlineData(Drawing + "-N3", "KSIA_XREF_531101-N3")]
        public void DrawingBlockNameKeepsNumberAndRevision(string name, string expected) =>
            Assert.Equal(expected, NameMergeRules.DrawingBlockName(name));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("LEGEND BLOCK")]
        [InlineData("JCB-North Arrow")]
        [InlineData(Drawing + " Legend")]
        public void DrawingBlockNameRejectsNonDrawingNames(string name) =>
            Assert.Null(NameMergeRules.DrawingBlockName(name));

        [Fact]   // was a BUG skip (Codex 2026-11-26), fixed
        public void DrawingBlockNameRejectsAnOrdinaryNameEndingInSixDigits() =>
            Assert.Null(NameMergeRules.DrawingBlockName("Valve-531101"));

        [Fact]
        public void SingleItemIsRenamedToItsProposedName()
        {
            var item = Item("JCB-Legend");

            NameDecision decision = Assert.Single(NameMergeRules.Plan(new[] { item }));

            Assert.Same(item, decision.Item);
            Assert.Equal(NameAction.Rename, decision.Action);
            Assert.Equal(Target, decision.To);
            Assert.Null(decision.Into);
        }

        [Fact]
        public void ExistingHolderIsKeptIdenticalCopyMergesAndDifferentCopyIsNumbered()
        {
            var holder = Item(Target, fingerprint: "same", uses: 0, proposed: null);
            var identical = Item("JCB-Legend", fingerprint: "same", uses: 100);
            var different = Item("JAC-Legend", fingerprint: "different", uses: 200);

            var plan = NameMergeRules.Plan(new[] { different, identical, holder });

            Assert.Equal(2, plan.Count);
            Assert.DoesNotContain(plan, d => ReferenceEquals(d.Item, holder));
            NameDecision merge = DecisionFor(plan, identical);
            Assert.Equal(NameAction.Merge, merge.Action);
            Assert.Same(holder, merge.Into);
            Assert.Equal(Target, merge.To);
            NameDecision rename = DecisionFor(plan, different);
            Assert.Equal(NameAction.Rename, rename.Action);
            Assert.Equal(Target + "_2", rename.To);
            Assert.Equal(merge.Group, rename.Group);
        }

        [Fact]
        public void WithoutAHolderMostUsedItemKeepsTheTargetEvenWithALongerName()
        {
            var lessUsed = Item("JCB-Legend", fingerprint: "same", uses: 2);
            var mostUsed = Item("Drawing$0$JCB-Legend", fingerprint: "same", uses: 20);

            var plan = NameMergeRules.Plan(new[] { lessUsed, mostUsed });

            Assert.Equal(2, plan.Count);
            NameDecision keeper = DecisionFor(plan, mostUsed);
            Assert.Equal(NameAction.Rename, keeper.Action);
            Assert.Equal(Target, keeper.To);
            NameDecision merge = DecisionFor(plan, lessUsed);
            Assert.Equal(NameAction.Merge, merge.Action);
            Assert.Same(mostUsed, merge.Into);
            Assert.Equal(Target, merge.To);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EqualUsesPreferTheShorterNameRegardlessOfInputOrder(bool shortFirst)
        {
            var shorter = Item("JCB-Legend", uses: 5);
            var longer = Item("Drawing$0$JCB-Legend", uses: 5);
            var items = shortFirst ? new[] { shorter, longer } : new[] { longer, shorter };

            var plan = NameMergeRules.Plan(items);

            Assert.Equal(2, plan.Count);
            Assert.Equal(Target, DecisionFor(plan, shorter).To);
            Assert.Equal(NameAction.Rename, DecisionFor(plan, shorter).Action);
            Assert.Equal(Target + "_2", DecisionFor(plan, longer).To);
            Assert.Equal(NameAction.Rename, DecisionFor(plan, longer).Action);
        }

        [Theory]
        [InlineData("KSIA_Legend_2", "KSIA_Legend_3")]
        [InlineData("ksia_legend_2", "KSIA_Legend_3")]
        public void NumberingSkipsNamesAlreadyInTheDrawing(string taken, string expected)
        {
            var holder = Item(Target, fingerprint: "keeper", proposed: null);
            var different = Item("JCB-Legend", fingerprint: "other");
            var occupied = Item(taken, proposed: null);

            NameDecision decision = Assert.Single(NameMergeRules.Plan(new[] { different, holder, occupied }));

            Assert.Same(different, decision.Item);
            Assert.Equal(NameAction.Rename, decision.Action);
            Assert.Equal(expected, decision.To);
        }

        [Fact]
        public void NumberingSkipsSeveralOccupiedSuffixesAndReservesNewOnes()
        {
            var holder = Item(Target, fingerprint: "keeper", proposed: null);
            var first = Item("JCB-Legend", fingerprint: "first");
            var second = Item("JAC-Legend", fingerprint: "second");

            var plan = NameMergeRules.Plan(new[]
            {
                holder, first, second,
                Item(Target + "_2", proposed: null), Item(Target + "_3", proposed: null)
            });

            Assert.Equal(2, plan.Count);
            Assert.Equal(Target + "_4", DecisionFor(plan, first).To);
            Assert.Equal(Target + "_5", DecisionFor(plan, second).To);
            Assert.All(plan, d => Assert.Equal(NameAction.Rename, d.Action));
        }

        [Fact]
        public void BlocksAndLinetypesWithTheSameTargetNeverMergeWithEachOther()
        {
            var block = Item("JCB-Legend", fingerprint: "same", uses: 20);
            var linetype = Item("JAC-Legend", kind: "linetype", fingerprint: "same", uses: 1);

            var plan = NameMergeRules.Plan(new[] { block, linetype });

            Assert.Equal(2, plan.Count);
            Assert.All(plan, d =>
            {
                Assert.Equal(NameAction.Rename, d.Action);
                Assert.Equal(Target, d.To);
                Assert.Null(d.Into);
            });
            Assert.NotEqual(DecisionFor(plan, block).Group, DecisionFor(plan, linetype).Group);
        }

        [Fact]
        public void AHolderAndOccupiedSuffixInAnotherKindDoNotAffectTheTarget()
        {
            var block = Item("JCB-Legend", fingerprint: "same");
            var linetypeHolder = Item(Target, kind: "linetype", fingerprint: "same", proposed: null);
            var linetypeSuffix = Item(Target + "_2", kind: "linetype", proposed: null);

            NameDecision decision = Assert.Single(NameMergeRules.Plan(new[] { linetypeHolder, linetypeSuffix, block }));

            Assert.Same(block, decision.Item);
            Assert.Equal(NameAction.Rename, decision.Action);
            Assert.Equal(Target, decision.To);
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData(null, "known")]
        [InlineData("known", null)]
        [InlineData("", "")]
        public void AnUnknownFingerprintNeverAllowsAMerge(string keeperPrint, string otherPrint)
        {
            var holder = Item(Target, fingerprint: keeperPrint, proposed: null);
            var other = Item("JCB-Legend", fingerprint: otherPrint);

            NameDecision decision = Assert.Single(NameMergeRules.Plan(new[] { other, holder }));

            Assert.Same(other, decision.Item);
            Assert.Equal(NameAction.Rename, decision.Action);
            Assert.Equal(Target + "_2", decision.To);
            Assert.Null(decision.Into);
        }

        [Fact]
        public void OrderedPutsMergesBeforeRenamesAndPreservesOrderWithinEachAction()
        {
            var firstRename = new NameDecision { Action = NameAction.Rename };
            var firstMerge = new NameDecision { Action = NameAction.Merge };
            var secondRename = new NameDecision { Action = NameAction.Rename };
            var secondMerge = new NameDecision { Action = NameAction.Merge };
            var decisions = new[] { firstRename, firstMerge, secondRename, secondMerge };

            Assert.Equal(new[] { firstMerge, secondMerge, firstRename, secondRename }, NameMergeRules.Ordered(decisions));
            Assert.Equal(new[] { firstRename, firstMerge, secondRename, secondMerge }, decisions);
        }

        private static NamedItem Item(string name, string kind = "block", string fingerprint = null,
            int uses = 0, string proposed = Target) =>
            new NamedItem { Name = name, Kind = kind, Fingerprint = fingerprint, Uses = uses, Proposed = proposed };

        private static NameDecision DecisionFor(IEnumerable<NameDecision> plan, NamedItem item) =>
            Assert.Single(plan, d => ReferenceEquals(d.Item, item));
    }
}
