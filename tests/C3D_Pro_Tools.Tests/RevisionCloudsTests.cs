using System.Linq;
using C3DProTools.Features.Standards;
using Xunit;

namespace C3DProTools.Tests;

public sealed class RevisionCloudsTests
{
    // The cloud AutoCAD 2026 made from a 50 x 30 rectangle (REVCLOUD Object, KSIA template copy, 2026-11-28): 26 arcs, 0.520567.
    static readonly double[] Made = Enumerable.Repeat(0.520567, 26).ToArray();

    [Fact]
    public void The_cloud_revcloud_made_is_a_cloud() => Assert.True(RevisionClouds.IsCloud(Made, closed: true));

    [Fact]
    public void A_cloud_drawn_the_other_way_is_a_cloud() => Assert.True(RevisionClouds.IsCloud(Made.Select(b => -b).ToArray(), true));

    [Fact]
    public void A_plain_polyline_is_not() => Assert.False(RevisionClouds.IsCloud(new[] { 0.0, 0.0, 0.0, 0.0 }, true));

    [Fact]
    public void One_straight_segment_makes_it_not_a_cloud()
    {
        var b = Made.ToArray(); b[7] = 0;
        Assert.False(RevisionClouds.IsCloud(b, true));
    }

    [Fact]
    public void Arcs_of_different_sizes_are_not_a_cloud() =>
        Assert.False(RevisionClouds.IsCloud(new[] { 0.5, 0.5, 0.2, 0.5, 0.5 }, true));

    [Fact]
    public void Arcs_bulging_both_ways_are_not_a_cloud() =>
        Assert.False(RevisionClouds.IsCloud(new[] { 0.5, -0.5, 0.5, -0.5, 0.5 }, true));

    [Fact]
    public void A_polyline_circle_is_not_a_cloud() => Assert.False(RevisionClouds.IsCloud(new[] { 1.0, 1.0 }, true));

    [Fact]
    public void An_open_cloud_ignores_the_unused_last_bulge() =>
        Assert.True(RevisionClouds.IsCloud(new[] { 0.52, 0.52, 0.52, 0.52, 0.0 }, closed: false));
}
