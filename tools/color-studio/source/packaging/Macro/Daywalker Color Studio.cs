#pragma warning disable 1633
#pragma reference "Tekla.Macros.Runtime"
#pragma reference "Tekla.Structures"
#pragma reference "System.Windows.Forms"
#pragma warning restore 1633

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Tekla.Structures;

namespace OpenDcs2026Launcher
{
    public sealed class Macro
    {
        [Tekla.Macros.Runtime.MacroEntryPointAttribute()]
        public static void Run(Tekla.Macros.Runtime.IMacroRuntime runtime)
        {
            try
            {
                string executable = Locate();
                if (executable == null)
                    throw new FileNotFoundException("Daywalker Color Studio was not found. Import its TSEP into Tekla 2026 and restart Tekla. Expected: Environments\\common\\extensions\\OpenDCS2026\\app\\Daywalker.ColorStudio.exe");
                Process.Start(new ProcessStartInfo
                {
                    FileName = executable,
                    WorkingDirectory = Path.GetDirectoryName(executable),
                    UseShellExecute = false
                });
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Daywalker Color Studio", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string SourcePath([CallerFilePath] string path = "") { return path; }

        private static string Locate()
        {
            // Resolve relative to this installed macro first (also supports isolated TSEP environments).
            var folders = new List<string>();
            string source = SourcePath();
            if (!string.IsNullOrEmpty(source)) folders.Add(Path.GetDirectoryName(source));
            AddOption(folders, "XS_MACRO_DIRECTORY");
            AddOption(folders, "XS_APPLICATIONS_PATH");
            string data = "";
            TeklaStructuresSettings.GetAdvancedOption("XSDATADIR", ref data);
            if (!string.IsNullOrWhiteSpace(data))
                folders.Add(Path.Combine(data.Trim().Trim('"'), "Environments", "common"));
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in folders)
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                string expanded = Environment.ExpandEnvironmentVariables(folder.Trim().Trim('"'));
                if (!Path.IsPathRooted(expanded)) continue;
                DirectoryInfo current;
                try { current = new DirectoryInfo(expanded); }
                catch (ArgumentException) { continue; }
                for (int level = 0; current != null && level < 4; level++, current = current.Parent)
                {
                    if (!visited.Add(current.FullName)) continue;
                    string direct = Path.Combine(current.FullName, "OpenDCS2026", "app", "Daywalker.ColorStudio.exe");
                    if (File.Exists(direct)) return direct;
                    string nested = Path.Combine(current.FullName, "extensions", "OpenDCS2026", "app", "Daywalker.ColorStudio.exe");
                    if (File.Exists(nested)) return nested;
                }
            }
            return null;
        }

        private static void AddOption(List<string> folders, string name)
        {
            string value = "";
            TeklaStructuresSettings.GetAdvancedOption(name, ref value);
            if (!string.IsNullOrWhiteSpace(value)) folders.AddRange(value.Split(';'));
        }
    }
}
