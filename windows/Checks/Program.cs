using PiLink;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
}

var folder = Path.Combine(AppContext.BaseDirectory, "../../../../../fixtures");
byte[] bytes = File.ReadAllBytes(Path.Combine(folder, "v3.bin"));
var decoder = new FrameDecoder(Profile.V3_20000);
var frames = bytes.Chunk(19).SelectMany((data, i) => decoder.Feed(data, i * 1000L)).ToList();
Check(frames.Select(f => f.Sequence).SequenceEqual(new long[] { 65535, 0, 1, 2 }), "Sequence wrap");
Check(frames.All(f => !f.Discontinuous && f.SampleRateHz == 20000), "Profile or loss");
Check(frames.SelectMany(f => f.Bytes).SequenceEqual(bytes), "Wire bytes");
Check(frames[0].Samples.SequenceEqual(frames[2].Samples), "RAW12 delta escape");
for (int i = 0; i < 2048; i++)
{
    Check(frames[0].Samples[i] == (i % 2 == 0 ? -2048 : 2047), "Signed limits");
    Check(frames[1].Samples[i] == ((i % 64) switch { 1 => 0, 2 => 2, _ => -1 }), "Deltas");
    Check(frames[3].Samples[i] == -(i % 2), "Mixed widths");
}

decoder = new FrameDecoder();
var first = frames[0].Bytes;
decoder.Feed(first[..150], 0);
bytes[first.Length + 40] = 1;
var valid = decoder.Feed(first.Concat(bytes).ToArray(), 500001);
Check(valid.Select(f => f.Sequence).SequenceEqual(new long[] { 65535, 1, 2 }), "CRC or duplicate");
Check(valid[0].Discontinuous && valid[1].Discontinuous && !valid[2].Discontinuous, "Loss reporting");
Check(valid[0].SampleRateHz == null, "Unknown rate");

var tone = Enumerable.Range(0, 2048)
    .Select(i => 101 + (int)Math.Round(1100 * Math.Sin(Math.Tau * 64 * i / 2048))).ToArray();
var bins = Spectrum.Compute(tone);
Check(bins.Length == 1025 && Array.IndexOf(bins, bins.Max()) == 64, "FFT peak");
Check(Math.Abs(bins[64] - 1100) < 0.25 && bins[0] < .01, "Hann normalization");

string json = File.ReadAllText(Path.Combine(folder, "pitches.json"));
PitchBatch Parse(string payload) => PitchClient.ParseBatch(payload, "c9acbacec3ba48dabed47c1cf9fdf28a", 11);
var pitches = Parse(json).Pitches;
Check(pitches.Count == 2 && pitches[0].Speed == pitches[1].Speed && pitches[1].EstimatedPeakAt == null,
    "Identical speeds should both be delivered.");
foreach (var bad in new[] { json.Replace("kmh", "mph"), json.Replace("07.210Z", "07.999Z"),
    json.Replace("\"next_after\": 13", "\"next_after\": 14"),
    json.Replace("\"pitch_number\": 13", "\"pitch_number\": 12") })
{
    try { Parse(bad); }
    catch (InvalidDataException) { continue; }
    throw new Exception("Broken batch accepted.");
}
Console.WriteLine("Frame, stream, FFT and pitch checks passed.");
