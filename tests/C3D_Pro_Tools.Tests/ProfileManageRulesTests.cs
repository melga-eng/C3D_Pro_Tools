using C3DProTools.ProfileTool;
using C3DProTools.Shared;

namespace C3DProTools.Tests;

public sealed class ProfileManageRulesTests
{
    private static ProfileNameInfo P(string id, string name, string alignment = "A", string readOnly = "") =>
        new() { Handle = id, Name = name, AlignmentKey = alignment, Alignment = alignment, Type = "FG", Surface = "Ground", ReadOnlyReason = readOnly };

    [Fact]
    public void DuplicatesAreScopedToAlignmentAndSkipEveryCollidingTarget()
    {
        var plan = ProfileManageRules.Plan(new[] { P("1", "One"), P("2", "Two"), P("3", "Three", "B") },
            new Dictionary<string, string> { ["1"] = "Same", ["2"] = "same", ["3"] = "Same" });
        Assert.All(plan.Take(2), p => Assert.NotEmpty(p.Error)); Assert.Empty(plan[2].Error);
    }
    [Fact]
    public void UntouchedAndReadOnlyOccupantsBlockTheirNamesAndPropagate()
    {
        var plan = ProfileManageRules.Plan(new[] { P("1", "One"), P("2", "Two"), P("3", "Three", readOnly: "Reference") },
            new Dictionary<string, string> { ["1"] = "Two", ["2"] = "Three", ["3"] = "Four" });
        Assert.All(plan, p => Assert.NotEmpty(p.Error));
        plan = ProfileManageRules.Plan(new[] { P("1", "One"), P("2", "Two") }, new Dictionary<string, string> { ["1"] = "two" });
        Assert.NotEmpty(plan.Single().Error);
    }
    [Fact]
    public void SwapsCyclesAndCaseOnlyRenamesArePlannedTogether()
    {
        var profiles = new[] { P("1", "One"), P("2", "Two"), P("3", "Three") };
        var plan = ProfileManageRules.Plan(profiles, new Dictionary<string, string> { ["1"] = "Two", ["2"] = "Three", ["3"] = "One" });
        Assert.All(plan, p => Assert.Empty(p.Error));
        Assert.Empty(ProfileManageRules.Plan(profiles, new Dictionary<string, string> { ["1"] = "ONE" }).Single().Error);
    }
    [Theory]
    [InlineData("")][InlineData(" ")][InlineData("Bad/name")][InlineData("Bad:name")][InlineData("Bad\nname")][InlineData(" Ends ")]
    [InlineData("Bad+Name")][InlineData("Bad'Name")]
    public void InvalidNamesAreRejected(string name) => Assert.NotEmpty(ProfileManageRules.NameError(name));
    [Fact]
    public void PatternExpandsTokensOnceAndRejectsUnknownTokens()
    {
        var p = P("1", "TOP old");
        Assert.Equal("A-FG-Ground-TOP old", ProfileManageRules.Rename(p, new() { Pattern = "{alignment}-{TYPE}-{surface}-{name}" }));
        Assert.NotEmpty(ProfileManageRules.Plan(new[] { p }, new Dictionary<string, string> { ["1"] = "{unknown}" }).Single().Error);
        p.Name = "{type}";
        Assert.Equal("{type}", ProfileManageRules.Expand("{name}", p));
    }
    [Fact]
    public void ReusesStyleManagerRenameRuleAndReservesEveryCopyName()
    {
        var p = P("1", "TOP old");
        var rule = new ProfileRenameOptions { Find = "OLD", Replace = "new", Prefix = "A-", Suffix = "-Z" };
        p.Name = ProfileManageRules.Rename(p, rule); Assert.Equal("A-TOP new-Z", p.Name);
        Assert.Equal(p.Name, ProfileManageRules.Rename(p, rule));
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "TOP", "TOP (COPY)", "TOP 2" };
        Assert.Equal("TOP 3", ProfileManageRules.CopyName("TOP", taken));
        Assert.Equal("TOP 4", ProfileManageRules.CopyName("TOP", taken));
        Assert.Equal("Other (copy)", ProfileManageRules.CopyName("Other", taken));
    }
    [Theory]
    [InlineData("TOP MV Ground", "ground top -LV", true)]
    [InlineData("TOP MV Ground", "* -mv", false)]
    [InlineData("B_01 LV", "B_*LV", true)]
    [InlineData("A [B]", "[B]", true)]
    [InlineData(null, null, true)]
    public void SearchUsesTheClashGrouperWordRules(string text, string query, bool expected) => Assert.Equal(expected, WordSearch.Matches(text, query));
    [Fact]
    public void FiltersCombineAndSearchAcrossColumns()
    {
        var p = P("1", "TOP old");
        Assert.True(ProfileManageRules.Matches(p, "ground TOP", "A", "FG", "Ground"));
        Assert.False(ProfileManageRules.Matches(p, "TOP", "B", "FG", "Ground"));
        Assert.False(ProfileManageRules.Matches(p, "TOP", "A", "EG", "Ground"));
    }
}
