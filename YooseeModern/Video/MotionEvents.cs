using System.Text.Json;

namespace YooseeModern.Video;

/// <summary>Um movimento detectado. Tempos em milissegundos desde 1970.</summary>
/// <param name="Photo">Endereço da foto. Dá acesso à imagem: não deve ir para o log.</param>
public sealed record MotionEvent(string Id, long Start, long End, int Type, string? Photo);

/// <summary>
/// Histórico de alarmes guardado pelo servidor do Yoosee, pedido pela conexão de vídeo. O endereço não é
/// documentado: uma falha aqui não deve impedir o uso das gravações. Deve ser usada na thread da interface.
/// </summary>
public sealed class MotionEvents
{
    /// <summary>O servidor guarda os alarmes por cerca de uma semana.</summary>
    public const int DaysKept = 7;

    private const string Topic = "HTTP_PROXY/REQ";
    // Identificador fixo do Yoosee.exe, enviado nas consultas dele.
    private const string ClientId = "20aea48e985f519539679487802ba59f";
    private const int PageSize = 50;
    private const int MaxPages = 40;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private readonly IVideoBackend _backend;
    private readonly VideoWorker _worker;
    private readonly Action<Action> _post;
    private readonly TimeProvider _time;
    // A resposta pode chegar antes de se saber o número do pedido.
    private readonly Dictionary<uint, string?> _early = [];
    private Search? _search;

    public MotionEvents(IVideoBackend backend, VideoWorker worker, Action<Action> post, TimeProvider? time = null)
    {
        _backend = backend;
        _worker = worker;
        _post = post;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Busca os movimentos de um período; uma busca nova substitui a anterior.</summary>
    /// <param name="answered">Recebe os movimentos em ordem, ou nulo se a busca falhou.</param>
    public void Ask(ulong deviceId, long accessId, long from, long to, Action<IReadOnlyList<MotionEvent>?> answered)
    {
        // O servidor trabalha em segundos.
        _search = new Search(deviceId, accessId, from / 1000, to / 1000, answered);
        AskPage(_search);
    }

    public void Forget()
    {
        _search = null;
        _early.Clear();
    }

    public void Tick()
    {
        if (_search is { } search && _time.GetElapsedTime(search.SentAt) > Limit)
            Finish(search, false);
    }

    private void AskPage(Search search)
    {
        search.Request = 0;
        search.Pages++;
        search.SentAt = _time.GetTimestamp();
        _early.Clear();
        var message = JsonSerializer.Serialize(new
        {
            http = new { url = "/vas/event/list", type = "POST" },
            data = new
            {
                devId = search.DeviceId.ToString(),
                accessId = search.AccessId.ToString(),
                tencentCid = ClientId,
                startTime = search.From,
                endTime = search.To,
                pageNum = 1,
                pageSize = PageSize
            }
        });
        _worker.Post(() =>
        {
            _backend.ListenService((request, failed, answer) => _post(() => OnAnswer(request, failed ? null : answer)));
            var request = _backend.SendService(Topic, message);
            _post(() => OnSent(search, request));
        }, _ => _post(() => Finish(search, false)));
    }

    private void OnSent(Search search, uint request)
    {
        if (_search != search)
            return;
        if (request == 0)
        {
            Finish(search, false);
            return;
        }
        search.Request = request;
        if (_early.Remove(request, out var answer))
            Read(search, answer);
    }

    private void OnAnswer(uint request, string? answer)
    {
        if (_search is not { } search)
            return;
        if (search.Request == request)
            Read(search, answer);
        else if (search.Request == 0)
            _early[request] = answer;
    }

    private void Read(Search search, string? answer)
    {
        search.Request = 0;
        var added = 0;
        var oldest = search.To;
        bool last;
        try
        {
            using var document = JsonDocument.Parse(answer ?? "");
            var root = document.RootElement;
            // Um endereço que não existe também responde código 0, mas sem dados.
            if (root.GetProperty("code").GetInt32() != 0 || root.GetProperty("data") is not { ValueKind: JsonValueKind.Object } data)
            {
                Finish(search, false);
                return;
            }
            last = data.GetProperty("pageEnd").GetBoolean();
            var prefix = Text(data, "imgUrlPrefix") ?? "";
            foreach (var item in data.GetProperty("list").EnumerateArray())
            {
                var start = item.GetProperty("startTime").GetInt64();
                oldest = Math.Min(oldest, start);
                var id = item.GetProperty("alarmId").ToString();
                var photo = Text(item, "imgUrlSuffix") is { Length: > 0 } suffix ? prefix + suffix : null;
                var type = item.TryGetProperty("firstAlarmType", out var kind) && kind.TryGetInt32(out var number) ? number : 0;
                if (search.Found.TryAdd(id, new MotionEvent(id, start * 1000,
                        Math.Max(start, item.GetProperty("endTime").GetInt64()) * 1000, type, photo)))
                    added++;
            }
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            Finish(search, false);
            return;
        }

        if (last || added == 0 || search.Pages >= MaxPages)
        {
            Finish(search, true);
            return;
        }
        // O servidor ignora o número da página: a continuação é pedida pelo horário do alarme mais antigo.
        search.To = oldest;
        AskPage(search);
    }

    private void Finish(Search search, bool succeeded)
    {
        if (_search != search)
            return;
        _search = null;
        search.Answered(succeeded ? search.Found.Values.OrderBy(item => item.Start).ToArray() : null);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed class Search(ulong deviceId, long accessId, long from, long to, Action<IReadOnlyList<MotionEvent>?> answered)
    {
        public ulong DeviceId => deviceId;
        public long AccessId => accessId;
        public long From => from;
        public long To { get; set; } = to;
        public Action<IReadOnlyList<MotionEvent>?> Answered => answered;
        public Dictionary<string, MotionEvent> Found { get; } = [];
        public uint Request { get; set; }
        public int Pages { get; set; }
        public long SentAt { get; set; }
    }
}
