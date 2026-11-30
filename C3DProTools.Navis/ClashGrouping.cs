using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace C3DProTools.Navis
{
    /// <summary>One clash as the grouping sees it (metres, plain data).</summary>
    public sealed class ClashPoint
    {
        public int Index;
        public string Status = "";
        public double X, Y, Z;
        /// <summary>The main side's element (item 1 by default), as an index into the element list.</summary>
        public int Element;
    }

    /// <summary>An element of the main side: its box and some of its points (metres), to tell whether two elements touch.</summary>
    public sealed class MainElement
    {
        public string Name = "";
        public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
        /// <summary>Its shape as triangles (nine numbers each: three corners); empty when only the box is known.</summary>
        public double[] Points = new double[0];
    }

    public sealed class GroupingOptions
    {
        /// <summary>Elements closer than this (m) are connected (default 1 m).</summary>
        public double ConnectGap = 1.0;
        /// <summary>No two clashes of a group are farther apart than this (m, by their clash points; default 25 m).</summary>
        public double MaxSpan = 25.0;
        /// <summary>The statuses that are grouped; clashes of other statuses stay ungrouped.</summary>
        public HashSet<string> Statuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "New", "Active", "Reviewed" };
    }

    /// <summary>One row of "Review and send" (2026-11-30, your request for more selection and filtering): a group or a single clash.</summary>
    public sealed class ReviewRow
    {
        public Guid Id;                            // the group's or clash's own id: names can repeat (review finding)
        public Guid TestId;                        // its clash test (the list can hold several tests, 2026-11-30)
        public string Test = "";
        public string Name = "";
        public bool Group;
        public string Status = "";                 // one status, or "mixed"
        public HashSet<string> Statuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int Clashes;
        public string MainElement = "";            // the main side's element(s), base names
        public string OtherModel = "";             // the other side's model file(s)
        public string OtherLayer = "";             // the other side's layer(s)
        public double DepthMm;                     // deepest penetration (0 when nothing penetrates, e.g. clearance)
        public double E, N;                        // centre of the clash points, model coordinates in metres
        public List<string> OtherModels = new List<string>();
    }

    /// <summary>What the review list shows: every condition must hold.</summary>
    public sealed class ReviewFilter
    {
        public string Text = "";                   // words, as the test search: "storm -fcc", "B_*"
        public HashSet<string> Statuses;           // null: any
        public string OtherModel = "";             // "" any; else one model file
        public int MinClashes;
        public double MinDepthMm;

        public bool Matches(ReviewRow r) =>
            (Statuses == null || r.Statuses.Overlaps(Statuses)) &&
            (OtherModel.Length == 0 || r.OtherModels.Contains(OtherModel, StringComparer.OrdinalIgnoreCase)) &&
            r.Clashes >= MinClashes && r.DepthMm >= MinDepthMm &&
            (string.IsNullOrWhiteSpace(Text) || C3DProTools.Shared.WordSearch.Matches(string.Join(" ", r.Name, r.Test, r.Status, r.MainElement, r.OtherModel, string.Join(" ", r.OtherModels), r.OtherLayer), Text));

        /// <summary>A model file name as the list shows it: "AF00020136002D-C00002-JCB-ZZ-MOD-EL-XX-048492-N3.nwc" is "JCB 048492-N3";
        /// a name without the KSIA pattern is kept.</summary>
        public static string ShortModel(string file)
        {
            var m = System.Text.RegularExpressions.Regex.Match(file ?? "", @"-([A-Z]{3})-[A-Z]{2}-MOD-[A-Z]{2}-[A-Z]{2}-(.+?)(\.\w+)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.ToUpperInvariant() + " " + m.Groups[2].Value : file ?? "";
        }
    }

    /// <summary>
    /// Clash grouping (your rules, 2026-11-22): two clashes belong together when they have the same status, their main-side
    /// elements are the same or connected (touching within the gap, through other main-side elements too), and every clash
    /// of the group is within the largest span of every other one. A group of one clash is no group: it stays single.
    /// </summary>
    public static class ClashGrouping
    {
        /// <summary>Connected element sets: each element's set number (elements touching within the gap, chained).</summary>
        public static int[] ConnectedSets(IReadOnlyList<MainElement> elements, double gap, Func<bool> cancelled = null)
        {
            int n = elements.Count;
            var parent = Enumerable.Range(0, n).ToArray();
            int Find(int i) { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; }
            // Sorted by the left edge of the box: an element only meets those starting before its right edge plus the gap
            // (2026-11-30, every pair was compared). The sets do not depend on the order.
            int[] order = Enumerable.Range(0, n).OrderBy(i => elements[i].MinX).ToArray();
            for (int p = 0; p < n; p++)
            {
                int i = order[p];
                double reach = elements[i].MaxX + gap;
                for (int q = p + 1; q < n && elements[order[q]].MinX <= reach; q++)
                {
                    int j = order[q];
                    if (Find(i) != Find(j) && Touch(elements[i], elements[j], gap)) parent[Find(i)] = Find(j);
                }
                if ((p & 255) == 0 && cancelled?.Invoke() == true) throw new OperationCanceledException("Grouping stopped.");
            }
            // The numbers only tell sets apart; the groups are sorted afterwards, so the order of joining does not show.
            return Enumerable.Range(0, n).Select(Find).ToArray();
        }

        /// <summary>
        /// True when the boxes are within the gap and (when both shapes are known) a corner of one is within the gap of a face of
        /// the other. Faces, not corners only: a duct ending in the middle of a manhole wall is far from every corner of the
        /// manhole (your duct and manhole, 2026-11-22, were left apart).
        /// </summary>
        public static bool Touch(MainElement a, MainElement b, double gap)
        {
            double dx = Math.Max(0, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX));
            double dy = Math.Max(0, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
            double dz = Math.Max(0, Math.Max(a.MinZ - b.MaxZ, b.MinZ - a.MaxZ));
            if (dx * dx + dy * dy + dz * dz > gap * gap) return false;
            if (a.Points.Length < 9 || b.Points.Length < 9) return true;
            // A long diagonal duct's box covers ground it is far from: the shapes decide.
            return CornerNearFace(a, b, gap) || CornerNearFace(b, a, gap);
        }

        /// <summary>A corner of <paramref name="a"/> (its triangles' corners) within the gap of a triangle of <paramref name="b"/>.</summary>
        private static bool CornerNearFace(MainElement a, MainElement b, double gap)
        {
            double g2 = gap * gap;
            double[] t = b.Points;
            for (int i = 0; i + 2 < a.Points.Length; i += 3)
            {
                double x = a.Points[i], y = a.Points[i + 1], z = a.Points[i + 2];
                if (x < b.MinX - gap || x > b.MaxX + gap || y < b.MinY - gap || y > b.MaxY + gap || z < b.MinZ - gap || z > b.MaxZ + gap) continue;
                for (int j = 0; j + 8 < t.Length; j += 9)
                    if (PointTriangle2(x, y, z, t[j], t[j + 1], t[j + 2], t[j + 3], t[j + 4], t[j + 5], t[j + 6], t[j + 7], t[j + 8]) <= g2) return true;
            }
            return false;
        }

        /// <summary>The squared distance from a point to a triangle (closest point on the triangle, Ericson's method).</summary>
        public static double PointTriangle2(double px, double py, double pz, double ax, double ay, double az, double bx, double by, double bz, double cx, double cy, double cz)
        {
            double abx = bx - ax, aby = by - ay, abz = bz - az, acx = cx - ax, acy = cy - ay, acz = cz - az;
            double apx = px - ax, apy = py - ay, apz = pz - az;
            double d1 = abx * apx + aby * apy + abz * apz, d2 = acx * apx + acy * apy + acz * apz;
            double qx, qy, qz;
            if (d1 <= 0 && d2 <= 0) { qx = ax; qy = ay; qz = az; }
            else
            {
                double bpx = px - bx, bpy = py - by, bpz = pz - bz;
                double d3 = abx * bpx + aby * bpy + abz * bpz, d4 = acx * bpx + acy * bpy + acz * bpz;
                double cpx = px - cx, cpy = py - cy, cpz = pz - cz;
                double d5 = abx * cpx + aby * cpy + abz * cpz, d6 = acx * cpx + acy * cpy + acz * cpz;
                double vc = d1 * d4 - d3 * d2, vb = d5 * d2 - d1 * d6, va = d3 * d6 - d5 * d4;
                if (d3 >= 0 && d4 <= d3) { qx = bx; qy = by; qz = bz; }
                else if (vc <= 0 && d1 >= 0 && d3 <= 0) { double v = d1 / (d1 - d3); qx = ax + v * abx; qy = ay + v * aby; qz = az + v * abz; }
                else if (d6 >= 0 && d5 <= d6) { qx = cx; qy = cy; qz = cz; }
                else if (vb <= 0 && d2 >= 0 && d6 <= 0) { double w = d2 / (d2 - d6); qx = ax + w * acx; qy = ay + w * acy; qz = az + w * acz; }
                else if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0) { double w = (d4 - d3) / ((d4 - d3) + (d5 - d6)); qx = bx + w * (cx - bx); qy = by + w * (cy - by); qz = bz + w * (cz - bz); }
                else
                {
                    double denom = 1.0 / (va + vb + vc), v = vb * denom, w = vc * denom;
                    qx = ax + abx * v + acx * w; qy = ay + aby * v + acy * w; qz = az + abz * v + acz * w;
                }
            }
            double ex = px - qx, ey = py - qy, ez = pz - qz;
            return ex * ex + ey * ey + ez * ez;
        }
        /// <summary>
        /// The groups (each a list of clash indexes, two or more), largest first. Within one status and one connected element
        /// set, clashes are joined closest first while every clash stays within the largest span of every other (complete
        /// linkage), so a chain along a long route never grows past the span.
        /// </summary>
        public static List<List<int>> Group(IReadOnlyList<ClashPoint> clashes, int[] elementSet, GroupingOptions o, Action<int, int> progress = null, Func<bool> cancelled = null)
        {
            var result = new List<List<int>>();
            var buckets = clashes.Where(c => o.Statuses.Contains(c.Status))
                                 .GroupBy(c => (c.Status.ToLowerInvariant(), elementSet[c.Element])).ToList();
            int done = 0, total = buckets.Sum(b => b.Count());
            foreach (var bucket in buckets)
            {
                if (cancelled?.Invoke() == true) throw new OperationCanceledException("Grouping stopped.");
                List<ClashPoint> pts = bucket.ToList();
                result.AddRange(Cluster(pts, o.MaxSpan, cancelled).Where(g => g.Count > 1).Select(g => g.Select(i => pts[i].Index).OrderBy(x => x).ToList()));
                done += pts.Count; progress?.Invoke(done, total);
            }
            return result.OrderByDescending(g => g.Count).ThenBy(g => g[0]).ToList();
        }

        /// <summary>Most clash pairs closer than the span that one bucket may hold (memory guard): about 1 GB.</summary>
        public const long MaxPairs = 8_000_000;

        /// <summary>
        /// The same joining as before (2026-11-30, 18,531 clashes froze the window): repeatedly join the two groups whose closest
        /// clashes are nearest, among those whose farthest clashes are within the span; ties go to the earlier groups. Only
        /// pairs within the span are kept (a pair farther apart can never be in one group), in a queue, so thousands of clashes
        /// take seconds instead of hours. Returns positions in <paramref name="pts"/>.
        /// </summary>
        private static List<List<int>> Cluster(List<ClashPoint> pts, double span, Func<bool> cancelled)
        {
            int n = pts.Count;
            // Pairs within the span, found through a grid of span-sized cells.
            var cells = new Dictionary<(long, long, long), List<int>>();
            (long, long, long) Cell(ClashPoint p) => ((long)Math.Floor(p.X / span), (long)Math.Floor(p.Y / span), (long)Math.Floor(p.Z / span));
            for (int i = 0; i < n; i++)
            {
                var c = Cell(pts[i]);
                if (!cells.TryGetValue(c, out var list)) cells[c] = list = new List<int>();
                list.Add(i);
            }
            // links[g][k] = (closest, farthest) between groups g and k; only pairs whose farthest is within the span.
            var links = new Dictionary<int, (double near, double far)>[n];
            for (int i = 0; i < n; i++) links[i] = new Dictionary<int, (double, double)>();
            var queue = new PairQueue();
            long pairs = 0;
            for (int i = 0; i < n; i++)
            {
                var (cx, cy, cz) = Cell(pts[i]);
                for (long x = cx - 1; x <= cx + 1; x++)
                    for (long y = cy - 1; y <= cy + 1; y++)
                        for (long z = cz - 1; z <= cz + 1; z++)
                        {
                            if (!cells.TryGetValue((x, y, z), out var list)) continue;
                            foreach (int j in list)
                            {
                                if (j <= i) continue;
                                double d = Dist(pts[i], pts[j]);
                                if (d > span) continue;
                                links[i][j] = (d, d); links[j][i] = (d, d);
                                queue.Push(d, i, j);
                                if (++pairs > MaxPairs) throw new InvalidOperationException($"too many clashes close together ({n:N0} clashes within reach of each other). Group a test with fewer clashes, or a smaller largest span.");
                            }
                        }
                if ((i & 1023) == 0 && cancelled?.Invoke() == true) throw new OperationCanceledException("Grouping stopped.");
            }
            // A group is known by its earliest clash position, as the list order of the old method.
            var members = new List<int>[n];
            for (int i = 0; i < n; i++) members[i] = new List<int> { i };
            int merges = 0;
            while (queue.Count > 0)
            {
                var (near, a, b) = queue.Pop();
                if (members[a] == null || members[b] == null || !links[a].TryGetValue(b, out var ab) || ab.near != near) continue;   // stale entry
                // Join b into a (a < b): a pair stays only if both old pairs were within the span.
                members[a].AddRange(members[b]); members[b] = null;
                var joined = new Dictionary<int, (double, double)>();
                foreach (var kv in links[a])
                {
                    int k = kv.Key;
                    if (k == b) continue;
                    links[k].Remove(a);
                    if (links[b].TryGetValue(k, out var bk))
                    {
                        var v = (Math.Min(kv.Value.near, bk.near), Math.Max(kv.Value.far, bk.far));
                        if (v.Item2 <= span) { joined[k] = v; links[k][a] = v; queue.Push(v.Item1, Math.Min(a, k), Math.Max(a, k)); }
                    }
                }
                foreach (int k in links[b].Keys) links[k].Remove(b);
                links[a] = joined; links[b] = null;
                if ((++merges & 1023) == 0 && cancelled?.Invoke() == true) throw new OperationCanceledException("Grouping stopped.");
            }
            return members.Where(m => m != null).ToList();
        }

        /// <summary>A binary heap of (distance, a, b), smallest first, ties by a then b (.NET Framework has no PriorityQueue).</summary>
        private sealed class PairQueue
        {
            private readonly List<(double d, int a, int b)> _h = new List<(double, int, int)>();
            public int Count => _h.Count;
            private static bool Less((double d, int a, int b) x, (double d, int a, int b) y) => x.d < y.d || (x.d == y.d && (x.a < y.a || (x.a == y.a && x.b < y.b)));
            public void Push(double d, int a, int b)
            {
                _h.Add((d, a, b));
                int i = _h.Count - 1;
                while (i > 0) { int p = (i - 1) / 2; if (!Less(_h[i], _h[p])) break; (_h[i], _h[p]) = (_h[p], _h[i]); i = p; }
            }
            public (double d, int a, int b) Pop()
            {
                var top = _h[0]; int last = _h.Count - 1;
                _h[0] = _h[last]; _h.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < _h.Count && Less(_h[l], _h[m])) m = l;
                    if (r < _h.Count && Less(_h[r], _h[m])) m = r;
                    if (m == i) break;
                    (_h[i], _h[m]) = (_h[m], _h[i]); i = m;
                }
                return top;
            }
        }

        private static double Dist(ClashPoint a, ClashPoint b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>An element's name without Navisworks' copy numbers: "IF-PIP-MVDCT-T1-212 (3)" -> "IF-PIP-MVDCT-T1-212".</summary>
        public static string BaseName(string name) => Regex.Replace(name ?? "", @"(\s*\(\d+\))+$", "").Trim();

        /// <summary>"Active 01 - IF-PIP-MVDCT-T1-212 - 14 clashes" (the first two main elements by name; "+n" for more).</summary>
        public static string GroupName(string status, int number, IEnumerable<string> mainNames, int count)
        {
            var names = mainNames.Select(BaseName).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            string what = names.Count == 0 ? "" : string.Join(", ", names.Take(2)) + (names.Count > 2 ? $" +{names.Count - 2}" : "");
            return $"{status} {number:00}" + (what.Length > 0 ? " - " + what : "") + $" - {count} clashes";
        }

        /// <summary>
        /// The Clash Grouper's search box (2026-11-26): every word must be in the test name (any case, any order); a word
        /// starting with "-" must not be ("mv dry -lv"); "*" matches anything inside a word ("B_*LV"). Empty: every test.
        /// </summary>
        public static bool TestMatches(string name, string query) => C3DProTools.Shared.WordSearch.Matches(name, query);
    }
}
