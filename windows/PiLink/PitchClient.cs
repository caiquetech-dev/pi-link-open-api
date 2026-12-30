using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace PiLink;

public sealed record Pitch(int PitchNumber, double Speed, string Unit,
    DateTimeOffset ConfirmedAt, DateTimeOffset? EstimatedPeakAt)
{
    public double Mph => Speed / 1.609344;
}

public sealed record PitchBatch(string SessionId, string State, DateTimeOffset ServerTime,
    IReadOnlyList<Pitch> Pitches, int NextAfter);

public sealed class PitchClient : IDisposable
{
    readonly HttpClient http;
    readonly X509Certificate2 certificate;
    public string SessionId { get; }

    public PitchClient(string pairing)
    {
        if (pairing.Length > 8192) throw new InvalidDataException("Invalid pairing.");
        using var json = JsonDocument.Parse(pairing);
        var root = json.RootElement;
        var host = root.GetProperty("host").GetString();
        int port = root.GetProperty("port").GetInt32();
        SessionId = root.GetProperty("session_id").GetString() ?? "";
        var token = root.GetProperty("token").GetString() ?? "";
        if (!IPAddress.TryParse(host, out var ip) || ip.ToString() != host ||
            ip.GetAddressBytes() is not ([10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _] or [127, 0, 0, 1]) ||
            port is < 1 or > 65535 || SessionId.Length != 32 || !SessionId.All(char.IsAsciiHexDigitLower) ||
            token.Length != 43 || !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new InvalidDataException("Invalid local pairing.");
        byte[] der = root.GetProperty("certificate").GetBytesFromBase64();
        certificate = X509CertificateLoader.LoadCertificate(der);
        if (!certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>()
            .SelectMany(san => san.EnumerateIPAddresses()).Contains(ip) || !InDate())
            throw new InvalidDataException("Invalid certificate address or date.");

        var policy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck
        };
        policy.CustomTrustStore.Add(certificate);
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            SslOptions = new()
            {
                CertificateChainPolicy = policy,
                RemoteCertificateValidationCallback = (_, leaf, _, errors) =>
                    errors == SslPolicyErrors.None && InDate() &&
                    leaf != null && leaf.GetRawCertData().AsSpan().SequenceEqual(der)
            }
        };
        http = new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://{host}:{port}/"),
            Timeout = TimeSpan.FromSeconds(25),
            MaxResponseContentBufferSize = 512 * 1024
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.Accept.Add(new("application/json"));
    }

    bool InDate() => certificate.NotBefore.ToUniversalTime() <= DateTime.UtcNow &&
        DateTime.UtcNow < certificate.NotAfter.ToUniversalTime();

    public async Task<PitchBatch> ReadPitches(int after, int waitMs = 15000,
        CancellationToken cancellationToken = default)
    {
        if (after is < 0 or > 1000 || waitMs is < 0 or > 15000)
            throw new ArgumentOutOfRangeException();
        if (!InDate()) throw new InvalidDataException("Pairing expired.");
        using var response = await http.GetAsync($"v1/pitches?after={after}&wait_ms={waitMs}",
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"Pitch API returned {(int)response.StatusCode}.", null, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseBatch(body, SessionId, after);
    }

    public static PitchBatch ParseBatch(string body, string sessionId, int after)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        string? state = root.GetProperty("state").GetString();
        var next = root.GetProperty("next_after").GetInt32();
        var serverTime = Time(root.GetProperty("server_time"));
        if (root.GetProperty("session_id").GetString() != sessionId ||
            state is not ("measuring" or "waiting_for_radar" or "full") ||
            next < after || after < 0 || next > 1000 || (state == "full") != (next == 1000))
            throw new InvalidDataException("Inconsistent session or cursor.");
        var pitches = new List<Pitch>();
        foreach (var row in root.GetProperty("pitches").EnumerateArray())
        {
            int number = row.GetProperty("pitch_number").GetInt32();
            double speed = row.GetProperty("speed").GetDouble();
            var confirmed = Time(row.GetProperty("confirmed_at"));
            var peak = row.GetProperty("estimated_peak_at");
            DateTimeOffset? estimate = peak.ValueKind == JsonValueKind.Null ? null : Time(peak);
            if (number != after + pitches.Count + 1 || number > next ||
                row.GetProperty("unit").GetString() != "kmh" || !double.IsFinite(speed) || speed <= 0 ||
                confirmed > serverTime || estimate > confirmed)
                throw new InvalidDataException("Invalid pitch, order or timestamp.");
            pitches.Add(new(number, speed, "kmh", confirmed, estimate));
        }
        if (after + pitches.Count != next) throw new InvalidDataException("Incomplete pitch batch.");
        return new(sessionId, state, serverTime, pitches.AsReadOnly(), next);
    }

    static DateTimeOffset Time(JsonElement value) => DateTimeOffset.ParseExact(value.GetString()!,
        "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    public void Dispose()
    {
        http.Dispose();
        certificate.Dispose();
    }
}
