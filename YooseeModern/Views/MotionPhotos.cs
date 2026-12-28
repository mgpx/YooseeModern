using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;

namespace YooseeModern.Views;

/// <summary>Fotos dos movimentos, só em memória. Os endereços dão acesso à imagem e não vão para o log.</summary>
internal sealed class MotionPhotos
{
    private const int Kept = 30;
    private const int MaxBytes = 5_000_000;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MaxBytes };
    private readonly Dictionary<string, BitmapSource> _photos = [];

    public void Clear() => _photos.Clear();

    /// <returns>A foto, ou nulo se ela não pôde ser carregada.</returns>
    public async Task<BitmapSource?> Get(string address)
    {
        if (_photos.TryGetValue(address, out var known))
            return known;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return null;
        try
        {
            using var data = new MemoryStream(await Http.GetByteArrayAsync(uri));
            var photo = new BitmapImage();
            photo.BeginInit();
            photo.CacheOption = BitmapCacheOption.OnLoad;
            photo.DecodePixelWidth = 960;
            photo.StreamSource = data;
            photo.EndInit();
            photo.Freeze();
            if (_photos.Count >= Kept)
                _photos.Clear();
            return _photos[address] = photo;
        }
        // Uma foto que falta não deve atrapalhar as gravações.
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or NotSupportedException
            or IOException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
