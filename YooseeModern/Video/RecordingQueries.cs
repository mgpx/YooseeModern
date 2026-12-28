namespace YooseeModern.Video;

/// <summary>
/// Consultas ao cartão das câmeras, uma por vez: a resposta do SDK não traz o número do pedido e,
/// em caso de falha, nem a câmera. Deve ser usada na thread da interface.
/// </summary>
public sealed class RecordingQueries
{
    // O SDK desiste sozinho em cerca de 9 segundos; este prazo só vale se ele não avisar.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    private readonly IVideoBackend _backend;
    private readonly VideoWorker _worker;
    private readonly Action<Action> _post;
    private readonly TimeProvider _time;
    private readonly List<Query> _waiting = [];
    private Query? _current;
    private long _sentAt;

    public RecordingQueries(IVideoBackend backend, VideoWorker worker, Action<Action> post, TimeProvider? time = null)
    {
        _backend = backend;
        _worker = worker;
        _post = post;
        _time = time ?? TimeProvider.System;
    }

    /// <param name="answered">Recebe os dias com gravação, ou nulo se a câmera não respondeu.</param>
    public void AskDays(ulong deviceId, long from, long to, Action<IReadOnlyList<DateOnly>?> answered) =>
        Ask(new Query(deviceId, from, to, answered, null));

    /// <param name="answered">Recebe as gravações em ordem, ou nulo se a câmera não respondeu.</param>
    public void AskRecordings(ulong deviceId, long from, long to, Action<IReadOnlyList<Recording>?> answered) =>
        Ask(new Query(deviceId, from, to, null, answered));

    /// <summary>Descarta o que ainda não foi enviado e ignora a resposta do que já foi.</summary>
    public void Forget()
    {
        _waiting.Clear();
        if (_current is not null)
            _current.Ignored = true;
    }

    /// <summary>A conexão caiu: nenhuma resposta virá.</summary>
    public void Reset()
    {
        _waiting.Clear();
        _current = null;
    }

    public void Tick()
    {
        if (_current is { } query && _time.GetElapsedTime(_sentAt) > Limit)
            Finish(query, null, null);
    }

    private void Ask(Query query)
    {
        // Só interessa o último dia escolhido.
        _waiting.RemoveAll(other => other.ForDays == query.ForDays);
        if (_current is { } current && current.ForDays == query.ForDays)
            current.Ignored = true;
        _waiting.Add(query);
        SendNext();
    }

    private void SendNext()
    {
        if (_current is not null || _waiting.Count == 0)
            return;
        var query = _current = _waiting[0];
        _waiting.RemoveAt(0);
        _sentAt = _time.GetTimestamp();
        _worker.Post(() =>
        {
            _backend.ListenRecordings(
                answer => _post(() => OnDays(answer)),
                answer => _post(() => OnRecordings(answer)));
            var sent = query.ForDays
                ? _backend.RequestRecordingDays(query.DeviceId, query.From, query.To)
                : _backend.RequestRecordings(query.DeviceId, query.From, query.To);
            if (!sent)
                _post(() => Finish(query, null, null));
        }, _ => _post(() => Finish(query, null, null)));
    }

    private void OnDays(RecordingAnswer<long> answer)
    {
        if (_current is not { ForDays: true } query || !Matches(query, answer.Failed, answer.DeviceId))
            return;
        // A câmera marca cada dia como meia-noite UTC, mas o valor é só a data.
        Finish(query, answer.Failed ? null : answer.Items
            .Select(day => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(day).UtcDateTime))
            .Distinct().Order().ToArray(), null);
    }

    private void OnRecordings(RecordingAnswer<Recording> answer)
    {
        if (_current is not { ForDays: false } query || !Matches(query, answer.Failed, answer.DeviceId))
            return;
        Finish(query, null, answer.Failed ? null : answer.Items
            .Where(item => item.End > item.Start && item.End > query.From && item.Start < query.To)
            .OrderBy(item => item.Start).ToArray());
    }

    private static bool Matches(Query query, bool failed, string deviceId) =>
        deviceId == query.DeviceId.ToString() || (failed && deviceId.Length == 0);

    private void Finish(Query query, IReadOnlyList<DateOnly>? days, IReadOnlyList<Recording>? recordings)
    {
        if (_current != query)
            return;
        _current = null;
        if (!query.Ignored)
        {
            query.Days?.Invoke(days);
            query.Recordings?.Invoke(recordings);
        }
        SendNext();
    }

    private sealed class Query(ulong deviceId, long from, long to, Action<IReadOnlyList<DateOnly>?>? days,
        Action<IReadOnlyList<Recording>?>? recordings)
    {
        public ulong DeviceId => deviceId;
        public long From => from;
        public long To => to;
        public Action<IReadOnlyList<DateOnly>?>? Days => days;
        public Action<IReadOnlyList<Recording>?>? Recordings => recordings;
        public bool ForDays => days is not null;
        public bool Ignored { get; set; }
    }
}
