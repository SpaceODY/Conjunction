LiteNetLib 1.3.1 (tag 1.3.1, https://github.com/RevenantX/LiteNetLib), MIT, see LICENSE.txt.
Vendored as source and compiled into Conjunction.dll because the NuGet build references
System.Runtime.Serialization.dll, which KSP 1.12.5 does not ship (FileNotFoundException in NetManager's constructor).
Only change: Utils/NetSerializer.cs no longer uses IgnoreDataMemberAttribute (2 lines, marked "Conjunction patch").
The server compiles this same vendored copy.
Also: NetManager.cs network-simulation methods are [Conditional("CONJ_NETSIM")] instead of DEBUG (marked "Conjunction patch"), so M8 tests can impair a release plugin's inbound link; nothing is simulated unless SimulatePacketLoss/SimulateLatency are set.
Hardening: NetPeer.AddReliablePacket refuses fragment sets with FragmentsTotal > MaxFragments (8192) and
more than MaxHeldFragmentSets (128) incomplete sets per peer (marked "Conjunction patch"). The server now compiles this vendored
copy too (Conjunction.Shared.csproj), no longer the NuGet package.
