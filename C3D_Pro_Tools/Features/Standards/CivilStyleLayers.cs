using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices.Styles;
using Autodesk.Civil.Settings;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("LayerManagerSafeFixture")]

namespace C3DProTools.Features.Standards
{
    /// <summary>Read-only Civil layer references, including invisible components and unused styles.
    /// API signatures checked against api_combined_2026.db (types/members/parameters, 2026-11-28).
    /// Never retain Civil wrappers beyond the caller's transaction.</summary>
    internal sealed class CivilStyleLayers
    {
        private readonly Dictionary<string, List<string>> _styles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _settings = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<ObjectId> _seen = new();
        private readonly List<string> _errors = new();
        internal IEnumerable<string> Names => _styles.Keys.Concat(_settings.Keys).Distinct(StringComparer.OrdinalIgnoreCase);
        internal string IncompleteReason => _errors.Count == 0 ? null : "Civil 3D layer references could not all be read: " + _errors[0];

        internal string Reason(string layer)
        {
            if (_styles.TryGetValue(layer, out var styles)) return "used by Civil 3D style " + string.Join(", ", styles);
            if (_settings.TryGetValue(layer, out var settings)) return "used by Civil 3D object layers " + string.Join(", ", settings);
            // An incomplete scan must never authorize erasing an unexamined reference.
            return IncompleteReason;
        }

        internal static CivilStyleLayers Read(Transaction tr, Database db)
        {
            var result = new CivilStyleLayers();
            result.Try("Civil styles", () =>
            {
                CivilDocument civil = CivilDocument.GetCivilDocument(db);
                StylesRoot root = civil.Styles;
                result.Walk(root, tr, 0);
                // Extension-method collections are not visible to the property walker (as in StyleCatalog).
                result.Try("pressure pipes", () => result.Collection(root.GetPressurePipeStyles(), tr));
                result.Try("pressure fittings", () => result.Collection(root.GetPressureFittingStyles(), tr));
                result.Try("pressure appurtenances", () => result.Collection(root.GetPressureAppurtenanceStyles(), tr));
                result.Try("pressure pipe labels", () => result.Walk(root.LabelStyles.GetPressurePipeLabelStyles(), tr, 0));
                result.Try("pressure fitting labels", () => result.Walk(root.LabelStyles.GetPressureFittingLabelStyles(), tr, 0));
                result.Try("pressure appurtenance labels", () => result.Walk(root.LabelStyles.GetPressureAppurtenanceLabelStyles(), tr, 0));
                result.Try("survey labels", () => result.Walk(root.LabelStyles.GetSurveyLabelStyles(), tr, 0));
                result.Try("pressure bands", () => result.Collection(root.BandStyles.GetProfileViewPressureNetworkBandStyles(), tr));
                result.Try("pressure pipe tables", () => result.Collection(root.TableStyles.GetPressurePipeTableStyles(), tr));
                result.Try("pressure fitting tables", () => result.Collection(root.TableStyles.GetPressureFittingTableStyles(), tr));
                result.Try("pressure appurtenance tables", () => result.Collection(root.TableStyles.GetPressureAppurtenanceTableStyles(), tr));
                result.Try("object layers", () =>
                {
                    var layers = civil.Settings.DrawingSettings.ObjectLayerSettings;
                    foreach (SettingsObjectLayerType kind in Enum.GetValues(typeof(SettingsObjectLayerType)))
                        result.Try("object layers " + kind, () =>
                        {
                            var setting = layers.GetObjectLayerSetting(kind);
                            Add(result._settings, setting.LayerName, kind.ToString());
                            if (!setting.LayerId.IsNull && tr.GetObject(setting.LayerId, OpenMode.ForRead) is LayerTableRecord layer)
                                Add(result._settings, layer.Name, kind.ToString());
                        });
                });
            });
            return result;
        }

        // Walk only the styles tree. Do not probe arbitrary settings/ambient properties (some native getters crash).
        private void Walk(object node, Transaction tr, int depth)
        {
            if (node == null) return;
            if (depth > 8) { _errors.Add("style collection nesting exceeds 8"); return; }
            if (node is IEnumerable collection) { Collection(collection, tr); return; }
            foreach (PropertyInfo p in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Type type = p.PropertyType;
                if (!p.CanRead || p.GetIndexParameters().Length > 0 || type.IsValueType || type == typeof(string) ||
                    type.Namespace == null || !type.Namespace.StartsWith("Autodesk.Civil", StringComparison.Ordinal) ||
                    p.Name.Contains("Expression") || p.Name.Contains("Setting")) continue;
                Try(node.GetType().Name + "." + p.Name, () => Walk(p.GetValue(node), tr, depth + 1));
            }
        }

        private void Collection(IEnumerable collection, Transaction tr)
        {
            if (collection == null) return;
            foreach (object entry in collection)
                if (entry is ObjectId id) Style(id, tr);
        }

        private void Style(ObjectId id, Transaction tr)
        {
            if (id.IsNull || !id.IsValid || id.IsErased || !_seen.Add(id)) return;
            Try("style " + id.Handle, () =>
            {
                if (tr.GetObject(id, OpenMode.ForRead) is not StyleBase style) return;
                string name = style.Name;
                Type type = style.GetType();
                // Display properties include marker, feature-line, table and view-frame components whose getters
                // are named GetMarkerDisplayStyle..., GetDataTextDisplayStyle..., etc., rather than GetDisplayStyle*.
                foreach (PropertyInfo p in DisplayProperties(type))
                    Try(name + "." + p.Name, () => Add(_styles, ((DisplayStyle)p.GetValue(style)).Layer, name));
                foreach (MethodInfo method in DisplayMethods(type))
                {
                    ParameterInfo[] args = method.GetParameters();
                    if (args.Length == 0)
                        Try(name + "." + method.Name, () => Add(_styles, ((DisplayStyle)method.Invoke(style, null)).Layer, name));
                    else
                        foreach (object value in Enum.GetValues(args[0].ParameterType))
                            Try(name + "." + method.Name + "(" + value + ")", () =>
                                Add(_styles, ((DisplayStyle)method.Invoke(style, new[] { value })).Layer, name));
                }
                if (style is LabelStyle label)
                {
                    Try(name + ".Label.Layer", () => Add(_styles, label.Properties.Label.Layer.Value, name));
                    for (int i = 0; i < label.ChildrenCount; i++)
                    {
                        int child = i;
                        Try(name + ".child", () => Style(label[child], tr));
                    }
                }
                // Bands own internal label styles, not all of which appear in LabelStylesRoot's collections.
                // A link that cannot be read (no parent, no marker style) is no reference; the linked style's own layers are
                // still read through Style(), whose failures do count (TEST DRAWING 2026-11-28: 3530 ParentLabelStyleId errors).
                foreach (PropertyInfo p in StyleReferences(type))
                {
                    ObjectId linked;
                    try { linked = (ObjectId)p.GetValue(style); } catch (Exception) { continue; }
                    Style(linked, tr);
                }
            });
        }

        private static readonly Dictionary<Type, PropertyInfo[]> _displayProperties = new();
        private static readonly Dictionary<Type, MethodInfo[]> _displayMethods = new();
        private static readonly Dictionary<Type, PropertyInfo[]> _styleReferences = new();
        private static PropertyInfo[] DisplayProperties(Type type) => Cached(_displayProperties, type, () => type.GetProperties()
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.PropertyType == typeof(DisplayStyle) &&
                !type.GetMethods().Any(m => m.Name == "Get" + p.Name && m.ReturnType == typeof(DisplayStyle) && m.GetParameters().Length == 0)).ToArray());
        private static MethodInfo[] DisplayMethods(Type type) => Cached(_displayMethods, type, () => type.GetMethods()
            // GroupPlotStyle.GetDisplayPlan(enum) is another display getter; do not depend on the GetDisplayStyle prefix.
            .Where(m => m.Name.StartsWith("Get", StringComparison.Ordinal) && m.ReturnType == typeof(DisplayStyle) &&
                (m.GetParameters().Length == 0 || m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsEnum)).ToArray());
        private static PropertyInfo[] StyleReferences(Type type) => Cached(_styleReferences, type, () => type.GetProperties()
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.PropertyType == typeof(ObjectId) && p.Name.EndsWith("StyleId", StringComparison.Ordinal) && p.Name != "ParentLabelStyleId").ToArray());
        private static T Cached<T>(Dictionary<Type, T> cache, Type type, Func<T> read)
        {
            if (!cache.TryGetValue(type, out T value)) cache[type] = value = read();
            return value;
        }

        private static void Add(Dictionary<string, List<string>> into, string layer, string name)
        {
            if (string.IsNullOrWhiteSpace(layer)) return;
            if (!into.TryGetValue(layer, out var names)) into[layer] = names = new List<string>();
            if (names.Count < 2 && !names.Contains(name)) names.Add(name);
        }

        internal IReadOnlyList<string> Errors => _errors;

        // Civil 3D's ways of saying a style has no such part: an empty link, a component that does not apply, or (IFC Tile 105
        // copy, 2026-11-28: Basic.DataTextDisplayStyleModel of a table style) "not valid in the current state of the object".
        private static bool NoSuchPart(Exception ex) =>
            ex is InvalidOperationException ||
            ex is Autodesk.AutoCAD.Runtime.Exception ae && (ae.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.NullObjectId ||
                ae.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.NotApplicable || ae.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.InvalidInput);

        private void Try(string member, Action read)
        {
            try { read(); }
            catch (Exception ex)
            {
                if (ex is TargetInvocationException invocation && invocation.InnerException != null) ex = invocation.InnerException;
                // "This style has no such part" is not a reference we failed to read (TEST DRAWING 2026-11-28: KSIA_Standard's
                // empty ProfileEndingVertexMarkerStyleId made every layer look unreadable, so Delete removed nothing).
                if (NoSuchPart(ex)) return;
                _errors.Add(member + ": " + ex.Message);
            }
        }
    }
}
