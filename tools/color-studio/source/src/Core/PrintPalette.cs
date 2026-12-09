using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenDcs.Core
{
    // This is an RGB contrast aid on white, not a printer/CMYK proof or an alpha implementation.
    public static class PrintPalette
    {
        public const double MinimumWhiteContrast = 4.5;
        private static readonly Lazy<string[]> Candidates = new Lazy<string[]>(() =>
            new[] { "#C62828", "#1565C0", "#006B4F", "#7B1FA2", "#A34B00", "#006D85" }
            .Concat(Enumerable.Range(0, 360).SelectMany(h =>
                new[] { .60, .78, .92 }.SelectMany(s =>
                    new[] { .55, .70, .85 }.Select(v => Palette.Distinct(h, s, v)))))
            .Where(c => Palette.WhiteContrast(c) >= MinimumWhiteContrast)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

        public static void Assign(IEnumerable<ColorGroup> selection, IEnumerable<ColorGroup> allRows, bool faces)
        {
            if (selection == null || allRows == null) throw new ArgumentNullException();
            var targets = selection.Distinct().OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase).ToList();
            if (targets.Count == 0) return;
            var targetSet = new HashSet<ColorGroup>(targets);
            var others = allRows.Where(r => !targetSet.Contains(r)).ToList();
            var used = new HashSet<string>(others.Select(r => (faces ? r.Face : r.Line).Hex), StringComparer.OrdinalIgnoreCase);
            var palette = Candidates.Value.Where(c => !used.Contains(c)).ToArray();
            if (targets.Count > palette.Length)
                throw new InvalidOperationException("Too many groups for the print palette. Select fewer groups or use a saved preset.");
            var lab = palette.Select(Palette.Lab).ToArray();
            var nearest = Enumerable.Repeat(double.MaxValue, palette.Length).ToArray();
            Action<double[]> include = color =>
            {
                for (int i = 0; i < palette.Length; i++) nearest[i] = Math.Min(nearest[i], Palette.LabDistance(lab[i], color));
            };
            foreach (string color in used) include(Palette.Lab(color));
            var assigned = new List<ColorSpec>();
            foreach (var row in targets)
            {
                int best = -1;
                for (int i = 0; i < palette.Length; i++)
                    if (!used.Contains(palette[i]) && (best < 0 || nearest[i] > nearest[best])) best = i;
                if (best < 0) throw new InvalidOperationException("Print palette exhausted.");
                assigned.Add(new ColorSpec { Hex = palette[best] });
                used.Add(palette[best]); include(lab[best]);
            }
            // Compute and validate the complete assignment before modifying any UI rows.
            for (int i = 0; i < targets.Count; i++)
                if (faces) targets[i].Face = assigned[i]; else targets[i].Line = assigned[i];
        }
    }
}
