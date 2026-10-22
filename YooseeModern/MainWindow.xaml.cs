using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using YooseeModern.Core;

namespace YooseeModern;

public partial class MainWindow : Window
{
    private readonly CredentialVault _vault = new();
    private readonly ObservableCollection<YooseeDevice> _devices = [];
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private VaultContents _vaultContents = new(null);
    private YooseeApiClient? _api;
    private QrLoginChallenge? _challenge;
    private NativeVideoClient? _video;
    private CancellationTokenSource? _pollCancellation;
    private bool _pollInFlight;
    private bool _audioMuted;
    private bool _talkActive;

    public MainWindow()
    {
        InitializeComponent();
        DevicesList.ItemsSource = _devices;
        _pollTimer.Tick += PollTimer_Tick;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            ConfigureApi(YooseeAppIdentity.Credentials);
            _vaultContents = _vault.Load();
            if (_vaultContents.Session is { } session)
            {
                StatusText.Text = "Sessão local carregada. Buscando câmeras...";
                await RefreshDevicesAsync();
            }
            else
            {
                StatusText.Text = "Credenciais do aplicativo carregadas. Gere um QR Code para entrar.";
            }
        }
        catch (CryptographicException)
        {
            StatusText.Text = "Não foi possível abrir a sessão local. Gere um novo QR Code para entrar novamente.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (_api is null)
        {
            StatusText.Text = "As credenciais do aplicativo não foram carregadas.";
            return;
        }

        try
        {
            _pollTimer.Stop();
            _pollCancellation?.Cancel();
            _challenge = await _api.CreateQrChallengeAsync(CancellationToken.None);
            QrImage.Source = CreateQrImage(_challenge.Token);
            QrExpiryText.Text = $"Escaneie com o Yoosee. Expira às {_challenge.ExpiresAt.ToLocalTime():HH:mm:ss}.";
            StatusText.Text = "Aguardando autorização no celular...";
            _pollCancellation = new CancellationTokenSource();
            _pollTimer.Start();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        if (_pollInFlight || _challenge is null || _api is null || _pollCancellation is null)
            return;

        _pollInFlight = true;
        try
        {
            var result = await _api.PollQrChallengeAsync(_challenge, _pollCancellation.Token);
            if (result.Status == QrPollStatus.Expired)
            {
                _pollTimer.Stop();
                QrImage.Source = null;
                QrExpiryText.Text = "O QR Code expirou. Gere um novo para tentar novamente.";
                StatusText.Text = "QR Code expirado.";
                return;
            }

            if (result.Status == QrPollStatus.Authorized && result.Session is { } session)
            {
                _pollTimer.Stop();
                _vaultContents = new VaultContents(session);
                _vault.Save(_vaultContents);
                StatusText.Text = "Login autorizado. Carregando câmeras...";
                await RefreshDevicesAsync();
            }
        }
        catch (OperationCanceledException)
        {
            _pollTimer.Stop();
        }
        catch (HttpRequestException exception)
        {
            StatusText.Text = $"Falha de conexão durante a consulta do QR Code: {exception.Message}";
        }
        catch (Exception exception)
        {
            _pollTimer.Stop();
            ShowError(exception);
        }
        finally
        {
            _pollInFlight = false;
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await RefreshDevicesAsync();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task RefreshDevicesAsync()
    {
        if (_api is null || _vaultContents.Session is not { } session)
        {
            StatusText.Text = "Entre com QR Code para listar as câmeras.";
            return;
        }

        var devices = await _api.ListDevicesAsync(session, CancellationToken.None);
        _devices.Clear();
        foreach (var device in devices)
            _devices.Add(device);
        DeviceCountText.Text = devices.Count.ToString();
        StatusText.Text = devices.Count == 0
            ? "Nenhuma câmera foi retornada para esta conta."
            : $"{devices.Count} câmera(s) carregada(s). Selecione uma para assistir.";
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (DevicesList.SelectedItem is not YooseeDevice device || _vaultContents.Session is not { } session)
        {
            StatusText.Text = "Selecione uma câmera e entre na sua conta primeiro.";
            return;
        }

        try
        {
            StopVideo();
            if (!long.TryParse(session.AccessId, out var accessId))
                throw new InvalidDataException("O identificador de sessão recebido não é numérico e não pode ser usado pelo SDK.");
            if (!ulong.TryParse(device.DeviceId, out var deviceId))
                throw new InvalidDataException("O identificador desta câmera não é numérico e não pode ser usado pelo SDK.");

            _video = new NativeVideoClient();
            _video.SetCallbacks(OnVideoStatus, OnVideoError);
            _video.Register(accessId, session.AccessToken);
            _video.StartLive(deviceId, VideoHost.WindowHandle);
            VideoPlaceholder.Visibility = Visibility.Collapsed;
            StatusText.Text = $"Conectando à câmera {device.Name}...";
        }
        catch (Exception exception)
        {
            StopVideo();
            ShowError(exception);
        }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        StopVideo();
        VideoPlaceholder.Visibility = Visibility.Visible;
        StatusText.Text = "Transmissão encerrada.";
    }

    private void PtzLeftButton_Click(object sender, RoutedEventArgs e) => SendPtz(0);
    private void PtzRightButton_Click(object sender, RoutedEventArgs e) => SendPtz(1);
    private void PtzUpButton_Click(object sender, RoutedEventArgs e) => SendPtz(2);
    private void PtzDownButton_Click(object sender, RoutedEventArgs e) => SendPtz(3);

    private void SendPtz(int direction)
    {
        if (_video is null)
        {
            StatusText.Text = "Inicie a transmissão antes de mover a câmera.";
            return;
        }

        try
        {
            _video.SendPtz(direction);
            StatusText.Text = "Comando de movimento enviado à câmera.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_video is null)
        {
            StatusText.Text = "Inicie a transmissão antes de alterar o áudio.";
            return;
        }

        try
        {
            _audioMuted = !_audioMuted;
            _video.SetMuted(_audioMuted);
            MuteButton.Content = _audioMuted ? "Ativar áudio" : "Silenciar áudio";
            StatusText.Text = _audioMuted ? "Áudio da câmera silenciado." : "Áudio da câmera ativado.";
        }
        catch (Exception exception)
        {
            _audioMuted = !_audioMuted;
            ShowError(exception);
        }
    }

    private void TalkButton_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_video is null || _talkActive)
            return;
        try
        {
            _video.StartTalk();
            _talkActive = true;
            TalkButton.Content = "Falando… solte para parar";
            StatusText.Text = "Sessão de intercom solicitada ao SDK. O envio de voz requer o encoder de captura compatível com este modelo de câmera.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void TalkButton_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e) => StopTalk();
    private void TalkButton_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e) => StopTalk();

    private void StopTalk()
    {
        if (!_talkActive)
            return;
        _talkActive = false;
        try
        {
            _video?.StopTalk();
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
        TalkButton.Content = "Segure para falar";
    }

    private void OnVideoStatus(int status)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (status == 2)
                StatusText.Text = "Preparando a transmissão...";
            else if (status == 5)
            {
                VideoPlaceholder.Visibility = Visibility.Collapsed;
                StatusText.Text = "Transmissão ao vivo.";
            }
            else if (status == 7)
            {
                VideoPlaceholder.Visibility = Visibility.Visible;
                StatusText.Text = "Transmissão encerrada.";
            }
        }));
    }

    private void OnVideoError(int error)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            VideoPlaceholder.Visibility = Visibility.Visible;
            StatusText.Text = $"O SDK não conseguiu iniciar a câmera. Código: {error}.";
        }));
    }

    private void DevicesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DevicesList.SelectedItem is YooseeDevice device)
            StatusText.Text = $"Câmera selecionada: {device.Name}";
    }

    private void ConfigureApi(AppCredentials credentials)
    {
        _api?.Dispose();
        _api = new YooseeApiClient(credentials);
    }

    private static BitmapSource CreateQrImage(string token)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(token, QRCodeGenerator.ECCLevel.Q);
        var bytes = new PngByteQRCode(data).GetGraphic(8);
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void StopVideo()
    {
        StopTalk();
        if (_video is null)
            return;
        try
        {
            _video.Stop();
            _video.Unregister();
            _video.Dispose();
        }
        catch
        {
            // A falha ao encerrar não deve impedir o fechamento da janela.
        }
        _video = null;
        _audioMuted = false;
        MuteButton.Content = "Silenciar áudio";
    }

    private void ShowError(Exception exception)
    {
        StatusText.Text = exception.Message;
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _pollTimer.Stop();
        _pollCancellation?.Cancel();
        StopVideo();
        _api?.Dispose();
    }
}

internal sealed class NativeVideoClient : IDisposable
{
    private readonly object _instance;
    private readonly Type _type;
    private Action<int>? _statusCallback;
    private Action<int>? _errorCallback;

    public NativeVideoClient()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "VideoBridge.dll");
        if (!File.Exists(path))
            throw new FileNotFoundException("A ponte nativa VideoBridge.dll não foi encontrada. Compile a solução com o SDK IoTVideo PC instalado.", path);

        var assembly = Assembly.LoadFrom(path);
        _type = assembly.GetType("YooseeModern.VideoBridge.VideoSdkBridge", throwOnError: true)!;
        _instance = Activator.CreateInstance(_type)
            ?? throw new InvalidOperationException("Não foi possível inicializar a ponte do SDK de vídeo.");
    }

    public void Register(long accessId, string accessToken) => Invoke("Register", accessId, accessToken);
    public void StartLive(ulong deviceId, IntPtr windowHandle) => Invoke("StartLive", deviceId, windowHandle);
    public void Stop() => Invoke("Stop");
    public void Unregister() => Invoke("Unregister");
    public void SetMuted(bool muted) => Invoke("SetMuted", muted);
    public void SendPtz(int direction) => Invoke("SendPtz", direction);
    public void StartTalk() => Invoke("StartTalk");
    public void StopTalk() => Invoke("StopTalk");

    public void SetCallbacks(Action<int> statusCallback, Action<int> errorCallback)
    {
        _statusCallback = statusCallback;
        _errorCallback = errorCallback;
        Invoke("SetCallbacks", statusCallback, errorCallback);
    }

    private void Invoke(string method, params object[] arguments)
    {
        try
        {
            var target = _type.GetMethod(method) ?? throw new MissingMethodException(_type.FullName, method);
            target.Invoke(_instance, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    public void Dispose()
    {
        if (_instance is IDisposable disposable)
            disposable.Dispose();
    }
}
