using System.IO;
using System.Reflection;

namespace YooseeModern.Video;

/// <summary>
/// Acesso à VideoBridge.dll. A ponte é compilada à parte e só é carregada no primeiro uso,
/// por isso os métodos são ligados por delegados em vez de uma referência direta.
/// </summary>
public sealed class NativeVideoBackend : IVideoBackend
{
    private static readonly Lazy<Assembly> Bridge = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "VideoBridge.dll");
        if (!File.Exists(path))
            throw new FileNotFoundException(
                "A VideoBridge.dll não foi encontrada ao lado do aplicativo. Compile com Build-YooseeModern.ps1.", path);
        return Assembly.LoadFrom(path);
    });

    private static Type BridgeType(string name) =>
        Bridge.Value.GetType("YooseeModern.VideoBridge." + name, throwOnError: true)!;

    private static T Bind<T>(Type type, object? target, string method) where T : Delegate =>
        (type.GetMethod(method) ?? throw new MissingMethodException(type.FullName, method)).CreateDelegate<T>(target);

    private static object Create(Type type, params object[] arguments)
    {
        try
        {
            return Activator.CreateInstance(type, arguments)!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    public void Connect(long accessId, string accessToken, Action<ServerLink> linkChanged) =>
        Bind<Action<long, string, Action<int>>>(BridgeType("VideoSession"), null, "Connect")(
            accessId, accessToken, state => linkChanged((ServerLink)state));

    public void Disconnect()
    {
        if (Bridge.IsValueCreated)
            Bind<Action>(BridgeType("VideoSession"), null, "Disconnect")();
    }

    public IVideoFrames CreateFrames(Action frameReady) => new Frames(frameReady);

    public IVideoStream CreateStream(IVideoFrames frames, Action<int> statusChanged, Action<int> failed) =>
        new Stream((Frames)frames, statusChanged, failed);

    internal sealed class Frames : IVideoFrames
    {
        private readonly Action<int, int> _setTargetSize;
        private readonly Action<bool> _setPaused;
        private readonly Func<long> _getFrameSize;
        private readonly Func<IntPtr, int, int, int, bool> _copyTo;

        public Frames(Action frameReady)
        {
            var type = BridgeType("VideoFrameBuffer");
            Instance = Create(type, frameReady);
            _setTargetSize = Bind<Action<int, int>>(type, Instance, "SetTargetSize");
            _setPaused = Bind<Action<bool>>(type, Instance, "SetPaused");
            _getFrameSize = Bind<Func<long>>(type, Instance, "GetFrameSize");
            _copyTo = Bind<Func<IntPtr, int, int, int, bool>>(type, Instance, "CopyTo");
            Push = Bind<Action<IntPtr, IntPtr, IntPtr, int, int>>(type, Instance, "Push");
        }

        public object Instance { get; }
        public Action<IntPtr, IntPtr, IntPtr, int, int> Push { get; }

        public (int Width, int Height) Size
        {
            get
            {
                var size = _getFrameSize();
                return ((int)(size >> 32), (int)(size & 0xFFFFFFFF));
            }
        }

        public void SetTargetSize(int width, int height) => _setTargetSize(width, height);
        public void SetPaused(bool paused) => _setPaused(paused);
        public bool CopyTo(IntPtr destination, int stride, int width, int height) => _copyTo(destination, stride, width, height);
        public void Dispose() => ((IDisposable)Instance).Dispose();
    }

    private sealed class Stream : IVideoStream
    {
        private readonly object _instance;
        private readonly Action<ulong, int> _start;
        private readonly Func<int, int> _setDefinition;
        private readonly Action<bool> _setMuted;
        private readonly Action<int> _move;

        public Stream(Frames frames, Action<int> statusChanged, Action<int> failed)
        {
            var type = BridgeType("VideoPlayer");
            _instance = Create(type, frames.Instance, statusChanged, failed);
            _start = Bind<Action<ulong, int>>(type, _instance, "Start");
            _setDefinition = Bind<Func<int, int>>(type, _instance, "SetDefinition");
            _setMuted = Bind<Action<bool>>(type, _instance, "SetMuted");
            _move = Bind<Action<int>>(type, _instance, "Move");
        }

        public void Start(ulong deviceId, VideoQuality quality) => _start(deviceId, (int)quality);

        public void SetQuality(VideoQuality quality)
        {
            var result = _setDefinition((int)quality);
            if (result < 0)
                throw new InvalidOperationException($"A câmera recusou a troca de qualidade. Código: {result}.");
        }

        public void SetMuted(bool muted) => _setMuted(muted);
        public void Move(int direction) => _move(direction);
        public void Dispose() => ((IDisposable)_instance).Dispose();
    }
}
