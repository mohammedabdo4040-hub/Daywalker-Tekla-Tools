using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace OpenDcs.UI
{
    /// <summary>
    /// Three icon designs the user can switch between inside the program (header button "Icon").
    /// The choice changes the window/taskbar icon at once and rewrites the Tekla toolbar icon
    /// (macro PNGs in the Tekla environment); Tekla shows the new toolbar icon after a restart.
    /// </summary>
    public static class IconStyle
    {
        public static readonly string[] Styles = { "A", "B", "C" };
        public static readonly string[] Names = { "Colored letters", "Wide type + color rule", "Navy plate" };
        private static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenDCS2026", "icon-style.txt");

        public static string Current
        {
            get
            {
                try { var s = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath).Trim().ToUpperInvariant() : "A"; return Styles.Contains(s) ? s : "A"; }
                catch (Exception) { return "A"; }
            }
        }

        private static byte[] Bytes(string style)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Daywalker.Icon." + style + ".png"))
            {
                if (stream == null) throw new InvalidOperationException("Missing icon design " + style);
                var memory = new MemoryStream(); stream.CopyTo(memory); return memory.ToArray();
            }
        }

        public static BitmapSource Image(string style)
        {
            var image = BitmapFrame.Create(new MemoryStream(Bytes(style)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            image.Freeze(); return image;
        }

        /// <summary>Shows the three designs; returns the chosen style, or null when closed.</summary>
        public static string Choose(Window owner)
        {
            string chosen = null, current = Current;
            var window = new Window { Title = "Icon style", Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize };
            Theme.Dress(window, owner);
            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock { Text = "Choose the icon for the program and its Tekla toolbar button", Margin = new Thickness(4, 0, 0, 12) });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < Styles.Length; i++)
            {
                string style = Styles[i];
                var tile = new StackPanel();
                tile.Children.Add(new Image { Source = Image(style), Width = 150, Height = 150 });
                tile.Children.Add(new TextBlock { Text = (style == current ? "● " : "") + Names[i], Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
                var button = new Button { Content = tile, Margin = new Thickness(6), Padding = new Thickness(12) };
                button.Click += (s, e) => { chosen = style; window.DialogResult = true; };
                row.Children.Add(button);
            }
            root.Children.Add(row);
            root.Children.Add(new TextBlock { Text = "The window icon changes now. Tekla shows the new toolbar icon after Tekla is restarted.", Margin = new Thickness(4, 12, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left });
            window.Content = root;
            return window.ShowDialog() == true ? chosen : null;
        }

        /// <summary>Remembers the choice and applies it to every open window.</summary>
        public static void Use(string style)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
            File.WriteAllText(SettingsPath, style);
            var icon = Image(style);
            foreach (var window in OpenWindows()) window.Icon = icon;
        }

        private static IEnumerable<Window> OpenWindows()
        {
            var app = Application.Current; if (app == null) yield break;
            foreach (var item in (System.Collections.IEnumerable)app.Windows) if (item is Window w) yield return w;
        }

        /// <summary>
        /// Rewrites the Tekla toolbar icon files installed by the extension
        /// (&lt;environment&gt;\macros\modeling|drawings\Daywalker Color Studio.png and OpenDCS2026.png).
        /// Returns a short report for the user.
        /// </summary>
        public static string InstallToTekla(string style)
        {
            var bytes = Bytes(style);
            // app folder = <environment>\extensions\OpenDCS2026\app
            var app = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/'));
            var environment = app.Parent?.Parent?.Parent;
            if (environment == null) return "Tekla toolbar icon not changed: the Tekla environment folder could not be found.";
            int written = 0; var denied = new List<string>();
            foreach (var sub in new[] { "modeling", "drawings" })
                foreach (var name in new[] { "Daywalker Color Studio.png", "OpenDCS2026.png" })
                {
                    var path = Path.Combine(environment.FullName, "macros", sub, name);
                    if (!File.Exists(path)) continue;
                    try { File.WriteAllBytes(path, bytes); written++; }
                    catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException) { denied.Add(path); }
                }
            if (written == 0 && denied.Count == 0) return "Tekla toolbar icon not changed: the icon files were not found under " + environment.FullName + "\\macros.";
            var text = written + " Tekla toolbar icon file(s) updated. Restart Tekla to see the new button icon.";
            if (denied.Count > 0) text += "\n\nWindows did not allow writing:\n" + string.Join("\n", denied) + "\nRun Tekla as administrator once and choose the icon again, or copy the icon there by hand.";
            return text;
        }
    }
}
