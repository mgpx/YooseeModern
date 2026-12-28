namespace YooseeModern.Video;

/// <summary>Qualidade pedida à câmera; os valores são os do SDK.</summary>
public enum VideoQuality
{
    Standard = 1,
    High = 2
}

public enum ServerLink
{
    Online = 1,
    Offline = 2,
    /// <summary>A sessão foi encerrada porque a conta entrou em outro lugar.</summary>
    Replaced = 3
}

/// <summary>Imagem mais recente de uma câmera, em BGRA. Pode ser usada em qualquer thread.</summary>
public interface IVideoFrames : IDisposable
{
    (int Width, int Height) Size { get; }
    void SetTargetSize(int width, int height);
    void SetPaused(bool paused);
    bool CopyTo(IntPtr destination, int stride, int width, int height);
}

/// <summary>Transmissão de uma câmera. As chamadas podem demorar: use a <see cref="VideoWorker"/>.</summary>
public interface IVideoStream : IDisposable
{
    void Start(ulong deviceId, VideoQuality quality);
    void SetQuality(VideoQuality quality);
    void SetMuted(bool muted);
    void Move(int direction);
}

/// <summary>De onde uma tela tira as imagens: câmera ao vivo ou gravação.</summary>
public interface IVideoSource
{
    IVideoFrames Frames { get; }
    /// <summary>Falso depois que as imagens foram descartadas.</summary>
    bool FramesUsable { get; }
    bool ShowsImages { get; }
    /// <summary>Chamado na thread de vídeo do SDK.</summary>
    event Action? FrameReady;
}

/// <summary>Um arquivo do cartão. Tempos em milissegundos desde 1970.</summary>
public sealed record Recording(long Start, long End, string Type);

/// <param name="DeviceId">Vazio quando o SDK desiste de esperar a câmera.</param>
public sealed record RecordingAnswer<T>(bool Failed, string DeviceId, IReadOnlyList<T> Items);

/// <summary>Reprodução do cartão; ao fim de um arquivo, o SDK segue para o próximo.</summary>
public interface IPlaybackStream : IDisposable
{
    void Start(ulong deviceId, long fileStart, long position);
    void Seek(long fileStart, long position);
    /// <summary>Só tem efeito depois do próximo <see cref="Seek"/>.</summary>
    void SetSpeed(float speed);
    void Pause();
    void Resume();
    void SetMuted(bool muted);
}

public interface IVideoBackend
{
    void Connect(long accessId, string accessToken, Action<ServerLink> linkChanged);
    void Disconnect();
    IVideoFrames CreateFrames(Action frameReady);
    IVideoStream CreateStream(IVideoFrames frames, Action<int> statusChanged, Action<int> failed);

    /// <summary>Define quem recebe as respostas das consultas; vale a última chamada.</summary>
    void ListenRecordings(Action<RecordingAnswer<long>> days, Action<RecordingAnswer<Recording>> recordings);
    /// <summary>Retorna falso se o pedido não foi enviado.</summary>
    bool RequestRecordingDays(ulong deviceId, long from, long to);
    bool RequestRecordings(ulong deviceId, long from, long to);
    /// <summary>Define quem recebe as respostas do servidor: número do pedido, falha e texto.</summary>
    void ListenService(Action<uint, bool, string> answered);
    /// <summary>Retorna o número do pedido, ou 0 se ele não foi enviado.</summary>
    uint SendService(string topic, string message);
    IPlaybackStream CreatePlayback(IVideoFrames frames, Action<int> statusChanged, Action<int> failed,
        Action<long> timeChanged, Action ended);
}
