using System;
using System.IO;
using System.Xml.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;

namespace C3DProTools.Navis.ClashMatrix
{
    [Plugin("C3DProTools.ClashMatrix", "C3DPro", DisplayName = "Run Clash Tests", ToolTip = "Run the clash tests of chosen networks")]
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
        private static FormClashRun _form;

        /// <summary>Opens (or brings back) the Run Clash Tests window.</summary>
        public static void ShowWindow()
        {
            var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
            if (doc == null || doc.IsClear) { System.Windows.Forms.MessageBox.Show("Open the clash model first.", "Run Clash Tests"); return; }
            if (_form == null || _form.IsDisposed) _form = new FormClashRun();
            _form.Show();
            _form.Activate();
            _form.Fill();
        }
    }
}
