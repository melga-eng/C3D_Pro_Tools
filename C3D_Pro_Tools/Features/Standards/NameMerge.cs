using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;

namespace C3DProTools.Features.Standards
{
    /// <summary>
    /// Blocks, text styles, linetypes and dimension styles: read with what they are made of and where they are used, and
    /// renamed / merged per <see cref="NameMergeRules"/> (2026-11-26). A merge points every reference the drawing holds (inserts,
    /// objects, layers, dimension / multileader / table styles, attributes) at the item kept, then deletes the copy only when
    /// nothing uses it any more (Civil 3D styles included): otherwise the copy keeps its own name and is reported.
    /// </summary>
    internal static class NameMerge
    {
        public static readonly string[] Kinds = { "block", "text style", "linetype", "dimension style" };

        // =====================================================================================
        // Reading
        // =====================================================================================

        public static List<NamedItem> Read(Transaction tr, Database db)
        {
            var items = new List<(NamedItem item, ObjectId id)>();
            void Table(ObjectId tableId, string kind, Func<SymbolTableRecord, string> fingerprint)
            {
                foreach (ObjectId id in (SymbolTable)tr.GetObject(tableId, OpenMode.ForRead))
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is SymbolTableRecord r) || r.IsDependent) continue;
                    if (r is BlockTableRecord b && (b.IsLayout || b.IsFromExternalReference || b.IsAnonymous || b.Name.StartsWith("A$C", StringComparison.OrdinalIgnoreCase))) continue;
                    if (r is TextStyleTableRecord ts && ts.IsShapeFile) continue;
                    if (r is LinetypeTableRecord && (r.Name.Equals("ByLayer", StringComparison.OrdinalIgnoreCase) || r.Name.Equals("ByBlock", StringComparison.OrdinalIgnoreCase) || r.Name.Equals("Continuous", StringComparison.OrdinalIgnoreCase))) continue;
                    string proposed = NamePrefix.Proposed(r.Name);
                    if (proposed == null && kind == "block" && NamePrefix.IsDrawingName(r.Name)) proposed = NameMergeRules.DrawingBlockName(r.Name);
                    string fp;
                    try { fp = fingerprint(r); } catch (System.Exception) { fp = null; }
                    items.Add((new NamedItem { Kind = kind, Name = r.Name, Handle = id.Handle.ToString(), Proposed = proposed, Fingerprint = fp }, id));
                }
            }
            Table(db.BlockTableId, "block", r => BlockPrint(tr, (BlockTableRecord)r));
            Table(db.TextStyleTableId, "text style", r => TextPrint((TextStyleTableRecord)r));
            Table(db.LinetypeTableId, "linetype", r => LinetypePrint((LinetypeTableRecord)r));
            Table(db.DimStyleTableId, "dimension style", r => DimPrint(tr, (DimStyleTableRecord)r));

            // Uses, counted by the same pass a merge uses to repoint (so the counts are what a merge would move).
            var uses = new Dictionary<ObjectId, (int model, int sheets, int blocks, int other)>();
            void Count(ObjectId id, string where)
            {
                if (id.IsNull) return;
                uses.TryGetValue(id, out var u);
                if (where == "model") u.model++; else if (where == "sheets") u.sheets++; else if (where == "blocks") u.blocks++; else u.other++;
                uses[id] = u;
            }
            Visit(tr, db, (id, where) => { Count(id, where); return id; }, write: false);
            foreach ((NamedItem item, ObjectId id) in items)
            {
                uses.TryGetValue(id, out var u);
                item.Uses = u.model + u.sheets + u.blocks + u.other;
                var parts = new List<string>();
                if (u.model > 0) parts.Add($"model {u.model}");
                if (u.sheets > 0) parts.Add($"sheets {u.sheets}");
                if (u.blocks > 0) parts.Add($"in blocks {u.blocks}");
                if (u.other > 0) parts.Add($"styles / layers {u.other}");
                item.Where = parts.Count == 0 ? "not used" : string.Join(", ", parts);
            }
            return items.Select(x => x.item).ToList();
        }

        private static string Hash(string s)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(s)));
        }

        private static string R(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);

        /// <summary>A block's contents: each object's kind, layer, colour and extents from the base point; attribute tags.</summary>
        private static string BlockPrint(Transaction tr, BlockTableRecord b)
        {
            if (b.IsDynamicBlock) return null;   // dynamic blocks are never merged (their inserts point at anonymous copies)
            var lines = new List<string>();
            foreach (ObjectId id in b)
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e)) continue;
                string ext;
                try { Extents3d x = e.GeometricExtents; ext = $"{R(x.MinPoint.X - b.Origin.X)},{R(x.MinPoint.Y - b.Origin.Y)},{R(x.MaxPoint.X - b.Origin.X)},{R(x.MaxPoint.Y - b.Origin.Y)}"; }
                catch (System.Exception) { ext = "-"; }
                string extra = e is AttributeDefinition ad ? "|" + ad.Tag : e is BlockReference br ? "|" + br.Name : e is DBText t ? "|" + t.TextString : e is MText m ? "|" + m.Contents : "";
                // The geometry itself, not only its box (review finding: two blocks with opposite diagonals of one square
                // have the same extents).
                lines.Add($"{e.GetType().Name}|{e.Layer}|{e.ColorIndex}|{e.Linetype}|{ext}{extra}|{Shape(e, b.Origin)}");
            }
            lines.Sort(StringComparer.Ordinal);
            return Hash(string.Join("\n", lines));
        }

        /// <summary>An object's defining points from the block's base point: ends, vertices, centres, radii, positions, angles.</summary>
        private static string Shape(Entity e, Autodesk.AutoCAD.Geometry.Point3d o)
        {
            string P(Autodesk.AutoCAD.Geometry.Point3d p) => $"{R(p.X - o.X)},{R(p.Y - o.Y)},{R(p.Z - o.Z)}";
            try
            {
                switch (e)
                {
                    case Polyline pl:
                    {
                        var sb = new StringBuilder(pl.Closed ? "C" : "O");
                        for (int i = 0; i < pl.NumberOfVertices; i++) sb.Append($";{P(pl.GetPoint3dAt(i))},{R(pl.GetBulgeAt(i))},{R(pl.GetStartWidthAt(i))},{R(pl.GetEndWidthAt(i))}");
                        return sb.ToString();
                    }
                    case Circle c: return $"{P(c.Center)};{R(c.Radius)}";
                    case Arc a: return $"{P(a.Center)};{R(a.Radius)};{R(a.StartAngle)};{R(a.EndAngle)}";
                    case Line l: return $"{P(l.StartPoint)};{P(l.EndPoint)}";
                    case Curve cv: return $"{P(cv.StartPoint)};{P(cv.EndPoint)};{R(cv.GetDistanceAtParameter(cv.EndParam))}";
                    case BlockReference br: return $"{P(br.Position)};{R(br.Rotation)};{R(br.ScaleFactors.X)},{R(br.ScaleFactors.Y)}";
                    case DBText t: return $"{P(t.Position)};{R(t.Height)};{R(t.Rotation)}";
                    case MText m: return $"{P(m.Location)};{R(m.TextHeight)};{R(m.Rotation)};{R(m.Width)}";
                    case Hatch h: return $"{h.PatternName};{R(h.PatternScale)};{R(h.PatternAngle)};{R(h.Area)}";
                    case DBPoint pt: return P(pt.Position);
                    default: return "";
                }
            }
            catch (System.Exception) { return "?"; }
        }

        private static string TextPrint(TextStyleTableRecord t) =>
            string.Join("|", (t.FileName ?? "").ToLowerInvariant(), (t.BigFontFileName ?? "").ToLowerInvariant(), t.Font.TypeFace ?? "", t.Font.Bold, t.Font.Italic,
                        R(t.TextSize), R(t.XScale), R(t.ObliquingAngle), t.IsVertical, t.FlagBits);

        private static string LinetypePrint(LinetypeTableRecord l)
        {
            var sb = new StringBuilder($"{R(l.PatternLength)}|{l.NumDashes}|{l.IsScaledToFit}");
            // Shape and text placement too (review finding: offsets and rotations change how a complex linetype looks).
            for (int i = 0; i < l.NumDashes; i++)
                sb.Append($"|{R(l.DashLengthAt(i))},{l.ShapeNumberAt(i)},{l.TextAt(i)},{R(l.ShapeScaleAt(i))},{R(l.ShapeOffsetAt(i).X)},{R(l.ShapeOffsetAt(i).Y)},{R(l.ShapeRotationAt(i))},{l.ShapeIsUcsOrientedAt(i)},{l.ShapeStyleAt(i).Handle}");
            return sb.ToString();
        }

        /// <summary>A name without its bound-xref and company prefixes, so copies of one style compare equal.</summary>
        private static string Plain(string name) => NamePrefix.Proposed(name) ?? name;

        private static string DimPrint(Transaction tr, DimStyleTableRecord d)
        {
            string Name(ObjectId id) => id.IsNull ? "" : Plain((tr.GetObject(id, OpenMode.ForRead) as SymbolTableRecord)?.Name ?? "");
            return string.Join("|", R(d.Dimscale), R(d.Dimasz), R(d.Dimtxt), R(d.Dimexe), R(d.Dimexo), R(d.Dimgap), d.Dimdec, R(d.Dimlfac), d.Dimtad, d.Dimtih, d.Dimtoh,
                               d.Dimclrd.ColorIndex, d.Dimclre.ColorIndex, d.Dimclrt.ColorIndex, Name(d.Dimtxsty), Name(d.Dimblk), Name(d.Dimblk1), Name(d.Dimblk2), d.Dimlunit, R(d.Dimrnd),
                               // What the numbers read like (review finding: DIMPOST "<>mm" vs "<>m").
                               d.Dimpost, d.Dimapost, d.Dimalt, d.Dimzin, R(d.Dimtfac), d.Dimfrac, d.Dimdsep, d.Dimtol, d.Dimlim, R(d.Dimtp), R(d.Dimtm), d.Dimtdec, d.Dimaunit, d.Dimadec,
                               Name(d.Dimldrblk), Name(d.Dimltype), R(d.Dimcen), d.Dimsd1, d.Dimsd2, d.Dimse1, d.Dimse2, d.Dimtix, d.Dimtofl, d.Dimsoxd, d.Dimjust, d.Dimtmove);
        }

        // =====================================================================================
        // One pass over every reference the drawing holds to a block, text style, linetype or dimension style
        // =====================================================================================

        /// <summary>
        /// Calls <paramref name="map"/> for every reference (with where it is: model, sheets, blocks, other); with
        /// <paramref name="write"/> the reference is set to what map returns when that differs.
        /// </summary>
        private static void Visit(Transaction tr, Database db, Func<ObjectId, string, ObjectId> map, bool write)
        {
            ObjectId Map(ObjectId id, string where) => id.IsNull ? id : map(id, where);
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            ObjectId ms = bt[BlockTableRecord.ModelSpace];
            foreach (ObjectId bid in bt)
            {
                var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                if (btr.IsFromExternalReference || btr.IsDependent) continue;
                string where = bid == ms ? "model" : btr.IsLayout ? "sheets" : "blocks";
                foreach (ObjectId id in btr)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e)) continue;
                    void Set(Action a) { if (!write) return; if (!e.IsWriteEnabled) e.UpgradeOpen(); a(); }
                    ObjectId lt = Map(e.LinetypeId, where); if (lt != e.LinetypeId) Set(() => e.LinetypeId = lt);
                    switch (e)
                    {
                        case Table _: break;   // a table's block is its own anonymous one
                        case BlockReference br:
                        {
                            ObjectId to = Map(br.BlockTableRecord, where);
                            if (to != br.BlockTableRecord) Set(() => br.BlockTableRecord = to);
                            foreach (ObjectId aid in br.AttributeCollection)
                                if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar)
                                {
                                    ObjectId ts = Map(ar.TextStyleId, where);
                                    if (ts != ar.TextStyleId && write) { ar.UpgradeOpen(); ar.TextStyleId = ts; }
                                }
                            break;
                        }
                        case DBText t: { ObjectId ts = Map(t.TextStyleId, where); if (ts != t.TextStyleId) Set(() => t.TextStyleId = ts); break; }
                        case MText m: { ObjectId ts = Map(m.TextStyleId, where); if (ts != m.TextStyleId) Set(() => m.TextStyleId = ts); break; }
                        case Dimension d:
                        {
                            ObjectId ds = Map(d.DimensionStyle, where); if (ds != d.DimensionStyle) Set(() => d.DimensionStyle = ds);
                            ObjectId ts = Map(d.TextStyleId, where); if (ts != d.TextStyleId) Set(() => d.TextStyleId = ts);
                            break;
                        }
                        case Leader l: { ObjectId ds = Map(l.DimensionStyle, where); if (ds != l.DimensionStyle) Set(() => l.DimensionStyle = ds); break; }
                        case MLeader ml:
                        {
                            ObjectId ts = Map(ml.TextStyleId, where); if (ts != ml.TextStyleId) Set(() => ml.TextStyleId = ts);
                            ObjectId bc = Map(ml.BlockContentId, where); if (bc != ml.BlockContentId) Set(() => ml.BlockContentId = bc);
                            break;
                        }
                    }
                }
            }
            void Rec<T>(ObjectId id, Action<T> act) where T : DBObject { if (tr.GetObject(id, OpenMode.ForRead) is T o) act(o); }
            void Up(DBObject o) { if (write && !o.IsWriteEnabled) o.UpgradeOpen(); }
            foreach (ObjectId id in (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))
                Rec<LayerTableRecord>(id, l => { if (l.IsDependent) return; ObjectId to = Map(l.LinetypeObjectId, "other"); if (to != l.LinetypeObjectId && write) { Up(l); l.LinetypeObjectId = to; } });
            foreach (ObjectId id in (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead))
                Rec<DimStyleTableRecord>(id, d =>
                {
                    if (d.IsDependent) return;
                    ObjectId a = Map(d.Dimtxsty, "other"); if (a != d.Dimtxsty && write) { Up(d); d.Dimtxsty = a; }
                    ObjectId b = Map(d.Dimltype, "other"); if (b != d.Dimltype && write) { Up(d); d.Dimltype = b; }
                    ObjectId c = Map(d.Dimltex1, "other"); if (c != d.Dimltex1 && write) { Up(d); d.Dimltex1 = c; }
                    ObjectId e = Map(d.Dimltex2, "other"); if (e != d.Dimltex2 && write) { Up(d); d.Dimltex2 = e; }
                    ObjectId f = Map(d.Dimblk, "other"); if (f != d.Dimblk && write) { Up(d); d.Dimblk = f; }
                    ObjectId g = Map(d.Dimblk1, "other"); if (g != d.Dimblk1 && write) { Up(d); d.Dimblk1 = g; }
                    ObjectId h = Map(d.Dimblk2, "other"); if (h != d.Dimblk2 && write) { Up(d); d.Dimblk2 = h; }
                    ObjectId k = Map(d.Dimldrblk, "other"); if (k != d.Dimldrblk && write) { Up(d); d.Dimldrblk = k; }
                });
            var mls = (DBDictionary)tr.GetObject(db.MLeaderStyleDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry en in mls)
                Rec<MLeaderStyle>(en.Value, s =>
                {
                    ObjectId a = Map(s.TextStyleId, "other"); if (a != s.TextStyleId && write) { Up(s); s.TextStyleId = a; }
                    ObjectId b = Map(s.BlockId, "other"); if (b != s.BlockId && write) { Up(s); s.BlockId = b; }
                    ObjectId c = Map(s.LeaderLineTypeId, "other"); if (c != s.LeaderLineTypeId && write) { Up(s); s.LeaderLineTypeId = c; }
                });
            var tss = (DBDictionary)tr.GetObject(db.TableStyleDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry en in tss)
                Rec<TableStyle>(en.Value, s =>
                {
                    foreach (RowType rt in new[] { RowType.TitleRow, RowType.HeaderRow, RowType.DataRow })
                    {
                        ObjectId a = Map(s.TextStyle(rt), "other");
                        if (a != s.TextStyle(rt) && write) { Up(s); s.SetTextStyle(a, (int)rt); }
                    }
                });
        }

        // =====================================================================================
        // Applying
        // =====================================================================================

        /// <summary>
        /// Merges then renames, in the caller's transaction. Each merged copy that still has users after the repoint (a
        /// Civil 3D style, an object type this pass does not reach) keeps its own name with a suffix, reported.
        /// </summary>
        public static string Apply(Transaction tr, Database db, IList<NameDecision> decisions)
        {
            var log = new StringBuilder();
            var tables = new Dictionary<string, ObjectId> { ["block"] = db.BlockTableId, ["text style"] = db.TextStyleTableId, ["linetype"] = db.LinetypeTableId, ["dimension style"] = db.DimStyleTableId };
            ObjectId IdOf(NamedItem i)
            {
                long h = Convert.ToInt64(i.Handle, 16);
                return db.GetObjectId(false, new Handle(h), 0);
            }
            List<NameDecision> ordered = NameMergeRules.Ordered(decisions);
            var merges = ordered.Where(d => d.Action == NameAction.Merge && d.Into != null).ToList();
            var map = merges.ToDictionary(d => IdOf(d.Item), d => IdOf(d.Into));
            int merged = 0, renamed = 0;
            var keptDecisions = new List<NameDecision>();
            var failed = new List<string>();
            if (map.Count > 0)
            {
                Visit(tr, db, (id, where) => map.TryGetValue(id, out ObjectId to) ? to : id, write: true);
                var ids = new ObjectIdCollection(map.Keys.ToArray());
                db.Purge(ids);   // leaves only what nothing uses any more
                var free = new HashSet<ObjectId>(ids.Cast<ObjectId>());
                foreach (NameDecision d in merges)
                {
                    ObjectId id = IdOf(d.Item);
                    if (free.Contains(id)) { tr.GetObject(id, OpenMode.ForWrite).Erase(); merged++; }
                    else { d.Action = NameAction.Rename; d.To = Unique(tr, tables[d.Item.Kind], Stem(d.To) + "_2"); keptDecisions.Add(d); }
                }
            }
            foreach (NameDecision d in ordered.Where(x => x.Action == NameAction.Rename))
            {
                using (Transaction one = tr.TransactionManager.StartTransaction())
                {
                    try
                    {
                        var r = (SymbolTableRecord)one.GetObject(IdOf(d.Item), OpenMode.ForWrite);
                        if (!string.Equals(r.Name, d.To, StringComparison.Ordinal))
                        {
                            if (((SymbolTable)one.GetObject(tables[d.Item.Kind], OpenMode.ForRead)).Has(d.To) && !string.Equals(r.Name, d.To, StringComparison.OrdinalIgnoreCase))
                                d.To = Unique(one, tables[d.Item.Kind], Stem(d.To) + "_2");
                            r.Name = d.To;
                        }
                        one.Commit();
                        renamed++;
                    }
                    catch (System.Exception ex) { one.Abort(); failed.Add($"{d.Item.Kind} {d.Item.Name} ({ex.Message})"); }
                }
            }
            // The final names, after any number taken in the meantime (review of the 462124 run: the planned _2 was shown).
            var kept = keptDecisions.Select(d => $"{d.Item.Kind} {d.Item.Name} (still used by an object or style this tool does not reach, kept as {d.To})").ToList();
            log.AppendLine($"  {renamed} names changed to KSIA_, {merged} identical copies merged into one");
            if (kept.Count > 0) log.AppendLine($"  {kept.Count} copies still used elsewhere were kept under their own KSIA_ name: {string.Join("; ", kept.Take(8))}");
            if (failed.Count > 0) log.AppendLine($"  {failed.Count} not renamed: {string.Join("; ", failed.Take(5))}");
            return log.ToString();
        }

        /// <summary>A name without its number suffixes: KSIA_Standard_2_2 -> KSIA_Standard.</summary>
        private static string Stem(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"(_\d+)+$", "");

        private static string Unique(Transaction tr, ObjectId tableId, string name)
        {
            var table = (SymbolTable)tr.GetObject(tableId, OpenMode.ForRead);
            if (!table.Has(name)) return name;
            string stem = Stem(name);
            for (int n = 2; ; n++) if (!table.Has($"{stem}_{n}")) return $"{stem}_{n}";
        }
    }
}
