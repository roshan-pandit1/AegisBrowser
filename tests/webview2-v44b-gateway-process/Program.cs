using AegisBrowser.GatewayDev;

int checks = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
void Reject(Action action) { try { action(); } catch (ArgumentException) { checks++; return; } throw new Exception("Expected invalid request rejection."); }
var sample = new GatewaySyntheticRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 41001, 41002);
var encoded = sample.Encode();
Check(encoded.Length == GatewaySyntheticRequest.FrameLength, "Unexpected frame size.");
Check(GatewaySyntheticRequest.Decode(encoded) == sample, "Frame did not round-trip.");
Reject(() => GatewaySyntheticRequest.Decode(encoded.AsSpan(0, encoded.Length - 1)));
Reject(() => GatewaySyntheticRequest.Decode(encoded.Concat(new byte[1]).ToArray()));
var wrongMagic = (byte[])encoded.Clone(); wrongMagic[0] ^= 1;
Reject(() => GatewaySyntheticRequest.Decode(wrongMagic));
Reject(() => (sample with { ProfileTag = Guid.Empty }).Encode());
Reject(() => (sample with { SessionTag = Guid.Empty }).Encode());
Reject(() => (sample with { GenerationTag = Guid.Empty }).Encode());
Reject(() => (sample with { UpstreamPort = 0 }).Encode());
Reject(() => (sample with { DestinationPort = 0 }).Encode());
Reject(() => (sample with { DestinationPort = sample.UpstreamPort }).Encode());
Console.WriteLine($"V44B_GATEWAY_PROTOCOL_CHECKS={checks}");
