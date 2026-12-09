using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using OpenDcs.Core;
using D = Tekla.Structures.Drawing;

namespace OpenDcs.UI
{
    public sealed class SwatchConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        { try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(((ColorSpec)value).Hex)); } catch { return Brushes.Gray; } }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    public sealed class ContrastConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        { try { return Palette.ContrastText(((ColorSpec)value).Hex) == "#000000" ? Brushes.Black : Brushes.White; } catch { return Brushes.Black; } }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    public static class ColorPicker
    {
        private static string ValidHex(string value, string fallback)
        { try { new ColorSpec { Hex = value.Trim() }.Validate(); return value.Trim(); } catch { return fallback; } }
        public static ColorSpec Pick(Window owner, ColorSpec current)
        {
            ColorSpec selected = null;
            var window = new Window { Title = "Color", Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, Background = Brushes.White };
            Theme.Dress(window, owner);
            var panel = new StackPanel { Margin = new Thickness(16), Width = 390 };
            panel.Children.Add(new TextBlock { Text = "Tekla palette", Margin = new Thickness(0,0,0,8) });
            var palette = new WrapPanel();
            foreach (D.DrawingColors native in Enum.GetValues(typeof(D.DrawingColors)))
            {
                if (native == D.DrawingColors.Invisible) continue;
                var c = new D.TeklaDrawingColor(native).RGBColor;
                var spec = new ColorSpec { Native = native.ToString(), Hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}" };
                var button = new Button { Content = native.ToString(), ToolTip = native.ToString(), Width = 91, Height = 33, Margin = new Thickness(3), Background = (Brush)new SwatchConverter().Convert(spec,null,null,null), Foreground = (Brush)new ContrastConverter().Convert(spec,null,null,null) };
                button.Click += (s,e) => { selected = spec; window.DialogResult = true; }; palette.Children.Add(button);
            }
            panel.Children.Add(palette);
            var hex = new TextBox { Text = current.Hex, Margin = new Thickness(0,14,0,8), Padding = new Thickness(6) }; panel.Children.Add(hex);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var rgb = new Button { Content = "RGB picker…", Padding = new Thickness(12,5,12,5), Margin = new Thickness(3) };
            rgb.Click += (s,e) =>
            {
                using (var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.ColorTranslator.FromHtml(ValidHex(hex.Text, current.Hex)) })
                { if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) hex.Text = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}"; }
            };
            var use = new Button { Content = "Use RGB", Padding = new Thickness(12,5,12,5), Margin = new Thickness(3) };
            use.Click += (s,e) => { try { selected = new ColorSpec { Hex = hex.Text.Trim().ToUpperInvariant() }; selected.Validate(); window.DialogResult = true; } catch (Exception ex) { MessageBox.Show(window, ex.Message); } };
            buttons.Children.Add(rgb); buttons.Children.Add(use); panel.Children.Add(buttons); window.Content = panel; window.ShowDialog(); return selected;
        }
    }
}
