using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace C3DProTools.Navis
{
    /// <summary>What one grouping run did to one test.</summary>
    public sealed class TestGrouping
    {
        public string Test = "";
        public int Clashes, Groups, Grouped, Single, Skipped;
        public List<string> GroupNames = new List<string>();
        public string Error;
    }

    /// <summary>
    /// Clash Grouper in Navisworks: reads a clash test's results, finds the main side's elements (item 1 by default) and the
    /// main-side pieces near them, groups the clashes (ClashGrouping), and writes the test back with the new groups (its old
    /// groups discarded). The test before the change is kept in memory so the last grouping can be undone.
    /// </summary>
    public static class ClashGrouperEngine
    {
        /// <summary>Each test as it was before the last grouping, for Undo.</summary>
        private static readonly Dictionary<string, ClashTest> Before = new Dictionary<string, ClashTest>(StringComparer.Ordinal);  // by test name: a replaced test may get a new id

        public static IEnumerable<ClashTest> Tests(Document doc) => doc.GetClash().TestsData.Tests.OfType<ClashTest>();

        /// <summary>Every clash result of the test, groups opened.</summary>
        public static List<ClashResult> Results(ClashTest t)
        {
            var list = new List<ClashResult>();
            void Walk(SavedItem s)
            {
                if (s is ClashResult r) list.Add(r);
                else if (s is GroupItem g) foreach (SavedItem c in g.Children) Walk(c);
            }
            foreach (SavedItem s in t.Children) Walk(s);
            return list;
        }

        private static ModelItem MainItem(ClashResult r, bool item1) => item1 ? r.Item1 : r.Item2;

        /// <param name="progress">What is being done and how far (0 to 1), for the progress bar.</param>
        /// <param name="cancelled">True when the user pressed Cancel: the test is then left exactly as it was.</param>
        public static TestGrouping Group(Document doc, ClashTest test, bool item1Main, GroupingOptions o, Action<string, double> progress = null, Func<bool> cancelled = null)
        {
            void Stop() { if (cancelled?.Invoke() == true) throw new OperationCanceledException("Grouping stopped; the test was left as it was."); }
            var report = new TestGrouping { Test = test.DisplayName };
            double toMetres = NavisExtractor.ToMetres(doc.Units);
            List<ClashResult> results = Results(test);
            report.Clashes = results.Count;
            if (results.Count == 0) return report;

            // The main-side elements: those of the clashes, then the main-side pieces near them (a run of ducts is several
            // pieces; a piece between two clashing ones connects them though it clashes with nothing).
            var elements = new List<MainElement>();
            var index = new Dictionary<ModelItem, int>();
            int Add(ModelItem m)
            {
                if (index.TryGetValue(m, out int i)) return i;
                i = elements.Count;
                elements.Add(Element(m, toMetres));
                index[m] = i;
                return i;
            }
            var points = new List<ClashPoint>();
            for (int k = 0; k < results.Count; k++)
            {
                if (k % 200 == 0) { progress?.Invoke($"{test.DisplayName}: reading clash {k + 1:N0} of {results.Count:N0}", 0.4 * k / results.Count); Stop(); }
                ClashResult r = results[k];
                ModelItem main = MainItem(r, item1Main);
                if (main == null) { report.Skipped++; continue; }
                Point3D c = r.Center;
                points.Add(new ClashPoint { Index = k, Status = r.Status.ToString(), X = c.X * toMetres, Y = c.Y * toMetres, Z = c.Z * toMetres, Element = Add(main) });
            }
            progress?.Invoke($"{test.DisplayName}: finding the pieces between the clashes", 0.4);
            int pieces = 0;
            foreach (ModelItem near in NearbyMainPieces(test, item1Main, points, o, toMetres))
            {
                Add(near);
                if (++pieces % 100 == 0) { progress?.Invoke($"{test.DisplayName}: reading pieces between the clashes ({elements.Count:N0} elements)", 0.5); Stop(); }
            }

            progress?.Invoke($"{test.DisplayName}: connecting {elements.Count:N0} elements", 0.6);
            int[] sets = ClashGrouping.ConnectedSets(elements, o.ConnectGap, cancelled);
            progress?.Invoke($"{test.DisplayName}: grouping {points.Count:N0} clashes", 0.7);
            List<List<int>> groups = ClashGrouping.Group(points, sets, o, (d, n) => progress?.Invoke($"{test.DisplayName}: grouping clash {d:N0} of {n:N0}", 0.7 + 0.15 * d / Math.Max(1, n)), cancelled);
            Stop();
            progress?.Invoke($"{test.DisplayName}: writing {groups.Count:N0} groups", 0.9);
            Stop();   // Cancel pressed during that last update (review finding): the test is not touched

            // The test written back: the new groups, then every clash not grouped, as it was (old groups discarded).
            ClashTest copy = (ClashTest)test.CreateCopy();
            copy.Children.Clear();
            var used = new HashSet<int>();
            var perStatus = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (List<int> g in groups)
            {
                string status = results[g[0]].Status.ToString();
                perStatus[status] = perStatus.TryGetValue(status, out int n) ? n + 1 : 1;
                var group = new ClashResultGroup
                {
                    DisplayName = ClashGrouping.GroupName(status, perStatus[status], g.Select(i => MainItem(results[i], item1Main)?.DisplayName ?? ""), g.Count)
                };
                foreach (int i in g) { group.Children.Add(results[i].CreateCopy()); used.Add(i); }
                copy.Children.Add(group);
                report.GroupNames.Add(group.DisplayName);
            }
            for (int i = 0; i < results.Count; i++)
                if (!used.Contains(i)) copy.Children.Add(results[i].CreateCopy());

            // TestsEditTestFromCopy takes the settings only, not the results (2026-11-22, the groups were not written):
            // the whole test is replaced by the copy.
            Before[Key(doc, test)] = (ClashTest)test.CreateCopy();
            Replace(doc, test, copy);
            report.Groups = groups.Count;
            report.Grouped = used.Count;
            report.Single = results.Count - used.Count;
            return report;
        }

        /// <summary>The undo key: the model file and the test name (review finding: another model's test of the same name must not be overwritten).</summary>
        private static string Key(Document doc, ClashTest test) => (doc.FileName ?? "") + "|" + test.DisplayName;

        /// <summary>Replaces the test (settings and results) by the copy, in its place in the list.</summary>
        private static void Replace(Document doc, ClashTest test, ClashTest copy)
        {
            DocumentClashTests data = doc.GetClash().TestsData;
            int at = -1;
            for (int i = 0; i < data.Tests.Count; i++) if (data.Tests[i].Guid == test.Guid) { at = i; break; }
            if (at < 0) throw new InvalidOperationException($"the clash test \"{test.DisplayName}\" is no longer in the document");
            data.TestsReplaceWithCopy(at, copy);
        }

        /// <summary>Puts the test back as it was before its last grouping; false when there is none.</summary>
        public static bool Undo(Document doc, ClashTest test)
        {
            if (!Before.TryGetValue(Key(doc, test), out ClashTest was)) return false;
            Replace(doc, test, was);
            Before.Remove(Key(doc, test));
            return true;
        }

        /// <summary>The main-side geometry items whose box comes within the span of a clash (pieces that may join two clashing ones).</summary>
        private static IEnumerable<ModelItem> NearbyMainPieces(ClashTest test, bool item1Main, List<ClashPoint> points, GroupingOptions o, double toMetres)
        {
            if (points.Count == 0) yield break;
            ModelItemCollection side;
            try { side = (item1Main ? test.SelectionA : test.SelectionB).Selection.GetSelectedItems(); }
            catch (Exception) { yield break; }
            double reach = o.MaxSpan + o.ConnectGap;
            double minX = points.Min(p => p.X) - reach, maxX = points.Max(p => p.X) + reach, minY = points.Min(p => p.Y) - reach, maxY = points.Max(p => p.Y) + reach;
            // Clash points in reach-sized cells (2026-11-30: every piece was checked against every clash point).
            var cells = new Dictionary<(long, long), List<ClashPoint>>();
            foreach (ClashPoint p in points)
            {
                var key = ((long)Math.Floor(p.X / reach), (long)Math.Floor(p.Y / reach));
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<ClashPoint>();
                list.Add(p);
            }
            bool AnyPointNear(double x0, double x1, double y0, double y1)
            {
                bool Near(ClashPoint p) => p.X >= x0 - reach && p.X <= x1 + reach && p.Y >= y0 - reach && p.Y <= y1 + reach;
                long cx0 = (long)Math.Floor((x0 - reach) / reach), cx1 = (long)Math.Floor((x1 + reach) / reach);
                long cy0 = (long)Math.Floor((y0 - reach) / reach), cy1 = (long)Math.Floor((y1 + reach) / reach);
                if ((cx1 - cx0 + 1) * (cy1 - cy0 + 1) > 4096) return points.Any(Near);   // a very long piece: the plain check
                for (long cx = cx0; cx <= cx1; cx++)
                    for (long cy = cy0; cy <= cy1; cy++)
                        if (cells.TryGetValue((cx, cy), out var list) && list.Any(Near)) return true;
                return false;
            }
            foreach (ModelItem root in side)
                foreach (ModelItem m in root.DescendantsAndSelf)
                {
                    if (!m.HasGeometry) continue;
                    BoundingBox3D b = m.BoundingBox();
                    if (b == null || b.IsEmpty) continue;
                    double bx0 = b.Min.X * toMetres, bx1 = b.Max.X * toMetres, by0 = b.Min.Y * toMetres, by1 = b.Max.Y * toMetres;
                    if (bx1 < minX || bx0 > maxX || by1 < minY || by0 > maxY) continue;
                    if (AnyPointNear(bx0, bx1, by0, by1)) yield return m;
                }
        }

        /// <summary>A main-side element: its box and up to 4,000 of its shape's triangles, in metres.</summary>
        private static MainElement Element(ModelItem m, double toMetres)
        {
            var e = new MainElement { Name = m.DisplayName ?? "" };
            BoundingBox3D b = m.BoundingBox();
            if (b != null && !b.IsEmpty)
            {
                e.MinX = b.Min.X * toMetres; e.MinY = b.Min.Y * toMetres; e.MinZ = b.Min.Z * toMetres;
                e.MaxX = b.Max.X * toMetres; e.MaxY = b.Max.Y * toMetres; e.MaxZ = b.Max.Z * toMetres;
            }
            try
            {
                var tris = new List<double>();
                if (m.HasGeometry) NavisExtractor.AddTriangles(m, tris, toMetres);
                else foreach (ModelItem d in m.Descendants) if (d.HasGeometry) NavisExtractor.AddTriangles(d, tris, toMetres);
                // Whole triangles (every k-th, up to 4,000), so a point can be measured to the faces.
                int nt = tris.Count / 9, step = Math.Max(1, nt / 4000);
                var pts = new List<double>();
                for (int k = 0; k < nt; k += step) for (int q = 0; q < 9; q++) pts.Add(tris[9 * k + q]);
                e.Points = pts.ToArray();
            }
            catch (Exception ex) { C3DProLogger.Warn($"Clash Grouper: the shape of {e.Name} could not be read; its box is used", ex); }
            return e;
        }

        /// <summary>
        /// The review list (2026-11-30): each group or single clash with its other side's model and layer, the main side's
        /// element, the deepest penetration and where it is, so the list can be filtered and sorted.
        /// </summary>
        public static List<ReviewRow> ReviewRows(Document doc, ClashTest test, bool item1Main)
        {
            double toMetres = NavisExtractor.ToMetres(doc.Units);
            var rows = new List<ReviewRow>();
            var modelOf = new Dictionary<ModelItem, string>();
            var layerOf = new Dictionary<ModelItem, string>();
            string Model(ModelItem i)
            {
                if (modelOf.TryGetValue(i, out string m)) return m;
                ModelItem root = i; while (root.Parent != null) root = root.Parent;
                return modelOf[i] = root.DisplayName ?? "";
            }
            string Layer(ModelItem i)
            {
                if (layerOf.TryGetValue(i, out string l)) return l;
                return layerOf[i] = i.AncestorsAndSelf.FirstOrDefault(a => a.IsLayer)?.DisplayName ?? "";
            }
            static string Few(IEnumerable<string> names)
            {
                var list = names.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return list.Count == 0 ? "" : string.Join(", ", list.Take(2)) + (list.Count > 2 ? $" +{list.Count - 2}" : "");
            }
            foreach (SavedItem s in test.Children)
            {
                List<ClashResult> rs = s is GroupItem g ? g.Children.OfType<ClashResult>().ToList() : s is ClashResult r ? new List<ClashResult> { r } : new List<ClashResult>();
                if (rs.Count == 0) continue;
                var others = rs.Select(c => item1Main ? c.Item2 : c.Item1).Where(i => i != null).ToList();
                var row = new ReviewRow
                {
                    Id = s.Guid, TestId = test.Guid, Test = test.DisplayName, Name = s.DisplayName, Group = s is GroupItem, Clashes = rs.Count,
                    MainElement = Few(rs.Select(c => item1Main ? c.Item1 : c.Item2).Where(i => i != null).Select(i => ClashGrouping.BaseName(i.DisplayName))),
                    OtherModels = others.Select(Model).Where(m => m.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    OtherLayer = Few(others.Select(Layer)),
                    DepthMm = Math.Max(0, -rs.Min(c => c.Distance)) * toMetres * 1000,
                    E = rs.Average(c => c.Center.X) * toMetres, N = rs.Average(c => c.Center.Y) * toMetres,
                };
                foreach (ClashResult c in rs) row.Statuses.Add(c.Status.ToString());
                row.Status = row.Statuses.Count == 1 ? row.Statuses.First() : "mixed";
                row.OtherModel = Few(row.OtherModels.Select(ReviewFilter.ShortModel));
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// Click to look (2026-11-30): selects the row's items, colours the main side red and the other side green (temporary,
        /// as Clash Detective does) and zooms to them. <paramref name="isolate"/> also hides everything else.
        /// </summary>
        public static int Show(Document doc, ClashTest test, Guid id, bool item1Main, bool isolate)
        {
            var main = Items(test, new[] { id }, item1Main, !item1Main);
            var other = Items(test, new[] { id }, !item1Main, item1Main);
            var both = new ModelItemCollection(); both.AddRange(main); both.AddRange(other);
            doc.Models.ResetAllTemporaryMaterials();
            _coloured = true;
            if (main.Count > 0) doc.Models.OverrideTemporaryColor(main, Autodesk.Navisworks.Api.Color.Red);
            if (other.Count > 0) doc.Models.OverrideTemporaryColor(other, Autodesk.Navisworks.Api.Color.Green);
            if (isolate) Isolate(doc, both);
            doc.CurrentSelection.CopyFrom(both);
            try { Autodesk.Navisworks.Api.ComApi.ComApiBridge.State.ZoomInCurViewOnCurSel(); } catch (Exception ex) { C3DProLogger.Warn("Clash Grouper: zoom failed", ex); }
            return both.Count;
        }

        // What the review hid and coloured, so it can be put back exactly (review finding: your own hidden models stay hidden).
        private static readonly List<ModelItem> _isolated = new List<ModelItem>();
        private static bool _coloured;

        /// <summary>Hides everything but these items (their ancestors and descendants stay), as Navisworks' Hide Unselected.
        /// Only items that were visible are hidden, and they are remembered; a previous isolation is undone first.</summary>
        private static void Isolate(Document doc, ModelItemCollection keep)
        {
            RestoreIsolation(doc);
            var onPath = new HashSet<ModelItem>(keep.SelectMany(i => i.AncestorsAndSelf));
            var chosen = new HashSet<ModelItem>(keep);
            var hide = new ModelItemCollection();
            foreach (ModelItem a in onPath)
                if (!chosen.Contains(a))
                    foreach (ModelItem c in a.Children) if (!onPath.Contains(c) && !c.IsHidden) hide.Add(c);
            foreach (Model m in doc.Models)
                if (m.RootItem != null && m.RootItem.Parent == null && !onPath.Contains(m.RootItem) && !m.RootItem.IsHidden) hide.Add(m.RootItem);
            if (hide.Count > 0) { doc.Models.SetHidden(hide, true); _isolated.AddRange(hide); }
        }

        private static void RestoreIsolation(Document doc)
        {
            if (_isolated.Count > 0) { try { doc.Models.SetHidden(_isolated, false); } catch (Exception ex) { C3DProLogger.Warn("Clash Grouper: could not show the isolated items again", ex); } }
            _isolated.Clear();
        }

        /// <summary>Undoes what the review did: shows what its double-click hid (nothing else) and takes its colours off.</summary>
        public static void ClearReview(Document doc)
        {
            if (doc == null) return;
            RestoreIsolation(doc);
            if (_coloured) { doc.Models.ResetAllTemporaryMaterials(); _coloured = false; }
        }

        /// <summary>The items of the groups (and single clashes) chosen by name (the command-line path); the window uses ids.</summary>
        public static ModelItemCollection Items(ClashTest test, IEnumerable<string> groupNames, bool item1, bool item2) =>
            Items(test, IdsOf(test, groupNames), item1, item2);

        /// <summary>The ids of the test's groups and clashes with these names.</summary>
        public static List<Guid> IdsOf(ClashTest test, IEnumerable<string> names)
        {
            var set = new HashSet<string>(names ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            return test.Children.Where(s => set.Contains(s.DisplayName)).Select(s => s.Guid).ToList();
        }

        /// <summary>The items of the groups (and single clashes) chosen: item 1, item 2 or both. By id: two rows may share a name (review finding).</summary>
        public static ModelItemCollection Items(ClashTest test, IEnumerable<Guid> ids, bool item1, bool item2)
        {
            var chosen = new HashSet<Guid>(ids ?? Enumerable.Empty<Guid>());
            var items = new ModelItemCollection();
            foreach (SavedItem s in test.Children)
            {
                if (!chosen.Contains(s.Guid)) continue;
                IEnumerable<ClashResult> rs = s is ClashResult r ? new[] { r } : s is GroupItem g ? g.Children.OfType<ClashResult>() : Enumerable.Empty<ClashResult>();
                foreach (ClashResult c in rs)
                {
                    if (item1 && c.Item1 != null) items.Add(c.Item1);
                    if (item2 && c.Item2 != null) items.Add(c.Item2);
                }
            }
            return items;
        }

        // ---- Send to Civil 3D: the other side's items and one area per group or clash, saved as the clash package ----

        /// <summary>
        /// Saves the clash package (<see cref="NavisLink.NavisClashPackage"/>): the other side's items of the chosen groups and
        /// single clashes (the main side, the network being changed, is not imported), read with their geometry, and one area per
        /// group or clash. The items are also selected, to show what was sent. Returns the package.
        /// </summary>
        public static NavisLink.NavisResponse Send(Document doc, ClashTest test, IEnumerable<string> names, bool item1Main) =>
            Send(doc, test, IdsOf(test, names), item1Main);

        public static NavisLink.NavisResponse Send(Document doc, ClashTest test, IEnumerable<Guid> ids, bool item1Main) =>
            Send(doc, new[] { (test, ids) }, item1Main);

        /// <summary>Several tests in one package (2026-11-30, your request): one area per group or clash, named with its test;
        /// an element clashing in two tests is sent once.</summary>
        public static NavisLink.NavisResponse Send(Document doc, IEnumerable<(ClashTest test, IEnumerable<Guid> ids)> chosenTests, bool item1Main)
        {
            double toMetres = NavisExtractor.ToMetres(doc.Units);
            var items = new ModelItemCollection();
            var seen = new HashSet<ModelItem>();
            var areas = new List<NavisLink.NavisClashArea>();
            foreach (var (test, ids) in chosenTests)
            {
            var chosen = new HashSet<Guid>(ids ?? Enumerable.Empty<Guid>());
            foreach (SavedItem s in test.Children)
            {
                if (!chosen.Contains(s.Guid)) continue;
                List<ClashResult> rs = s is ClashResult r ? new List<ClashResult> { r } : s is GroupItem g ? g.Children.OfType<ClashResult>().ToList() : new List<ClashResult>();
                if (rs.Count == 0) continue;
                var a = new NavisLink.NavisClashArea
                {
                    Name = s.DisplayName, Test = test.DisplayName, Clashes = rs.Count,
                    Status = rs.Select(x => x.Status.ToString()).Distinct().Count() == 1 ? rs[0].Status.ToString() : "mixed",
                    MinX = double.MaxValue, MinY = double.MaxValue, MaxX = double.MinValue, MaxY = double.MinValue
                };
                double z = 0;
                foreach (ClashResult c in rs)
                {
                    ModelItem other = item1Main ? c.Item2 : c.Item1;
                    if (other != null && seen.Add(other)) items.Add(other);
                    // The clash point, not the result's box: that box covers both whole elements, so a long duct made a 24 x 40 m
                    // area of clashes 6 m apart (test 04, 2026-11-22). Civil 3D adds the margin round the points.
                    Point3D p = c.Center;
                    a.MinX = Math.Min(a.MinX, p.X * toMetres); a.MaxX = Math.Max(a.MaxX, p.X * toMetres);
                    a.MinY = Math.Min(a.MinY, p.Y * toMetres); a.MaxY = Math.Max(a.MaxY, p.Y * toMetres);
                    z += p.Z * toMetres;
                }
                a.Z = z / rs.Count;
                areas.Add(a);
            }
            }
            NavisLink.NavisResponse package = NavisExtractor.ReadItems(doc, items);
            package.ClashAreas = areas;
            NavisLink.NavisClashPackage.Save(package);
            doc.CurrentSelection.CopyFrom(items);
            return package;
        }

        public static string Describe(IEnumerable<TestGrouping> runs)
        {
            var sb = new StringBuilder();
            foreach (TestGrouping t in runs)
            {
                if (t.Error != null) { sb.AppendLine($"{t.Test}: failed ({t.Error})"); continue; }
                sb.AppendLine($"{t.Test}: {t.Clashes} clashes -> {t.Groups} groups ({t.Grouped} clashes), {t.Single} single" + (t.Skipped > 0 ? $", {t.Skipped} without a main-side item" : ""));
                foreach (string g in t.GroupNames) sb.AppendLine("    " + g);
            }
            return sb.ToString();
        }
    }
}
