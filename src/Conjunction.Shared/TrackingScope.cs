using System;
using System.Collections.Generic;

namespace Conjunction.Shared
{
    public enum ScopeKind { All, Mine, MyNation, Nation, Player }

    /// <summary>
    /// Whose vessels the Tracking Station lists (ui.md "Tracking Station filters"). Combined (AND) with the stock vessel-type
    /// filter; it only narrows what the player may already see. A vessel with no known owner (debris without meta, asteroids,
    /// comets) matches only All.
    /// </summary>
    public struct TrackingScope : IEquatable<TrackingScope>
    {
        public readonly ScopeKind Kind;
        public readonly string Name; // nation or player name for Nation / Player, else ""

        public TrackingScope(ScopeKind kind, string name = "")
        {
            Kind = kind;
            Name = kind == ScopeKind.Nation || kind == ScopeKind.Player ? (name ?? "").Trim() : "";
            if (Name.Length == 0 && (kind == ScopeKind.Nation || kind == ScopeKind.Player)) Kind = ScopeKind.All;
        }

        public static readonly TrackingScope All = new TrackingScope(ScopeKind.All);
        public static TrackingScope OfNation(string n) { return new TrackingScope(ScopeKind.Nation, n); }
        public static TrackingScope OfPlayer(string p) { return new TrackingScope(ScopeKind.Player, p); }

        public bool IsAll => Kind == ScopeKind.All;

        public static bool Matches(TrackingScope s, string owner, string ownerNation, string myName, string myNation)
        {
            if (s.Kind == ScopeKind.All) return true;
            if (string.IsNullOrEmpty(owner)) return false; // unknown / unowned
            switch (s.Kind)
            {
                case ScopeKind.Mine: return Same(owner, myName);
                case ScopeKind.MyNation: return !string.IsNullOrEmpty(myNation) && Same(ownerNation, myNation);
                case ScopeKind.Nation: return Same(ownerNation, s.Name);
                case ScopeKind.Player: return Same(owner, s.Name);
            }
            return false;
        }

        private static bool Same(string a, string b)
        {
            return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>ui.cfg form: All | Mine | MyNation | Nation:&lt;name&gt; | Player:&lt;name&gt;.</summary>
        public override string ToString()
        {
            return Kind == ScopeKind.Nation || Kind == ScopeKind.Player ? Kind + ":" + Name : Kind.ToString();
        }

        public static TrackingScope Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return All;
            s = s.Trim();
            int c = s.IndexOf(':');
            string head = c < 0 ? s : s.Substring(0, c), rest = c < 0 ? "" : s.Substring(c + 1);
            ScopeKind k;
            if (!Enum.TryParse(head, true, out k) || !Enum.IsDefined(typeof(ScopeKind), k)) return All;
            return new TrackingScope(k, rest);
        }

        public bool Equals(TrackingScope o) { return Kind == o.Kind && string.Equals(Name, o.Name, StringComparison.OrdinalIgnoreCase); }
        public override bool Equals(object o) { return o is TrackingScope && Equals((TrackingScope)o); }
        public override int GetHashCode() { return ((int)Kind * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(Name ?? ""); }
    }

    /// <summary>
    /// Order of the grouped Tracking Station list: nation groups (mine first, then A-Z), players without a nation, then vessels
    /// with no owner. Inside a nation: me first, then players A-Z.
    /// </summary>
    public static class TrackingOrder
    {
        /// <summary>0 = my nation, 1 = other nations, 2 = players without a nation, 3 = no owner.</summary>
        public static int Band(string owner, string nation, string myNation)
        {
            if (string.IsNullOrEmpty(owner)) return 3;
            if (string.IsNullOrEmpty(nation)) return 2;
            return !string.IsNullOrEmpty(myNation) && string.Equals(nation, myNation, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        }

        public static int Compare(string ownerA, string nationA, string ownerB, string nationB, string myName, string myNation)
        {
            int ba = Band(ownerA, nationA, myNation), bb = Band(ownerB, nationB, myNation);
            if (ba != bb) return ba.CompareTo(bb);
            if (ba == 3) return 0;
            if (ba == 1)
            {
                int n = string.Compare(nationA, nationB, StringComparison.OrdinalIgnoreCase);
                if (n != 0) return n;
            }
            bool meA = string.Equals(ownerA, myName, StringComparison.OrdinalIgnoreCase), meB = string.Equals(ownerB, myName, StringComparison.OrdinalIgnoreCase);
            if (meA != meB) return meA ? -1 : 1;
            return string.Compare(ownerA, ownerB, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Stable sort of items by owner group (ties keep their input order, i.e. the stock order).
        /// </summary>
        public static List<T> Sort<T>(IList<T> items, Func<T, string> owner, Func<T, string> nation, string myName, string myNation)
        {
            var idx = new List<int>(items.Count);
            for (int i = 0; i < items.Count; i++) idx.Add(i);
            idx.Sort((a, b) =>
            {
                int c = Compare(owner(items[a]) ?? "", nation(items[a]) ?? "", owner(items[b]) ?? "", nation(items[b]) ?? "", myName, myNation);
                return c != 0 ? c : a.CompareTo(b);
            });
            var r = new List<T>(items.Count);
            foreach (int i in idx) r.Add(items[i]);
            return r;
        }

        /// <summary>Header text for a group: "Kerbal Union · Bill · 4", "No nation · Val · 1", "Unowned · 3".</summary>
        public static string Header(string owner, string nation, int count)
        {
            if (string.IsNullOrEmpty(owner)) return "Unowned · " + count;
            return (string.IsNullOrEmpty(nation) ? "No nation" : nation) + " · " + owner + " · " + count;
        }

        /// <summary>Key that identifies a group (for fold state): case-insensitive owner, "" for unowned.</summary>
        public static string GroupKey(string owner) { return (owner ?? "").Trim().ToLowerInvariant(); }
    }
}
