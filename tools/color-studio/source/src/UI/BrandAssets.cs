using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace OpenDcs.UI
{
    internal static class BrandAssets
    {
        private static BitmapSource Load(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) throw new InvalidOperationException("Missing Daywalker brand asset: " + name);
                var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                image.Freeze(); return image;
            }
        }
        /// <summary>The full Daywalker logo (mark + name + tagline) on paper white.</summary>
        public static BitmapSource Logo() => Load("Daywalker.Brand.Logo.png");
        public static void Apply(Window window)
        {
            try { window.Icon = IconStyle.Image(IconStyle.Current); } catch (Exception) { window.Icon = Load("Daywalker.Brand.Icon.png"); }
            var image = window.FindName("BrandLogo") as Image;
            if (image == null) throw new InvalidOperationException("The Daywalker logo host is missing.");
            image.Source = Logo();
        }
    }
}
