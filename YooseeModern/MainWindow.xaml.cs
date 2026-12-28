using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using YooseeModern.Core;
using YooseeModern.Video;

namespace YooseeModern;

/// <summary>Leva a pessoa entre Entrar e Câmeras e cuida da sessão, das preferências e da janela.</summary>
public partial class MainWindow : Window
{
    private readonly bool _demo;
    private readonly DiagnosticLog _log = new(DiagnosticLog.DefaultFolder);
    private readonly CredentialVault _vault = new();
    private readonly AppSettings _settings;
    private readonly WallController _wall;
    private readonly DispatcherTimer _stallTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _pauseTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private YooseeApiClient? _api;
    private YooseeSession? _session;
    private string _savedWall = "";
    private bool _wallReady;
    private int _loading;

    /// <param name="demo">Câmeras fictícias, sem rede e sem ler ou gravar dados da pessoa.</param>
    public MainWindow(bool demo)
    {
        _demo = demo;
        _settings = demo ? new AppSettings() : AppSettings.Load(AppSettings.DefaultPath);
        ThemeManager.Apply(_settings.Theme);
        InitializeComponent();
        Title += " " + AppVersion.Text;
        _log.Enabled = _settings.LogEnabled && !demo;
        _log.Write("Aplicativo iniciado.");

        IVideoBackend backend = demo ? new DemoVideoBackend() : new NativeVideoBackend();
        _wall = new WallController(backend, new CameraWall(_settings.Layout, _settings.Slots, _settings.Selected),
            action => Dispatcher.BeginInvoke(action), _log);
        _wall.Changed += OnWallChanged;
        _wall.SessionReplaced += () => ShowLogin(
            "Esta conta entrou em outro lugar, como o Yoosee do computador, e as câmeras daqui foram desconectadas. Escaneie o código para voltar.");

        Cameras.Attach(_wall);
        Cameras.SetSidebarHidden(_settings.SidebarHidden);
        Cameras.SettingsRequested += OpenSettings;
        Cameras.FullScreenToggled += () => SetFullScreen(WindowStyle != WindowStyle.None);
        Cameras.RetryRequested += () => _ = LoadCamerasAsync();
        Cameras.LoginRequested += () => ShowLogin(null);
        Cameras.RecordingsRequested += OpenRecordings;
        Playback.CloseRequested += CloseRecordings;
        Cameras.SidebarToggled += hidden =>
        {
            _settings.SidebarHidden = hidden;
            SaveSettings();
        };
        Login.Authorized += OnAuthorized;
        Settings.SettingsChanged += OnSettingsChanged;
        Settings.LogoutRequested += Logout;
        Settings.LogFolderRequested += OpenLogFolder;
        Settings.Closed += () => Cameras.SettingsButton.Focus();

        _stallTimer.Tick += (_, _) => _wall.Tick();
        _pauseTimer.Tick += (_, _) => PauseVideos();
        SourceInitialized += (_, _) => ThemeManager.PaintTitleBar(this);
        Loaded += (_, _) => Start();
        StateChanged += (_, _) => OnWindowStateChanged();
        Closing += OnClosing;
        PreviewKeyDown += OnKeyDown;
    }

    private void Start()
    {
        if (_demo)
        {
            Title += " (demonstração)";
            _session = DemoVideoBackend.Session;
            ShowCameras();
            _ = LoadCamerasAsync();
            return;
        }

        _api = new YooseeApiClient(YooseeAppIdentity.Credentials, _log);
        try
        {
            _session = _vault.Load().Session;
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or System.Text.Json.JsonException)
        {
            _log.WriteException("Abrir a sessão salva", exception);
            ShowLogin("O acesso salvo neste computador não pôde ser aberto. Escaneie o código para entrar de novo.");
            return;
        }

        if (_session is null)
        {
            ShowLogin(null);
            return;
        }
        ShowCameras();
        _ = LoadCamerasAsync();
    }

    private void ShowLogin(string? reason)
    {
        _loading++;
        _stallTimer.Stop();
        Playback.Close();
        _wall.Disconnect();
        SetFullScreen(false);
        Settings.Visibility = Visibility.Collapsed;
        Cameras.Visibility = Visibility.Collapsed;
        Login.Visibility = Visibility.Visible;
        Login.Start(_api, reason);
    }

    private void ShowCameras()
    {
        Login.Stop();
        Login.Visibility = Visibility.Collapsed;
        Cameras.HideNotice();
        Cameras.Visibility = Visibility.Visible;
        _stallTimer.Start();
    }

    private async void OnAuthorized(YooseeSession session)
    {
        _session = session;
        try
        {
            _vault.Save(new VaultContents(session));
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
        {
            // O acesso vale até fechar o aplicativo; depois será preciso outro código.
            _log.WriteException("Salvar a sessão", exception);
        }
        await LoadCamerasAsync(count =>
        {
            Login.ShowProgress(count == 1 ? "1 câmera encontrada" : $"{count} câmeras encontradas");
            return Task.Delay(900);
        });
        if (Login.IsVisible && _session == session)
            ShowCameras();
    }

    /// <param name="found">Chamado com a quantidade de câmeras antes de mostrar a grade.</param>
    private async Task LoadCamerasAsync(Func<int, Task>? found = null)
    {
        if (_session is not { } session)
            return;
        var loading = ++_loading;
        Cameras.HideNotice();
        try
        {
            var devices = _demo ? DemoVideoBackend.Devices : await _api!.ListDevicesAsync(session, CancellationToken.None);
            if (loading != _loading)
                return;
            if (found is not null)
            {
                await found(devices.Count);
                if (loading != _loading)
                    return;
                ShowCameras();
            }
            // Uma conta sem câmeras não conta como primeira montagem da grade.
            _wallReady = devices.Count > 0;
            _wall.SetDevices(devices, firstAccess: _settings.Slots is null);
            if (!_wall.Online)
                await _wall.ConnectAsync(session);
        }
        catch (OperationCanceledException)
        {
            // Outra tentativa ou a tela Entrar tomou o lugar desta.
        }
        catch (Exception exception)
        {
            _log.WriteException("Carregar câmeras", exception);
            if (loading != _loading)
                return;
            if (Login.IsVisible)
                ShowCameras();
            if (exception is HttpRequestException)
                Cameras.ShowNotice("Não foi possível falar com o Yoosee. Verifique a internet deste computador.", canRetry: true);
            else
                Cameras.ShowNotice(exception.Message, canRetry: true, canLogin: exception is InvalidOperationException);
        }
    }

    private void OnWallChanged()
    {
        if (!_wallReady)
            return;
        var wall = _wall.Wall;
        var state = $"{wall.Layout}|{wall.Selected}|{string.Join(",", wall.Slots)}";
        if (state == _savedWall)
            return;
        _savedWall = state;
        _settings.Layout = wall.Layout;
        _settings.Selected = wall.Selected;
        _settings.Slots = [.. wall.Slots];
        SaveSettings();
    }

    private void SaveSettings()
    {
        if (!_demo)
            _settings.Save(AppSettings.DefaultPath);
    }

    private void OpenRecordings()
    {
        if (_wall.OpenRecordings() is not { } recordings)
            return;
        SetFullScreen(false);
        Cameras.Visibility = Visibility.Collapsed;
        Playback.Open(recordings);
    }

    private void CloseRecordings()
    {
        Playback.Close();
        _wall.CloseRecordings();
        Cameras.Visibility = Visibility.Visible;
        Cameras.RecordingsButton.Focus();
    }

    private void OpenSettings()
    {
        var devices = _wall.Devices.Count;
        Settings.Open(_settings, devices == 1 ? "1 câmera nesta conta" : $"{devices} câmeras nesta conta");
    }

    private void OnSettingsChanged()
    {
        if (!_demo && _log.Enabled != _settings.LogEnabled)
        {
            _log.Enabled = true;
            _log.Write(_settings.LogEnabled ? "Log ativado." : "Log desativado.");
            _log.Enabled = _settings.LogEnabled;
        }
        SaveSettings();
    }

    private void Logout()
    {
        _session = null;
        if (!_demo)
        {
            try
            {
                _vault.Save(new VaultContents(null));
            }
            catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
            {
                _log.WriteException("Apagar a sessão", exception);
                Settings.Close();
                Cameras.ShowNotice("O acesso salvo não pôde ser apagado deste computador. Tente sair de novo.");
                return;
            }
        }
        ShowLogin(null);
    }

    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(_log.Folder);
            Process.Start(new ProcessStartInfo(_log.Folder) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            Settings.Close();
            Cameras.ShowNotice(exception.Message);
        }
    }

    private void OnWindowStateChanged()
    {
        var minimized = WindowState == WindowState.Minimized;
        _pauseTimer.Stop();
        _wall.SetMinimized(minimized);
        if (minimized && _settings.PauseWhenMinimized)
            _pauseTimer.Start();
        if (!minimized)
        {
            Cameras.SetPaused(false);
            _wall.SetSuspended(false);
        }
    }

    private void PauseVideos()
    {
        _pauseTimer.Stop();
        _log.Write("Vídeos pausados com a janela minimizada.");
        Cameras.SetPaused(true);
        _wall.SetSuspended(true);
    }

    private void SetFullScreen(bool fullScreen)
    {
        if (fullScreen == (WindowStyle == WindowStyle.None))
            return;
        // Passa por Normal para o Windows recalcular o tamanho e cobrir a barra de tarefas.
        WindowState = WindowState.Normal;
        WindowStyle = fullScreen ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        if (fullScreen)
            WindowState = WindowState.Maximized;
        Cameras.SetFullScreen(fullScreen);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Playback.IsVisible && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = Playback.HandleKey(e.Key, e.IsRepeat);
            return;
        }
        if (!Cameras.IsVisible || Keyboard.Modifiers != ModifierKeys.None)
            return;
        if (Settings.IsVisible)
        {
            if (e.Key == Key.Escape)
            {
                Settings.Close();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.F11)
            SetFullScreen(WindowStyle != WindowStyle.None);
        else if (e.Key == Key.Escape && _wall.Wall.Expanded)
            _wall.SetExpanded(false);
        else if (e.Key == Key.Escape && WindowStyle == WindowStyle.None)
            SetFullScreen(false);
        else if (Keyboard.FocusedElement is TextBox)
            return;
        else if (e.Key is >= Key.D1 and <= Key.D8)
            _wall.Select(e.Key - Key.D1);
        else if (e.Key is >= Key.NumPad1 and <= Key.NumPad8)
            _wall.Select(e.Key - Key.NumPad1);
        else if (e.Key == Key.M && !e.IsRepeat)
        {
            if (_wall.SelectedFeed?.CanControl == true)
                _wall.ToggleSound();
        }
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            // Segurar a seta não acumula movimentos na câmera.
            if (!e.IsRepeat)
                _wall.Move(e.Key switch { Key.Left => 0, Key.Right => 1, Key.Up => 2, _ => 3 });
        }
        else
            return;
        e.Handled = true;
    }

    /// <summary>
    /// Encerrar costuma levar cerca de 1 segundo. Se o SDK não devolver o controle, o processo é
    /// finalizado em vez de ficar invisível, ocupando memória; as preferências já estão salvas.
    /// </summary>
    private void StartExitWatchdog() => new Thread(() =>
    {
        Thread.Sleep(TimeSpan.FromSeconds(6));
        _log.Write("O encerramento não terminou em 6 segundos; processo finalizado.");
        Process.GetCurrentProcess().Kill();
    }) { IsBackground = true, Name = "Encerramento" }.Start();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // Encerrar o SDK leva um instante; a janela some antes.
        Hide();
        Login.Stop();
        _stallTimer.Stop();
        _pauseTimer.Stop();
        _wallReady = false;
        StartExitWatchdog();
        _log.Write("Encerrando os vídeos.");
        _wall.Dispose();
        _api?.Dispose();
        _log.Write("Aplicativo encerrado.");
    }
}
