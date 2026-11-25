using C3DProTools.Features.Standards;
using Xunit;

namespace C3DProTools.Tests
{
    /// <summary>Name prefixes (KSIA_), bound xref layers (XREF_) and revision letters, from the IFC drawing 462124-N3.</summary>
    public class NamePrefixTests
    {
        [Theory]
        [InlineData("JAC-SCALE-DYN", "KSIA_SCALE-DYN")]
        [InlineData("JCB-TTB_KSIAATTRIBUTES_A1", "KSIA_TTB_KSIAATTRIBUTES_A1")]
        [InlineData("JCB-TMP_DWG_Title_A1", "KSIA_TMP_DWG_Title_A1")]
        [InlineData("JCP_Section Marker", "KSIA_Section Marker")]
        [InlineData("NCRD_ICT Network_N2 (AGC Modified)$0$Manhole Type C", "KSIA_Manhole Type C")]
        [InlineData("SW00650052000D-C00002-JCB-ZZ-DWG-EL-XX-462124 Legend", "KSIA_Legend")]
        [InlineData("Plan$0$JAC-North Arrow", "KSIA_North Arrow")]
        [InlineData("KSIA-North Arrow$0$x", "KSIA_x")]
        public void ForeignPrefixesBecomeKsia(string name, string expected) => Assert.Equal(expected, NamePrefix.Proposed(name));

        [Theory]
        [InlineData("KSIA_SCALE-DYN")]
        [InlineData("LEGEND BLOCK")]
        [InlineData("Health & Safety block")]
        [InlineData("CutSheetPlan")]
        [InlineData("JACKET")]                       // a word, not the JAC prefix
        [InlineData("$0$EdgeColorOff")]              // AutoCAD's internal per-viewport visual styles (330 in TEST DRAWING)
        [InlineData("SW00650052000D-C00002-JCB-ZZ-DWG-EL-XX-462124")] // a drawing number alone (an xref): not renamed
        public void OtherNamesStay(string name) => Assert.Null(NamePrefix.Proposed(name));

        [Theory]
        [InlineData("AF00020136002D-C00002-JCB-ZZ-MOA-CE-XX-001015", true)]   // TEST DRAWING: an xref inserted as a block
        [InlineData("SW00670060000D-C00002-JCB-ZZ-MOD-IC-XX-000501-N4", true)]
        [InlineData("SW00650052000D-C00002-JCB-ZZ-DWG-EL-XX-462124 Legend", false)] // a name is left: KSIA_Legend
        [InlineData("NCRD_ICT_CCTV-POLE", false)]
        public void BlocksNamedAfterADrawing(string name, bool alone) => Assert.Equal(alone, NamePrefix.IsDrawingName(name));

        [Theory]
        [InlineData("JCB-TMP_DWG_Title_A1$0$CENTER", "KSIA_CENTER")]   // IFC 462124: bound linetypes
        [InlineData("AF00020136002D-C00002-JCB-ZZ-MOA-CE-XX-001501$0$Standard", "KSIA_Standard")]
        public void LinetypesAndStylesToo(string name, string expected) => Assert.Equal(expected, NamePrefix.Proposed(name));

        [Theory]
        [InlineData("NCRD_ICT Network_N2 (AGC Modified)$0$C-ANNO-DIM", "XREF_C-ANNO-DIM")]
        [InlineData("A$0$B$1$O-Ss_50_35_06_14-M-IctManholeTypeC", "XREF_O-Ss_50_35_06_14-M-IctManholeTypeC")]
        [InlineData("C-Ss_55-M-Pipe", null)]
        [InlineData("Tile 105$0$XREF_C-DUCT", "XREF_C-DUCT")]            // bound again after an earlier clean: XREF_ once
        [InlineData("A$0$XREF_XREF_C-DUCT", "XREF_C-DUCT")]
        public void BoundXrefLayers(string layer, string expected) => Assert.Equal(expected, NamePrefix.XrefLayerName(layer));

        [Theory]
        [InlineData("XREF_XREF_C-DUCT", "XREF_C-DUCT")]                   // the doubled prefix you found
        [InlineData("xref_XREF_XREF_C-DUCT", "XREF_C-DUCT")]
        [InlineData("XREF_C-DUCT", null)]                                 // already right
        [InlineData("C-DUCT", null)]
        public void XrefPrefixOnce(string layer, string expected) => Assert.Equal(expected, NamePrefix.XrefTarget(layer));

        [Theory]
        [InlineData("KSIA_KSIA_SCALE-DYN", "KSIA_SCALE-DYN")]
        [InlineData("JCB-KSIA_KSIA_Legend", "KSIA_Legend")]
        public void KsiaPrefixOnce(string name, string expected) => Assert.Equal(expected, NamePrefix.Proposed(name));

        [Theory]
        [InlineData("JCB-TTB_KSIAATTRIBUTES_A1", "KSIA_TTB_KSIAATTRIBUTES_A1", true)]
        [InlineData("JCB-TTB_KSIAATTRIBUTES_A1", "JCB-TTB_KSIAATTRIBUTES_A1", true)]
        [InlineData("JCB-TTB_KSIAATTRIBUTES_A1", "KSIA_TTB_OTHER", false)]
        public void SavedNamesStillFindTheBlock(string a, string b, bool same) => Assert.Equal(same, NamePrefix.SameIgnoringPrefix(a, b));

        [Theory]
        [InlineData("Design Status (IFC)", "N3", true)]
        [InlineData("Design Status (IFC)", "C1", false)]
        [InlineData("SDR - Shop Drawing", "C1", true)]
        [InlineData("SDR", "N2", false)]
        [InlineData("Preliminary", "P1", true)]   // neither stage: not checked
        public void RevisionLetterFollowsTheStage(string stage, string rev, bool fits) => Assert.Equal(fits, NamePrefix.RevisionFits(rev, NamePrefix.RevisionLetter(stage)));
    }
}
