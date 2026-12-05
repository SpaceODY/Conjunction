using System;
using System.Globalization;

namespace Conjunction.Server
{
    /// <summary>
    /// M7 step 4b (design.md 5a "hidden"): the server decides when a player is close enough to find a hidden vessel. It reads
    /// each vessel's stored ORBIT (or landed lat/lon/alt) from its blob and propagates the orbit to a common UT (two-body,
    /// stock body constants). Coarse on purpose: blobs are seconds old and the threshold is the 2.5 km physics range.
    /// </summary>
    public static class Proximity
    {
        public const double FindRangeM = 2500;

        public struct Place
        {
            public bool Ok, Landed; public int Ref;
            public double Sma, Ecc, Inc, Lpe, Lan, Mna, Eph, Lat, Lon, Alt;
        }

        // Stock 1.12.5 bodies by flightGlobalsIndex: gravitational parameter (m^3/s^2), radius (m).
        private static readonly double[] Mu = { 1.1723328e18, 3.5316e12, 6.5138398e10, 1.7658e9, 1.6860938e11, 8.1717302e12, 3.0136321e11, 1.8568369e10, 2.82528e14, 1.962e12, 2.074815e11, 2.4868349e9, 2.82528e12, 8289449.8, 7.2170208e8, 2.1484489e10, 7.4410815e10 };
        private static readonly double[] Radius = { 261600000, 600000, 200000, 60000, 250000, 700000, 320000, 130000, 6000000, 500000, 300000, 65000, 600000, 13000, 44000, 138000, 210000 };

        public static Place Read(byte[] blob)
        {
            var p = new Place();
            string text;
            try { text = VesselTools.Decode(blob); } catch { return p; }
            int depth = 0; bool inOrbit = false; int orbitDepth = -1; string pending = null; string sit = "";
            bool haveOrbit = false, haveLat = false;
            foreach (var raw in text.Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line == "{") { depth++; if (pending == "ORBIT" && orbitDepth < 0 && depth <= 2) { inOrbit = true; orbitDepth = depth; } pending = null; continue; }
                if (line == "}") { if (inOrbit && depth == orbitDepth) inOrbit = false; depth--; continue; }
                int eq = line.IndexOf('=');
                if (eq < 0) { pending = line; continue; }
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                double d; bool num = double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
                if (inOrbit && depth == orbitDepth && num)
                {
                    switch (k)
                    {
                        case "SMA": p.Sma = d; haveOrbit = true; break; case "ECC": p.Ecc = d; break; case "INC": p.Inc = d; break;
                        case "LPE": p.Lpe = d; break; case "LAN": p.Lan = d; break; case "MNA": p.Mna = d; break;
                        case "EPH": p.Eph = d; break; case "REF": p.Ref = (int)d; break;
                    }
                }
                else if (depth <= 1 && !inOrbit)
                {
                    if (k == "sit") sit = v;
                    else if (k == "lat" && num) { p.Lat = d; haveLat = true; }
                    else if (k == "lon" && num) p.Lon = d;
                    else if (k == "alt" && num) p.Alt = d;
                }
            }
            p.Landed = sit == "LANDED" || sit == "SPLASHED" || sit == "PRELAUNCH";
            p.Ok = p.Ref >= 0 && p.Ref < Mu.Length && (p.Landed ? haveLat : haveOrbit && p.Sma != 0);
            return p;
        }

        /// <summary>Distance in metres between two places at universe time ut, or NaN when they cannot be compared.</summary>
        public static double Distance(Place a, Place b, double ut)
        {
            if (!a.Ok || !b.Ok || a.Ref != b.Ref) return double.NaN;
            if (a.Landed && b.Landed)
            {
                double r = Radius[a.Ref];
                double la1 = a.Lat * Math.PI / 180, la2 = b.Lat * Math.PI / 180, dl = (b.Lon - a.Lon) * Math.PI / 180;
                double c = Math.Sin(la1) * Math.Sin(la2) + Math.Cos(la1) * Math.Cos(la2) * Math.Cos(dl);
                double ground = r * Math.Acos(Math.Max(-1, Math.Min(1, c)));
                return Math.Sqrt(ground * ground + (a.Alt - b.Alt) * (a.Alt - b.Alt));
            }
            if (a.Landed || b.Landed) return double.NaN; // a surface spot vs an orbit needs the body's rotation: not compared
            double x1, y1, z1, x2, y2, z2;
            if (!Position(a, ut, out x1, out y1, out z1) || !Position(b, ut, out x2, out y2, out z2)) return double.NaN;
            return Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2) + (z1 - z2) * (z1 - z2));
        }

        /// <summary>Two-body position relative to the parent body (any fixed axes: only differences are used).</summary>
        public static bool Position(Place p, double ut, out double x, out double y, out double z)
        {
            x = y = z = 0;
            double mu = Mu[p.Ref], a = p.Sma, e = p.Ecc;
            if (a == 0 || double.IsNaN(a) || e < 0) return false;
            double n = Math.Sqrt(mu / Math.Abs(a * a * a));
            double M = p.Mna + n * (ut - p.Eph);
            double px, py;
            if (e < 1)
            {
                M = M % (2 * Math.PI);
                double E = e < 0.8 ? M : Math.PI;
                for (int i = 0; i < 50; i++) { double f = E - e * Math.Sin(E) - M; double dE = f / (1 - e * Math.Cos(E)); E -= dE; if (Math.Abs(dE) < 1e-12) break; }
                px = a * (Math.Cos(E) - e); py = a * Math.Sqrt(1 - e * e) * Math.Sin(E);
            }
            else
            {
                double H = Math.Log(2 * Math.Abs(M) / e + 1.8) * Math.Sign(M);
                for (int i = 0; i < 80; i++) { double f = e * Math.Sinh(H) - H - M; double dH = f / (e * Math.Cosh(H) - 1); H -= dH; if (Math.Abs(dH) < 1e-12) break; }
                px = a * (Math.Cosh(H) - e); py = -a * Math.Sqrt(e * e - 1) * Math.Sinh(H);
            }
            double w = p.Lpe * Math.PI / 180, inc = p.Inc * Math.PI / 180, O = p.Lan * Math.PI / 180;
            double cw = Math.Cos(w), sw = Math.Sin(w), ci = Math.Cos(inc), si = Math.Sin(inc), cO = Math.Cos(O), sO = Math.Sin(O);
            double xw = cw * px - sw * py, yw = sw * px + cw * py;
            x = cO * xw - sO * ci * yw; y = sO * xw + cO * ci * yw; z = si * yw;
            return !double.IsNaN(x + y + z);
        }
    }
}
