using System;
using System.Collections.Generic;
using System.Linq;
using C3DProTools.Features.Standards;
using Xunit;

namespace C3DProTools.Tests;

public sealed class RevisionCloudsTests
{
    // Like the cloud AutoCAD 2026 made from a 50 x 30 rectangle (REVCLOUD Object, KSIA template copy, 2026-11-28): equal chords
    // around the rectangle, every bulge 0.520567.
    const double CloudBulge = 0.520567;

    static (List<double> x, List<double> y) Rectangle(double w, double h, double step)
    {
        var x = new List<double>(); var y = new List<double>();
        void Edge(double x0, double y0, double x1, double y1)
        {
            int parts = Math.Max(1, (int)Math.Round(Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)) / step));
            for (int i = 0; i < parts; i++) { x.Add(x0 + (x1 - x0) * i / parts); y.Add(y0 + (y1 - y0) * i / parts); }
        }
        Edge(0, 0, w, 0); Edge(w, 0, w, h); Edge(w, h, 0, h); Edge(0, h, 0, 0);
        return (x, y);
    }

    static (List<double> x, List<double> y) Circle(int arcs)
    {
        var x = new List<double>(); var y = new List<double>();
        for (int i = 0; i < arcs; i++) { double a = 2 * Math.PI * i / arcs; x.Add(10 * Math.Cos(a)); y.Add(10 * Math.Sin(a)); }
        return (x, y);
    }

    static List<double> Same(int n, double b) => Enumerable.Repeat(b, n).ToList();

    [Fact]
    public void A_cloud_around_a_rectangle_is_a_cloud()
    {
        var (x, y) = Rectangle(50, 30, 6.25);
        Assert.True(RevisionClouds.IsCloud(x, y, Same(x.Count, CloudBulge), closed: true));
    }

    [Fact]
    public void A_cloud_drawn_the_other_way_is_a_cloud()
    {
        var (x, y) = Rectangle(50, 30, 6.25);
        x.Reverse(); y.Reverse();
        Assert.True(RevisionClouds.IsCloud(x, y, Same(x.Count, -CloudBulge), true));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    public void A_polyline_circle_of_equal_arcs_is_not_a_cloud(int arcs)
    {
        var (x, y) = Circle(arcs);
        Assert.False(RevisionClouds.IsCloud(x, y, Same(arcs, Math.Tan(Math.PI / (2 * arcs))), true));
    }

    [Fact]
    public void A_smooth_open_arc_chain_is_not_a_cloud()
    {
        var (x, y) = Circle(16);
        var xs = x.Take(7).ToList(); var ys = y.Take(7).ToList();
        Assert.False(RevisionClouds.IsCloud(xs, ys, Same(7, Math.Tan(Math.PI / 32)), closed: false));
    }

    [Fact]
    public void An_open_scallop_chain_is_a_cloud()
    {
        var x = new List<double> { 0, 6, 12, 18, 24, 30 }; var y = Same(6, 0);
        Assert.True(RevisionClouds.IsCloud(x, y, Same(6, CloudBulge), closed: false));
    }

    [Fact]
    public void A_plain_polyline_is_not()
    {
        var (x, y) = Rectangle(50, 30, 50);
        Assert.False(RevisionClouds.IsCloud(x, y, Same(x.Count, 0), true));
    }

    [Fact]
    public void One_straight_segment_makes_it_not_a_cloud()
    {
        var (x, y) = Rectangle(50, 30, 6.25);
        var b = Same(x.Count, CloudBulge); b[7] = 0;
        Assert.False(RevisionClouds.IsCloud(x, y, b, true));
    }

    [Fact]
    public void Arcs_of_different_sizes_are_not_a_cloud()
    {
        var (x, y) = Rectangle(50, 30, 6.25);
        var b = Same(x.Count, CloudBulge); b[3] = 0.2;
        Assert.False(RevisionClouds.IsCloud(x, y, b, true));
    }

    [Fact]
    public void Arcs_bulging_both_ways_are_not_a_cloud()
    {
        var (x, y) = Rectangle(50, 30, 6.25);
        var b = Same(x.Count, CloudBulge); for (int i = 0; i < b.Count; i += 2) b[i] = -CloudBulge;
        Assert.False(RevisionClouds.IsCloud(x, y, b, true));
    }
}
