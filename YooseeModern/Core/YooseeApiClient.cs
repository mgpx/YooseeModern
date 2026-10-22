using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace YooseeModern.Core;

public sealed class YooseeApiClient : IDisposable
{
    private static readonly Uri ApiBase = new("https://openapi-iot.cloudlinks.cn/");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;
    private readonly AppCredentials _credentials;
    private readonly string _uniqueId = Guid.NewGuid().ToString("N");

    public YooseeApiClient(AppCredentials credentials)
    {
        _credentials = credentials;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    }

    public async Task<QrLoginChallenge> CreateQrChallengeAsync(CancellationToken cancellationToken)
    {
        var body = new Dictionary<string, object>
        {
            ["language"] = "en",
            ["pkgName"] = "Yoosee.PC",
            ["terminalOS"] = 1,
            ["appVersion"] = "1.0.0.1",
            ["appName"] = "Yoosee.PC",
            ["appId"] = _credentials.AppId,
            ["appToken"] = _credentials.AppToken,
            ["qrcodeType"] = 1,
            ["action"] = "genLoginQrcode",
            ["uniqueId"] = _uniqueId
        };

        using var response = await _http.PostAsJsonAsync(
            new Uri(ApiBase, "openapi/app/user/login/genLoginQrcode"), body, JsonOptions, cancellationToken);
        var root = await ReadEnvelopeAsync(response, cancellationToken);
        var data = root.Data;
        var token = ReadString(data, "token") ?? throw ApiError("O serviço não retornou o token do QR Code.");
        var topic = ReadString(data, "topic") ?? throw ApiError("O serviço não retornou o tópico do QR Code.");
        var queryUrl = ReadString(data, "queryLoginByQrUrl")
            ?? throw ApiError("O serviço não retornou a URL de consulta do QR Code.");
        var seconds = ReadInt(data, "expireSecond") ?? 180;
        if (!Uri.TryCreate(queryUrl, UriKind.Absolute, out var queryUri) || queryUri.Scheme != Uri.UriSchemeHttps)
            throw ApiError("A URL de consulta recebida não é HTTPS válida.");

        return new QrLoginChallenge(token, topic, queryUri, DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(seconds, 1, 1800)));
    }

    public async Task<QrPollResult> PollQrChallengeAsync(QrLoginChallenge challenge, CancellationToken cancellationToken)
    {
        if (DateTimeOffset.UtcNow >= challenge.ExpiresAt)
            return new QrPollResult(QrPollStatus.Expired);

        var body = new Dictionary<string, string>
        {
            ["appToken"] = _credentials.AppToken,
            ["action"] = "blockQueryOperationResult",
            ["topic"] = challenge.Topic,
            ["token"] = challenge.Token
        };

        using var response = await _http.PostAsJsonAsync(challenge.QueryUri, body, JsonOptions, cancellationToken);
        var root = await ReadEnvelopeAsync(response, cancellationToken, allowNonZeroCode: true);
        var data = root.Data;
        var responseCode = ReadString(root.Root, "code");
        if (responseCode is not null && responseCode != "0")
        {
            var message = ReadString(root.Root, "msg") ?? string.Empty;
            if (message.Contains("expir", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("timeout", StringComparison.OrdinalIgnoreCase))
                return new QrPollResult(QrPollStatus.Expired);
            return new QrPollResult(QrPollStatus.Pending);
        }

        var accessToken = ReadString(data, "accessToken");
        var accessId = ReadString(data, "accessId");

        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(accessId))
            return new QrPollResult(QrPollStatus.Pending);

        var expires = ReadLong(data, "expireTime");
        DateTimeOffset? expiresAt = expires is null
            ? null
            : expires > 10_000_000_000
                ? DateTimeOffset.FromUnixTimeMilliseconds(expires.Value)
                : DateTimeOffset.FromUnixTimeSeconds(expires.Value);

        var session = new YooseeSession(
            accessId,
            accessToken,
            expiresAt,
            ReadString(data, "userId"),
            ReadString(data, "nick"));

        return new QrPollResult(QrPollStatus.Authorized, session);
    }

    public async Task<IReadOnlyList<YooseeDevice>> ListDevicesAsync(YooseeSession session, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, string>
        {
            ["lastDeviceId"] = "0",
            ["accessToken"] = session.AccessToken,
            ["language"] = "en",
            ["terminalOS"] = "1",
            ["pkgName"] = "Yoosee.PC",
            ["appName"] = "Yoosee.PC",
            ["appId"] = _credentials.AppId,
            ["appToken"] = _credentials.AppToken,
            ["appVersion"] = "1.0.0.1",
            ["apiVersion"] = "1.0",
            ["uniqueId"] = _uniqueId
        };
        var query = string.Join("&", values.Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        var uri = new Uri(ApiBase, $"openapi/app/user/device/listDevice?{query}");

        using var response = await _http.GetAsync(uri, cancellationToken);
        var root = await ReadEnvelopeAsync(response, cancellationToken);
        var data = root.Data;
        if (!data.TryGetProperty("deviceList", out var list) || list.ValueKind != JsonValueKind.Array)
            return Array.Empty<YooseeDevice>();

        return list.EnumerateArray()
            .Select(item => new YooseeDevice(
                ReadString(item, "devId") ?? string.Empty,
                ReadString(item, "remarkName") ?? ReadString(item, "devId") ?? "Câmera sem nome",
                ReadString(item, "deviceCate"),
                ReadString(item, "relation"),
                ReadString(item, "ownerId")))
            .Where(device => !string.IsNullOrWhiteSpace(device.DeviceId))
            .ToArray();
    }

    private static async Task<ApiEnvelope> ReadEnvelopeAsync(HttpResponseMessage response, CancellationToken cancellationToken,
        bool allowNonZeroCode = false)
    {
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw ApiError($"Yoosee respondeu HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement.Clone();
            if (root.ValueKind != JsonValueKind.Object)
                throw ApiError("O serviço retornou uma resposta JSON inesperada.");

            var code = ReadString(root, "code");
            if (!allowNonZeroCode && code is not null && code != "0")
            {
                var message = ReadString(root, "msg") ?? "Falha na solicitação.";
                throw ApiError(message);
            }
            return new ApiEnvelope(root);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("O serviço retornou JSON inválido.", exception);
        }
    }

    private static string? ReadString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static int? ReadInt(JsonElement element, string property) =>
        int.TryParse(ReadString(element, property), out var value) ? value : null;

    private static long? ReadLong(JsonElement element, string property) =>
        long.TryParse(ReadString(element, property), out var value) ? value : null;

    private static InvalidOperationException ApiError(string message) => new(message);

    public void Dispose() => _http.Dispose();
}
