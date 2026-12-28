using YooseeModern.Core;

namespace YooseeModern.Video;

/// <summary>
/// Liga a grade às transmissões. Todo comando da barra passa por aqui e vale só para a câmera
/// selecionada. Deve ser usado na thread da interface.
/// </summary>
public sealed class WallController : IDisposable
{
    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(15);
    private readonly IVideoBackend _backend;
    private readonly VideoWorker _worker = new();
    private readonly Action<Action> _post;
    private readonly DiagnosticLog? _log;
    private readonly Dictionary<string, CameraFeed> _feeds = [];
    private readonly Dictionary<string, FeedState> _lastStates = [];
    private readonly HashSet<string> _highQuality = [];
    private readonly Queue<string> _candidates = new();
    private readonly HashSet<string> _answered = [];
    private Dictionary<string, YooseeDevice> _devices = [];
    private TaskCompletionSource? _online;
    private int _connection;
    private bool _minimized;
    private bool _suspended;
    private bool _firstAccess;
    private readonly RecordingQueries _queries;
    private readonly MotionEvents _motions;
    private long _accessId;

    public WallController(IVideoBackend backend, CameraWall wall, Action<Action> post, DiagnosticLog? log = null)
    {
        _backend = backend;
        Wall = wall;
        _post = post;
        _log = log;
        _queries = new RecordingQueries(backend, _worker, post);
        _motions = new MotionEvents(backend, _worker, post);
    }

    public CameraWall Wall { get; }
    public IReadOnlyList<YooseeDevice> Devices { get; private set; } = [];
    public bool Online { get; private set; }
    /// <summary>Gravações abertas; enquanto existirem, o ao vivo fica desconectado.</summary>
    public PlaybackController? Recordings { get; private set; }
    public bool SoundOn { get; private set; }
    public CameraFeed? SelectedFeed => FeedAt(Wall.Selected);
    public bool SelectedHighQuality => SelectedFeed?.Quality == VideoQuality.High;
    /// <summary>Uma câmera sozinha na tela já usa a qualidade alta.</summary>
    public bool CanChooseQuality => !Wall.Expanded && Wall.Layout > 1;

    public event Action? Changed;
    public event Action<string>? Notice;
    public event Action? SessionReplaced;

    public CameraFeed? FeedAt(int slot) =>
        slot >= 0 && Wall.Slots[slot] is { } id ? _feeds.GetValueOrDefault(id) : null;

    public YooseeDevice? DeviceAt(int slot) =>
        slot >= 0 && Wall.Slots[slot] is { } id ? _devices.GetValueOrDefault(id) : null;

    /// <summary>Último estado visto da câmera, ou nulo se ela ainda não foi aberta.</summary>
    public FeedState? LastState(string id) => _lastStates.TryGetValue(id, out var state) ? state : null;

    /// <param name="firstAccess">Monta a primeira grade com até quatro câmeras que responderem.</param>
    public void SetDevices(IReadOnlyList<YooseeDevice> devices, bool firstAccess)
    {
        Devices = devices;
        _devices = devices.GroupBy(device => device.DeviceId).ToDictionary(group => group.Key, group => group.First());
        Wall.Keep(_devices.Keys.ToHashSet());
        _candidates.Clear();
        _answered.Clear();
        _firstAccess = firstAccess;
        if (firstAccess)
        {
            foreach (var id in _devices.Keys)
                _candidates.Enqueue(id);
            for (var i = 0; i < 4 && _candidates.TryDequeue(out var id); i++)
                Wall.Open(id);
            Wall.Select(0);
        }
        Sync();
    }

    public async Task ConnectAsync(YooseeSession session)
    {
        if (!long.TryParse(session.AccessId, out var accessId))
            throw new InvalidOperationException("O identificador da sessão não pode ser usado para vídeo. Entre de novo.");
        _accessId = accessId;
        var connection = ++_connection;
        var online = _online = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _worker.Post(() => _backend.Connect(accessId, session.AccessToken,
                link => _post(() => OnLink(connection, link))),
            exception => online.TrySetException(exception));
        try
        {
            await online.Task.WaitAsync(ConnectLimit);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("O servidor de vídeo não respondeu. Verifique a internet deste computador.");
        }
    }

    public void Disconnect()
    {
        _connection++;
        Online = false;
        _online?.TrySetCanceled();
        Recordings?.Dispose();
        Recordings = null;
        _queries.Reset();
        _motions.Forget();
        ReleaseFeeds();
        _worker.Post(() =>
        {
            _worker.CurrentStep = "desconectar do servidor";
            _backend.Disconnect();
        });
        Changed?.Invoke();
    }

    public void Open(string id)
    {
        EndFirstAccess();
        if (!_devices.ContainsKey(id))
            return;
        var wasOpen = _feeds.TryGetValue(id, out var feed);
        Wall.Open(id);
        Sync();
        if (wasOpen && feed!.State == FeedState.Offline)
            OpenFeed(feed);
    }

    public void Place(string id, int slot)
    {
        EndFirstAccess();
        if (!_devices.ContainsKey(id))
            return;
        Wall.Place(id, slot);
        Sync();
    }

    public void Close(int slot)
    {
        EndFirstAccess();
        Wall.Close(slot);
        Sync();
    }

    public void CloseAll()
    {
        EndFirstAccess();
        Wall.CloseAll();
        Sync();
    }

    public void Select(int slot)
    {
        Wall.Select(slot);
        Sync();
    }

    public void SetLayout(int layout)
    {
        Wall.SetLayout(layout);
        Sync();
    }

    public void SetExpanded(bool expanded)
    {
        Wall.SetExpanded(expanded);
        Sync();
    }

    public void Retry(int slot)
    {
        if (FeedAt(slot) is { State: FeedState.Offline } feed)
            OpenFeed(feed);
    }

    public void ToggleSound()
    {
        SoundOn = !SoundOn;
        Sync();
    }

    public void ToggleHighQuality()
    {
        if (!CanChooseQuality || Wall.SelectedId is not { } id)
            return;
        if (!_highQuality.Remove(id))
            _highQuality.Add(id);
        Sync();
    }

    /// <param name="direction">0 = esquerda, 1 = direita, 2 = cima, 3 = baixo.</param>
    public void Move(int direction)
    {
        if (SelectedFeed is { CanControl: true } feed)
            feed.Move(direction);
    }

    public void SetMinimized(bool minimized)
    {
        _minimized = minimized;
        Sync();
    }

    /// <summary>Desconecta todas as câmeras sem desmontar a grade; ao voltar, reabre.</summary>
    public void SetSuspended(bool suspended)
    {
        if (_suspended == suspended)
            return;
        _suspended = suspended;
        if (suspended)
            Recordings?.Pause();
        ApplySuspension();
    }

    /// <summary>Abre as gravações da câmera selecionada no lugar do ao vivo.</summary>
    public PlaybackController? OpenRecordings()
    {
        if (!Online || Recordings is not null || DeviceAt(Wall.Selected) is not { } device)
            return null;
        try
        {
            Recordings = new PlaybackController(device, _backend, _worker, _queries, _motions, _accessId, _post, _log);
        }
        catch (Exception exception)
        {
            _log?.WriteException("Abrir gravações", exception);
            Notice?.Invoke(exception.Message);
            return null;
        }
        EndFirstAccess();
        ApplySuspension();
        Recordings.Load();
        return Recordings;
    }

    public void CloseRecordings()
    {
        if (Recordings is not { } recordings)
            return;
        Recordings = null;
        recordings.Dispose();
        ApplySuspension();
    }

    private void ApplySuspension()
    {
        foreach (var feed in _feeds.Values.ToArray())
            if (_suspended || Recordings is not null)
                feed.Suspend();
            else if (feed.State is FeedState.Idle or FeedState.Offline)
                OpenFeed(feed);
        Changed?.Invoke();
    }

    /// <summary>Verificação periódica de câmeras que pararam de enviar imagens.</summary>
    public void Tick()
    {
        foreach (var feed in _feeds.Values.ToArray())
            feed.CheckStall();
        _queries.Tick();
        _motions.Tick();
        Recordings?.Tick();
    }

    public void Dispose()
    {
        Disconnect();
        if (!_worker.Finish(TimeSpan.FromSeconds(5)))
            _log?.Write($"O SDK não respondeu ao encerrar; etapa: {_worker.CurrentStep}.");
    }

    private void Sync()
    {
        var visible = Wall.Slots.Take(Wall.Layout).OfType<string>().ToHashSet();
        foreach (var (id, feed) in _feeds.ToArray())
        {
            if (visible.Contains(id))
                continue;
            _feeds.Remove(id);
            Release(feed);
        }

        foreach (var id in visible)
        {
            if (_feeds.ContainsKey(id) || !_devices.TryGetValue(id, out var device))
                continue;
            try
            {
                var feed = new CameraFeed(device, _backend, _worker, _post, _log);
                feed.Changed += OnFeedChanged;
                feed.CommandFailed += OnCommandFailed;
                _feeds[id] = feed;
                Configure(id, feed);
                OpenFeed(feed);
            }
            catch (Exception exception)
            {
                _log?.WriteException("Abrir câmera", exception);
                Notice?.Invoke(exception.Message);
            }
        }

        foreach (var (id, feed) in _feeds.ToArray())
            Configure(id, feed);
        Changed?.Invoke();
    }

    private void Configure(string id, CameraFeed feed)
    {
        var selected = id == Wall.SelectedId;
        var alone = Wall.Layout == 1 || (Wall.Expanded && selected);
        feed.SetQuality(alone || _highQuality.Contains(id) ? VideoQuality.High : VideoQuality.Standard);
        feed.SetMuted(!(SoundOn && selected));
        feed.SetDrawing(!_minimized && (!Wall.Expanded || selected));
    }

    private void OpenFeed(CameraFeed feed)
    {
        if (Online && !_suspended && Recordings is null)
            feed.Open();
    }

    private void OnLink(int connection, ServerLink link)
    {
        if (connection != _connection)
            return;
        _log?.Write($"Servidor de vídeo: {link}.");
        if (link == ServerLink.Replaced)
        {
            _online?.TrySetCanceled();
            Disconnect();
            SessionReplaced?.Invoke();
            return;
        }

        var wasOnline = Online;
        Online = link == ServerLink.Online;
        if (Online)
        {
            _online?.TrySetResult();
            if (!wasOnline)
                foreach (var feed in _feeds.Values.Where(feed => feed.State is FeedState.Idle or FeedState.Offline).ToArray())
                    OpenFeed(feed);
        }
        Changed?.Invoke();
    }

    private void OnFeedChanged(CameraFeed feed)
    {
        if (feed.State is FeedState.Connecting or FeedState.Live or FeedState.Offline)
            _lastStates[feed.Device.DeviceId] = feed.State;
        if (feed.State == FeedState.Live)
            _answered.Add(feed.Device.DeviceId);
        // Quem já respondeu fica na grade: uma queda depois disso oferece "Tentar de novo".
        if (_firstAccess && feed.State == FeedState.Offline && !_answered.Contains(feed.Device.DeviceId))
            // Fora desta chamada, para não mudar a grade no meio de um aviso.
            _post(() => ReplaceCandidate(feed));
        Changed?.Invoke();
    }

    private void ReplaceCandidate(CameraFeed feed)
    {
        var slot = Wall.IndexOf(feed.Device.DeviceId);
        if (!_firstAccess || slot < 0 || feed.State != FeedState.Offline)
            return;
        if (_candidates.TryDequeue(out var next))
        {
            var selected = Wall.Selected;
            Wall.Place(next, slot);
            Wall.Select(selected);
        }
        else if (Wall.Slots.Count(id => id is not null) > 1)
        {
            Wall.Close(slot);
        }
        Sync();
    }

    /// <summary>A partir da primeira escolha da pessoa, a grade não muda mais sozinha.</summary>
    private void EndFirstAccess()
    {
        _firstAccess = false;
        _candidates.Clear();
    }

    private void OnCommandFailed(CameraFeed feed, string message) =>
        Notice?.Invoke($"{feed.Device.Name}: {message}");

    private void Release(CameraFeed feed)
    {
        feed.Changed -= OnFeedChanged;
        feed.CommandFailed -= OnCommandFailed;
        if (_lastStates.GetValueOrDefault(feed.Device.DeviceId) != FeedState.Offline)
            _lastStates.Remove(feed.Device.DeviceId);
        feed.Dispose();
    }

    private void ReleaseFeeds()
    {
        foreach (var feed in _feeds.Values)
            Release(feed);
        _feeds.Clear();
    }
}
