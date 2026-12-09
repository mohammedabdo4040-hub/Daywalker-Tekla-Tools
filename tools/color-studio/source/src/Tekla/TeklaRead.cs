using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using M = Tekla.Structures.Model;

namespace OpenDcs.Tekla
{
    /// <summary>
    /// Tekla Open API calls added in 0.6 that were not used by earlier builds.
    /// Each one sits in its own non-inlined method so that, if a Tekla installation does not
    /// expose it exactly as expected, the failure is caught here (MissingMethodException at JIT time)
    /// and the caller falls back to the older, verified behaviour.
    /// </summary>
    internal static class TeklaRead
    {
        private static bool batchUnavailable, autoFetchUnavailable;

        public static bool SetAutoFetch(bool value)
        {
            if (autoFetchUnavailable) return false;
            try { return SetAutoFetchCore(value); }
            catch (Exception) { autoFetchUnavailable = true; return false; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SetAutoFetchCore(bool value)
        {
            bool old = M.ModelObjectEnumerator.AutoFetch;
            M.ModelObjectEnumerator.AutoFetch = value;
            return old;
        }

        /// <summary>Report properties in one round trip when possible; otherwise one call per property.</summary>
        public static Dictionary<string, object> Report(M.ModelObject item, string[] strings, string[] doubles)
        {
            if (!batchUnavailable)
            {
                try { return ReportBatch(item, strings, doubles); }
                catch (MissingMethodException) { batchUnavailable = true; }
                catch (TypeLoadException) { batchUnavailable = true; }
                catch (Exception) { /* fall back for this object only */ }
            }
            var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in strings) { string value = ""; if (item.GetReportProperty(name, ref value)) result[name] = value; }
            foreach (var name in doubles) { double value = 0; if (item.GetReportProperty(name, ref value)) result[name] = value; }
            return result;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, object> ReportBatch(M.ModelObject item, string[] strings, string[] doubles)
        {
            var values = new Hashtable();
            if (!item.GetAllReportProperties(new ArrayList(strings), new ArrayList(doubles), new ArrayList(), ref values))
                throw new InvalidOperationException("Report properties unavailable.");
            var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in values) if (entry.Key is string key) result[key] = entry.Value;
            return result;
        }

        public static string Text(Dictionary<string, object> report, string name) =>
            report.TryGetValue(name, out var value) && value != null ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture).Trim() : "";
    }
}
