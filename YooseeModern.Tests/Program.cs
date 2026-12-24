using System.Net;
using System.Text;
using System.Text.Json;
using YooseeModern.Core;

var cases = new (string Name, object? Url, string? Error)[]
{
    ("HTTPS aceita", "https://example.invalid/consulta?token=SEGREDO", null),
    ("HTTP convertido para HTTPS", "http://example.invalid/consulta?token=SEGREDO", null),
    ("Porta HTTP padrão convertida", "http://example.invalid:80/consulta?token=SEGREDO", null),
    ("Porta explícita preservada", "http://example.invalid:8443/consulta?token=SEGREDO", null),
    ("Esquema incompatível rejeitado", "ftp://example.invalid/consulta", "esquema=ftp"),
    ("Caminho relativo identificado", "/consulta?token=SEGREDO", "queryLoginByQrUrl"),
    ("Endereço sem esquema identificado", "//example.invalid/consulta", "queryLoginByQrUrl"),
    ("Endereço malformado identificado", "https://[invalido", "malformado"),
    ("Valor vazio identificado", "", "vazio"),
    ("Espaços identificados", "   ", "espaços"),
    ("Campo ausente identificado", null, "não retornou a URL"),
};
int failures = 0;
foreach (var test in cases)
{
    try
    {
        using var handler = new FakeHandler(test.Url);
        using var client = new YooseeApiClient(new("teste", "CREDENCIAL_SECRETA"), handler);
        try
        {
            var result = await client.CreateQrChallengeAsync(CancellationToken.None);
            if (test.Error is not null) throw new Exception("Deveria rejeitar a URL.");
            if (result.QueryUri.Scheme != "https" || result.Token != "TOKEN_SECRETO" || result.Topic != "TOPICO_SECRETO")
                throw new Exception("Desafio incorreto.");
            var source = new Uri((string)test.Url!);
            if (result.QueryUri.Host != source.Host || result.QueryUri.PathAndQuery != source.PathAndQuery ||
                result.QueryUri.Port != (source.IsDefaultPort ? 443 : source.Port))
                throw new Exception("Conversão alterou o destino ou os parâmetros.");
        }
        catch (InvalidOperationException error) when (test.Error is not null)
        {
            if (!error.Message.Contains(test.Error)) throw new Exception("Diagnóstico inesperado: " + error.Message);
            foreach (var secret in new[] { "SEGREDO", "TOKEN_SECRETO", "TOPICO_SECRETO", "CREDENCIAL_SECRETA" })
                if (error.Message.Contains(secret)) throw new Exception("Diagnóstico expôs um segredo.");
        }
        if (handler.Count != 1) throw new Exception("Quantidade inesperada de requisições.");
        Console.WriteLine("PASSOU: " + test.Name);
    }
    catch (Exception error) { failures++; Console.WriteLine("FALHOU: " + test.Name + ": " + error.Message); }
}
failures += await LoginFlowTests.RunAsync();
failures += WallTests.Run();
return failures == 0 ? 0 : 1;

sealed class FakeHandler(object? url) : HttpMessageHandler
{
    public int Count { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Count++;
        if (request.Method != HttpMethod.Post || request.RequestUri?.AbsolutePath != "/openapi/app/user/login/genLoginQrcode")
            throw new Exception("Requisição de geração incorreta.");
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        if (payload.RootElement.GetProperty("action").GetString() != "genLoginQrcode") throw new Exception("Ação incorreta.");
        var data = new Dictionary<string, object?> { ["token"] = "TOKEN_SECRETO", ["topic"] = "TOPICO_SECRETO", ["expireSecond"] = 180 };
        if (url is not null) data["queryLoginByQrUrl"] = url;
        return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { code = 0, data }), Encoding.UTF8, "application/json") };
    }
}
