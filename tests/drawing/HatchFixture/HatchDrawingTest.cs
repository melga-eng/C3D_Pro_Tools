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
                if (above && below) full++;
                else { partial++; doc.Editor.WriteMessage($"\nHATCH-PARTIAL {h.Handle} on {layout.LayoutName}: pattern only {(above ? "above" : "below")} the diagonal of {w:0.##} x {ht:0.##}"); }
            }
        }
        tr.Commit();
        doc.Editor.WriteMessage($"\nHATCH-CHECK rectangles filled whole {full}, partial {partial}");
    }
}
