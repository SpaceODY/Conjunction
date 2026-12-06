using System;

namespace Conjunction.Shared
{
    /// <summary>
    /// A release's SHA256SUMS file is signed by SpaceODY (Ed25519, the keys in OfficialServers.SignerKeys) and the signature is
    /// published beside it as SHA256SUMS.txt.sig (base64). The updaters check it before they trust any hash in the file, so a
    /// release someone else managed to publish on GitHub is never installed: they would need the signing key too, and that
    /// key is not on GitHub. File names in the sums carry their version, so an older signed file cannot pass for a newer release.
    /// </summary>
    public static class ReleaseSignature
    {
        public const string Suffix = ".sig";
        /// <summary>Tests only: other keys than SpaceODY's.</summary>
        public static string[] SignersOverride;

        /// <summary>Null when <paramref name="sigText"/> is a pinned key's signature over exactly these bytes, else why not.</summary>
        public static string Verify(byte[] sums, string sigText, string[] signers = null)
        {
            if (sums == null || sums.Length == 0) return "the release's SHA256SUMS is empty";
            byte[] sig;
            try { sig = Convert.FromBase64String((sigText ?? "").Trim()); } catch (FormatException) { return "the release's signature is not readable"; }
            if (sig.Length != 64) return "the release's signature is not readable";
            foreach (var k in signers ?? SignersOverride ?? OfficialServers.SignerKeys)
            {
                byte[] pub; try { pub = Convert.FromBase64String(k); } catch (FormatException) { continue; }
                if (pub.Length == 32 && Crypto.EdVerify(pub, sums, sig)) return null;
            }
            return "the release is not signed by SpaceODY";
        }

        public static string Sign(byte[] sums, byte[] seed) => Convert.ToBase64String(Crypto.EdSign(seed, sums));
    }
}
