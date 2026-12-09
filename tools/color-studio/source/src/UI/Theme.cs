using System;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace OpenDcs.UI
{
    /// <summary>
    /// Dark / light for everything outside a window's own tree: right-click menus, tooltips, popups
    /// and the small dialogs (color picker, batch review). Windows themselves switch through their Tag.
    /// </summary>
    public static class Theme
    {
        private static bool loaded;
        public static bool IsDark(Window window) =>
            window != null && (window.Tag is bool b ? b : string.Equals(window.Tag as string, "True", StringComparison.OrdinalIgnoreCase));

        public static void Apply(bool dark)
        {
            var app = Application.Current; if (app == null) return;
            if (!loaded)
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("OpenDcs.UI.Theme.xaml"))
                    if (stream != null) app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
                loaded = true;
            }
            var r = app.Resources;
            r["PopupBg"] = Brush(dark ? "#121A23" : "#FFFFFF");
            r["PopupFg"] = Brush(dark ? "#F1F5F9" : "#0E1621");
            r["PopupBorder"] = Brush(dark ? "#2E3C4A" : "#C9D2DC");
            r["KeyBg"] = Brush(dark ? "#243444" : "#EEF1F5");
            r["KeyBorder"] = Brush(dark ? "#4A5D70" : "#AEB9C5");
            r["MenuHover"] = Brush(dark ? "#163A66" : "#DCE9FC");
        }

        /// <summary>Gives a code-built dialog the owner's styles and current light/dark look.</summary>
        public static void Dress(Window dialog, Window owner)
        {
            if (owner == null) return;
            dialog.Tag = owner.Tag;
            try { dialog.Resources.MergedDictionaries.Add(owner.Resources); }
            catch (Exception ex) { Program.Log(ex); /* plain dialog look; colors below still apply */ }
            bool dark = IsDark(owner);
            dialog.Background = Brush(dark ? "#080D12" : "#E9EDF2");
            dialog.Foreground = Brush(dark ? "#F1F5F9" : "#0E1621");
        }

        public static SolidColorBrush Brush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze(); return brush;
        }
    }
}
