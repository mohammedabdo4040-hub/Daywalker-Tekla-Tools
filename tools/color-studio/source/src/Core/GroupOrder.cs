using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OpenDcs.Core
{
    public static class GroupOrder
    {
        public static IComparer<string> Comparer(GroupMode mode) =>
            mode == GroupMode.Profile ? (IComparer<string>)ProfileComparer.Instance : StringComparer.OrdinalIgnoreCase;

        private sealed class ProfileComparer : IComparer<string>
        {
            public static readonly ProfileComparer Instance = new ProfileComparer();
            private static readonly Regex Tokens = new Regex(@"[0-9]+(?:[.,][0-9]+)?|[^0-9]+", RegexOptions.CultureInvariant);
            private static int CompareNumber(string x, string y)
            {
                var a = x.Replace(',', '.').Split('.'); var b = y.Replace(',', '.').Split('.');
                string ai = a[0].TrimStart('0'), bi = b[0].TrimStart('0');
                int result = ai.Length.CompareTo(bi.Length);
                if (result != 0) return result;
                result = StringComparer.Ordinal.Compare(ai, bi);
                if (result != 0) return result;
                string af = a.Length > 1 ? a[1] : "", bf = b.Length > 1 ? b[1] : "";
                int digits = Math.Max(af.Length, bf.Length);
                return StringComparer.Ordinal.Compare(af.PadRight(digits, '0'), bf.PadRight(digits, '0'));
            }
            public int Compare(string x, string y)
            {
                if (ReferenceEquals(x, y)) return 0;
                if (x == null) return -1;
                if (y == null) return 1;
                var a = Tokens.Matches(x); var b = Tokens.Matches(y);
                for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
                {
                    string left = a[i].Value, right = b[i].Value;
                    int result;
                    if (left[0] >= '0' && left[0] <= '9' && right[0] >= '0' && right[0] <= '9')
                        result = CompareNumber(left, right);
                    else result = StringComparer.OrdinalIgnoreCase.Compare(left, right);
                    if (result != 0) return result;
                }
                int count = a.Count.CompareTo(b.Count);
                // Equivalent dimensions retain a deterministic spelling order; keys are never rewritten.
                return count != 0 ? count : StringComparer.OrdinalIgnoreCase.Compare(x, y);
            }
        }
    }
}
