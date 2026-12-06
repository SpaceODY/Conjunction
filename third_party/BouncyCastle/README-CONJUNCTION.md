BouncyCastle C# (bc-csharp) release-2.6.2 (commit b4f2f6ad76bc, https://github.com/bcgit/bc-csharp), MIT, see LICENSE.md.
Only the files Conjunction needs, vendored as source and compiled into Conjunction.dll and the server, for the same
reason as LiteNetLib: KSP 1.12.5's Managed folder has no room for extra assemblies, and .NET Framework 4.7.2 / Mono
have no Ed25519, X25519 or ChaCha20-Poly1305.
Used: Ed25519 (RFC 8032, player and server identity signatures), X25519 (RFC 7748, per-session key exchange),
ChaCha20-Poly1305 (RFC 8439, session encryption) and their dependencies. The folder layout mirrors crypto/src upstream.
Changes (all marked "Conjunction patch" or listed here):
- SecureRandomShim.cs replaces Org.BouncyCastle.Security.SecureRandom (the full class pulls in the whole provider
  tree); it only forwards NextBytes to System.Security.Cryptography.RandomNumberGenerator.
- math/raw/Nat.cs, math/raw/Nat256.cs, util/Arrays.cs: the BigInteger helper methods were removed (unused here;
  BigInteger would pull in ~4000 more lines).
- crypto/macs/Poly1305.cs: the unused `using Org.BouncyCastle.Crypto.Generators;` was removed.
- The server (net8 and later) compiles the Span/intrinsics code paths, so runtime/intrinsics, util/Spans.cs and
  math/raw/Nat512.cs are included too; the plugin (net472) does not use them.
To update: copy the same files from a newer release, re-apply the three changes above, run the crypto test vectors.
