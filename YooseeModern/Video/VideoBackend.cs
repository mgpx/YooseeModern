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

public interface IVideoBackend
{
    void Connect(long accessId, string accessToken, Action<ServerLink> linkChanged);
    void Disconnect();
    IVideoFrames CreateFrames(Action frameReady);
    IVideoStream CreateStream(IVideoFrames frames, Action<int> statusChanged, Action<int> failed);
}
