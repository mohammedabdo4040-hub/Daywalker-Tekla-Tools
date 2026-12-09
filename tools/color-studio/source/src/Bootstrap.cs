using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace OpenDcs
{
    internal static class Bootstrap
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string path);
        public static string TeklaBin { get; private set; }
        public static void Initialize()
        {
            // Use the user's installed Tekla runtime. NuGet's transitive packages
            // explicitly exclude several runtime assemblies from distribution.
            string configured = Environment.GetEnvironmentVariable("OPEN_DCS_TEKLA2026_BIN");
            if (!string.IsNullOrWhiteSpace(configured)) TeklaBin = Validate(configured);
            else
            {
                var candidates = Process.GetProcessesByName("TeklaStructures").Select(p =>
                {
                    try { return Validate(Path.GetDirectoryName(p.MainModule.FileName)); }
                    catch { return null; }
                    finally { p.Dispose(); }
                }).Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                // Only the install folder is needed here. Several Tekla windows of the same 2026 install share it,
                // so they are fine; the model the tool works on is the one Tekla's API connects to.
                if (candidates.Count >= 1) TeklaBin = candidates[0];
                else TeklaBin = Validate(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tekla Structures", "2026.0", "bin"));
            }
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            if (!SetDllDirectory(TeklaBin)) throw new InvalidOperationException("Could not set the Tekla runtime directory.");
        }
        private static string Validate(string folder)
        {
            string full = Path.GetFullPath(folder), api = Path.Combine(full, "Tekla.Structures.Model.dll");
            if (!File.Exists(api)) throw new DirectoryNotFoundException("Tekla 2026 runtime not found. Open Tekla 2026, or set OPEN_DCS_TEKLA2026_BIN to its bin folder.");
            if (AssemblyName.GetAssemblyName(api).Version.Major != 2026) throw new InvalidOperationException("This build requires Tekla Structures 2026.");
            return full;
        }
        private static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (name != Path.GetFileName(name)) return null;
            string path = Path.Combine(TeklaBin, name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }
    }
}
