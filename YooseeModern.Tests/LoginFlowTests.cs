using System.Net;
using System.Text;
using System.Text.Json;
using YooseeModern.Core;

static class LoginFlowTests
{
    private static readonly string PublicPart = new('A', 96);
    private static readonly string FullToken = PublicPart + "000102030405060708090a0b0c0d0e0f" + "RESTO";
    private const string AccessId = "9876543210123";
    private const string CameraId = "55512345678";

    public static async Task<int> RunAsync()
    {
        var cases = new (string Name, Func<Task> Run)[]
        {
            ("Consulta mais lenta que o prazo comum é aguardada", SlowPoll),
            ("Falhas temporárias são repetidas até autorizar", RetriesUntilAuthorized),
            ("QR Code expira sem resposta", Expires),
            ("Código desconhecido é informado e a consulta continua", UnknownCode),
            ("Cancelamento encerra a espera", Cancellation),
            ("Prazo comum gera erro de tempo esgotado", RequestTimeout),
            ("Consulta envia os campos do original", PollBody),
            ("Assinatura confere com vetor externo", SignatureVector),
            ("Token curto é rejeitado", ShortToken),
            ("Lista envia cabeçalhos e assinatura corretos", SignedList),
            ("Erro da lista mostra código e mensagem", ListError),
            ("Log não contém segredos", LogHasNoSecrets),
            ("Log desligado não cria arquivo", LogDisabled),
        };
        var results = await Task.WhenAll(cases.Select(async test =>
        {
            try { await test.Run(); return (test.Name, Error: (string?)null); }
            catch (Exception error) { return (test.Name, Error: $"{error.GetType().Name}: {error.Message}"); }
        }));
        foreach (var (name, error) in results)
            Console.WriteLine(error is null ? "PASSOU: " + name : $"FALHOU: {name}: {error}");
        return results.Count(result => result.Error is not null);
    }

    private static async Task SlowPoll()
    {
        using var client = Client(async (_, token) =>
        {
            await Task.Delay(600, token);
            return Authorized();
        }, request: 150);
        Check((await client.WaitForAuthorizationAsync(Challenge(), null, default)).Status == QrPollStatus.Authorized, "não autorizou");
    }

    private static async Task RetriesUntilAuthorized()
    {
        var count = 0;
        var problems = new List<string>();
        using var client = Client((_, _) => Task.FromResult(++count switch
        {
            1 => new HttpResponseMessage(HttpStatusCode.GatewayTimeout) { Content = new StringContent("<html/>") },
            2 => throw new HttpRequestException("queda simulada"),
            3 => throw new TaskCanceledException("timeout simulado"),
            4 => Json("isto não é JSON"),
            _ => Authorized()
        }));
        var result = await client.WaitForAuthorizationAsync(Challenge(), problems.Add, default);
        Check(result.Session?.AccessToken == FullToken && result.Session.AccessId == AccessId, "sessão incorreta");
        Check(count == 5, $"consultas: {count}");
        Check(problems.Count == 2, $"problemas informados: {problems.Count}");
    }

    private static async Task Expires()
    {
        using var client = Client(Hang);
        var result = await client.WaitForAuthorizationAsync(Challenge(0.3), null, default);
        Check(result.Status == QrPollStatus.Expired, "deveria expirar");
    }

    private static async Task UnknownCode()
    {
        var count = 0;
        var problems = new List<string>();
        using var client = Client((_, _) => Task.FromResult(++count == 1
            ? Json("""{"code":10028,"msg":"mensagem do servidor"}""") : Authorized()));
        var result = await client.WaitForAuthorizationAsync(Challenge(), problems.Add, default);
        Check(result.Status == QrPollStatus.Authorized, "deveria continuar");
        Check(problems.Single().Contains("10028") && problems[0].Contains("mensagem do servidor"), "código não informado");
    }

    private static async Task Cancellation()
    {
        using var client = Client(Hang);
        using var source = new CancellationTokenSource(200);
        await Throws<OperationCanceledException>(() => client.WaitForAuthorizationAsync(Challenge(), null, source.Token));
    }

    private static async Task RequestTimeout()
    {
        using var client = Client(Hang, request: 100);
        await Throws<TimeoutException>(() => client.CreateQrChallengeAsync(default));
    }

    private static async Task PollBody()
    {
        string? body = null;
        using var client = Client(async (request, token) =>
        {
            body = await request.Content!.ReadAsStringAsync(token);
            return Authorized();
        });
        await client.PollQrChallengeAsync(Challenge(), default);
        using var json = JsonDocument.Parse(body!);
        foreach (var name in new[] { "language", "pkgName", "terminalOS", "appVersion", "appName", "appId", "appToken", "action", "topic", "token" })
            Check(json.RootElement.TryGetProperty(name, out _), "faltou " + name);
    }

    private static Task SignatureVector()
    {
        // Valor calculado com hmac/hashlib do Python.
        var signature = RequestSigner.Sign(FullToken, new Dictionary<string, string>
        {
            ["b"] = "2", ["a"] = "1", ["host"] = "h", ["accessToken"] = PublicPart, ["X"] = "9"
        });
        Check(signature == "8aWjOQEjasiOgmAXX/ADY9k0gSg=", signature);
        return Task.CompletedTask;
    }

    private static Task ShortToken() =>
        Throws<InvalidOperationException>(() => Task.FromResult(RequestSigner.PublicToken(new string('A', 127))));

    private static async Task SignedList()
    {
        HttpRequestMessage? sent = null;
        using var client = Client((request, _) => { sent = request; return Task.FromResult(DeviceList()); });
        var devices = await client.ListDevicesAsync(Session(), default);
        Check(devices.Single() is { DeviceId: CameraId, Name: "Garagem" }, "câmera incorreta");

        var values = sent!.RequestUri!.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2))
            .ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]));
        Check(values["accessToken"] == PublicPart, "a chave de assinatura foi enviada na URL");
        string Header(string name) => sent.Headers.GetValues(name).Single();
        values["host"] = sent.RequestUri.Host;
        values["x-iotvideo-accessid"] = Header("X-IotVideo-AccessID");
        values["x-iotvideo-nonce"] = Header("X-IotVideo-Nonce");
        values["x-iotvideo-timestamp"] = Header("X-IotVideo-Timestamp");
        Check(values["x-iotvideo-accessid"] == AccessId, "accessId incorreto");
        Check(Header("X-IotVideo-Signature") == RequestSigner.Sign(FullToken, values), "assinatura não cobre a requisição enviada");
    }

    private static async Task ListError()
    {
        using var client = Client((_, _) => Task.FromResult(Json("""{"code":10001,"msg":"assinatura recusada"}""")));
        var error = await Throws<InvalidOperationException>(() => client.ListDevicesAsync(Session(), default));
        Check(error.Message.Contains("10001") && error.Message.Contains("assinatura recusada"), error.Message);
    }

    private static async Task LogHasNoSecrets()
    {
        var folder = NewFolder();
        try
        {
            var log = new DiagnosticLog(folder) { Enabled = true };
            string? signature = null;
            using var client = Client((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("genLoginQrcode"))
                    return Task.FromResult(Json(JsonSerializer.Serialize(new
                    {
                        code = 0, msg = "Success",
                        data = new { token = "TOKEN_SECRETO", topic = "TOPICO_SECRETO", expireSecond = 60, queryLoginByQrUrl = "http://example.invalid/consulta?x=PARAMETRO" }
                    })));
                if (!path.EndsWith("listDevice"))
                    return Task.FromResult(Authorized());
                signature = request.Headers.GetValues("X-IotVideo-Signature").Single();
                return Task.FromResult(Json(JsonSerializer.Serialize(new { code = 7, msg = $"falha em {CameraId} com {signature} e {PublicPart}" })));
            }, log: log);
            var challenge = await client.CreateQrChallengeAsync(default);
            var session = (await client.WaitForAuthorizationAsync(challenge, null, default)).Session!;
            await Throws<InvalidOperationException>(() => client.ListDevicesAsync(session, default));
            log.Write("GET https://example.invalid/a?x=PARAMETRO");

            var text = File.ReadAllText(Directory.GetFiles(folder).Single());
            foreach (var secret in new[] { "TOKEN_SECRETO", "TOPICO_SECRETO", "CREDENCIAL_SECRETA", "PARAMETRO", "Apelido", PublicPart, "0001020304", AccessId, CameraId, signature! })
                Check(!text.Contains(secret), "o log contém " + secret);
            foreach (var expected in new[] { "openapi/app/user/device/listDevice", "HTTP 200", "code=7", "accessToken, accessId", "Authorized" })
                Check(text.Contains(expected), "o log não contém " + expected);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    private static Task LogDisabled()
    {
        var folder = NewFolder();
        new DiagnosticLog(folder).Write("teste");
        Check(!Directory.Exists(folder), "criou a pasta");
        return Task.CompletedTask;
    }

    private static string NewFolder() => Path.Combine(Path.GetTempPath(), "yoosee-teste-" + Guid.NewGuid().ToString("N"));

    private static YooseeSession Session() => new(AccessId, FullToken, null, null, null);

    private static QrLoginChallenge Challenge(double seconds = 30) =>
        new("TOKEN_SECRETO", "TOPICO_SECRETO", new Uri("https://example.invalid/consulta"), DateTimeOffset.UtcNow.AddSeconds(seconds));

    private static YooseeApiClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
        int request = 5000, DiagnosticLog? log = null) =>
        new(new("teste", "CREDENCIAL_SECRETA"), new DelegateHandler(respond), log,
            new YooseeApiTimings(TimeSpan.FromMilliseconds(request), TimeSpan.Zero, TimeSpan.FromMilliseconds(10)));

    private static async Task<HttpResponseMessage> Hang(HttpRequestMessage request, CancellationToken token)
    {
        await Task.Delay(Timeout.Infinite, token);
        throw new InvalidOperationException();
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Authorized() => Json(JsonSerializer.Serialize(new
    {
        code = 0, msg = "Success",
        data = new { accessToken = FullToken, accessId = AccessId, expireTime = 1900000000, userId = "44455566", nick = "Apelido" }
    }));

    private static HttpResponseMessage DeviceList() => Json(JsonSerializer.Serialize(new
    {
        code = 0, data = new { count = 1, deviceList = new[] { new { devId = CameraId, remarkName = "Garagem" } } }
    }));

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task<T> Throws<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T error) { return error; }
        throw new Exception("esperava " + typeof(T).Name);
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
