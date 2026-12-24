using System.Runtime.InteropServices;
using YooseeModern.Core;

namespace YooseeModern.Video;

/// <summary>
/// Câmeras fictícias para ver a interface sem conta nem rede (<c>YooseeModern.exe --demo</c>).
/// As imagens passam pela mesma conversão das câmeras reais.
/// </summary>
public sealed class DemoVideoBackend : IVideoBackend
{
    private const ulong OfflineId = 6;

    public static YooseeSession Session { get; } = new("1", "demo", null, null, null);

    public static IReadOnlyList<YooseeDevice> Devices { get; } =
        new[] { "Garagem", "Portão", "Quintal", "Corredor", "Varanda", "Depósito", "Entrada", "Piscina", "Cozinha" }
            .Select((name, index) => new YooseeDevice((index + 1).ToString(), name, null, null, null)).ToArray();

    private readonly NativeVideoBackend _native = new();

    public void Connect(long accessId, string accessToken, Action<ServerLink> linkChanged) => linkChanged(ServerLink.Online);
    public void Disconnect() { }
    public IVideoFrames CreateFrames(Action frameReady) => _native.CreateFrames(frameReady);

    public IVideoStream CreateStream(IVideoFrames frames, Action<int> statusChanged, Action<int> failed) =>
        new Stream((NativeVideoBackend.Frames)frames, statusChanged, failed);

    private sealed class Stream(NativeVideoBackend.Frames frames, Action<int> statusChanged, Action<int> failed) : IVideoStream
    {
        private readonly object _lock = new();
        private Timer? _timer;
        private Scene? _scene;
        private ulong _id;
        private int _tick;

        public void Start(ulong deviceId, VideoQuality quality)
        {
            _id = deviceId;
            if (deviceId == OfflineId)
            {
                _timer = new Timer(_ => failed(-1), null, 1500, Timeout.Infinite);
                return;
            }
            SetQuality(quality);
            statusChanged(5);
            _timer = new Timer(_ => Draw(), null, 0, 66);
        }

        public void SetQuality(VideoQuality quality)
        {
            lock (_lock)
                _scene = quality == VideoQuality.High ? new Scene((int)_id, 1920, 1080) : new Scene((int)_id, 640, 360);
        }

        public void SetMuted(bool muted) { }
        public void Move(int direction) { }

        private void Draw()
        {
            if (!Monitor.TryEnter(_lock))
                return;
            try
            {
                _scene?.Draw(frames, _tick++);
            }
            finally
            {
                Monitor.Exit(_lock);
            }
        }

        public void Dispose()
        {
            _timer?.Dispose();
            lock (_lock)
                _scene = null;
        }
    }

    /// <summary>Cena desenhada uma vez, com uma pessoa passando.</summary>
    private sealed class Scene
    {
        private readonly int _width, _height;
        private readonly byte[] _y, _u, _v;

        public Scene(int id, int width, int height)
        {
            (_width, _height) = (width, height);
            _y = new byte[width * height];
            _u = new byte[width * height / 4];
            _v = new byte[width * height / 4];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var (luma, blue, red) = Paint(id, (double)x / width, (double)y / height);
                    var noise = (x * 7919 + y * 104729) % 7 - 3;
                    _y[y * width + x] = (byte)Math.Clamp(luma + noise, 16, 235);
                    if (x % 2 == 0 && y % 2 == 0)
                    {
                        _u[y / 2 * (width / 2) + x / 2] = (byte)blue;
                        _v[y / 2 * (width / 2) + x / 2] = (byte)red;
                    }
                }
        }

        public void Draw(NativeVideoBackend.Frames frames, int tick)
        {
            var left = (int)((tick % 240) / 240.0 * _width);
            var width = Math.Min(_width / 28, _width - left);
            var (top, height) = ((int)(_height * 0.58), (int)(_height * 0.26));
            var saved = new byte[width * height];
            for (var y = 0; y < height; y++)
            {
                var line = _y.AsSpan((top + y) * _width + left, width);
                line.CopyTo(saved.AsSpan(y * width));
                line.Fill(y < height / 5 ? (byte)150 : (byte)48);
            }
            Send(frames);
            for (var y = 0; y < height; y++)
                saved.AsSpan(y * width, width).CopyTo(_y.AsSpan((top + y) * _width + left));

            void Send(NativeVideoBackend.Frames target)
            {
                GCHandle a = GCHandle.Alloc(_y, GCHandleType.Pinned), b = GCHandle.Alloc(_u, GCHandleType.Pinned), c = GCHandle.Alloc(_v, GCHandleType.Pinned);
                try
                {
                    target.Push(a.AddrOfPinnedObject(), b.AddrOfPinnedObject(), c.AddrOfPinnedObject(), _width, _height);
                }
                finally
                {
                    a.Free();
                    b.Free();
                    c.Free();
                }
            }
        }

        /// <summary>Luz e cor de um ponto; metade das cenas é cinza, como na visão noturna.</summary>
        private static (int Luma, int Blue, int Red) Paint(int id, double x, double y)
        {
            var night = id % 2 == 1;
            var glow = 60 * Math.Exp(-((x - 0.5) * (x - 0.5) * 5 + (y - 0.45) * (y - 0.45) * 7));
            (int, int, int) Tone(double luma, int blue = 0, int red = 0) =>
                night ? ((int)(luma * 0.75 + glow), 128, 128) : ((int)(luma + glow * 0.4), 128 + blue, 128 + red);
            switch (id % 4)
            {
                case 1: // Portão de garagem com carro
                    if (y > 0.5 && x is > 0.3 and < 0.72 && y < 0.8 && (y > 0.62 || x is > 0.38 and < 0.64)) return Tone(y is > 0.53 and < 0.61 ? 60 : 125);
                    if (x is > 0.18 and < 0.82 && y is > 0.2 and < 0.72) return Tone((int)(y * 26) % 2 == 0 ? 105 : 92);
                    return Tone(y > 0.72 ? 70 : 45);
                case 2: // Grade e rua
                    if (y > 0.3 && (int)(x * 34) % 3 == 0) return Tone(40, 4, -2);
                    if (y > 0.68) return Tone(112, -4, 3);
                    return y > 0.42 ? Tone(88, -16, -12) : Tone(178, 18, -12);
                case 3: // Árvores e gramado
                    var crown = Math.Min((x - 0.2) * (x - 0.2) * 3 + (y - 0.35) * (y - 0.35), (x - 0.78) * (x - 0.78) * 4 + (y - 0.3) * (y - 0.3));
                    if (crown < 0.05) return Tone(62);
                    return Tone(y > 0.62 ? 82 : 38);
                default: // Corredor em perspectiva
                    var depth = Math.Max(Math.Abs(x - 0.5), Math.Abs(y - 0.45) * 0.9);
                    if (depth < 0.1) return Tone(190, -10, 8);
                    if (y - 0.45 > Math.Abs(x - 0.5) / 0.9) return Tone(95 + depth * 60, -14, 14);
                    return Tone(120 + depth * 110, -6, 4);
            }
        }
    }
}
