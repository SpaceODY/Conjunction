using System;

// Compiled into the plugin, the launcher, the server and the tests. No Unity or KSP types here.
namespace Conjunction.Shared
{
    /// <summary>
    /// Release numbers and channels (docs/compatibility.md). "0.12.0-b" is a beta, "0.12.0" the official release, which sorts
    /// after its beta. Numbers compare as numbers; any other pre-release text compares after the numbers.
    /// </summary>
    public static class ReleaseVersion
    {
        /// <summary>Negative when a is older than b, 0 when equal, positive when newer. A leading "v" and a "+build" tail are ignored.</summary>
        public static int Compare(string a, string b)
        {
            int[] na, nb; string pa, pb;
            Split(a, out na, out pa); Split(b, out nb, out pb);
            for (int i = 0; i < Math.Max(na.Length, nb.Length); i++)
            {
                int x = i < na.Length ? na[i] : 0, y = i < nb.Length ? nb[i] : 0;
                if (x != y) return x.CompareTo(y);
            }
            if (pa == pb) return 0;
            if (pa == "") return 1;
            if (pb == "") return -1;
            var xs = pa.Split('.'); var ys = pb.Split('.');
            for (int i = 0; i < Math.Max(xs.Length, ys.Length); i++)
            {
                if (i >= xs.Length) return -1; if (i >= ys.Length) return 1;
                int xi, yi;
                int c = int.TryParse(xs[i], out xi) && int.TryParse(ys[i], out yi) ? xi.CompareTo(yi) : string.CompareOrdinal(xs[i], ys[i]);
                if (c != 0) return c;
            }
            return 0;
        }

        private static void Split(string v, out int[] nums, out string pre)
        {
            v = (v ?? "").Trim().TrimStart('v', 'V');
            int plus = v.IndexOf('+'); if (plus >= 0) v = v.Substring(0, plus);
            int dash = v.IndexOf('-'); pre = dash < 0 ? "" : v.Substring(dash + 1); if (dash >= 0) v = v.Substring(0, dash);
            var parts = v.Split('.'); nums = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++) int.TryParse(parts[i], out nums[i]);
        }

        /// <summary>A beta ("0.12.0-b") or any other pre-release ("-rc1").</summary>
        public static bool IsPre(string v) { v = (v ?? "").Trim(); int plus = v.IndexOf('+'); if (plus >= 0) v = v.Substring(0, plus); return v.IndexOf('-') >= 0; }

        /// <summary>The release rule: "X.Y.Z" official, "X.Y.Z-b" beta. Nothing else is published.</summary>
        public static bool IsPublishable(string v)
        {
            v = v ?? ""; string core = v.EndsWith("-b", StringComparison.Ordinal) ? v.Substring(0, v.Length - 2) : v;
            var p = core.Split('.'); if (p.Length != 3) return false;
            foreach (var s in p) { int n; if (s.Length == 0 || (s.Length > 1 && s[0] == '0') || !int.TryParse(s, out n) || n < 0) return false; }
            return true;
        }

        /// <summary>
        /// Should a build on <paramref name="current"/> offer <paramref name="candidate"/>? Only newer ones. An official build
        /// offers official releases only; a beta build offers betas and official releases (whichever is newest).
        /// </summary>
        public static bool Offers(string current, string candidate, bool candidateIsPre)
        {
            if (Compare(candidate, current) <= 0) return false;
            return !candidateIsPre || IsPre(current);
        }
    }
}
