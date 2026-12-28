using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using YooseeModern.Core;

namespace YooseeModern.Views;

public partial class LoginView : UserControl
{
    private const int MaxRenewals = 5;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private YooseeApiClient? _api;
    private CancellationTokenSource? _cancellation;
    private DateTimeOffset _expiresAt;
    private string? _problem;

    public LoginView()
    {
        InitializeComponent();
        VersionText.Text = "Yoosee Modern " + AppVersion.Text;
        _clock.Tick += (_, _) => ShowCountdown();
    }

    public event Action<YooseeSession>? Authorized;

    /// <param name="api">Nulo no modo de demonstração, que mostra um código de exemplo.</param>
    public void Start(YooseeApiClient? api, string? reason)
    {
        _api = api;
        ReasonText.Text = reason ?? "";
        ReasonBox.Visibility = reason is null ? Visibility.Collapsed : Visibility.Visible;
        Run();
    }

    public void Stop()
    {
        _cancellation?.Cancel();
        _cancellation = null;
        _clock.Stop();
        QrImage.Source = null;
    }

    public void ShowProgress(string text) => StatusText.Text = text;

    private async void Run()
    {
        Stop();
        NewCodeButton.Visibility = Visibility.Collapsed;
        if (_api is null)
        {
            QrMessage.Text = "";
            QrImage.Source = CreateQrImage("Exemplo do YooseeModern. Este código não entra em nenhuma conta.");
            StatusText.Text = "Código de exemplo";
            return;
        }

        var cancellation = _cancellation = new CancellationTokenSource();
        try
        {
            for (var renewal = 0; renewal <= MaxRenewals; renewal++)
            {
                if (renewal == 0)
                    ShowQrMessage("Gerando o código...");
                var challenge = await _api.CreateQrChallengeAsync(cancellation.Token);
                QrImage.Source = CreateQrImage(challenge.Token);
                QrMessage.Text = "";
                _expiresAt = challenge.ExpiresAt;
                _problem = null;
                ShowCountdown();
                _clock.Start();
                var result = await _api.WaitForAuthorizationAsync(challenge, problem => _problem = problem, cancellation.Token);
                _clock.Stop();
                if (result is not { Status: QrPollStatus.Authorized, Session: { } session })
                    continue;
                ShowQrMessage("Acesso confirmado");
                StatusText.Text = "Buscando suas câmeras...";
                Authorized?.Invoke(session);
                return;
            }
            ShowQrMessage("O código expirou");
            StatusText.Text = "Gere um novo código quando estiver com o celular em mãos.";
            NewCodeButton.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _clock.Stop();
            ShowQrMessage("Não foi possível gerar o código");
            StatusText.Text = exception is HttpRequestException or TimeoutException
                ? "O Yoosee não respondeu. Verifique a internet deste computador."
                : exception.Message;
            NewCodeButton.Visibility = Visibility.Visible;
        }
    }

    private void ShowQrMessage(string text)
    {
        QrImage.Source = null;
        QrMessage.Text = text;
    }

    private void ShowCountdown()
    {
        var seconds = Math.Max(0, (int)Math.Ceiling((_expiresAt - DateTimeOffset.UtcNow).TotalSeconds));
        StatusText.Text = _problem ?? (seconds > 0 ? $"Novo código em {seconds} s" : "Gerando outro código...");
    }

    private void NewCodeButton_Click(object sender, RoutedEventArgs e) => Run();

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        var show = HelpText.Visibility != Visibility.Visible;
        HelpText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        HelpButton.Content = show ? "Fechar ajuda" : "Não funcionou? Ver ajuda";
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
}
