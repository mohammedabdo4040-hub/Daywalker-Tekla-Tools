using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Markup;
using OpenDcs.UI;

namespace OpenDcs
{
    internal static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            try
            {
                Bootstrap.Initialize();
                Run(args);
            }
            catch (Exception ex) { Log(ex); MessageBox.Show(ex.ToString(), (IsGaStudio ? "Daywalker GA Studio" : "Daywalker Color Studio") + " — startup error", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Run(string[] args)
        {
                if (args.Length > 0 && args[0] == "--probe")
                {
                    if (args.Length != 2) throw new ArgumentException("Usage: Daywalker.ColorStudio.exe --probe output.json");
                    var engine = new OpenDcs.Tekla.Engine();
                    OpenDcs.Core.JsonFiles.Write(args[1], engine.CaptureActiveState());
                    MessageBox.Show("Drawing state captured to:\n" + args[1], "Read-only drawing capture"); return;
                }
                var app = new Application { ShutdownMode = ShutdownMode.OnLastWindowClose };
                app.DispatcherUnhandledException += (s,e) => { Log(e.Exception); MessageBox.Show(e.Exception.Message, IsGaStudio ? "Daywalker GA Studio" : "Daywalker Color Studio", MessageBoxButton.OK, MessageBoxImage.Error); e.Handled = true; };
                if (IsGaStudio)
                {
                    // Daywalker GA Studio: the same engine built as its own program; opens straight into GA tools.
                    var ga = GaToolsController.CreateStandalone(); app.MainWindow = ga;
                    app.Run(ga); return;
                }
                Window window;
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("OpenDcs.UI.MainWindow.xaml"))
                { if (stream == null) throw new InvalidOperationException("Main window resource is missing."); window = (Window)XamlReader.Load(stream); }
                BrandAssets.Apply(window);
                var controller = new MainController(window); app.MainWindow = window;
                app.Run(window); controller.Dispose();
        }
        /// <summary>True when this build is Daywalker.GaStudio.exe (the separate GA tool).</summary>
        public static bool IsGaStudio => string.Equals(Assembly.GetExecutingAssembly().GetName().Name, "Daywalker.GaStudio", StringComparison.OrdinalIgnoreCase);
        public static void Log(Exception ex)
        {
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenDCS2026");
                Directory.CreateDirectory(folder); File.AppendAllText(Path.Combine(folder, "errors.log"), DateTime.Now.ToString("O") + "\n" + ex + "\n\n");
            }
            catch { /* Logging must not hide the original exception. */ }
        }
    }
}
