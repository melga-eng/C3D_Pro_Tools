using System;
using System.IO;
using System.Xml.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;

namespace C3DProTools.Navis.ClashMatrix
{
    [Plugin("C3DProTools.ClashMatrix", "C3DPro", DisplayName = "Clash Matrix", ToolTip = "Update model files, maintain the Excel clash matrix and run tests by network")]
    [AddInPlugin(AddInLocation.None)]
    public sealed class ClashMatrixCommand : AddInPlugin
    {
        public override int Execute(params string[] args)
        {
            var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (args == null || args.Length == 0) { ShowWindow(); return 0; }
            try
            {
                if (args[0] == "profile" && args.Length == 2) { ModelProfile.Write(args[1], MatrixEngine.Profile(doc)); return 0; }
                if (args[0] != "request" || args.Length != 3) throw new ArgumentException("Expected request <settings.xml> <report.xml>, or profile <profiles.xml>.");
                var result = MatrixOperations.Execute(doc, XDocument.Load(args[1]).Root); new XDocument(result).Save(args[2]);
                return result.Name == "Run" && (int)result.Attribute("Errors") > 0 ? 1 : 0;
            }
            catch (Exception ex)
            {
                if (args.Length >= 3) new XDocument(new XElement("Failed", ex.ToString())).Save(args[2]);
                return 1;
            }
        }
        public static void ShowWindow()
        {
            var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (doc == null || doc.IsClear || !string.Equals(Path.GetExtension(doc.FileName), ".nwf", StringComparison.OrdinalIgnoreCase))
            { System.Windows.Forms.MessageBox.Show("Open and save the clash project NWF first.", "Clash Matrix"); return; }
            using (var form = new FormClashMatrix(doc)) form.ShowDialog();
        }
    }
}
