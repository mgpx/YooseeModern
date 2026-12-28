using System.Globalization;
using System.Xml.Linq;
using YooseeModern.Core;
using YooseeModern.Video;

static partial class WallTests
{
    public static int Run()
    {
        var cases = new (string Name, Action Run)[]
        {
            ("Grade: abre no próximo quadro livre e seleciona", OpensInFreeSlot),
            ("Grade: aumenta quando está cheia e, no máximo, troca a selecionada", GrowsWhenFull),
            ("Grade: arrastar troca câmeras de lugar", SwapsPlaces),
            ("Grade: diminuir mantém a selecionada à vista e lembra as outras", ShrinkKeepsSelection),
            ("Grade: fechar passa a seleção para outra câmera", CloseMovesSelection),
            ("Grade: dados salvos inválidos são ignorados", IgnoresBadState),
            ("Comandos vão só para a câmera selecionada", CommandsReachSelected),
            ("Som toca só na câmera selecionada", SoundFollowsSelection),
            ("Qualidade alta só na câmera ampliada", QualityFollowsExpansion),
            ("Escolhas feitas enquanto conecta são enviadas ao ficar ao vivo", PreferencesWaitForLive),
            ("Câmera com falha não afeta as outras e pode ser reaberta", FailureIsIsolated),
            ("Primeiro acesso troca câmeras que não respondem", FirstAccessReplacesOffline),
            ("Primeiro acesso mantém na grade a câmera que caiu depois de abrir", FirstAccessKeepsDropped),
            ("Sessão encerrada fecha tudo e avisa uma vez", ReplacedSession),
            ("Volta do servidor reabre as câmeras", ReconnectReopens),
            ("Pausa desconecta e reabre sem desmontar a grade", SuspendAndResume),
            ("Minimizar para de desenhar e mantém conectado", MinimizeStopsDrawing),
            ("Preferências são salvas; arquivo danificado vira padrão", SettingsRoundTrip),
            ("Temas têm as mesmas cores e contraste legível", ThemesAreComplete),
        };
        var failures = 0;
        foreach (var (name, run) in cases.Concat(RecordingCases))
        {
            try { run(); Console.WriteLine("PASSOU: " + name); }
            catch (Exception error) { failures++; Console.WriteLine($"FALHOU: {name}: {error.GetType().Name}: {error.Message}"); }
        }
        return failures;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static string Text(CameraWall wall) =>
        $"{wall.Layout}:{string.Join(",", wall.Slots.Select(id => id ?? "-"))}:{wall.Selected}";

    private static void Same(string expected, string actual) => Check(expected == actual, $"esperado {expected}, obtido {actual}");

    private static void OpensInFreeSlot()
    {
        var wall = new CameraWall(4, ["1", null, "3"]);
        wall.Open("2");
        Same("4:1,2,3,-,-,-,-,-:1", Text(wall));
        wall.Open("3");
        Same("4:1,2,3,-,-,-,-,-:2", Text(wall));
    }

    private static void GrowsWhenFull()
    {
        var wall = new CameraWall(2, ["1", "2"]);
        wall.Open("3");
        Same("4:1,2,3,-,-,-,-,-:2", Text(wall));
        foreach (var id in new[] { "4", "5", "6", "7", "8" }) wall.Open(id);
        Same("8:1,2,3,4,5,6,7,8:7", Text(wall));
        wall.Select(2);
        wall.Open("9");
        Same("8:1,2,9,4,5,6,7,8:2", Text(wall));
    }

    private static void SwapsPlaces()
    {
        var wall = new CameraWall(4, ["1", "2"]);
        wall.Place("1", 1);
        Same("4:2,1,-,-,-,-,-,-:1", Text(wall));
        wall.Place("2", 3);
        Same("4:-,1,-,2,-,-,-,-:3", Text(wall));
        wall.Place("9", 1);
        Same("4:-,9,-,2,-,-,-,-:1", Text(wall));
        wall.Place("9", 6);
        Same("4:-,9,-,2,-,-,-,-:1", Text(wall));
    }

    private static void ShrinkKeepsSelection()
    {
        var wall = new CameraWall(4, ["1", null, "3", "4"], 3);
        wall.SetLayout(1);
        Same("1:4,1,3,-,-,-,-,-:0", Text(wall));
        wall.SetLayout(4);
        Same("4:4,1,3,-,-,-,-,-:0", Text(wall));
    }

    private static void CloseMovesSelection()
    {
        var wall = new CameraWall(4, ["1", "2"], 1);
        wall.SetExpanded(true);
        wall.Close(1);
        Check(!wall.Expanded, "continuou ampliada");
        Same("4:1,-,-,-,-,-,-,-:0", Text(wall));
        wall.Close(0);
        Same("4:-,-,-,-,-,-,-,-:-1", Text(wall));
        wall.SetExpanded(true);
        Check(!wall.Expanded, "ampliou sem câmera");
    }

    private static void IgnoresBadState()
    {
        Same("4:1,-,-,2,-,-,-,-:0", Text(new CameraWall(5, ["1", "1", "", "2"], 40)));
        Same("8:a,b,c,d,e,f,g,h:7", Text(new CameraWall(8, "a b c d e f g h i".Split(' '), 7)));
    }

    private static void CommandsReachSelected()
    {
        using var rig = new Rig("1", "2", "3");
        rig.Live("1", "2", "3");
        for (var slot = 0; slot < 3; slot++)
        {
            rig.Wall.Select(slot);
            rig.Wall.Move(slot);
        }
        rig.Wall.Place("1", 2);
        rig.Wall.Move(3);
        rig.Settle();
        Same("move0,move3", rig.Moves("1"));
        Same("move1", rig.Moves("2"));
        Same("move2", rig.Moves("3"));
        rig.Wall.Close(2);
        rig.Wall.CloseAll();
        rig.Wall.Move(0);
        rig.Settle();
        Same("move0,move3", rig.Moves("1"));
    }

    private static void SoundFollowsSelection()
    {
        using var rig = new Rig("1", "2");
        rig.Live("1", "2");
        rig.Wall.Select(0);
        rig.Settle();
        Check(rig.Stream("1").Muted && rig.Stream("2").Muted, "deveria começar sem som");
        rig.Wall.ToggleSound();
        rig.Settle();
        Check(!rig.Stream("1").Muted && rig.Stream("2").Muted, "som na câmera errada");
        rig.Wall.Select(1);
        rig.Settle();
        Check(rig.Stream("1").Muted && !rig.Stream("2").Muted, "som não acompanhou a seleção");
    }

    private static void QualityFollowsExpansion()
    {
        using var rig = new Rig("1", "2");
        rig.Live("1", "2");
        Check(rig.Stream("1").Quality == VideoQuality.Standard, "grade deveria usar SD");
        rig.Wall.Select(1);
        rig.Wall.SetExpanded(true);
        rig.Settle();
        Check(rig.Stream("2").Quality == VideoQuality.High && rig.Stream("1").Quality == VideoQuality.Standard, "qualidade errada ao ampliar");
        Check(rig.Frames("1").Paused && !rig.Frames("2").Paused, "a câmera escondida continuou sendo desenhada");
        rig.Wall.SetExpanded(false);
        rig.Settle();
        Check(rig.Stream("2").Quality == VideoQuality.Standard && !rig.Frames("1").Paused, "não voltou ao normal");
        rig.Wall.ToggleHighQuality();
        rig.Settle();
        Check(rig.Stream("2").Quality == VideoQuality.High, "HD escolhido não foi aplicado");
    }

    private static void PreferencesWaitForLive()
    {
        using var rig = new Rig("1");
        rig.Wall.ToggleSound();
        rig.Wall.SetExpanded(true);
        rig.Settle();
        Check(rig.Stream("1").Muted, "comando enviado antes da hora");
        rig.Live("1");
        Check(!rig.Stream("1").Muted && rig.Stream("1").Quality == VideoQuality.High, "preferências não foram enviadas");
    }

    private static void FailureIsIsolated()
    {
        using var rig = new Rig("1", "2");
        rig.Live("1", "2");
        var failed = rig.Stream("1");
        failed.Failed(-1);
        rig.Settle();
        Check(rig.Wall.FeedAt(0)!.State == FeedState.Offline && failed.Disposed, "falha não encerrou a transmissão");
        Check(rig.Wall.FeedAt(1)!.State == FeedState.Live, "falha afetou outra câmera");
        failed.Status(5);
        rig.Settle();
        Check(rig.Wall.FeedAt(0)!.State == FeedState.Offline, "aviso atrasado reviveu a câmera");
        rig.Wall.Retry(0);
        rig.Live("1");
        Check(rig.Wall.FeedAt(0)!.State == FeedState.Live && rig.Stream("1") != failed, "não reabriu");
    }

    private static void FirstAccessReplacesOffline()
    {
        using var rig = new Rig(firstAccess: true, "1", "2", "3", "4", "5", "6");
        Same("4:1,2,3,4,-,-,-,-:0", Text(rig.Wall.Wall));
        rig.Stream("2").Failed(-1);
        rig.Settle();
        Same("4:1,5,3,4,-,-,-,-:0", Text(rig.Wall.Wall));
        rig.Stream("5").Failed(-1);
        rig.Settle();
        rig.Stream("6").Failed(-1);
        rig.Settle();
        Same("4:1,-,3,4,-,-,-,-:0", Text(rig.Wall.Wall));
        Check(rig.Wall.LastState("2") == FeedState.Offline, "a lista deveria mostrar offline");
        rig.Wall.Open("2");
        rig.Settle();
        rig.Stream("2").Failed(-1);
        rig.Settle();
        Same("4:1,2,3,4,-,-,-,-:1", Text(rig.Wall.Wall));
    }

    private static void FirstAccessKeepsDropped()
    {
        using var rig = new Rig(firstAccess: true, "1", "2", "3", "4", "5");
        rig.Live("1", "2");
        rig.Stream("2").Failed(-1);
        rig.Settle();
        Same("4:1,2,3,4,-,-,-,-:0", Text(rig.Wall.Wall));
        Check(rig.Wall.FeedAt(1)!.State == FeedState.Offline, "deveria oferecer nova tentativa");
        rig.Wall.Retry(1);
        rig.Live("2");
        Check(rig.Wall.FeedAt(1)!.State == FeedState.Live, "não reabriu");
    }

    private static void ReplacedSession()
    {
        using var rig = new Rig("1", "2");
        rig.Live("1", "2");
        var count = 0;
        rig.Wall.SessionReplaced += () => count++;
        var stream = rig.Stream("1");
        rig.Backend.Link!(ServerLink.Replaced);
        rig.Backend.Link!(ServerLink.Replaced);
        rig.Settle();
        Check(count == 1 && stream.Disposed && !rig.Wall.Online, "sessão não foi encerrada corretamente");
        Same("4:1,2,-,-,-,-,-,-:0", Text(rig.Wall.Wall));
    }

    private static void ReconnectReopens()
    {
        using var rig = new Rig("1");
        rig.Live("1");
        var first = rig.Stream("1");
        rig.Backend.Link!(ServerLink.Offline);
        first.Failed(-1);
        rig.Settle();
        Check(rig.Wall.FeedAt(0)!.State == FeedState.Offline, "deveria estar offline");
        rig.Backend.Link!(ServerLink.Online);
        rig.Settle();
        Check(rig.Stream("1") != first && rig.Wall.FeedAt(0)!.State == FeedState.Connecting, "não reabriu sozinha");
    }

    private static void SuspendAndResume()
    {
        using var rig = new Rig("1", "2");
        rig.Live("1", "2");
        var first = rig.Stream("1");
        rig.Wall.SetSuspended(true);
        rig.Settle();
        Check(first.Disposed && rig.Wall.FeedAt(0)!.State == FeedState.Idle, "não pausou");
        Same("4:1,2,-,-,-,-,-,-:0", Text(rig.Wall.Wall));
        rig.Wall.SetSuspended(false);
        rig.Live("1", "2");
        Check(rig.Wall.FeedAt(1)!.State == FeedState.Live, "não voltou");
    }

    private static void MinimizeStopsDrawing()
    {
        using var rig = new Rig("1");
        rig.Live("1");
        rig.Wall.SetMinimized(true);
        rig.Settle();
        Check(rig.Frames("1").Paused && !rig.Stream("1").Disposed, "minimizar deveria só parar o desenho");
        rig.Wall.SetMinimized(false);
        Check(!rig.Frames("1").Paused, "não voltou a desenhar");
    }

    private static void SettingsRoundTrip()
    {
        var folder = Directory.CreateTempSubdirectory("yoosee-teste-").FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            var defaults = AppSettings.Load(path);
            Check(defaults is { Layout: 4, PauseWhenMinimized: false, LogEnabled: false, Slots: null } &&
                defaults.Theme == AppSettings.DefaultTheme, "padrões incorretos");
            new AppSettings { Theme = "NoiteAzul", Layout = 6, Slots = ["1", null], PauseWhenMinimized = true }.Save(path);
            var loaded = AppSettings.Load(path);
            Check(loaded is { Theme: "NoiteAzul", Layout: 6, PauseWhenMinimized: true, Slots: ["1", null] }, "não preservou");
            File.WriteAllText(path, "{ quebrado");
            Check(AppSettings.Load(path).Layout == 4, "arquivo danificado deveria virar padrão");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void ThemesAreComplete()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "YooseeModern", "Themes")))
            root = root.Parent;
        var files = Directory.GetFiles(Path.Combine(root!.FullName, "YooseeModern", "Themes"), "*.xaml");
        Check(files.Length >= 2, "faltam temas");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var themes = files.ToDictionary(file => Path.GetFileName(file), file => XDocument.Load(file).Root!.Elements()
            .Where(item => item.Name.LocalName == "SolidColorBrush")
            .ToDictionary(item => item.Attribute(x + "Key")!.Value, item => item.Attribute("Color")!.Value));
        var expected = themes[AppSettings.DefaultTheme + ".xaml"].Keys.Order().ToArray();
        foreach (var (name, colors) in themes)
        {
            Check(expected.SequenceEqual(colors.Keys.Order()), $"{name} não tem as mesmas cores");
            foreach (var back in new[] { "Background", "Panel", "PanelRaised", "Glass" })
                foreach (var front in new[] { "Text", "TextMuted", "Failure", "Selection", "Motion" })
                    if (!(back == "PanelRaised" && front == "Failure") && !(back != "Glass" && front == "Motion"))
                        Check(Contrast(colors[front], colors[back]) >= 4.5,
                            $"{name}: {front} sobre {back} = {Contrast(colors[front], colors[back]):0.00}");
            Check(Contrast(colors["OnSelection"], colors["Selection"]) >= 4.5, $"{name}: texto sobre a seleção");
        }
    }

    private static double Contrast(string first, string second)
    {
        static double Luminance(string color)
        {
            double Channel(int start)
            {
                var value = int.Parse(color.AsSpan(start, 2), NumberStyles.HexNumber) / 255.0;
                return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
        }
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary>Grade completa com câmeras simuladas; a "thread da interface" é a do teste.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _posted = new();

        public Rig(params string[] ids) : this(false, ids) { }

        public Rig(bool firstAccess, params string[] ids)
        {
            Wall = new WallController(Backend, new CameraWall(4, firstAccess ? null : ids), _posted.Enqueue);
            var devices = ids.Select(id => new YooseeDevice(id, "Câmera " + id, null, null, null)).ToArray();
            Wall.SetDevices(devices, firstAccess);
            var connection = Wall.ConnectAsync(new YooseeSession("1", "token", null, null, null));
            Settle();
            Check(connection.Wait(2000), "não conectou");
        }

        public FakeBackend Backend { get; } = new();
        public WallController Wall { get; }
        public FakeStream Stream(string id) => Backend.Streams.Last(stream => stream.Id == id);
        public FakeFrames Frames(string id) => Stream(id).Frames;
        public string Moves(string id) => string.Join(",", Backend.Streams.Where(stream => stream.Id == id).SelectMany(stream => stream.Moves));

        public void Live(params string[] ids)
        {
            Settle();
            foreach (var id in ids) Stream(id).Status(5);
            Settle();
        }

        /// <summary>Alterna entre as duas filas até não restar nada.</summary>
        public void Settle()
        {
            for (var round = 0; round < 6; round++)
            {
                using var done = new ManualResetEventSlim();
                Backend.Worker(Wall).Post(done.Set);
                Check(done.Wait(2000), "a fila de vídeo travou");
                while (_posted.TryDequeue(out var action)) action();
            }
        }

        public void Dispose() => Wall.Dispose();
    }

    private sealed class FakeBackend : IVideoBackend
    {
        public List<FakeStream> Streams { get; } = [];
        public Action<ServerLink>? Link { get; private set; }

        public VideoWorker Worker(WallController wall) => (VideoWorker)typeof(WallController)
            .GetField("_worker", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(wall)!;

        public void Connect(long accessId, string accessToken, Action<ServerLink> linkChanged)
        {
            Link = linkChanged;
            linkChanged(ServerLink.Online);
        }

        public Action<RecordingAnswer<long>>? Days { get; private set; }
        public Action<RecordingAnswer<Recording>>? Files { get; private set; }
        public List<string> Requests { get; } = [];
        public Action<uint, bool, string>? Service { get; private set; }
        public List<string> Sent { get; } = [];
        /// <summary>Resposta que chega antes de o pedido voltar, como a conexão pode fazer.</summary>
        public string? Immediate { get; set; }

        public void ListenService(Action<uint, bool, string> answered) => Service = answered;

        public uint SendService(string topic, string message)
        {
            Sent.Add(message);
            if (Immediate is { } answer)
                Service!((uint)Sent.Count, false, answer);
            return (uint)Sent.Count;
        }
        public List<FakePlayback> Playbacks { get; } = [];

        public void ListenRecordings(Action<RecordingAnswer<long>> days, Action<RecordingAnswer<Recording>> recordings) =>
            (Days, Files) = (days, recordings);

        public bool RequestRecordingDays(ulong deviceId, long from, long to)
        {
            Requests.Add($"days {deviceId} {from} {to}");
            return true;
        }

        public bool RequestRecordings(ulong deviceId, long from, long to)
        {
            Requests.Add($"files {deviceId} {from} {to}");
            return true;
        }

        public IPlaybackStream CreatePlayback(IVideoFrames frames, Action<int> statusChanged, Action<int> failed,
            Action<long> timeChanged, Action ended)
        {
            var playback = new FakePlayback(statusChanged, timeChanged);
            Playbacks.Add(playback);
            return playback;
        }

        public void Disconnect() { }
        public IVideoFrames CreateFrames(Action frameReady) => new FakeFrames();

        public IVideoStream CreateStream(IVideoFrames frames, Action<int> statusChanged, Action<int> failed)
        {
            var stream = new FakeStream((FakeFrames)frames, statusChanged, failed);
            Streams.Add(stream);
            return stream;
        }
    }

    private sealed class FakeFrames : IVideoFrames
    {
        public bool Paused { get; private set; }
        public (int Width, int Height) Size => (0, 0);
        public void SetTargetSize(int width, int height) { }
        public void SetPaused(bool paused) => Paused = paused;
        public bool CopyTo(IntPtr destination, int stride, int width, int height) => false;
        public void Dispose() { }
    }

    private sealed class FakeStream(FakeFrames frames, Action<int> status, Action<int> failed) : IVideoStream
    {
        public string Id { get; private set; } = "";
        public FakeFrames Frames { get; } = frames;
        public Action<int> Status { get; } = status;
        public Action<int> Failed { get; } = failed;
        public VideoQuality Quality { get; private set; }
        public bool Muted { get; private set; } = true;
        public bool Disposed { get; private set; }
        public List<string> Moves { get; } = [];
        public void Start(ulong deviceId, VideoQuality quality) { Id = deviceId.ToString(); Quality = quality; }
        public void SetQuality(VideoQuality quality) => Quality = quality;
        public void SetMuted(bool muted) => Muted = muted;
        public void Move(int direction) => Moves.Add("move" + direction);
        public void Dispose() => Disposed = true;
    }
}
