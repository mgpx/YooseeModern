using System.Diagnostics;
using YooseeModern.Core;

namespace YooseeModern.Video;

public enum FeedState
{
    Idle,
    Connecting,
    Live,
    Offline,
    Closed
}

/// <summary>
/// Uma câmera aberta em um quadro. Deve ser usada na thread da interface; <paramref name="post"/>
/// leva os avisos do SDK para ela.
/// </summary>
public sealed class CameraFeed : IVideoSource, IDisposable
{
    // Estados do player informados pelo SDK.
    private const int StatusPlaying = 5;
    private const int StatusStopped = 7;
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(15);

    private readonly IVideoBackend _backend;
    private readonly VideoWorker _worker;
    private readonly Action<Action> _post;
    private readonly DiagnosticLog? _log;
    private readonly ulong _deviceId;
    // Só é lido e alterado na thread de vídeo.
    private IVideoStream? _stream;
    private int _attempt;
    private bool _drawing = true;
    private VideoQuality _sentQuality;
    private bool _sentMuted;
    private long _lastFrame;

    public CameraFeed(YooseeDevice device, IVideoBackend backend, VideoWorker worker, Action<Action> post,
        DiagnosticLog? log = null)
    {
        if (!ulong.TryParse(device.DeviceId, out _deviceId))
            throw new InvalidOperationException($"O identificador da câmera {device.Name} não pode ser usado para vídeo.");
        Device = device;
        _backend = backend;
        _worker = worker;
        _post = post;
        _log = log;
        Frames = backend.CreateFrames(OnFrame);
    }

    public YooseeDevice Device { get; }
    public IVideoFrames Frames { get; }
    public FeedState State { get; private set; } = FeedState.Idle;
    public VideoQuality Quality { get; private set; } = VideoQuality.Standard;
    public bool Muted { get; private set; } = true;
    public bool FramesUsable => State != FeedState.Closed;
    public bool ShowsImages => State is not (FeedState.Closed or FeedState.Idle);
    public bool CanControl => State == FeedState.Live;

    public event Action<CameraFeed>? Changed;
    public event Action<CameraFeed, string>? CommandFailed;
    /// <summary>Chamado na thread de vídeo do SDK.</summary>
    public event Action? FrameReady;

    public void Open()
    {
        if (State == FeedState.Closed)
            return;
        var attempt = ++_attempt;
        var quality = _sentQuality = Quality;
        _sentMuted = true;
        SetState(FeedState.Connecting);
        _worker.Post(() =>
        {
            ReleaseStream();
            _stream = _backend.CreateStream(Frames,
                status => _post(() => OnStatus(attempt, status)),
                error => _post(() => Fail(attempt, $"erro {error}")));
            _stream.Start(_deviceId, quality);
        }, exception => _post(() => Fail(attempt, exception.Message)));
    }

    /// <summary>Encerra a transmissão, mas mantém o quadro para reabrir depois.</summary>
    public void Suspend()
    {
        if (State is FeedState.Closed or FeedState.Idle)
            return;
        _attempt++;
        SetState(FeedState.Idle);
        _worker.Post(ReleaseStream);
    }

    public void SetQuality(VideoQuality quality)
    {
        if (Quality == quality)
            return;
        Quality = quality;
        SendPreferences();
        Changed?.Invoke(this);
    }

    public void SetMuted(bool muted)
    {
        if (Muted == muted)
            return;
        Muted = muted;
        SendPreferences();
        Changed?.Invoke(this);
    }

    public void Move(int direction) => Command(stream => stream.Move(direction));

    /// <summary>Sem desenho, a transmissão continua, mas as imagens não são convertidas.</summary>
    public void SetDrawing(bool drawing)
    {
        if (_drawing == drawing || State == FeedState.Closed)
            return;
        _drawing = drawing;
        Volatile.Write(ref _lastFrame, Stopwatch.GetTimestamp());
        Frames.SetPaused(!drawing);
    }

    /// <summary>Uma câmera sem energia pode parar de enviar imagens sem o SDK avisar.</summary>
    public void CheckStall()
    {
        if (State == FeedState.Live && _drawing && Stopwatch.GetElapsedTime(Volatile.Read(ref _lastFrame)) > StallLimit)
            Fail(_attempt, "sem imagens novas");
    }

    public void Dispose()
    {
        if (State == FeedState.Closed)
            return;
        _attempt++;
        SetState(FeedState.Closed);
        _worker.Post(() =>
        {
            ReleaseStream();
            Frames.Dispose();
        });
    }

    /// <summary>Envia o que mudou desde a abertura; antes de estar ao vivo, o SDK ignoraria.</summary>
    private void SendPreferences()
    {
        if (State != FeedState.Live)
            return;
        if (_sentQuality != Quality)
        {
            var quality = _sentQuality = Quality;
            Command(stream => stream.SetQuality(quality));
        }
        if (_sentMuted != Muted)
        {
            var muted = _sentMuted = Muted;
            Command(stream => stream.SetMuted(muted));
        }
    }

    private void Command(Action<IVideoStream> command)
    {
        if (State != FeedState.Live)
            return;
        _worker.Post(() =>
        {
            if (_stream is not null)
                command(_stream);
        }, exception => _post(() =>
        {
            _log?.WriteException("Comando de vídeo", exception);
            CommandFailed?.Invoke(this, exception.Message);
        }));
    }

    private void ReleaseStream()
    {
        var stream = _stream;
        _stream = null;
        if (stream is null)
            return;
        _worker.CurrentStep = $"fechar {Device.Name}";
        stream.Dispose();
    }

    private void OnFrame()
    {
        Volatile.Write(ref _lastFrame, Stopwatch.GetTimestamp());
        FrameReady?.Invoke();
    }

    private void OnStatus(int attempt, int status)
    {
        if (attempt != _attempt)
            return;
        _log?.Write($"Vídeo de {Device.Name}: estado {status}.");
        if (status == StatusPlaying)
        {
            Volatile.Write(ref _lastFrame, Stopwatch.GetTimestamp());
            SetState(FeedState.Live);
            SendPreferences();
        }
        else if (status == StatusStopped)
        {
            Fail(attempt, "transmissão encerrada");
        }
    }

    private void Fail(int attempt, string reason)
    {
        if (attempt != _attempt)
            return;
        _attempt++;
        _log?.Write($"Vídeo de {Device.Name}: {reason}.");
        SetState(FeedState.Offline);
        _worker.Post(ReleaseStream);
    }

    private void SetState(FeedState state)
    {
        State = state;
        Changed?.Invoke(this);
    }
}
