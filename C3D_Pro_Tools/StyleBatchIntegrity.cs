using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace C3DProTools
{
    /// <summary>Checks Civil entity style properties, including secondary label styles, in an unopened database.
    /// Properties that Civil says do not apply are recorded as unreadable; a previously valid reference must stay readable.</summary>
    internal sealed class StyleBatchIntegrity
    {
        public readonly Dictionary<string, bool> References = new Dictionary<string, bool>();
        public readonly HashSet<string> Entities = new HashSet<string>();
        public int InvalidObjects => References.Where(p => !p.Value).Select(p => p.Key.Split('/')[0]).Distinct().Count();

        public static StyleBatchIntegrity Read(Database db)
        {
            var result = new StyleBatchIntegrity();
            var properties = new Dictionary<Type, PropertyInfo[]>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                for (long h = 1; h < db.Handseed.Value; h++)
                {
                    if (!db.TryGetObjectId(new Handle(h), out ObjectId id) || id.IsNull || !id.IsValid || id.IsErased) continue;
                    DBObject obj = tr.GetObject(id, OpenMode.ForRead);
                    if (!(obj is Autodesk.Civil.DatabaseServices.Entity)) continue;
                    string handle = id.Handle.ToString();
                    result.Entities.Add(handle);
                    Type type = obj.GetType();
                    if (!properties.TryGetValue(type, out PropertyInfo[] props))
                        properties[type] = props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                            .Where(p => p.PropertyType == typeof(ObjectId) && p.CanRead && p.GetIndexParameters().Length == 0
                                && p.Name.Contains("Style", StringComparison.Ordinal)).ToArray();
                    foreach (PropertyInfo p in props)
                    {
                        bool valid = false;
                        try
                        {
                            ObjectId style = (ObjectId)p.GetValue(obj);
                            valid = !style.IsNull && style.IsValid && !style.IsErased;
                        }
                        catch (TargetInvocationException) { } // not all Civil entity kinds have a StyleId
                        result.References[handle + "/" + p.Name] = valid;
                    }
                }
                tr.Commit();
            }
            return result;
        }

        public void RequirePreserved(StyleBatchIntegrity after)
        {
            if (!Entities.SetEquals(after.Entities)) throw new InvalidOperationException("Civil 3D entity count/handles changed; drawing not saved.");
            foreach (var reference in References.Where(p => p.Value))
                if (!after.References.TryGetValue(reference.Key, out bool valid) || !valid)
                    throw new InvalidOperationException("Civil 3D object lost its style: " + reference.Key + "; drawing not saved.");
            if (after.InvalidObjects > InvalidObjects) throw new InvalidOperationException("More Civil 3D objects have null/erased styles; drawing not saved.");
        }
    }
}
