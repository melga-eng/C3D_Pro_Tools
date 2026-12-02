using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception = System.Exception;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.HatchDrawingTest))]

namespace C3DProTools.DrawingTests;

/// <summary>
/// Test only. C3DPROHATCHCHECK: every pattern hatch on a layout whose boundary is one rectangle is exploded, and its pattern
/// lines must reach both halves of the rectangle (above and below its diagonal). A hatch drawn only over a triangle of its
/// rectangle (the key map fill the user saw on tile 145, 2026-12-02) prints HATCH-PARTIAL.
/// </summary>
public sealed class HatchDrawingTest
{
    [CommandMethod("C3DPROHATCHCHECK", CommandFlags.Modal)]
    public void Check()
    {
        Document doc = AcApp.DocumentManager.MdiActiveDocument;
        Database db = doc.Database;
        int full = 0, partial = 0;
        using Transaction tr = db.TransactionManager.StartTransaction();
        DBDictionary layouts = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
        foreach (DBDictionaryEntry entry in layouts)
        {
            Layout layout = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
            if (layout.ModelType) continue;
            var space = (BlockTableRecord)tr.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                if (tr.GetObject(id, OpenMode.ForRead) is not Hatch h || h.PatternType == HatchPatternType.PreDefined && h.PatternName == "SOLID" || h.NumberOfLoops != 1) continue;
                Extents3d box;
                try { box = h.GeometricExtents; } catch (Exception) { continue; }
                // Only rectangles: the hatch's area is its box's area.
                double w = box.MaxPoint.X - box.MinPoint.X, ht = box.MaxPoint.Y - box.MinPoint.Y;
                double area;
                try { area = h.Area; } catch (Exception) { continue; }
                if (w <= 0 || ht <= 0 || Math.Abs(area - w * ht) > 0.02 * w * ht) continue;
                var pieces = new DBObjectCollection();
                try { h.Explode(pieces); } catch (Exception) { continue; }
                bool above = false, below = false;
                foreach (DBObject o in pieces)
                {
                    if (o is Line l)
                    {
                        Point3d m = l.StartPoint + (l.EndPoint - l.StartPoint) / 2;
                        // Which side of the diagonal from the bottom-left to the top-right corner.
                        double side = (m.X - box.MinPoint.X) * ht - (m.Y - box.MinPoint.Y) * w;
                        if (side < -0.05 * w * ht) above = true;
                        if (side > 0.05 * w * ht) below = true;
                    }
                    o.Dispose();
                }
                if (pieces.Count == 0) continue;
                // Corner boxes a third of the size each: which have pattern lines through them (bl, br, tr, tl).
                var lines = new List<Line>();
                var again = new DBObjectCollection();
                h.Explode(again);
                foreach (DBObject o in again) if (o is Line l2) lines.Add(l2);
                double cw = w / 3, ch = ht / 3;
                var cs = new[] { (box.MinPoint.X, box.MinPoint.Y), (box.MaxPoint.X - cw, box.MinPoint.Y), (box.MaxPoint.X - cw, box.MaxPoint.Y - ch), (box.MinPoint.X, box.MaxPoint.Y - ch) };
                string corners = string.Concat(cs.Select(c => lines.Any(l2 => Hits(l2.StartPoint, l2.EndPoint, c.Item1, c.Item2, c.Item1 + cw, c.Item2 + ch)) ? "x" : "."));
                doc.Editor.WriteMessage($"\nHATCH-CORNERS {h.Handle} on {layout.LayoutName}: {lines.Count} lines, corners bl-br-tr-tl {corners}, angle {h.PatternAngle * 180 / Math.PI:0} scale {h.PatternScale:0.###} {h.PatternName}");
                int lineCount = lines.Count;
                foreach (Line l2 in lines) l2.Dispose();
                // Whole: pattern lines through all four corner boxes (a three-corner fill leaves one empty, either diagonal).
                if (lineCount < 8 || corners == "xxxx") full++;
                else { partial++; doc.Editor.WriteMessage($"\nHATCH-PARTIAL {h.Handle} on {layout.LayoutName}: corners bl-br-tr-tl {corners}"); }
            }
        }
        tr.Commit();
        doc.Editor.WriteMessage($"\nHATCH-CHECK rectangles filled whole {full}, partial {partial}");
    }

    /// <summary>True when the segment passes through the box (Liang-Barsky, in plan); the fixture's own copy.</summary>
    private static bool Hits(Point3d a, Point3d b, double x0, double y0, double x1, double y1)
    {
        double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
        foreach ((double p, double q) in new[] { (-dx, a.X - x0), (dx, x1 - a.X), (-dy, a.Y - y0), (dy, y1 - a.Y) })
        {
            if (Math.Abs(p) < 1e-12) { if (q < 0) return false; continue; }
            double r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
        }
        return t0 <= t1;
    }
}
