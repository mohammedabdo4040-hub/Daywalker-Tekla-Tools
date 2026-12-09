using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenDcs.Core
{
    /// <summary>Which part property an exclusion rule looks at.</summary>
    public enum ExclusionField { Any, Profile, Name, Class, Material, Assembly }

    /// <summary>One "leave this alone" rule, e.g. Name = *ANCHOR* or Profile = D20.
    /// Excluded parts are skipped by the color scan/apply and by every GA tool (marks, hiding).</summary>
    public sealed class ExclusionRule
    {
        public ExclusionField Field { get; set; }
        public string Pattern { get; set; }
        public override string ToString() => (Field == ExclusionField.Any ? "Any field" : Field.ToString()) + " = " + Pattern;

        private Regex regex;
        private Regex Regex => regex ?? (regex = new Regex("^" + Regex.Escape((Pattern ?? "").Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

        public bool Matches(PartFacts part)
        {
            if (part == null || string.IsNullOrWhiteSpace(Pattern)) return false;
            switch (Field)
            {
                case ExclusionField.Profile: return Test(part.Profile);
                case ExclusionField.Name: return Test(part.Name);
                case ExclusionField.Class: return Test(part.Class);
                case ExclusionField.Material: return Test(part.Material);
                case ExclusionField.Assembly: return Test(part.Assembly);
                default: return Test(part.Profile) || Test(part.Name) || Test(part.Assembly);
            }
        }
        private bool Test(string value) => !string.IsNullOrWhiteSpace(value) && Regex.IsMatch(value.Trim());
    }

    /// <summary>The fields a rule can test. Filled from the model part.</summary>
    public sealed class PartFacts
    {
        public string Profile, Name, Class, Material, Assembly;
    }

    /// <summary>Per-model exclusion list stored in &lt;model&gt;/OpenDCS2026/exclusions.txt (one "Field|Pattern" per line).</summary>
    public static class Exclusions
    {
        public static string PathFor(string modelPath) => Path.Combine(modelPath, "OpenDCS2026", "exclusions.txt");

        public static List<ExclusionRule> Load(string modelPath)
        {
            var list = new List<ExclusionRule>();
            var path = PathFor(modelPath);
            if (!File.Exists(path)) return list;
            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                var line = raw.Trim(); if (line.Length == 0 || line.StartsWith("#")) continue;
                int bar = line.IndexOf('|');
                ExclusionField field = ExclusionField.Any; string pattern = line;
                if (bar > 0 && Enum.TryParse(line.Substring(0, bar).Trim(), true, out ExclusionField parsed)) { field = parsed; pattern = line.Substring(bar + 1).Trim(); }
                if (pattern.Length > 0) list.Add(new ExclusionRule { Field = field, Pattern = pattern });
            }
            return list;
        }

        public static void Save(string modelPath, IEnumerable<ExclusionRule> rules)
        {
            var path = PathFor(modelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var lines = new List<string> { "# Daywalker exclusions: parts matching any rule are never colored, marked or hidden.", "# Format: Field|Pattern   (Field = Any, Profile, Name, Class, Material, Assembly; * and ? are wildcards)" };
            lines.AddRange(Normalize(rules).Select(r => r.Field + "|" + r.Pattern.Trim()));
            File.WriteAllLines(path, lines, new UTF8Encoding(false));
        }

        public static List<ExclusionRule> Normalize(IEnumerable<ExclusionRule> rules) =>
            rules.Where(r => r != null && !string.IsNullOrWhiteSpace(r.Pattern))
                 .GroupBy(r => r.Field + "|" + r.Pattern.Trim().ToUpperInvariant()).Select(g => g.First()).ToList();

        public static bool IsExcluded(IEnumerable<ExclusionRule> rules, PartFacts part) => rules != null && rules.Any(r => r.Matches(part));

        /// <summary>The field that matches a color grouping, or null when the grouping cannot be expressed as a rule.</summary>
        public static ExclusionField? FieldFor(GroupMode mode)
        {
            switch (mode)
            {
                case GroupMode.Profile: return ExclusionField.Profile;
                case GroupMode.Material: return ExclusionField.Material;
                case GroupMode.Class: return ExclusionField.Class;
                case GroupMode.Assembly: return ExclusionField.Assembly;
                default: return null;
            }
        }
    }
}
