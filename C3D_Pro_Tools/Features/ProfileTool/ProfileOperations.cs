using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.DatabaseServices;

namespace C3DProTools.ProfileTool
{
    public sealed class OperationReport
    {
        public int Done;
        public int Skipped;
        public List<string> Notes = new();

        public string Summary(string verb)
        {
            string s = $"{verb}: {Done}" + (Skipped > 0 ? $", skipped: {Skipped}" : "");
            if (Notes.Count > 0)
                s += Environment.NewLine + string.Join(Environment.NewLine, Notes.Take(25))
                   + (Notes.Count > 25 ? $"{Environment.NewLine}... and {Notes.Count - 25} more" : "");
            return s;
        }
    }

    public sealed class CreateOptions
    {
        public ObjectId SurfaceId;
        public string SurfaceName;
        public ObjectId StyleId;
        public ObjectId LabelSetId;
        /// <summary>Null = current layer.</summary>
        public ObjectId LayerId;
        /// <summary>Tokens: {alignment}, {surface}.</summary>
        public string NameTemplate = "{alignment}_{surface}";
        public bool SkipExisting = true;
    }

    public static partial class ProfileOperations
    {
        /// <summary>Compatibility entry points; the headless manager owns locking, undo, validation and reporting.</summary>
        public static OperationReport Delete(Document doc, IEnumerable<ProfileRow> rows) => Legacy(Manage(doc,
            new ProfileManageSettings { Drawing = doc.Name, Action = ProfileManageAction.Delete, Handles = rows.Select(r => r.Handle).ToList() }));

        public static OperationReport CreateOnAll(Document doc, ScanResult scan, CreateOptions o)
        {
            string style, labels, layer;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                style = ProfileScanner.StyleName(tr, o.StyleId); labels = ProfileScanner.StyleName(tr, o.LabelSetId);
                layer = ((LayerTableRecord)tr.GetObject(o.LayerId.IsNull ? doc.Database.Clayer : o.LayerId, OpenMode.ForRead)).Name;
            }
            return Legacy(Manage(doc, new ProfileManageSettings { Drawing = doc.Name, Action = ProfileManageAction.CreateSurface,
                Surface = o.SurfaceName, Style = style, LabelSet = labels, Layer = layer, CreatePattern = o.NameTemplate, SkipExisting = o.SkipExisting }));
        }

        private static OperationReport Legacy(ProfileManageResult r) => new() { Done = r.Done,
            Skipped = r.Items.Count - r.Done, Notes = r.Text().Split(Environment.NewLine).ToList() };

        private static string UniqueName(string name, HashSet<string> taken)
        {
            if (!taken.Contains(name)) return name;
            for (int i = 1; ; i++)
            {
                string n = $"{name} ({i})";
                if (!taken.Contains(n)) return n;
            }
        }
    }
}
