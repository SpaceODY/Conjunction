// Conjunction patch: stands in for Org.BouncyCastle.Security.SecureRandom (the full class pulls in the provider tree).
// The vendored subset only asks it for random bytes, which come from the operating system's CSPRNG.
namespace Org.BouncyCastle.Security
{
    public class SecureRandom
    {
        private static readonly System.Security.Cryptography.RandomNumberGenerator Rng = System.Security.Cryptography.RandomNumberGenerator.Create();
        public virtual void NextBytes(byte[] buf) { lock (Rng) Rng.GetBytes(buf); }
        public virtual void NextBytes(byte[] buf, int off, int len) { var t = new byte[len]; NextBytes(t); System.Array.Copy(t, 0, buf, off, len); }
#if NETCOREAPP2_1_OR_GREATER || NETSTANDARD2_1_OR_GREATER
        public virtual void NextBytes(System.Span<byte> buf) { System.Security.Cryptography.RandomNumberGenerator.Fill(buf); }
#endif
    }
}
