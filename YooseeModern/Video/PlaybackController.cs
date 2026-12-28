using YooseeModern.Core;

namespace YooseeModern.Video;

public enum LoadState
{
    Loading,
    Ready,
    Failed
}

public enum PlaybackState
{
    Idle,
    Loading,
    Playing,
    Paused,
    Ended,
    Failed,
    Closed
}

/// <summary>Movimento do dia, vindo do servidor ou de um arquivo gravado por alarme.</summary>
/// <param name="Recorded">Falso se o cartão não tem gravação desse momento.</param>
public sealed record Motion(long Start, long End, int Type, string? Photo, bool Recorded);

public enum MotionState
{
    Loading,
    Ready,
    Failed,
    /// <summary>O dia é mais antigo do que o servidor guarda.</summary>
    Expired
}

/// <summary>Trecho contínuo, formado por gravações seguidas do mesmo tipo.</summary>
public sealed record RecordingSpan(long Start, long End, string Type);

/// <summary>
/// Gravações do cartão de uma câmera: dias, trechos e reprodução. Tempos em milissegundos desde 1970.
/// Deve ser usado na thread da interface.
/// </summary>
public sealed class PlaybackController : IVideoSource, IDisposable
{
    public static readonly float[] Speeds = [1, 4];

    // Estados do player informados pelo SDK.
    private const int StatusPlaying = 5;
    private const int StatusPaused = 6;
    private const int StatusStopped = 7;
    private const int DaysBack = 180;
    private const string AlarmType = "alarm";
    /// <summary>Quanto antes do movimento a reprodução começa.</summary>
    private const long Lead = 3000;
    // O alarme e o arquivo que ele gerou não começam no mesmo instante.
    private const long AlarmSlack = 15_000;
    private const long JoinGap = 2000;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(15);
    // Em 4x a câmera manda um quadro por segundo e às vezes congela depois do comando.
    private static readonly TimeSpan FastStallLimit = TimeSpan.FromSeconds(4);
    private const int FastRetries = 2;

    private readonly IVideoBackend _backend;
    private readonly VideoWorker _worker;
    private readonly RecordingQueries _queries;
    private readonly MotionEvents _motions;
    private readonly long _accessId;
    private readonly Action<Action> _post;
    private readonly DiagnosticLog? _log;
    private readonly TimeProvider _time;
    private readonly ulong _deviceId;
    // Só é lido e alterado na thread de vídeo.
    private IPlaybackStream? _stream;
    private int _attempt;
    private long _target;
    private long _played;
    private long _lastFrame;
    private float _sentSpeed;
    private bool _sentMuted;
    private bool _started;
    private int _fastFailures;
    private IReadOnlyList<MotionEvent> _events = [];
    private Motion? _lastMotion;

    public PlaybackController(YooseeDevice device, IVideoBackend backend, VideoWorker worker, RecordingQueries queries,
        MotionEvents motions, long accessId, Action<Action> post, DiagnosticLog? log = null, TimeProvider? time = null)
    {
        if (!ulong.TryParse(device.DeviceId, out _deviceId))
            throw new InvalidOperationException($"O identificador da câmera {device.Name} não pode ser usado para gravações.");
        Device = device;
        _backend = backend;
        _worker = worker;
        _queries = queries;
        _motions = motions;
        _accessId = accessId;
        _post = post;
        _log = log;
        _time = time ?? TimeProvider.System;
        Day = Today;
        Frames = backend.CreateFrames(OnFrame);
    }

    public YooseeDevice Device { get; }
    public IVideoFrames Frames { get; }
    public DateOnly Day { get; private set; }
    public DateOnly Today => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
    public IReadOnlySet<DateOnly> Days { get; private set; } = new HashSet<DateOnly>();
    public LoadState DaysState { get; private set; } = LoadState.Loading;
    public IReadOnlyList<Recording> Recordings { get; private set; } = [];
    public IReadOnlyList<RecordingSpan> Spans { get; private set; } = [];
    public LoadState RecordingsState { get; private set; } = LoadState.Loading;
    public IReadOnlyList<Motion> Motions { get; private set; } = [];
    public MotionState MotionState { get; private set; } = MotionState.Loading;
    /// <summary>Movimento escolhido que não está no cartão, ou nulo.</summary>
    public Motion? Unrecorded { get; private set; }
    public PlaybackState State { get; private set; } = PlaybackState.Idle;
    public float Speed { get; private set; } = 1;
    public bool Muted { get; private set; } = true;

    /// <summary>Instante da imagem na tela, ou nulo se nada foi aberto.</summary>
    public long? Position => State == PlaybackState.Idle || _target == 0 ? null
        : State == PlaybackState.Loading ? _target
        : Volatile.Read(ref _played) is var played and > 0 ? played : _target;

    public bool FramesUsable => State != PlaybackState.Closed;
    public bool ShowsImages => State is not (PlaybackState.Closed or PlaybackState.Idle);

    public event Action? Changed;
    public event Action? FrameReady;

    public (long Start, long End) DayRange(DateOnly day) => (Midnight(day), Midnight(day.AddDays(1)));

    /// <summary>Busca os dias gravados e abre o mais recente.</summary>
    public void Load()
    {
        DaysState = RecordingsState = LoadState.Loading;
        Changed?.Invoke();
        _queries.AskDays(_deviceId, Midnight(Today.AddDays(-DaysBack)), Midnight(Today.AddDays(1)), days =>
        {
            if (State == PlaybackState.Closed)
                return;
            _log?.Write($"Gravações de {Device.Name}: {(days is null ? "sem resposta" : days.Count + " dias")}.");
            DaysState = days is null ? LoadState.Failed : LoadState.Ready;
            Days = (days ?? []).ToHashSet();
            if (days is null)
            {
                RecordingsState = LoadState.Failed;
                Changed?.Invoke();
                return;
            }
            SelectDay(days.Count == 0 || days[^1] > Today ? Today : days[^1]);
        });
    }

    public void SelectDay(DateOnly day)
    {
        if (State == PlaybackState.Closed)
            return;
        Stop();
        Day = day;
        Recordings = [];
        Spans = [];
        _events = [];
        Motions = [];
        _lastMotion = Unrecorded = null;
        MotionState = day < Today.AddDays(-MotionEvents.DaysKept) ? MotionState.Expired : MotionState.Loading;
        RecordingsState = LoadState.Loading;
        Changed?.Invoke();
        var (from, to) = DayRange(day);
        _queries.AskRecordings(_deviceId, from, to, recordings =>
        {
            if (State == PlaybackState.Closed)
                return;
            _log?.Write($"Gravações de {Device.Name}: {(recordings is null ? "sem resposta" : recordings.Count + " arquivos")}.");
            RecordingsState = recordings is null ? LoadState.Failed : LoadState.Ready;
            Recordings = recordings ?? [];
            Spans = Join(Recordings);
            Motions = FindMotions(_events, Recordings);
            Changed?.Invoke();
        });
        if (MotionState == MotionState.Expired)
        {
            _motions.Forget();
            return;
        }
        _motions.Ask(_deviceId, _accessId, from, to, events =>
        {
            if (State == PlaybackState.Closed)
                return;
            _log?.Write($"Movimentos de {Device.Name}: {(events is null ? "sem resposta" : events.Count.ToString())}.");
            MotionState = events is null ? MotionState.Failed : MotionState.Ready;
            _events = events ?? [];
            Motions = FindMotions(_events, Recordings);
            Changed?.Invoke();
        });
    }

    /// <summary>Toca um movimento, começando pouco antes; sem gravação dele, só o mostra.</summary>
    public void PlayMotion(Motion motion)
    {
        if (State == PlaybackState.Closed)
            return;
        if (motion.Recorded)
        {
            // A câmera volta ao quadro completo anterior, que à noite pode estar 20 segundos antes.
            // Um arquivo que começa logo antes do movimento evita essa espera.
            var file = Recordings.LastOrDefault(item => item.Start >= motion.Start - Lead && item.Start <= motion.Start);
            PlayFrom(file?.Start ?? motion.Start - Lead);
        }
        else
        {
            Stop();
            Unrecorded = motion;
            Changed?.Invoke();
        }
        _lastMotion = motion;
    }

    public Motion? NextMotion => Reference is { } time ? Motions.FirstOrDefault(item => item.Start > time) : Motions.FirstOrDefault();
    public Motion? PreviousMotion => Reference is { } time ? Motions.LastOrDefault(item => item.Start < time) : Motions.LastOrDefault();

    /// <summary>Ponto de partida para o movimento anterior e o próximo.</summary>
    private long? Reference => Unrecorded?.Start
        // Até passar do movimento escolhido vale o horário dele, porque o vídeo começa antes.
        ?? (_lastMotion is { } last && Position < last.Start + 5000 ? last.Start : Position);

    /// <summary>Movimento escolhido ou que está passando no vídeo.</summary>
    public Motion? CurrentMotion => Unrecorded ?? (_lastMotion is { } last && Position < last.End ? last
        : Motions.LastOrDefault(item => item.Start <= Position && Position < item.End));

    /// <summary>Repete a consulta que falhou.</summary>
    public void Reload()
    {
        if (DaysState == LoadState.Failed)
            Load();
        else
            SelectDay(Day);
    }

    /// <summary>Toca a partir de um instante; se não há gravação nele, vai para a próxima.</summary>
    public void PlayFrom(long position)
    {
        if (State == PlaybackState.Closed)
            return;
        var recording = Recordings.FirstOrDefault(item => item.End > position);
        if (recording is null)
            return;
        _target = Math.Max(position, recording.Start);
        _fastFailures = 0;
        _lastMotion = Unrecorded = null;
        // Com o vídeo andando, o SDK salta sem reconectar.
        if (State == PlaybackState.Playing)
            Seek(recording.Start, _target);
        else
            Open(recording.Start, _target);
    }

    public void Skip(long milliseconds)
    {
        if (Position is not { } position)
            return;
        var wanted = position + milliseconds;
        // Para trás, um intervalo sem gravação levaria de volta ao mesmo lugar.
        if (milliseconds < 0 && !Recordings.Any(item => item.Start <= wanted && item.End > wanted))
        {
            var previous = Recordings.LastOrDefault(item => item.End <= wanted);
            wanted = previous is null ? Recordings.FirstOrDefault()?.Start ?? wanted
                : Math.Max(previous.Start, previous.End + milliseconds);
        }
        PlayFrom(wanted);
    }

    public void TogglePause()
    {
        if (State == PlaybackState.Playing)
            Pause();
        else if (State == PlaybackState.Paused)
            Command(stream => stream.Resume());
        else if (State is PlaybackState.Ended or PlaybackState.Failed && Position is { } position)
            PlayFrom(State == PlaybackState.Ended ? Recordings.FirstOrDefault()?.Start ?? position : position);
        else if (State == PlaybackState.Idle && Recordings.Count > 0)
            PlayFrom(Unrecorded?.Start ?? Recordings[0].Start);
    }

    public void Pause()
    {
        if (State == PlaybackState.Playing)
            Command(stream => stream.Pause());
        else if (State == PlaybackState.Loading)
            Stop();
    }

    public void SetSpeed(float speed)
    {
        if (Speed == speed || !Speeds.Contains(speed))
            return;
        Speed = speed;
        _fastFailures = 0;
        SendPreferences();
        Changed?.Invoke();
    }

    public void SetMuted(bool muted)
    {
        if (Muted == muted)
            return;
        Muted = muted;
        SendPreferences();
        Changed?.Invoke();
    }

    /// <summary>Verificação periódica: ao acabar a última gravação, as imagens param sem aviso.</summary>
    public void Tick()
    {
        var fast = _sentSpeed > 1;
        if (State is not (PlaybackState.Playing or PlaybackState.Loading) ||
            _time.GetElapsedTime(Volatile.Read(ref _lastFrame)) <= (fast ? FastStallLimit : StallLimit))
            return;
        if (State == PlaybackState.Playing && Recordings.Count > 0 && Position >= Recordings[^1].End - 5000)
            Finish(PlaybackState.Ended, "fim das gravações");
        else if (fast && Position is { } position && Recordings.FirstOrDefault(item => item.End > position) is { } recording)
        {
            _log?.Write($"Gravação de {Device.Name}: avanço rápido congelou.");
            if (++_fastFailures > FastRetries)
                Speed = 1;
            _target = Math.Max(position, recording.Start);
            Open(recording.Start, _target);
        }
        else
            Finish(PlaybackState.Failed, "sem imagens novas");
    }

    public void Dispose()
    {
        if (State == PlaybackState.Closed)
            return;
        _attempt++;
        _queries.Forget();
        _motions.Forget();
        State = PlaybackState.Closed;
        _worker.Post(() =>
        {
            ReleaseStream();
            Frames.Dispose();
        });
        Changed?.Invoke();
    }

    public static IReadOnlyList<RecordingSpan> Join(IReadOnlyList<Recording> recordings)
    {
        var spans = new List<RecordingSpan>();
        foreach (var item in recordings)
        {
            if (spans.Count > 0 && spans[^1] is var last && last.Type == item.Type && item.Start - last.End <= JoinGap)
                spans[^1] = last with { End = Math.Max(last.End, item.End) };
            else
                spans.Add(new RecordingSpan(item.Start, item.End, item.Type));
        }
        return spans;
    }

    /// <summary>Junta os alarmes do servidor com os arquivos de alarme que ele não listou.</summary>
    public static IReadOnlyList<Motion> FindMotions(IReadOnlyList<MotionEvent> events, IReadOnlyList<Recording> recordings)
    {
        var motions = events.Select(item => new Motion(item.Start, item.End, item.Type, item.Photo,
            recordings.Any(file => file.End > item.Start && file.Start <= item.End)));
        var files = Join(recordings.Where(item => item.Type == AlarmType).ToArray())
            .Where(span => !events.Any(item => item.End >= span.Start - AlarmSlack && item.Start <= span.End + AlarmSlack))
            .Select(span => new Motion(span.Start, span.End, 0, null, true));
        return motions.Concat(files).OrderBy(item => item.Start).ToArray();
    }

    private static long Midnight(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        // Em fusos com horário de verão, a meia-noite pode não existir.
        while (TimeZoneInfo.Local.IsInvalidTime(local))
            local = local.AddMinutes(30);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUnixTimeMilliseconds();
    }

    private void Open(long fileStart, long position)
    {
        var attempt = ++_attempt;
        _sentSpeed = 1;
        _sentMuted = true;
        _started = false;
        MarkAlive();
        SetState(PlaybackState.Loading);
        _worker.Post(() =>
        {
            ReleaseStream();
            _worker.CurrentStep = $"abrir gravação de {Device.Name}";
            _stream = _backend.CreatePlayback(Frames,
                status => _post(() => OnStatus(attempt, status)),
                error => _post(() => OnFailed(attempt, $"erro {error}")),
                time => Volatile.Write(ref _played, time),
                () => _post(() => OnEnded(attempt)));
            _stream.Start(_deviceId, fileStart, position);
        }, exception => _post(() => OnFailed(attempt, exception.Message)));
    }

    private void Seek(long fileStart, long position)
    {
        MarkAlive();
        SetState(PlaybackState.Loading);
        Command(stream => stream.Seek(fileStart, position));
    }

    private void Stop()
    {
        if (State is PlaybackState.Closed or PlaybackState.Idle)
            return;
        _attempt++;
        _target = 0;
        _worker.Post(ReleaseStream);
        SetState(PlaybackState.Idle);
    }

    private void SendPreferences()
    {
        if (!_started || State != PlaybackState.Playing)
            return;
        if (_sentMuted != Muted)
        {
            var muted = _sentMuted = Muted;
            Command(stream => stream.SetMuted(muted));
        }
        if (_sentSpeed != Speed && Position is { } position)
        {
            var recording = Recordings.FirstOrDefault(item => item.End > position);
            if (recording is null)
                return;
            _target = Math.Max(position, recording.Start);
            // Todo vídeo começa em 1x: reabrir é mais seguro do que pedir a volta à câmera.
            if (Speed == 1)
            {
                Open(recording.Start, _target);
                return;
            }
            var speed = _sentSpeed = Speed;
            Command(stream => stream.SetSpeed(speed));
            // A velocidade só vale depois de um salto, enviado logo em seguida.
            Seek(recording.Start, _target);
        }
    }

    private void Command(Action<IPlaybackStream> command)
    {
        var attempt = _attempt;
        _worker.Post(() =>
        {
            if (_stream is not null)
                command(_stream);
        }, exception => _post(() => OnFailed(attempt, exception.Message)));
    }

    private void ReleaseStream()
    {
        var stream = _stream;
        _stream = null;
        if (stream is null)
            return;
        _worker.CurrentStep = $"fechar gravação de {Device.Name}";
        stream.Dispose();
    }

    private void OnFrame()
    {
        MarkAlive();
        FrameReady?.Invoke();
    }

    private void MarkAlive() => Volatile.Write(ref _lastFrame, _time.GetTimestamp());

    private void OnStatus(int attempt, int status)
    {
        if (attempt != _attempt)
            return;
        _log?.Write($"Gravação de {Device.Name}: estado {status}.");
        if (status == StatusPlaying)
        {
            MarkAlive();
            _started = true;
            Volatile.Write(ref _played, _target);
            SetState(PlaybackState.Playing);
            SendPreferences();
        }
        else if (status == StatusPaused)
        {
            _target = Position ?? _target;
            SetState(PlaybackState.Paused);
        }
        else if (status == StatusStopped)
        {
            OnFailed(attempt, "transmissão encerrada");
        }
    }

    private void OnEnded(int attempt)
    {
        if (attempt == _attempt)
            Finish(PlaybackState.Ended, "fim das gravações");
    }

    private void OnFailed(int attempt, string reason)
    {
        if (attempt == _attempt)
            Finish(PlaybackState.Failed, reason);
    }

    private void Finish(PlaybackState state, string reason)
    {
        _target = Position ?? _target;
        _attempt++;
        _log?.Write($"Gravação de {Device.Name}: {reason}.");
        _worker.Post(ReleaseStream);
        SetState(state);
    }

    private void SetState(PlaybackState state)
    {
        State = state;
        Changed?.Invoke();
    }
}
