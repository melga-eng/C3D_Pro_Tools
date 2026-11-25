using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Aec.PropertyData.DatabaseServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using C3DProTools.Features.Standards;
using CivilDb = Autodesk.Civil.DatabaseServices;

namespace C3DProTools.Features.PropertySets
{
    /// <summary>One network part as the property set tool sees it.</summary>
    internal sealed class PsetPart
    {
        public ObjectId Id;
        public string Handle, Network, Kind, Name, Description, Size, Layer, Style;
        public double X, Y;
        public bool Structure => Kind == "structure" || Kind == "fitting" || Kind == "appurtenance";
        /// <summary>
        /// The rule key: kind, the system of its KSIA layer, type ("pipe | Ss_70_30_50 | MV 5X3 WAY DUCT BANK TYPE-1"). The
        /// layer's system keeps MV and LV parts that share a catalogue description apart (review finding 2026-11-25).
        /// </summary>
        public string Key => Kind + " | " + (PsetLogic.SsFromLayer(Layer) is string ss ? ss + " | " : "") + LayerRules.TypeKey(Description, Size);
    }

    /// <summary>
    /// KSIADC property sets on a drawing (2026-11-25): bring the four definitions in from the KSIADC template, extend Cost &amp;
    /// Estimating and Planning and Monitoring to pipes, delete old definitions, attach the sets by "applies to", fill values
    /// from the part-type rules kept in the drawing, write construction activity IDs on selected parts, check what is missing.
    /// Every change: lock, one transaction, one UNDO step, a per-item report.
    /// </summary>
    internal static class PropertySetsOp
    {
        private const string Key = "C3DPRO_PSETS";

        // =====================================================================================
        // Settings in the drawing
        // =====================================================================================

        public static PsetSettings Load(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                string json = null;
                if (nod.Contains(Key) && tr.GetObject(nod.GetAt(Key), OpenMode.ForRead) is Xrecord x && x.Data != null)
                {
                    var sb = new StringBuilder();
                    foreach (TypedValue v in x.Data) if (v.TypeCode == (short)DxfCode.Text) sb.Append(v.Value as string);
                    json = sb.ToString();
                }
                tr.Commit();
                return PsetSettings.Read(json);
            }
        }

        public static void Save(Document doc, PsetSettings s)
        {
            string json = s.Write();
            var values = new List<TypedValue>();
            for (int i = 0; i < json.Length; i += 1000) values.Add(new TypedValue((short)DxfCode.Text, json.Substring(i, Math.Min(1000, json.Length - i))));
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                var nod = (DBDictionary)tr.GetObject(doc.Database.NamedObjectsDictionaryId, OpenMode.ForRead);
                if (nod.Contains(Key)) ((Xrecord)tr.GetObject(nod.GetAt(Key), OpenMode.ForWrite)).Data = new ResultBuffer(values.ToArray());
                else
                {
                    nod.UpgradeOpen();
                    var x = new Xrecord { Data = new ResultBuffer(values.ToArray()) };
                    nod.SetAt(Key, x);
                    tr.AddNewlyCreatedDBObject(x, true);
                }
                tr.Commit();
            }
        }

        // =====================================================================================
        // Reading
        // =====================================================================================

        /// <summary>The parts of every gravity and pressure network (all when <paramref name="networks"/> is null).</summary>
        public static List<PsetPart> ReadParts(Transaction tr, Database db, ICollection<string> networks)
        {
            var list = new List<PsetPart>();
            Unreadable = 0;
            CivilDocument civil = CivilDocument.GetCivilDocument(db);
            bool Wanted(string n) => networks == null || networks.Contains(n, StringComparer.OrdinalIgnoreCase);
            // A part Civil 3D cannot read (dead data-shortcut networks throw "Retrieve attribute failed") is left out.
            void Try(Func<PsetPart> read) { try { list.Add(read()); } catch (System.Exception) { Unreadable++; } }
            foreach (ObjectId nid in civil.GetPipeNetworkIds())
            {
                string name;
                CivilDb.Network net;
                try { net = (CivilDb.Network)tr.GetObject(nid, OpenMode.ForRead); name = net.Name; } catch (System.Exception) { Unreadable++; continue; }
                if (!Wanted(name)) continue;
                foreach (ObjectId id in net.GetStructureIds())
                    Try(() =>
                    {
                        var s = (CivilDb.Structure)tr.GetObject(id, OpenMode.ForRead);
                        return new PsetPart { Id = id, Handle = id.Handle.ToString(), Network = name, Kind = "structure", Name = s.Name, Description = s.Description, Size = s.PartSizeName, Layer = s.Layer, Style = s.StyleName, X = s.Position.X, Y = s.Position.Y };
                    });
                foreach (ObjectId id in net.GetPipeIds())
                    Try(() =>
                    {
                        var p = (CivilDb.Pipe)tr.GetObject(id, OpenMode.ForRead);
                        return new PsetPart { Id = id, Handle = id.Handle.ToString(), Network = name, Kind = "pipe", Name = p.Name, Description = p.Description, Size = p.PartSizeName, Layer = p.Layer, Style = p.StyleName, X = (p.StartPoint.X + p.EndPoint.X) / 2, Y = (p.StartPoint.Y + p.EndPoint.Y) / 2 };
                    });
            }
            foreach (ObjectId nid in civil.GetPressurePipeNetworkIds())
            {
                string name;
                CivilDb.PressurePipeNetwork net;
                try { net = (CivilDb.PressurePipeNetwork)tr.GetObject(nid, OpenMode.ForRead); name = net.Name; } catch (System.Exception) { Unreadable++; continue; }
                if (!Wanted(name)) continue;
                void Add(ObjectIdCollection ids, string kind)
                {
                    foreach (ObjectId id in ids)
                        Try(() =>
                        {
                            var p = (CivilDb.PressurePart)tr.GetObject(id, OpenMode.ForRead);
                            double x = p.Position.X, y = p.Position.Y;
                            if (p is CivilDb.PressurePipe pp) { x = (pp.StartPoint.X + pp.EndPoint.X) / 2; y = (pp.StartPoint.Y + pp.EndPoint.Y) / 2; }
                            return new PsetPart { Id = id, Handle = id.Handle.ToString(), Network = name, Kind = kind, Name = p.Name, Description = p.PartDescription, Size = p.PartFamilyName, Layer = p.Layer, Style = p.StyleName, X = x, Y = y };
                        });
                }
                Add(net.GetPipeIds(), "pressure pipe");
                Add(net.GetFittingIds(), "fitting");
                Add(net.GetAppurtenanceIds(), "appurtenance");
            }
            return list;
        }

        /// <summary>Parts or networks the last reads could not open (reported, never guessed).</summary>
        public static int Unreadable;

        /// <summary>The network names of the drawing, with their part counts.</summary>
        public static List<(string name, int parts)> Networks(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                // Every network by name, also one whose parts Civil 3D cannot read (W-1 in 460203: 0 parts shown).
                var counts = ReadParts(tr, db, null).GroupBy(p => p.Network).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                CivilDocument civil = CivilDocument.GetCivilDocument(db);
                var names = new SortedSet<string>(counts.Keys, StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId nid in civil.GetPipeNetworkIds().Cast<ObjectId>().Concat(civil.GetPressurePipeNetworkIds().Cast<ObjectId>()))
                    try { names.Add(((Autodesk.AutoCAD.DatabaseServices.Entity)tr.GetObject(nid, OpenMode.ForRead)) is CivilDb.Network n ? n.Name : ((CivilDb.PressurePipeNetwork)tr.GetObject(nid, OpenMode.ForRead)).Name); }
                    catch (System.Exception) { }
                tr.Commit();
                return names.Select(n => (n, counts.TryGetValue(n, out int c) ? c : 0)).ToList();
            }
        }

        /// <summary>The KSIADC definitions of the drawing by name.</summary>
        public static Dictionary<string, ObjectId> Definitions(Transaction tr, Database db)
        {
            var d = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            var dict = new DictionaryPropertySetDefinitions(db);
            foreach (ObjectId id in dict.Records)
                d[((PropertySetDefinition)tr.GetObject(id, OpenMode.ForRead)).Name] = id;
            return d;
        }

        /// <summary>
        /// The dictionary property set definitions live in (AEC_PROPERTY_SET_DEFS in the named objects dictionary); opening
        /// the AEC wrapper first makes AEC create it in a drawing that has none.
        /// </summary>
        private static ObjectId DefinitionsDictionary(Transaction tr, Database db)
        {
            _ = new DictionaryPropertySetDefinitions(db).Records;
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            const string name = "AEC_PROPERTY_SET_DEFS";
            if (nod.Contains(name)) return nod.GetAt(name);
            foreach (ObjectId id in new DictionaryPropertySetDefinitions(db).Records)
                return tr.GetObject(id, OpenMode.ForRead).OwnerId;
            throw new InvalidOperationException("the drawing has no property set definitions dictionary");
        }

        /// <summary>The RX class names of an object and its parents (AeccDbPipe, AeccDbEntity, AcDbEntity...).</summary>
        private static HashSet<string> ClassChain(DBObject o)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (RXClass c = o.GetRXClass(); c != null; c = c.MyParent) set.Add(c.Name);
            return set;
        }

        private static bool AppliesTo(PropertySetDefinition def, HashSet<string> chain) =>
            def.AppliesToAll || def.AppliesToFilter.Cast<string>().Any(chain.Contains);

        // =====================================================================================
        // 1. Definitions: import, extend, delete old
        // =====================================================================================

        public static string ImportDefinitions(Document doc, PsetSettings s)
        {
            var log = new StringBuilder();
            if (!File.Exists(s.TemplatePath)) return $"Template not found: {s.TemplatePath}. Nothing was changed.";
            Database db = doc.Database;
            using (doc.LockDocument())
            using (var src = new Database(false, true))
            {
                src.ReadDwgFile(s.TemplatePath, FileOpenMode.OpenForReadAndAllShare, true, null);
                src.CloseInput(true);
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    Dictionary<string, ObjectId> have = Definitions(tr, db);
                    var toCopy = new ObjectIdCollection();
                    using (Transaction st = src.TransactionManager.StartTransaction())
                    {
                        Dictionary<string, ObjectId> theirs = Definitions(st, src);
                        foreach (string name in Ksi.Sets)
                        {
                            if (!theirs.TryGetValue(name, out ObjectId id)) { log.AppendLine($"  {name}: not in the template"); continue; }
                            if (have.ContainsKey(name)) log.AppendLine($"  {name}: already in the drawing (kept)");
                            else toCopy.Add(id);
                        }
                        st.Commit();
                    }
                    if (toCopy.Count > 0)
                    {
                        ObjectId owner = DefinitionsDictionary(tr, db);
                        var map = new IdMapping();
                        src.WblockCloneObjects(toCopy, owner, map, DuplicateRecordCloning.Ignore, false);
                        foreach (IdPair p in map)
                            if (p.IsPrimary && p.IsCloned && tr.GetObject(p.Value, OpenMode.ForRead) is PropertySetDefinition d) log.AppendLine($"  {d.Name}: brought in from the template");
                    }
                    have = Definitions(tr, db);
                    // Cost & Estimating and Planning and Monitoring on pipes too (template omission; your choice a).
                    foreach (string name in Ksi.ExtendedSets)
                    {
                        if (!have.TryGetValue(name, out ObjectId id)) continue;
                        var def = (PropertySetDefinition)tr.GetObject(id, OpenMode.ForRead);
                        if (def.AppliesToAll) continue;
                        StringCollection f = def.AppliesToFilter;
                        List<string> add = Ksi.PipeClasses.Where(c => !f.Contains(c)).ToList();
                        if (add.Count == 0) continue;
                        def.UpgradeOpen();
                        var nf = new StringCollection();
                        foreach (string c in f) nf.Add(c);
                        foreach (string c in add) nf.Add(c);
                        def.SetAppliesToFilter(nf, false);
                        log.AppendLine($"  {name}: now applies to {string.Join(", ", add)} too");
                    }
                    log.Insert(0, DeleteOld(tr, db, s.DeleteSets));
                    log.Append(MoveOldKsiSets(tr, db));
                    tr.Commit();
                }
            }
            return "Definitions:\n" + log;
        }

        /// <summary>Deletes the named definitions ("CHE_*" patterns): their property sets come off every object first.</summary>
        private static string DeleteOld(Transaction tr, Database db, IList<string> patterns)
        {
            if (patterns == null || patterns.Count == 0) return "";
            var log = new StringBuilder();
            Dictionary<string, ObjectId> defs = Definitions(tr, db);
            var doomed = defs.Where(kv => !Ksi.Sets.Contains(kv.Key, StringComparer.OrdinalIgnoreCase) && patterns.Any(p => Like(kv.Key, p)))
                             .ToDictionary(kv => kv.Value, kv => kv.Key);
            if (doomed.Count == 0) return "";
            var removed = doomed.Keys.ToDictionary(k => k, k => 0);
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId bid in bt)
            {
                var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                if (btr.IsFromExternalReference || btr.IsDependent) continue;
                foreach (ObjectId id in btr)
                {
                    DBObject o = tr.GetObject(id, OpenMode.ForRead);
                    ObjectIdCollection sets;
                    try { sets = PropertyDataServices.GetPropertySets(o); } catch { continue; }
                    if (sets == null || sets.Count == 0) continue;
                    foreach (ObjectId sid in sets)
                    {
                        var ps = (PropertySet)tr.GetObject(sid, OpenMode.ForRead);
                        if (!doomed.ContainsKey(ps.PropertySetDefinition)) continue;
                        if (!o.IsWriteEnabled) o.UpgradeOpen();
                        PropertyDataServices.RemovePropertySet(o, ps.PropertySetDefinition);
                        removed[ps.PropertySetDefinition]++;
                    }
                }
            }
            foreach (KeyValuePair<ObjectId, string> kv in doomed)
            {
                tr.GetObject(kv.Key, OpenMode.ForWrite).Erase();
                log.AppendLine($"  {kv.Value}: deleted ({removed[kv.Key]} objects carried it)");
            }
            return log.ToString();
        }

        /// <summary>
        /// The 3 June template's four sets (Asset Management, Classification, Cost &amp; Estimating, Planning and Monitoring):
        /// each value moves to the field of the same name in the 9 Sep sets (attached where needed; a value already there is
        /// kept), then the old sets come off and their definitions are deleted. A field the new template does not have (T&amp;C
        /// Activity ID) is reported, not moved.
        /// </summary>
        private static string MoveOldKsiSets(Transaction tr, Database db)
        {
            Dictionary<string, ObjectId> defs = Definitions(tr, db);
            var old = Ksi.OldSets.Where(defs.ContainsKey).ToDictionary(n => defs[n], n => n);
            var neu = Ksi.Sets.Where(defs.ContainsKey).ToDictionary(n => n, n => (PropertySetDefinition)tr.GetObject(defs[n], OpenMode.ForRead));
            if (old.Count == 0) return "";
            if (neu.Count == 0) return "  Old KSIADC sets kept: the new sets are not in the drawing.\n";
            var fieldsOf = neu.ToDictionary(kv => kv.Key, kv => new HashSet<string>(kv.Value.Definitions.Cast<PropertyDefinition>().Select(p => p.Name)));
            int objects = 0, moved = 0, kept = 0, left = 0;
            var dropped = new SortedSet<string>();
            var stillUsed = new HashSet<ObjectId>();
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId bid in bt)
            {
                var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                if (btr.IsFromExternalReference || btr.IsDependent) continue;
                foreach (ObjectId id in btr)
                {
                    DBObject o = tr.GetObject(id, OpenMode.ForRead);
                    ObjectIdCollection sets;
                    try { sets = PropertyDataServices.GetPropertySets(o); } catch { continue; }
                    if (sets == null || sets.Count == 0) continue;
                    var values = new List<(string field, string value)>();
                    var oldDefs = new List<ObjectId>();
                    foreach (ObjectId sid in sets)
                    {
                        var ps = (PropertySet)tr.GetObject(sid, OpenMode.ForRead);
                        if (!old.ContainsKey(ps.PropertySetDefinition)) continue;
                        oldDefs.Add(ps.PropertySetDefinition);
                        var od = (PropertySetDefinition)tr.GetObject(ps.PropertySetDefinition, OpenMode.ForRead);
                        foreach (PropertyDefinition pd in od.Definitions)
                        {
                            string v = Value(ps, pd.Name);
                            if (!string.IsNullOrWhiteSpace(v)) values.Add((pd.Name, v));
                        }
                    }
                    if (oldDefs.Count == 0) continue;
                    objects++;
                    if (!o.IsWriteEnabled) o.UpgradeOpen();
                    HashSet<string> chain = ClassChain(o);
                    bool stuck = false;   // a value that belongs in the new sets but has nowhere to go here
                    foreach ((string field, string value) in values)
                    {
                        string setName = fieldsOf.Where(kv => kv.Value.Contains(field)).Select(kv => kv.Key).FirstOrDefault();
                        if (setName == null)
                        {
                            // A field the 9 Sep template has (its set missing from the drawing) keeps the old set; one it
                            // dropped (T&C Activity ID) is reported and let go (review finding: no value lost by accident).
                            if (Ksi.Shown.Contains(field) || field.StartsWith("KSI_AM_")) stuck = true; else dropped.Add(field);
                            continue;
                        }
                        PropertySetDefinition nd = neu[setName];
                        PropertySet ns = SetOf(tr, o, nd.ObjectId, OpenMode.ForWrite);
                        if (ns == null)
                        {
                            if (!AppliesTo(nd, chain)) { stuck = true; continue; }
                            PropertyDataServices.AddPropertySet(o, nd.ObjectId);
                            ns = SetOf(tr, o, nd.ObjectId, OpenMode.ForWrite);
                        }
                        if (string.IsNullOrWhiteSpace(Value(ns, field))) { ns.SetAt(ns.PropertyNameToId(field), value); moved++; } else kept++;
                    }
                    if (stuck) { left++; foreach (ObjectId d in oldDefs) stillUsed.Add(d); continue; }
                    foreach (ObjectId d in oldDefs.Distinct()) PropertyDataServices.RemovePropertySet(o, d);
                }
            }
            var deleted = new List<string>();
            foreach (KeyValuePair<ObjectId, string> kv in old)
                if (!stillUsed.Contains(kv.Key)) { tr.GetObject(kv.Key, OpenMode.ForWrite).Erase(); deleted.Add(kv.Value); }
            return $"  3 June sets moved to the 9 Sep sets: {objects} objects, {moved} values moved, {kept} kept (already set)" +
                   (dropped.Count > 0 ? $"; not in the new template, dropped: {string.Join(", ", dropped)}" : "") +
                   (left > 0 ? $"; {left} objects keep their old sets (a value has no place in this drawing's new sets: bring in the full 9 Sep template)" : "") +
                   (deleted.Count > 0 ? $"; deleted {string.Join(", ", deleted)}" : "") + "\n";
        }

        private static bool Like(string name, string pattern) =>
            Regex.IsMatch(name, "^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase);

        // =====================================================================================
        // 2. Attach by "applies to"
        // =====================================================================================

        public static string Attach(Document doc)
        {
            Database db = doc.Database;
            var added = new Dictionary<string, int>();
            int failed = 0; string firstError = null;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Dictionary<string, ObjectId> have = Definitions(tr, db);
                var defs = Ksi.Sets.Where(have.ContainsKey).Select(n => (PropertySetDefinition)tr.GetObject(have[n], OpenMode.ForRead)).ToList();
                if (defs.Count == 0) return "Attach: the drawing has none of the KSIADC definitions. Run Import first. Nothing was changed.";
                var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in ms)
                {
                    DBObject o = tr.GetObject(id, OpenMode.ForRead);
                    HashSet<string> chain = ClassChain(o);
                    foreach (PropertySetDefinition def in defs)
                    {
                        if (!AppliesTo(def, chain)) continue;
                        try
                        {
                            if (!PropertyDataServices.GetPropertySet(o, def.ObjectId).IsNull) continue;
                        }
                        catch { /* not attached: GetPropertySet throws on some versions */ }
                        try
                        {
                            if (!o.IsWriteEnabled) o.UpgradeOpen();
                            PropertyDataServices.AddPropertySet(o, def.ObjectId);
                            added[def.Name] = added.TryGetValue(def.Name, out int n) ? n + 1 : 1;
                        }
                        catch (System.Exception ex) { failed++; firstError = firstError ?? $"{id.ObjectClass.DxfName} {id.Handle}: {ex.Message}"; }
                    }
                }
                tr.Commit();
            }
            var sb = new StringBuilder("Attach:\n");
            foreach (string n in Ksi.Sets) sb.AppendLine($"  {n}: attached to {(added.TryGetValue(n, out int c) ? c : 0)} objects");
            if (failed > 0) sb.AppendLine($"  {failed} could not take a set (first: {firstError})");
            return sb.ToString();
        }

        // =====================================================================================
        // Reading and writing values
        // =====================================================================================

        private static PropertySet SetOf(Transaction tr, DBObject o, ObjectId defId, OpenMode mode)
        {
            ObjectId sid;
            try { sid = PropertyDataServices.GetPropertySet(o, defId); } catch { return null; }
            return sid.IsNull ? null : (PropertySet)tr.GetObject(sid, mode);
        }

        private static string Value(PropertySet ps, string field)
        {
            try { return ps.GetAt(ps.PropertyNameToId(field))?.ToString() ?? ""; } catch { return null; }
        }

        /// <summary>Writes a field; true when the value changed.</summary>
        private static bool Write(PropertySet ps, string field, string value)
        {
            int pid = ps.PropertyNameToId(field);
            string now = ps.GetAt(pid)?.ToString() ?? "";
            if (now == (value ?? "")) return false;
            if (!ps.IsWriteEnabled) ps.UpgradeOpen();
            ps.SetAt(pid, value ?? "");
            return true;
        }

        /// <summary>The current values of every KSI field of a part (field -> value; null when the set is missing).</summary>
        public static Dictionary<string, string> Values(Transaction tr, Database db, ObjectId id)
        {
            Dictionary<string, ObjectId> have = Definitions(tr, db);
            DBObject o = tr.GetObject(id, OpenMode.ForRead);
            var d = new Dictionary<string, string>();
            foreach (string field in Ksi.Shown)
            {
                string set = Ksi.SetOf(field);
                PropertySet ps = have.TryGetValue(set, out ObjectId defId) ? SetOf(tr, o, defId, OpenMode.ForRead) : null;
                d[field] = ps == null ? null : Value(ps, field);
            }
            return d;
        }

        // =====================================================================================
        // 3. Rules: suggested for part types that have none
        // =====================================================================================

        public sealed class Sources
        {
            public List<BoqItem> Boq = new List<BoqItem>();
            public List<Activity> Programme = new List<Activity>();
            public Dictionary<string, string> Uniclass = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<(double x, double y)> Boundary;
            public string Notes = "";
            public Dictionary<string, Activity> ById;   // built on first use
        }

        /// <summary>Reads the attached files; what cannot be read is said in Notes, never guessed.</summary>
        public static Sources ReadSources(PsetSettings s)
        {
            var src = new Sources();
            var notes = new StringBuilder();
            try
            {
                if (File.Exists(s.BoqPath)) src.Boq = PsetLogic.ParseBoq(XlsxReader.Read(s.BoqPath).SelectMany(x => x.rows));
                else if (!string.IsNullOrEmpty(s.BoqPath)) notes.AppendLine($"  BOQ not found: {s.BoqPath}");
            }
            catch (System.Exception ex) { notes.AppendLine($"  BOQ could not be read: {ex.Message}"); }
            try
            {
                if (File.Exists(s.ProgrammePath)) src.Programme = PsetLogic.ParseProgramme(XlsxReader.Read(s.ProgrammePath).First().rows);
                else if (!string.IsNullOrEmpty(s.ProgrammePath)) notes.AppendLine($"  Programme not found: {s.ProgrammePath}");
            }
            catch (System.Exception ex) { notes.AppendLine($"  Programme could not be read: {ex.Message}"); }
            if (Directory.Exists(s.UniclassFolder))
            {
                foreach (string table in new[] { "EF", "Ss", "Pr" })
                {
                    string f = Directory.GetFiles(s.UniclassFolder, $"Uniclass2015_{table}_*.xlsx").OrderBy(x => x).LastOrDefault();
                    if (f == null) { notes.AppendLine($"  Uniclass {table} table not in {s.UniclassFolder}"); continue; }
                    try { foreach (var kv in PsetLogic.ParseUniclass(XlsxReader.Read(f).First().rows)) src.Uniclass[kv.Key] = kv.Value; }
                    catch (System.Exception ex) { notes.AppendLine($"  {Path.GetFileName(f)} could not be read: {ex.Message}"); }
                }
            }
            else if (!string.IsNullOrEmpty(s.UniclassFolder)) notes.AppendLine($"  Uniclass folder not found: {s.UniclassFolder}");
            if (!string.IsNullOrEmpty(s.BoundaryPath) && !File.Exists(s.BoundaryPath)) notes.AppendLine($"  Plot boundary not found: {s.BoundaryPath} (BOQ codes are not written)");
            if (File.Exists(s.BoundaryPath))
            {
                try { src.Boundary = ReadBoundary(s.BoundaryPath, s.BoundaryLayer); }
                catch (System.Exception ex) { notes.AppendLine($"  Plot boundary could not be read: {ex.Message}"); }
                if (src.Boundary == null) notes.AppendLine($"  No closed outline found in {Path.GetFileName(s.BoundaryPath)}");
            }
            src.Notes = notes.ToString();
            return src;
        }

        /// <summary>The largest closed polyline of the boundary drawing (on the given layer when one is named).</summary>
        private static List<(double x, double y)> ReadBoundary(string path, string layer)
        {
            using (var db = new Database(false, true))
            {
                db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                db.CloseInput(true);
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    List<(double, double)> best = null; double area = 0;
                    var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId id in ms)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is Polyline pl) || !pl.Closed) continue;
                        if (!string.IsNullOrEmpty(layer) && !string.Equals(pl.Layer, layer, StringComparison.OrdinalIgnoreCase)) continue;
                        if (pl.Area <= area) continue;
                        area = pl.Area;
                        best = new List<(double, double)>();
                        // Arcs are followed in 1 m steps so the inside test keeps their shape.
                        double len = pl.Length;
                        for (double d = 0; d < len; d += 1.0)
                        {
                            var p = pl.GetPointAtDist(d);
                            best.Add((p.X, p.Y));
                        }
                    }
                    tr.Commit();
                    return best;
                }
            }
        }

        /// <summary>Adds a suggested rule for every part type of the drawing's networks that has none; returns what was added.</summary>
        public static string SuggestRules(Database db, PsetSettings s, Sources src, ICollection<ObjectId> only = null)
        {
            List<PsetPart> parts;
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction()) { parts = ReadScope(tr, db, s, only); tr.Commit(); }
            var log = new StringBuilder();
            foreach (IGrouping<string, PsetPart> g in parts.GroupBy(p => p.Key).OrderBy(g => g.Key))
            {
                if (s.RuleFor(g.Key) != null) continue;
                string ss = g.Select(p => PsetLogic.SsFromLayer(p.Layer)).Where(x => x != null).GroupBy(x => x).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault() ?? "";
                // A layer code that the Ss table does not have is not used (the ICT parts' C-Ss_55 layers are piped supply).
                if (ss.Length > 0 && src.Uniclass.Count > 0 && !src.Uniclass.ContainsKey(ss)) ss = "";
                (List<BoqItem> inside, List<BoqItem> outside) = PsetLogic.SuggestBoq(g.Key, src.Boq);
                var rule = new PsetRule
                {
                    Key = g.Key, Ss = ss,
                    Ef = PsetLogic.EfFromSs(ss, src.Uniclass.Count > 0 ? src.Uniclass : null) ?? "",
                    Pr = PsetLogic.SuggestPr(g.Key) ?? "",
                    BoqInside = inside, BoqOutside = outside,
                    Nrm = PsetLogic.SuggestNrm(ss) ?? "",
                    Engineering = PsetLogic.SuggestEngineering(g.Key, s.EngineeringArea, src.Programme)?.Id ?? "",
                };
                s.Rules.Add(rule);
                log.AppendLine($"  {g.Key} ({g.Count()} parts): EF {Show(rule.Ef)}, Ss {Show(rule.Ss)}, Pr {Show(rule.Pr)}, BOQ {Show(PsetLogic.BoqValue(rule.BoqInside))}" +
                               $"{(PsetLogic.BoqValue(rule.BoqOutside) != PsetLogic.BoqValue(rule.BoqInside) ? $" (outside plot {PsetLogic.BoqValue(rule.BoqOutside)})" : "")}, NRM {Show(rule.Nrm)}, Eng {Show(rule.Engineering)}");
            }
            return log.Length == 0 ? "Rules: every part type already has a rule.\n" : "Rules suggested (check them):\n" + log;
        }

        private static string Show(string v) => string.IsNullOrEmpty(v) ? "-" : v;

        // =====================================================================================
        // 4. Fill from the rules
        // =====================================================================================

        /// <summary>
        /// The parts a step works on: the selected ones when <paramref name="only"/> is given (any network: your choice
        /// 2026-11-25, "selected shall be filled if selected and needed"), else every part of the networks ticked for this drawing.
        /// </summary>
        public static List<PsetPart> ReadScope(Transaction tr, Database db, PsetSettings s, ICollection<ObjectId> only)
        {
            if (only == null) return ReadParts(tr, db, s.Networks);
            var want = new HashSet<ObjectId>(only);
            var nets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ObjectId id in want)
                try
                {
                    DBObject o = tr.GetObject(id, OpenMode.ForRead);
                    if (o is CivilDb.Part gp) nets.Add(gp.NetworkName);
                    else if (o is CivilDb.PressurePart pp) nets.Add(pp.NetworkName);
                }
                catch (System.Exception) { Unreadable++; }
            return nets.Count == 0 ? new List<PsetPart>() : ReadParts(tr, db, nets).Where(p => want.Contains(p.Id)).ToList();
        }

        /// <summary>
        /// The WBS of a part from the baseline (the export has WBS names, not codes): the WBS path of the segment its
        /// construction activities belong to (several joined by " | "); null when it has none or the programme is not read.
        /// </summary>
        public static string WbsOf(IEnumerable<string> constructionIds, Sources src)
        {
            if (src == null || src.Programme.Count == 0) return null;
            var byId = src.ById ?? (src.ById = src.Programme.GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase));
            List<string> paths = constructionIds.Where(byId.ContainsKey).Select(i => byId[i].Segment).Distinct().ToList();
            return paths.Count == 0 ? null : string.Join(" | ", paths);
        }

        public static string Fill(Document doc, PsetSettings s, Sources src, ICollection<ObjectId> only = null)
        {
            Database db = doc.Database;
            int changed = 0, same = 0, noRule = 0, noSet = 0, outside = 0, unreadable = 0;
            var noRuleTypes = new SortedSet<string>();
            var noDesc = new SortedSet<string>();
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Dictionary<string, ObjectId> have = Definitions(tr, db);
                List<PsetPart> parts = ReadScope(tr, db, s, only);
                unreadable = Unreadable;
                foreach (PsetPart p in parts)
                {
                    PsetRule r = s.RuleFor(p.Key);
                    if (r == null) { noRule++; noRuleTypes.Add(p.Key); continue; }
                    // A boundary that was set but cannot be read leaves the BOQ field as it is: guessing "inside" would
                    // overwrite outside items (review finding 2026-11-25).
                    bool boundaryMissing = !string.IsNullOrEmpty(s.BoundaryPath) && src.Boundary == null;
                    bool inPlot = src.Boundary == null || PsetLogic.Inside(src.Boundary, p.X, p.Y);
                    if (!inPlot) outside++;
                    string Desc(string code)
                    {
                        if (string.IsNullOrEmpty(code)) return "";
                        if (src.Uniclass.TryGetValue(code, out string t)) return t;
                        noDesc.Add(code);
                        return null;   // unknown: the description is left as it is
                    }
                    var values = new Dictionary<string, string>
                    {
                        [Ksi.EfCode] = r.Ef, [Ksi.EfDesc] = Desc(r.Ef),
                        [Ksi.SsCode] = r.Ss, [Ksi.SsDesc] = Desc(r.Ss),
                        [Ksi.PrCode] = r.Pr, [Ksi.PrDesc] = Desc(r.Pr),
                        [Ksi.Boq] = boundaryMissing ? null : PsetLogic.BoqValue(inPlot ? r.BoqInside : r.BoqOutside),
                        [Ksi.Nrm] = r.Nrm,
                        [Ksi.Engineering] = r.Engineering,
                    };
                    DBObject o = tr.GetObject(p.Id, OpenMode.ForRead);
                    // WBS Code (Element Operations, structures) from the part's construction activities.
                    PropertySet desc = have.TryGetValue(Ksi.DescSet, out ObjectId dId) ? SetOf(tr, o, dId, OpenMode.ForRead) : null;
                    // A rule field left empty never clears a value already on the part (review finding: a fresh suggestion
                    // with no BOQ item must not wipe a BOQ code written before).
                    foreach (string k in values.Keys.ToList()) if (values[k] == "") values[k] = null;
                    if (desc != null)
                    {
                        List<string> cids = PsetLogic.SplitIds(Value(desc, Ksi.Construction));
                        values[Ksi.WbsCode] = cids.Count == 0 ? "" : WbsOf(cids, src);   // no activities: no WBS (review finding)
                    }
                    bool any = false, missing = false;
                    foreach (IGrouping<string, KeyValuePair<string, string>> g in values.Where(v => v.Value != null).GroupBy(v => Ksi.SetOf(v.Key)))
                    {
                        PropertySet ps = have.TryGetValue(g.Key, out ObjectId defId) ? SetOf(tr, o, defId, OpenMode.ForRead) : null;
                        // Element Operations applies to structures only: a pipe without it is not missing anything.
                        if (ps == null) { if (g.Key != Ksi.OpsSet) missing = true; continue; }
                        foreach (KeyValuePair<string, string> v in g) any |= Write(ps, v.Key, v.Value);
                    }
                    if (missing) noSet++;
                    if (any) changed++; else same++;
                }
                tr.Commit();
            }
            var sb = new StringBuilder("Fill:\n");
            sb.AppendLine($"  {changed} parts changed, {same} already right, {outside} outside the NCRD plot (outside items)");
            if (noSet > 0) sb.AppendLine($"  {noSet} parts lack a set (run Attach)");
            if (unreadable > 0) sb.AppendLine($"  {unreadable} parts or networks could not be read by Civil 3D: not filled, not checked");
            if (noRule > 0) sb.AppendLine($"  {noRule} parts of types with no rule: {string.Join("; ", noRuleTypes)}");
            if (noDesc.Count > 0) sb.AppendLine($"  Codes not in the Uniclass tables (description left): {string.Join(", ", noDesc)}");
            return sb.ToString();
        }

        // =====================================================================================
        // 5. Construction activity IDs on chosen parts
        // =====================================================================================

        /// <summary>Writes the construction IDs on the parts; pipes and structures may get different IDs of the same segment.</summary>
        public static string AssignConstruction(Document doc, IList<ObjectId> parts, Func<PsetPart, IEnumerable<string>> idsFor, PsetSettings s, Sources src = null)
        {
            Database db = doc.Database;
            int changed = 0, same = 0, noSet = 0, skipped = 0;
            var want = new HashSet<ObjectId>(parts);
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Dictionary<string, ObjectId> have = Definitions(tr, db);
                if (!have.TryGetValue(Ksi.PlanSet, out ObjectId defId)) return $"Assign: the drawing has no {Ksi.PlanSet} definition. Bring in the KSIADC sets first. Nothing was changed.";
                // The selection may hold parts of networks not chosen for filling; their networks are read too.
                var nets = new HashSet<string>(s.Networks, StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId id in want)
                    try
                    {
                        DBObject o = tr.GetObject(id, OpenMode.ForRead);
                        if (o is CivilDb.Part gp) nets.Add(gp.NetworkName);
                        else if (o is CivilDb.PressurePart pp) nets.Add(pp.NetworkName);
                    }
                    catch (System.Exception) { }
                List<PsetPart> all = ReadParts(tr, db, nets).Where(p => want.Contains(p.Id)).ToList();
                skipped = want.Count - all.Count;
                have.TryGetValue(Ksi.OpsSet, out ObjectId opsId);
                foreach (PsetPart p in all)
                {
                    DBObject o = tr.GetObject(p.Id, OpenMode.ForRead);
                    PropertySet ps = SetOf(tr, o, defId, OpenMode.ForRead);
                    if (ps == null) { noSet++; continue; }
                    List<string> ids = idsFor(p).ToList();
                    if (Write(ps, Ksi.Construction, PsetLogic.JoinIds(ids))) changed++; else same++;
                    // The WBS Code follows the construction activities (structures: Element Operations).
                    string wbs = ids.Count == 0 ? "" : WbsOf(ids, src);
                    PropertySet ops = opsId.IsNull ? null : SetOf(tr, o, opsId, OpenMode.ForRead);
                    if (wbs != null && ops != null) Write(ops, Ksi.WbsCode, wbs);
                }
                tr.Commit();
            }
            return $"Construction IDs: {changed} parts written, {same} already had them" + (noSet > 0 ? $", {noSet} lack {Ksi.PlanSet} (attach the sets)" : "") +
                   (skipped > 0 ? $", {skipped} selected objects are not network parts" : "") + ".\n";
        }

        // =====================================================================================
        // 5b. Construction IDs automatically: learn the taxiway key from your picks, place the rest
        // =====================================================================================

        /// <summary>The alignments of a drawing as sampled lines (every 2 m), read from a copy in memory.</summary>
        public static Dictionary<string, AlignmentLine> ReadAlignments(string path)
        {
            var lines = new Dictionary<string, AlignmentLine>(StringComparer.OrdinalIgnoreCase);
            using (var adb = new Database(false, true))
            {
                adb.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
                adb.CloseInput(true);
                using (Transaction tr = adb.TransactionManager.StartTransaction())
                {
                    var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(adb), OpenMode.ForRead);
                    foreach (ObjectId id in ms)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is CivilDb.Alignment a)) continue;
                        var line = new AlignmentLine { Name = a.Name };
                        for (double st = a.StartingStation; ; st += 2)
                        {
                            double s = Math.Min(st, a.EndingStation), x = 0, y = 0;
                            try { a.PointLocation(s, 0, ref x, ref y); line.Points.Add((s, x, y)); } catch (System.Exception) { }
                            if (s >= a.EndingStation) break;
                        }
                        if (line.Points.Count > 1) lines[a.Name] = line;
                    }
                    tr.Commit();
                }
            }
            return lines;
        }

        private static string SystemOf(string ss) =>
            string.IsNullOrEmpty(ss) ? null : ss.StartsWith("Ss_70_30_45") ? "LV" : ss.StartsWith("Ss_70") ? "MV" : ss.StartsWith("Ss_75") ? "ICT" : null;

        /// <summary>
        /// Construction IDs without picking: the taxiway key is learned from the parts that already carry one segment's IDs
        /// (you assigned them by hand); every part of the filled networks with no Construction ID yet is placed on the segment
        /// of its system whose taxiway alignment is nearest and whose chainage holds it. Parts it cannot place are listed, never
        /// guessed. With <paramref name="apply"/> false nothing is written (the preview).
        /// </summary>
        public static string AutoConstruction(Document doc, PsetSettings s, Sources src, bool apply)
        {
            var log = new StringBuilder();
            if (src.Programme.Count == 0) return "Automatic: no programme read. Nothing was changed.\n";
            if (!File.Exists(s.AlignmentsPath)) return $"Automatic: the alignments drawing is not set or not found ({s.AlignmentsPath}). Nothing was changed.\n";
            Dictionary<string, AlignmentLine> lines = ReadAlignments(s.AlignmentsPath);
            var byId = src.Programme.ToDictionary(a => a.Id, a => a, StringComparer.OrdinalIgnoreCase);
            List<SegmentRef> segments = PsetLogic.Segments(src.Programme).Select(x => AutoAssign.Parse(x.segment)).ToList();
            var segmentActs = PsetLogic.Segments(src.Programme).ToDictionary(x => x.segment.StartsWith("Construction > ") ? x.segment.Substring(15) : x.segment, x => x.activities);

            // The parts and what they carry now.
            var spots = new List<(PsetPart part, PartSpot spot, List<string> ids)>();
            using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (PsetPart p in ReadParts(tr, doc.Database, s.Networks))
                {
                    PsetRule r = s.RuleFor(p.Key);
                    string system = SystemOf(r?.Ss) ?? SystemOf(PsetLogic.SsFromLayer(p.Layer));
                    var ids = PsetLogic.SplitIds(Values(tr, doc.Database, p.Id)[Ksi.Construction]);
                    spots.Add((p, new PartSpot { Handle = p.Handle, Structure = p.Structure, System = system, X = p.X, Y = p.Y }, ids));
                }
                tr.Commit();
            }

            // Learn: parts whose IDs all belong to one segment.
            var assigned = new List<(SegmentRef seg, PartSpot part)>();
            foreach (var x in spots.Where(x => x.ids.Count > 0))
            {
                List<string> segs = x.ids.Where(byId.ContainsKey).Select(i => byId[i].Segment).Distinct().ToList();
                if (segs.Count != 1) continue;
                SegmentRef seg = segments.FirstOrDefault(g => "Construction > " + g.Segment == segs[0] || g.Segment == segs[0]);
                if (seg != null) assigned.Add((seg, x.spot));
            }
            var lineList = lines.Values.ToList();
            foreach (string tw in assigned.Where(a => a.seg.HasRange).Select(a => a.seg.Taxiway).Distinct())
            {
                TaxiwayKey have = s.Keys.FirstOrDefault(k => k.Taxiway == tw);
                if (have != null && have.Confirmed) continue;
                TaxiwayKey learned = AutoAssign.Learn(tw, assigned, lineList, s.MaxOffset, out string why);
                if (learned == null)
                {
                    // Your picks now contradict the key learned before: it is dropped, never used (review finding).
                    if (have != null) { s.Keys.Remove(have); log.AppendLine($"  Txwy. {tw}: the key learned before ({have.Alignment}, shift {have.Shift:0}) no longer fits your picks and was dropped"); }
                    log.AppendLine($"  Txwy. {tw}: not learned ({why})");
                    continue;
                }
                if (have != null) s.Keys.Remove(have);
                s.Keys.Add(learned);
            }
            log.Insert(0, "Taxiway key (programme name = alignment, chainage = station + shift):\n" +
                          (s.Keys.Count == 0 ? "  none yet: assign one run of each taxiway by hand first\n"
                           : string.Concat(s.Keys.OrderBy(k => k.Taxiway).Select(k => $"  Txwy. {k.Taxiway} = {k.Alignment}, shift {k.Shift:0}" +
                                 (k.Confirmed ? " (set by you)" : $" (learned; shifts {k.ShiftMin:0} to {k.ShiftMax:0} fit)") +
                                 (k.AirsideSign == 0 ? ", Airside side not known" : $", Airside on the {(k.AirsideSign > 0 ? "left" : "right")} of {k.Alignment}") + "\n"))));

            // Nothing to learn from yet: say what to do first instead of listing every part (your run 2026-11-25).
            if (s.Keys.Count == 0)
                return log.ToString() +
                       $"Nothing can be placed yet: none of the {spots.Count} parts has a Construction ID to learn from.\n" +
                       "First assign one run of each taxiway by hand (page 3: find its segment, click it, \"Pick parts in drawing & assign\"),\n" +
                       "then click \"Assign the rest automatically\" again. Nothing was written.\n";

            // Place the parts with no Construction ID.
            var plan = new List<(PsetPart part, SegmentRef seg)>();
            var open = new List<(PsetPart part, string why)>();
            foreach (var x in spots.Where(x => x.ids.Count == 0))
            {
                (SegmentRef seg, string why) = AutoAssign.Place(x.spot, segments, s.Keys, lines, s.MaxOffset);
                if (seg == null) open.Add((x.part, why)); else plan.Add((x.part, seg));
            }
            log.AppendLine($"Parts: {spots.Count}; already assigned {spots.Count(x => x.ids.Count > 0)}; placed {plan.Count}; for you {open.Count}.");
            foreach (var g in plan.GroupBy(p => p.seg.Segment).OrderBy(g => g.Key)) log.AppendLine($"  {g.Count()} parts -> {g.Key}");
            foreach (var g in open.GroupBy(o => o.why).OrderByDescending(g => g.Count()))
                log.AppendLine($"  for you: {g.Count()} parts, {g.Key}: {string.Join(", ", g.Take(8).Select(o => o.part.Name))}{(g.Count() > 8 ? " ..." : "")}");
            if (!apply || plan.Count == 0) return log.ToString() + (apply ? "" : "Preview only: nothing was written.\n");

            var want = plan.ToDictionary(p => p.part.Id, p => segmentActs.TryGetValue(p.seg.Segment, out List<Activity> acts) ? acts : new List<Activity>());
            log.Append(AssignConstruction(doc, want.Keys.ToList(), p => want[p.Id].Where(a => PsetLogic.TakesByDefault(a, p.Structure)).Select(a => a.Id), s, src));
            return log.ToString();
        }

        // =====================================================================================
        // 6. Check
        // =====================================================================================

        public sealed class Finding { public PsetPart Part; public string Problem; }

        public static List<Finding> Check(Database db, PsetSettings s, Sources src)
        {
            var list = new List<Finding>();
            var ids = new HashSet<string>(src.Programme.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);
            var boq = new HashSet<string>(src.Boq.Select(b => b.Item));
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (PsetPart p in ReadParts(tr, db, s.Networks))
                {
                    Dictionary<string, string> v = Values(tr, db, p.Id);
                    var problems = new List<string>();
                    foreach (string set in Ksi.Required.Select(Ksi.SetOf).Distinct())
                        if (Ksi.Required.Where(f => Ksi.SetOf(f) == set).All(f => v[f] == null)) problems.Add($"no {set} set");
                    List<string> empty = Ksi.Required.Where(f => v[f] != null && v[f].Trim().Length == 0).ToList();
                    if (empty.Count > 0) problems.Add("empty: " + string.Join(", ", empty.Select(Short)));
                    if (ids.Count > 0)
                        foreach (string f in new[] { Ksi.Engineering, Ksi.Construction })
                        {
                            List<string> gone = PsetLogic.SplitIds(v[f]).Where(i => !ids.Contains(i)).ToList();
                            if (gone.Count > 0) problems.Add($"{Short(f)} not in the programme: {string.Join(", ", gone)}");
                        }
                    if (boq.Count > 0)
                    {
                        List<string> gone = PsetLogic.SplitIds(v[Ksi.Boq]).Where(i => !boq.Contains(i)).ToList();
                        if (gone.Count > 0) problems.Add($"BOQ item not in the BOQ: {string.Join(", ", gone)}");
                    }
                    foreach (string pr in problems) list.Add(new Finding { Part = p, Problem = pr });
                }
                tr.Commit();
            }
            return list;
        }

        public static string Short(string field) => field.Replace("KSI_CL_Uniclass 2015 ", "").Replace("KSI_CE_", "").Replace("KSI_PM_", "").Replace(" Activity ID", " ID");

        // =====================================================================================
        // 7. A new BOQ: follow the rules' items
        // =====================================================================================

        /// <summary>
        /// Follows every rule item into the new BOQ. The rules take the new items only when every item was found
        /// (<paramref name="unresolved"/> = 0): an item that was removed or rewritten is never kept under its old number
        /// (review finding 2026-11-25).
        /// </summary>
        public static string FollowBoq(PsetSettings s, IList<BoqItem> boq, bool apply, out int unresolved)
        {
            var log = new StringBuilder();
            int same = 0;
            var moves = new List<(List<BoqItem> list, int i, BoqItem now)>();
            unresolved = 0;
            foreach (PsetRule r in s.Rules)
                foreach (List<BoqItem> items in new[] { r.BoqInside, r.BoqOutside })
                    for (int i = 0; i < items.Count; i++)
                    {
                        (BoqItem now, string change) = PsetLogic.Follow(items[i], boq);
                        if (change == null) { same++; continue; }
                        log.AppendLine($"  {r.Key}: {change}");
                        if (now == null) unresolved++; else moves.Add((items, i, now));
                    }
            if (apply && unresolved == 0) foreach ((List<BoqItem> list, int i, BoqItem now) in moves) list[i] = now;
            return $"BOQ: {same} items unchanged" + (log.Length > 0 ? ", changes:\n" + log : ".\n") +
                   (unresolved > 0 ? $"  {unresolved} items could not be followed: set them in the rules first. Nothing was changed.\n" : "");
        }
    }
}
