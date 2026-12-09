using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OpenDcs.Core
{
    public static class JsonFiles
    {
        public static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        { TypeNameHandling = TypeNameHandling.None, MaxDepth = 48, Formatting = Formatting.Indented };
        public static void Write<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
                { writer.Write(JsonConvert.SerializeObject(value, Settings)); writer.Flush(); fs.Flush(true); }
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        public static T Read<T>(string path)
        {
            if (new FileInfo(path).Length > 20 * 1024 * 1024) throw new InvalidDataException("File exceeds the 20 MB limit.");
            return JsonConvert.DeserializeObject<T>(File.ReadAllText(path, Encoding.UTF8), Settings);
        }
    }
    public sealed class Preset
    {
        public string Format { get; set; } = "OpenDCS";
        public int Version { get; set; } = 1;
        public Options Options { get; set; } = new Options();
        public List<ColorGroup> Groups { get; set; } = new List<ColorGroup>();
        public static Preset Load(string path)
        {
            if (new FileInfo(path).Length > 20 * 1024 * 1024) throw new InvalidDataException("Preset exceeds the size limit.");
            JObject document;
            using (var text = File.OpenText(path))
            using (var reader = new JsonTextReader(text) { MaxDepth = 48 }) document = JObject.Load(reader);
            if ((string)document["Format"] != "OpenDCS" || (int?)document["Version"] != 1 || !(document["Groups"] is JArray groupArray))
                throw new InvalidDataException("Unsupported preset format. Only presets saved by Daywalker Color Studio are supported.");
            foreach (var token in groupArray)
            {
                double opacity = (double?)token["Opacity"] ?? 50;
                if (double.IsNaN(opacity) || double.IsInfinity(opacity) || opacity < 0 || opacity > 100) throw new InvalidDataException("Invalid opacity in preset.");
            }
            var p = document.ToObject<Preset>(JsonSerializer.Create(JsonFiles.Settings));
            if (p == null || p.Format != "OpenDCS" || p.Version != 1 || p.Options == null || p.Groups == null)
                throw new InvalidDataException("Unsupported preset. Only presets saved by Daywalker Color Studio are supported.");
            p.Options.Validate();
            if (p.Groups.Any(g => g == null || string.IsNullOrEmpty(g.Key) || g.Line == null || g.Face == null) || p.Groups.Count > 50000)
                throw new InvalidDataException("Invalid preset groups.");
            if (p.Groups.GroupBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) throw new InvalidDataException("Duplicate preset groups.");
            foreach (var g in p.Groups) { g.Line.Validate(); g.Face.Validate(); }
            return p;
        }
    }
    public static class Report
    {
        public static void WriteHtml(string path, string model, Options options, IEnumerable<ColorGroup> groups, RunResult run)
        {
            var rows = groups.OrderBy(g => g.Key, GroupOrder.Comparer(options.Mode)).ToList();
            string H(string value) => WebUtility.HtmlEncode(value ?? "");
            string Swatch(ColorSpec color, bool enabled, double opacity = 100)
            {
                color.Validate(); if (!enabled || opacity <= 0) return "OFF";
                string fill = opacity < 100 && options.FillMode == FillMode.WhiteTint ? Palette.FaceTint(color.Hex, opacity) : color.Hex;
                // Inline SVG keeps the color key printable even with browser print backgrounds disabled.
                return "<svg width='24' height='14' viewBox='0 0 24 14' aria-label='" + H(fill)
                    + "'><rect x='1' y='1' width='22' height='12' fill='" + fill
                    + "' stroke='#555'/></svg> " + H(color.Label);
            }
            var b = new StringBuilder("<!doctype html><html><head><meta charset='utf-8'><title>Daywalker Color Studio — Color Report</title><style>body{font:12px Arial;margin:32px;color:#203346}h1{color:#1d527c;margin-bottom:4px}p{color:#555}table{border-collapse:collapse;width:100%}th{background:#20557e;color:white;text-align:left}td,th{padding:5px 7px;border:1px solid #aab4c0;overflow-wrap:anywhere}tr:nth-child(even){background:#f0f3f7}.num{text-align:right}.total{font-weight:bold}svg{vertical-align:middle}thead{display:table-header-group}tr{break-inside:avoid}@page{size:A4 landscape;margin:12mm}@media print{body{margin:0}th{background:white;color:#203346}th,td{print-color-adjust:exact}}</style></head><body>");
            b.Append("<h1>Daywalker Color Studio — Color Report</h1><p>Grouping: ").Append(H(options.Mode.ToString())).Append(" | Model: ").Append(H(model)).Append(" | ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append("</p>");
            b.Append("<p>Color scheme from the current scan; this is not a readback of saved drawings. Type: ").Append(H(options.DrawingType.ToString())).Append(" | Scope: ").Append(H(options.Scope.ToString())).Append(" | Views: ").Append(H(options.Views.ToString())).Append("</p>");
            b.Append("<table><thead><tr><th>Group</th><th>Line</th><th>Face</th><th>Opacity</th><th>Status</th><th class='num'>Count</th><th class='num'>Weight (kg)</th></tr></thead><tbody>");
            foreach (var g in rows)
            {
                b.Append("<tr><td>").Append(H(g.Key)).Append("</td><td>")
                    .Append(Swatch(g.Line, g.LineEnabled && (options.Visible || options.Hidden || options.Section))).Append("</td><td>")
                    .Append(Swatch(g.Face, g.FaceEnabled, g.Opacity)).Append("</td><td>").Append(g.Opacity.ToString("0.##", CultureInfo.InvariantCulture))
                    .Append("%</td><td>").Append(g.Skip ? "Skipped" : "Included").Append(g.SkipLegend ? " / No legend" : "")
                    .Append("</td><td class='num'>").Append(g.Count).Append("</td><td class='num'>").Append(g.Weight.ToString("0.00", CultureInfo.InvariantCulture)).Append("</td></tr>");
            }
            b.Append("<tr class='total'><td colspan='5'>TOTAL (").Append(rows.Count).Append(" scanned groups)</td><td class='num'>").Append(rows.Sum(g => g.Count)).Append("</td><td class='num'>").Append(rows.Sum(g => g.Weight).ToString("0.00", CultureInfo.InvariantCulture)).Append("</td></tr></tbody></table>");
            b.Append(options.FillMode == FillMode.WhiteTint ? "<p>Face opacity below 100% is a paper-white tint, not alpha transparency.</p>" : "<p>Open hatch: ANSI31, no background; percentages below 100 control approximate pattern density, not alpha transparency. Report swatches show the hatch line color.</p>");
            if (run != null) { b.Append("<p>Latest operation: ").Append(H(run.ToString())).Append("</p><ul>"); foreach (var message in run.Messages) b.Append("<li>").Append(H(message)).Append("</li>"); b.Append("</ul>"); }
            b.Append("</body></html>"); File.WriteAllText(path, b.ToString(), new UTF8Encoding(false));
        }
    }
}
