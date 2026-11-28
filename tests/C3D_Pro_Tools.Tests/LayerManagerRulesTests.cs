using System.Collections.Generic;
using System.Linq;
using C3DProTools.Features.Standards;
using Xunit;

namespace C3DProTools.Tests
{
    /// <summary>Layer Manager: issues, look-alike layers (consistency), and when a layer can be deleted or merged.</summary>
    public class LayerManagerRulesTests
    {
        private static LayerFacts L(string name, bool standard = true, int lw = 25, bool unused = false, int model = 0) =>
            new LayerFacts { Name = name, Standard = standard, LineWeight = lw, Unused = unused, Model = model };

        [Fact]
        public void LookAlikesIgnoreCaseSeparatorsAndXrefPrefixes()
        {
            Dictionary<string, List<string>> a = LayerManagerRules.LookAlikes(new[] { "C-DUCT", "C_Duct", "c duct", "XREF_XREF_C-GRID", "XREF_C-GRID", "Other" });
            Assert.Equal(new[] { "C_Duct", "c duct" }, a["C-DUCT"]);
            Assert.Equal(new[] { "XREF_C-GRID" }, a["XREF_XREF_C-GRID"]);
            Assert.False(a.ContainsKey("Other"));
        }

        [Fact]
        public void IssuesNameWeightUnusedAndDoubledPrefix()
        {
            Assert.Contains("name not in the KSIA form", LayerManagerRules.Issues(L("Background", standard: false)));
            Assert.Contains("XREF_ twice: XREF_C-DUCT", LayerManagerRules.Issues(L("XREF_XREF_C-DUCT", standard: false)));
            Assert.Contains("line weight 0.30 (allowed: 0.25)", LayerManagerRules.Issues(L("Z-Zz_90-M-X", lw: 30)));
            Assert.Contains("unused", LayerManagerRules.Issues(L("Z-Zz_90-M-X", unused: true)));
            Assert.Empty(LayerManagerRules.Issues(L("Z-Zz_90-M-X")));
            Assert.Empty(LayerManagerRules.Issues(new LayerFacts { Name = "x|C-DUCT", IsXref = true, LineWeight = 30 }));   // the xref's own
        }

        [Fact]
        public void DeleteOnlyWhatNothingUses()
        {
            Assert.Null(LayerManagerRules.CannotDelete(L("A", unused: true)));
            Assert.NotNull(LayerManagerRules.CannotDelete(L("0", unused: true)));
            Assert.NotNull(LayerManagerRules.CannotDelete(new LayerFacts { Name = "A", Unused = true, IsCurrent = true }));
            Assert.Contains("merge", LayerManagerRules.CannotDelete(L("A", model: 3)));
        }

        [Fact]
        public void CivilStyleReasonProtectsEvenWhenAutoCadPurgeAllowsTheLayer()
        {
            var fact = L("C-ROAD-PROF-TEXT", unused: true);
            fact.CivilUse = "used by Civil 3D style Road profile view";
            Assert.Equal(fact.CivilUse, LayerManagerRules.CannotDelete(fact));
            fact.Model = 3;
            Assert.Equal(fact.CivilUse, LayerManagerRules.CannotDelete(fact));
        }

        [Fact]
        public void MergeRefusesLayersFrozenInAViewport()
        {
            Assert.Null(LayerManagerRules.CannotMerge(new[] { L("A"), L("B") }, "C"));
            Assert.NotNull(LayerManagerRules.CannotMerge(new[] { new LayerFacts { Name = "A", FrozenInViewports = 2 } }, "C"));
            Assert.NotNull(LayerManagerRules.CannotMerge(new[] { L("0") }, "C"));
            Assert.NotNull(LayerManagerRules.CannotMerge(new[] { L("A") }, " "));
        }
    }
}
