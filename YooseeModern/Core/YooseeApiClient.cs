using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace YooseeModern.Core;

/// <param name="Request">Prazo das chamadas comuns.</param>
/// <param name="ExpiryGrace">Tolerância após o vencimento para uma autorização feita no último instante.</param>
/// <param name="RetryDelay">Pausa antes de repetir a consulta do QR Code.</param>
public sealed record YooseeApiTimings(TimeSpan Request, TimeSpan ExpiryGrace, TimeSpan RetryDelay)
{
    public static YooseeApiTimings Default { get; } =
        new(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(2));
}

public sealed class YooseeApiClient : IDisposable
{
    private static readonly Uri ApiBase = new("https://openapi-iot.cloudlinks.cn/");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;
    private readonly AppCredentials _credentials;
    private readonly DiagnosticLog? _log;
    private readonly YooseeApiTimings _timings;
    private readonly string _uniqueId = Guid.NewGuid().ToString("N");

    public YooseeApiClient(AppCredentials credentials, DiagnosticLog? log = null)
        : this(credentials, new HttpClientHandler(), log)
    {
    }

    public YooseeApiClient(AppCredentials credentials, HttpMessageHandler handler, DiagnosticLog? log = null,
        YooseeApiTimings? timings = null)
    {
        _credentials = credentials;
        _log = log;
        _timings = timings ?? YooseeApiTimings.Default;
        // Cada chamada define o próprio prazo: a consulta do QR Code fica retida pelo servidor.
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _log?.Protect(credentials.AppId, credentials.AppToken, _uniqueId);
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

        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(ApiBase, "openapi/app/user/login/genLoginQrcode"))
        { Content = JsonContent.Create(body, options: JsonOptions) };
        var root = await SendAsync("Gerar QR", request, _timings.Request, cancellationToken);
        var data = root.Data;
        var token = ReadString(data, "token") ?? throw ApiError("O serviço não retornou o token do QR Code.");
        var topic = ReadString(data, "topic") ?? throw ApiError("O serviço não retornou o tópico do QR Code.");
        var queryUrl = ReadString(data, "queryLoginByQrUrl")
            ?? throw ApiError("O serviço não retornou a URL de consulta do QR Code.");
        _log?.Protect(token, topic);
        var seconds = ReadInt(data, "expireSecond") ?? 180;
        _log?.Write($"Gerar QR: validade informada de {seconds} s.");
        if (!Uri.TryCreate(queryUrl, UriKind.Absolute, out var queryUri))
            throw ApiError($"A URL de consulta recebida não é HTTPS válida. Diagnóstico: {DescribeQueryUrl(queryUrl)}");

        if (queryUri.Scheme == Uri.UriSchemeHttp)
        {
            var secureUri = new UriBuilder(queryUri) { Scheme = Uri.UriSchemeHttps };
            if (queryUri.IsDefaultPort)
                secureUri.Port = -1;
            queryUri = secureUri.Uri;
        }

        if (queryUri.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(queryUri.Host))
            throw ApiError($"A URL de consulta recebida não é HTTPS válida. Diagnóstico: {DescribeQueryUrl(queryUrl)}");

        return new QrLoginChallenge(token, topic, queryUri, DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(seconds, 1, 1800)));
    }

    /// <summary>
    /// Consulta até o QR Code ser autorizado ou expirar. Falhas temporárias e códigos desconhecidos
    /// são informados em <paramref name="onProblem"/> e a consulta é repetida.
    /// </summary>
    public async Task<QrPollResult> WaitForAuthorizationAsync(QrLoginChallenge challenge, Action<string>? onProblem,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await PollQrChallengeAsync(challenge, cancellationToken);
                if (result.Status != QrPollStatus.Pending)
                {
                    _log?.Write($"Consulta do QR: estado final {result.Status}.");
                    return result;
                }
                if (result.Problem is not null)
                    onProblem?.Invoke(result.Problem);
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidDataException)
            {
                onProblem?.Invoke($"Falha temporária na consulta do QR Code: {exception.Message}");
            }
            await Task.Delay(_timings.RetryDelay, cancellationToken);
        }
    }

    public async Task<QrPollResult> PollQrChallengeAsync(QrLoginChallenge challenge, CancellationToken cancellationToken)
    {
        var remaining = challenge.ExpiresAt + _timings.ExpiryGrace - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
            return new QrPollResult(QrPollStatus.Expired);

        var body = new Dictionary<string, object>
        {
            ["language"] = "en",
            ["pkgName"] = "Yoosee.PC",
            ["terminalOS"] = 1,
            ["appVersion"] = "1.0.0.1",
            ["appName"] = "Yoosee.PC",
            ["appId"] = _credentials.AppId,
            ["appToken"] = _credentials.AppToken,
            ["action"] = "blockQueryOperationResult",
            ["topic"] = challenge.Topic,
            ["token"] = challenge.Token
        };

        ApiEnvelope root;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, challenge.QueryUri)
            { Content = JsonContent.Create(body, options: JsonOptions) };
            root = await SendAsync("Consultar QR", request, remaining, cancellationToken, allowNonZeroCode: true);
        }
        catch (TimeoutException)
        {
            return new QrPollResult(QrPollStatus.Pending);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.GatewayTimeout)
        {
            // Resposta normal do servidor quando ninguém autoriza durante a espera.
            return new QrPollResult(QrPollStatus.Pending);
        }

        var data = root.Data;
        var responseCode = ReadString(root.Root, "code");
        if (responseCode is not null && responseCode != "0")
        {
            var message = ReadString(root.Root, "msg") ?? string.Empty;
            if (message.Contains("expir", StringComparison.OrdinalIgnoreCase))
                return new QrPollResult(QrPollStatus.Expired);
            return new QrPollResult(QrPollStatus.Pending,
                Problem: $"O serviço respondeu à consulta com o código {responseCode}: {message}");
        }

        var accessToken = ReadString(data, "accessToken");
        var accessId = ReadString(data, "accessId");

        _log?.Protect(accessToken, accessId, ReadString(data, "userId"), ReadString(data, "nick"));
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
        _log?.Protect(session.AccessToken, session.AccessId, session.UserId, session.Nickname);
        var publicToken = RequestSigner.PublicToken(session.AccessToken);
        _log?.Protect(publicToken);
        var values = new Dictionary<string, string>
        {
            ["lastDeviceId"] = "0",
            ["accessToken"] = publicToken,
            ["language"] = "en",
            ["terminalOS"] = "1",
            ["pkgName"] = "Yoosee.PC",
            ["appName"] = "Yoosee.PC",
            ["appId"] = _credentials.AppId,
            ["appToken"] = _credentials.AppToken,
            ["appVersion"] = "10",
            ["apiVersion"] = "10"
        };
        var query = string.Join("&", values.Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        var uri = new Uri(ApiBase, $"openapi/app/user/device/listDevice?{query}");

        // A assinatura cobre os parâmetros da URL, o host e os cabeçalhos em minúsculas.
        var nonce = RandomNumberGenerator.GetInt32(1000).ToString();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = RequestSigner.Sign(session.AccessToken, new Dictionary<string, string>(values)
        {
            ["host"] = uri.Host,
            ["x-iotvideo-accessid"] = session.AccessId,
            ["x-iotvideo-nonce"] = nonce,
            ["x-iotvideo-timestamp"] = timestamp
        });
        _log?.Protect(signature);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Add("X-IotVideo-AccessID", session.AccessId);
        request.Headers.Add("X-IotVideo-Nonce", nonce);
        request.Headers.Add("X-IotVideo-Timestamp", timestamp);
        request.Headers.Add("X-IotVideo-Signature", signature);
        var root = await SendAsync("Listar câmeras", request, _timings.Request, cancellationToken);
        var data = root.Data;
        if (!data.TryGetProperty("deviceList", out var list) || list.ValueKind != JsonValueKind.Array)
            return Array.Empty<YooseeDevice>();

        _log?.Write($"Listar câmeras: {list.GetArrayLength()} item(ns) recebido(s).");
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

    private async Task<ApiEnvelope> SendAsync(string stage, HttpRequestMessage request, TimeSpan timeout,
        CancellationToken cancellationToken, bool allowNonZeroCode = false)
    {
        var watch = Stopwatch.StartNew();
        _log?.Write($"{stage}: {request.Method} {request.RequestUri!.Host}{request.RequestUri.AbsolutePath}");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            using var response = await _http.SendAsync(request, deadline.Token);
            var json = await response.Content.ReadAsStringAsync(deadline.Token);
            _log?.Write($"{stage}: HTTP {(int)response.StatusCode} em {watch.ElapsedMilliseconds} ms; {Describe(json)}");
            return ReadEnvelope(response, json, allowNonZeroCode);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            _log?.Write($"{stage}: sem resposta após {watch.ElapsedMilliseconds} ms.");
            throw new TimeoutException("O serviço Yoosee não respondeu a tempo.", exception);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log?.WriteException(stage, exception);
            throw;
        }
    }

    /// <summary>Resume a resposta para o log: código, mensagem e nomes de campos, nunca valores.</summary>
    private static string Describe(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return $"JSON do tipo {root.ValueKind}";
            var fields = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                ? string.Join(", ", data.EnumerateObject().Select(property => property.Name))
                : "nenhum";
            return $"code={ReadString(root, "code") ?? "ausente"}; msg={ReadString(root, "msg") ?? "ausente"}; campos de data: {fields}";
        }
        catch (JsonException)
        {
            return $"corpo não JSON com {json.Length} caracteres";
        }
    }

    private static ApiEnvelope ReadEnvelope(HttpResponseMessage response, string json, bool allowNonZeroCode)
    {
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Yoosee respondeu HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).", null, response.StatusCode);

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
                throw ApiError($"{message} (código {code})");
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

    private static string DescribeQueryUrl(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "queryLoginByQrUrl vazio ou composto apenas por espaços.";
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return $"queryLoginByQrUrl absoluto; esquema={uri.Scheme}; comprimento={value.Length}. Caminho e parâmetros omitidos.";
        var kind = value.StartsWith("//", StringComparison.Ordinal) ? "endereço sem esquema" :
            value.StartsWith("/", StringComparison.Ordinal) ? "caminho relativo à raiz" : "endereço relativo ou malformado";
        return $"queryLoginByQrUrl: {kind}; comprimento={value.Length}. Conteúdo omitido.";
    }

    private static int? ReadInt(JsonElement element, string property) =>
        int.TryParse(ReadString(element, property), out var value) ? value : null;

    private static long? ReadLong(JsonElement element, string property) =>
        long.TryParse(ReadString(element, property), out var value) ? value : null;

    private static InvalidOperationException ApiError(string message) => new(message);

    public void Dispose() => _http.Dispose();
}
