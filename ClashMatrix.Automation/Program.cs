using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Autodesk.Navisworks.Api.Automation;

namespace ClashMatrix.Automation
{
    internal static class Program
    {
        // run <nwf> <plugin.dll|-> <plugin-id> <request.xml> <report.xml> [save-copy.nwf]
        // inspect <files.xml> <plugin.dll|-> <plugin-id> <profiles.xml>
        [STAThread]
        static int Main(string[] args)
        {
            NavisworksApplication app = null;
            try
            {
                if (args.Length < 5 || (args[0] != "run" && args[0] != "inspect")) throw new ArgumentException("Usage: run <nwf> <plugin.dll|-> <plugin-id> <request.xml> <report.xml> [save-copy.nwf], or inspect <files.xml> <plugin.dll|-> <plugin-id> <profiles.xml>");
                app = new NavisworksApplication(); app.DisableProgress();
                if (args[2] != "-") app.AddPluginAssembly(Path.GetFullPath(args[2]));
                if (args[0] == "inspect")
                {
                    var output = new XElement("Profiles");
                    foreach (var file in XDocument.Load(args[1]).Root.Elements("File"))
                    {
                        string path = file.Value, part = Path.GetFullPath(args[4]) + ".part.xml";
                        try
                        {
                            app.OpenFile(path);
                            int code = app.ExecuteAddInPlugin(args[3], "profile", part);
                            if (code != 0 || !File.Exists(part)) throw new IOException("Model inspection plugin returned " + code);
                            var models = XDocument.Load(part).Root.Elements("Model").ToList();
                            // All roots belong to this candidate. A published NWD may expose multiple model roots.
                            output.Add(new XElement("Model", new XAttribute("Path", path), new XAttribute("Geometry", models.Sum(e => (int)e.Attribute("Geometry"))), new XAttribute("Error", ""), models.SelectMany(e => e.Elements("Source")).Select(e => e.Value).Distinct(StringComparer.OrdinalIgnoreCase).Select(s => new XElement("Source", s)), models.SelectMany(e => e.Elements("Layer")).Select(e => e.Value).Distinct(StringComparer.OrdinalIgnoreCase).Select(s => new XElement("Layer", s))));
                        }
                        catch (Exception ex) { output.Add(new XElement("Model", new XAttribute("Path", path), new XAttribute("Geometry", 0), new XAttribute("Error", ex.Message))); }
                        finally { if (File.Exists(part)) File.Delete(part); }
                        new XDocument(output).Save(args[4]); // completed candidates survive a later model failing to open.
                    }
                    return output.Elements("Model").Any(e => ((string)e.Attribute("Error")).Length > 0) ? 1 : 0;
                }
                if (args.Length < 6) throw new ArgumentException("A run needs request and report paths.");
                if (XDocument.Load(args[4]).Root.Attribute("RedirectSourceRoot") != null)
                {
                    // Test fixture only: install a resolver before opening the copied NWF. Production requests omit this.
                    if (app.ExecuteAddInPlugin(args[3], "redirect", Path.GetFullPath(args[4]), Path.GetFullPath(args[5])) != 0) throw new IOException("Could not install the test-copy resolver.");
                }
                app.OpenFile(Path.GetFullPath(args[1]));
                int result = app.ExecuteAddInPlugin(args[3], "request", Path.GetFullPath(args[4]), Path.GetFullPath(args[5]));
                if (result != 0) return result;
                if (args.Length > 6)
                {
                    if (Path.GetFullPath(args[1]).Equals(Path.GetFullPath(args[6]), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Automation only saves to a separate output NWF.");
                    if (File.Exists(args[6])) throw new IOException("The output NWF already exists: " + args[6]);
                    app.SaveFile(Path.GetFullPath(args[6]));
                }
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { app?.Dispose(); }
        }
    }
}
