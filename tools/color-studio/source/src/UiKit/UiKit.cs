// Daywalker.UiKit — small UI companion for Daywalker Color Studio.
// Adds keyboard shortcuts (Invoke command) and remembered window settings (WindowPrefs).
// Compiled against .NET Framework 4.8 base assemblies only; WPF types are reached by reflection
// so this library needs no Tekla or WPF build references.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;

[assembly: AssemblyTitle("Daywalker UiKit")]
[assembly: AssemblyProduct("Daywalker Color Studio")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace Daywalker.UiKit
{
    internal static class Wpf
    {
        private const string Pf = ", PresentationFramework, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        private const string Pc = ", PresentationCore, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
        public static Type F(string name) => Type.GetType(name + Pf, true);
        public static Type C(string name) => Type.GetType(name + Pc, true);
        public static object Get(object o, string p) => o.GetType().GetProperty(p).GetValue(o, null);
        public static void Set(object o, string p, object v) => o.GetType().GetProperty(p).SetValue(o, v, null);
        public static object Call(object o, string m, params object[] args)
        {
            var types = new Type[args.Length]; for (int i = 0; i < args.Length; i++) types[i] = args[i].GetType();
            MethodInfo method = null;
            foreach (var candidate in o.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (candidate.Name != m) continue;
                var ps = candidate.GetParameters(); if (ps.Length != args.Length) continue;
                bool ok = true; for (int i = 0; i < ps.Length; i++) if (!ps[i].ParameterType.IsAssignableFrom(types[i])) { ok = false; break; }
                if (ok) { method = candidate; break; }
            }
            return method?.Invoke(o, args);
        }
        public static object MainWindow()
        {
            var app = F("System.Windows.Application").GetProperty("Current").GetValue(null, null);
            return app == null ? null : Get(app, "MainWindow");
        }
    }

    internal static class Lookup { }

    /// <summary>Command for KeyBinding / MenuItem. CommandParameter = x:Name of a control in the main window.
    /// Button: click it (only if enabled and visible). Toggle/CheckBox: flip it. TextBox: focus and select all.</summary>
    public sealed class Invoke : ICommand
    {
        public event EventHandler CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object parameter) => true;
        /// <summary>Named control in the active window first (e.g. GA Tools), then in the main window.</summary>
        private static object Find(string name)
        {
            var app = Wpf.F("System.Windows.Application").GetProperty("Current").GetValue(null, null);
            if (app == null) return null;
            foreach (var w in (System.Collections.IEnumerable)Wpf.Get(app, "Windows"))
                if ((bool)Wpf.Get(w, "IsActive")) { var found = Wpf.Call(w, "FindName", name); if (found != null) return found; }
            var main = Wpf.Get(app, "MainWindow");
            return main == null ? null : Wpf.Call(main, "FindName", name);
        }
        public void Execute(object parameter)
        {
            try
            {
                var name = parameter as string; if (string.IsNullOrEmpty(name)) return;
                var element = Find(name); if (element == null) return;
                if (!(bool)Wpf.Get(element, "IsEnabled") || !(bool)Wpf.Get(element, "IsVisible")) return;
                var type = element.GetType();
                var toggle = Wpf.F("System.Windows.Controls.Primitives.ToggleButton");
                if (toggle.IsAssignableFrom(type))
                {
                    var dp = (DependencyProperty)toggle.GetField("IsCheckedProperty").GetValue(null);
                    var current = ((DependencyObject)element).GetValue(dp) as bool?;
                    // SetCurrentValue keeps any binding (e.g. Dark mode bound to Window.Tag) alive.
                    ((DependencyObject)element).SetCurrentValue(dp, current != true);
                    return;
                }
                var buttonBase = Wpf.F("System.Windows.Controls.Primitives.ButtonBase");
                if (buttonBase.IsAssignableFrom(type))
                {
                    var click = buttonBase.GetField("ClickEvent").GetValue(null);
                    var args = Activator.CreateInstance(Wpf.C("System.Windows.RoutedEventArgs"), click);
                    Wpf.Call(element, "RaiseEvent", args);
                    return;
                }
                if (Wpf.F("System.Windows.Controls.Primitives.TextBoxBase").IsAssignableFrom(type))
                { Wpf.Call(element, "Focus"); Wpf.Call(element, "SelectAll"); }
            }
            catch (Exception) { /* A shortcut must never crash the tool. */ }
        }
    }

    /// <summary>Attached property: dw:WindowPrefs.Remember="True" on the Window (set it as the LAST attribute).
    /// Restores size, position, maximized state and dark mode (Window.Tag) from the previous session.</summary>
    public static class WindowPrefs
    {
        public static readonly DependencyProperty RememberProperty = DependencyProperty.RegisterAttached(
            "Remember", typeof(bool), typeof(WindowPrefs), new PropertyMetadata(false, Changed));
        public static bool GetRemember(DependencyObject d) => (bool)d.GetValue(RememberProperty);
        public static void SetRemember(DependencyObject d, bool value) => d.SetValue(RememberProperty, value);

        private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenDCS2026", "ui-settings.txt");
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(e.NewValue is bool on) || !on) return;
            Safe(() => Restore(d));
            var closing = d.GetType().GetEvent("Closing");
            closing?.AddEventHandler(d, (CancelEventHandler)((s, a) => Safe(() => Save(d))));
        }

        private static void Safe(Action action) { try { action(); } catch (Exception) { /* settings are a convenience only */ } }

        private static Dictionary<string, string> Read()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(FilePath)) return map;
            foreach (var line in File.ReadAllLines(FilePath))
            { int i = line.IndexOf('='); if (i > 0) map[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim(); }
            return map;
        }

        private static double Num(Dictionary<string, string> m, string k) =>
            m.TryGetValue(k, out var s) && double.TryParse(s, NumberStyles.Float, Inv, out var v) && !double.IsNaN(v) && !double.IsInfinity(v) ? v : double.NaN;

        private static void Restore(DependencyObject window)
        {
            var m = Read(); if (m.Count == 0) return;
            // Dark is the default look (Tag="True" in XAML); a saved choice wins either way.
            if (m.TryGetValue("dark", out var dark)) Wpf.Set(window, "Tag", dark == "1");
            double l = Num(m, "left"), t = Num(m, "top"), w = Num(m, "width"), h = Num(m, "height");
            if (double.IsNaN(l) || double.IsNaN(t) || double.IsNaN(w) || double.IsNaN(h)) return;
            var sp = Wpf.F("System.Windows.SystemParameters");
            double vl = (double)sp.GetProperty("VirtualScreenLeft").GetValue(null, null), vt = (double)sp.GetProperty("VirtualScreenTop").GetValue(null, null);
            double vw = (double)sp.GetProperty("VirtualScreenWidth").GetValue(null, null), vh = (double)sp.GetProperty("VirtualScreenHeight").GetValue(null, null);
            double minW = (double)Wpf.Get(window, "MinWidth"), minH = (double)Wpf.Get(window, "MinHeight");
            w = Math.Max(minW, Math.Min(w, vw)); h = Math.Max(minH, Math.Min(h, vh));
            // Only restore a position that is still visible (monitor may have been unplugged).
            bool visible = l >= vl - 40 && t >= vt - 10 && l + 160 <= vl + vw && t + 60 <= vt + vh;
            Wpf.Set(window, "Width", w); Wpf.Set(window, "Height", h);
            if (visible)
            {
                var manual = Enum.Parse(Wpf.F("System.Windows.WindowStartupLocation"), "Manual");
                Wpf.Set(window, "WindowStartupLocation", manual);
                Wpf.Set(window, "Left", l); Wpf.Set(window, "Top", t);
            }
            if (m.TryGetValue("state", out var state) && state == "Maximized")
                Wpf.Set(window, "WindowState", Enum.Parse(Wpf.F("System.Windows.WindowState"), "Maximized"));
        }

        private static void Save(DependencyObject window)
        {
            string state = Wpf.Get(window, "WindowState").ToString();
            double l, t, w, h;
            if (state == "Normal") { l = (double)Wpf.Get(window, "Left"); t = (double)Wpf.Get(window, "Top"); w = (double)Wpf.Get(window, "ActualWidth"); h = (double)Wpf.Get(window, "ActualHeight"); }
            else { var r = (Rect)Wpf.Get(window, "RestoreBounds"); if (r.IsEmpty) return; l = r.Left; t = r.Top; w = r.Width; h = r.Height; }
            var tag = Wpf.Get(window, "Tag");
            bool dark = tag is bool b ? b : string.Equals(tag as string, "True", StringComparison.OrdinalIgnoreCase);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllLines(FilePath, new[] {
                "# Daywalker Color Studio interface settings",
                "dark=" + (dark ? "1" : "0"),
                "state=" + (state == "Maximized" ? "Maximized" : "Normal"),
                "left=" + l.ToString("0", Inv), "top=" + t.ToString("0", Inv),
                "width=" + w.ToString("0", Inv), "height=" + h.ToString("0", Inv) });
        }
    }
}
