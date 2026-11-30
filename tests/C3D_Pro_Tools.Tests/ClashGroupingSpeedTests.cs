using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using C3DProTools.Navis;
using Xunit;

namespace C3D_Pro_Tools.Tests
{
    /// <summary>
    /// Clash Grouper froze on tests with thousands of clashes (2026-11-30, your report; one AGL test had 18,531). The fast
    /// grouping must give exactly the groups of the old one, and finish in seconds.
    /// </summary>
    public class ClashGroupingSpeedTests
    {
        /// <summary>The old grouping, kept here as the reference (every pair of groups, every pair of clashes, each round).</summary>
        private static List<List<int>> OldGroup(IReadOnlyList<ClashPoint> clashes, int[] elementSet, GroupingOptions o)
        {
            var result = new List<List<int>>();
            foreach (var bucket in clashes.Where(c => o.Statuses.Contains(c.Status)).GroupBy(c => (c.Status.ToLowerInvariant(), elementSet[c.Element])))
            {
                List<List<ClashPoint>> groups = bucket.Select(c => new List<ClashPoint> { c }).ToList();
                while (true)
                {
                    int bi = -1, bj = -1; double best = double.MaxValue;
                    for (int i = 0; i < groups.Count; i++)
                        for (int j = i + 1; j < groups.Count; j++)
                        {
                            double far = 0, near = double.MaxValue;
                            foreach (var a in groups[i]) foreach (var b in groups[j])
                                {
                                    double d = Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
                                    far = Math.Max(far, d); near = Math.Min(near, d);
                                }
                            if (far <= o.MaxSpan && near < best) { best = near; bi = i; bj = j; }
                        }
                    if (bi < 0) break;
                    groups[bi].AddRange(groups[bj]); groups.RemoveAt(bj);
                }
                result.AddRange(groups.Where(g => g.Count > 1).Select(g => g.Select(c => c.Index).OrderBy(x => x).ToList()));
            }
            return result.OrderByDescending(g => g.Count).ThenBy(g => g[0]).ToList();
        }

        /// <summary>Clashes along a few routes, two statuses, three element sets; some on a grid so distances tie.</summary>
        private static List<ClashPoint> Clashes(int n, int seed, bool grid)
        {
            var r = new Random(seed); var list = new List<ClashPoint>();
            for (int i = 0; i < n; i++)
            {
                double along = r.NextDouble() * 400, route = r.Next(4) * 30;
                double x = grid ? Math.Round(along / 2) * 2 : along, y = grid ? route : route + r.NextDouble() * 3;
                list.Add(new ClashPoint { Index = i, Status = r.Next(5) == 0 ? "Active" : "New", X = x, Y = y, Z = grid ? 0 : r.NextDouble(), Element = r.Next(3) });
            }
            return list;
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(2, false)]
        [InlineData(3, true)]
        [InlineData(4, true)]
        [InlineData(5, false)]
        public void Fast_grouping_gives_the_old_groups(int seed, bool grid)
        {
            var clashes = Clashes(220, seed, grid);
            var o = new GroupingOptions { MaxSpan = 25 };
            int[] sets = { 0, 1, 1 };   // elements 1 and 2 connected
            var expected = OldGroup(clashes, sets, o);
            var actual = ClashGrouping.Group(clashes, sets, o);
            Assert.Equal(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++) Assert.Equal(expected[i], actual[i]);
        }

        [Fact]
        public void Eighteen_thousand_clashes_group_in_seconds()
        {
            var r = new Random(7);
            // 18,531 clashes along 60 km of routes (the AGL Primary vs Secondary test of 2026-11-30), one element set.
            var clashes = Enumerable.Range(0, 18531).Select(i => new ClashPoint { Index = i, Status = "New", X = r.NextDouble() * 20000, Y = r.Next(3) * 500 + r.NextDouble() * 5, Z = r.NextDouble(), Element = 0 }).ToList();
            var watch = Stopwatch.StartNew();
            var groups = ClashGrouping.Group(clashes, new[] { 0 }, new GroupingOptions { MaxSpan = 25 });
            Assert.True(watch.Elapsed.TotalSeconds < 20, $"took {watch.Elapsed.TotalSeconds:0.0} s");
            Assert.NotEmpty(groups);
            // Every group within the span, every clash in at most one group.
            Assert.All(groups, g => Assert.True(g.SelectMany(a => g.Select(b => Math.Sqrt(Math.Pow(clashes[a].X - clashes[b].X, 2) + Math.Pow(clashes[a].Y - clashes[b].Y, 2) + Math.Pow(clashes[a].Z - clashes[b].Z, 2)))).Max() <= 25));
            Assert.Equal(groups.Sum(g => g.Count), groups.SelectMany(g => g).Distinct().Count());
        }

        [Fact]
        public void Grouping_can_be_stopped()
        {
            var clashes = Clashes(3000, 9, false);
            Assert.Throws<OperationCanceledException>(() => ClashGrouping.Group(clashes, new[] { 0, 0, 0 }, new GroupingOptions(), null, () => true));
        }

        // Review and send filters (2026-11-30): every condition must hold.
        [Fact]
        public void Review_filter_takes_words_model_status_size_and_depth()
        {
            ReviewRow Row(string name, string status, int n, double depth, string model, string layer) =>
                new ReviewRow { Name = name, Status = status, Statuses = new HashSet<string> { status }, Clashes = n, DepthMm = depth, OtherModels = new List<string> { model }, OtherModel = model, OtherLayer = layer, MainElement = "AGL-PRI-12" };
            var a = Row("New 01 - AGL-PRI-12 - 14 clashes", "New", 14, 120, "SW-FCC-ZZ-MOD-IF-XX-000101.nwc", "C-STRM-PIPE");
            var b = Row("Clash17", "Active", 1, 4, "AF-JCB-ZZ-MOD-EL-XX-048492-N3.nwc", "E-AGL-SEC");
            Assert.True(new ReviewFilter { Text = "strm 000101" }.Matches(a));
            Assert.False(new ReviewFilter { Text = "-fcc" }.Matches(a));
            Assert.True(new ReviewFilter { OtherModel = "af-jcb-zz-mod-el-xx-048492-n3.nwc" }.Matches(b));
            Assert.False(new ReviewFilter { OtherModel = "AF-JCB-ZZ-MOD-EL-XX-048492-N3.nwc" }.Matches(a));
            Assert.False(new ReviewFilter { Statuses = new HashSet<string> { "New" } }.Matches(b));
            Assert.False(new ReviewFilter { MinClashes = 2 }.Matches(b));
            Assert.True(new ReviewFilter { MinDepthMm = 50 }.Matches(a));
            Assert.False(new ReviewFilter { MinDepthMm = 50 }.Matches(b));
            Assert.True(new ReviewFilter().Matches(b));
            Assert.Equal("JCB 048492-N3", ReviewFilter.ShortModel("AF00020136002D-C00002-JCB-ZZ-MOD-EL-XX-048492-N3.nwc"));
            Assert.Equal("FCC 000101", ReviewFilter.ShortModel("SW00020136002C-C00110-FCC-ZZ-MOD-IF-XX-000101.nwc"));
            Assert.Equal("Pond-Works-3D-Solids.nwc", ReviewFilter.ShortModel("Pond-Works-3D-Solids.nwc"));
        }

        [Fact]
        public void Connected_sets_are_the_same_as_comparing_every_pair()
        {
            var r = new Random(11);
            var els = Enumerable.Range(0, 400).Select(i => { double x = r.NextDouble() * 300, y = r.NextDouble() * 300; return new MainElement { MinX = x, MaxX = x + r.NextDouble() * 6, MinY = y, MaxY = y + 1, MinZ = 0, MaxZ = 1 }; }).ToList();
            int[] fast = ClashGrouping.ConnectedSets(els, 1.0);
            // Every pair: same set exactly when connected through touching boxes.
            var parent = Enumerable.Range(0, els.Count).ToArray();
            int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
            for (int i = 0; i < els.Count; i++) for (int j = i + 1; j < els.Count; j++) if (ClashGrouping.Touch(els[i], els[j], 1.0)) parent[Find(i)] = Find(j);
            for (int i = 0; i < els.Count; i++) for (int j = i + 1; j < els.Count; j++) Assert.Equal(Find(i) == Find(j), fast[i] == fast[j]);
        }
    }
}
