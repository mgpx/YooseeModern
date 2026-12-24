using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace YooseeModern.Video;

/// <summary>Desenha uma câmera. Reaproveita a mesma imagem e pula quadros se a tela atrasar.</summary>
public sealed class VideoSurface : FrameworkElement
{
    private readonly Action _present;
    private CameraFeed? _feed;
    private WriteableBitmap? _bitmap;
    private int _pending;

    public VideoSurface()
    {
        _present = Present;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.LowQuality);
        SizeChanged += (_, _) => UpdateTargetSize();
    }

    public int PresentedFrames { get; private set; }

    public CameraFeed? Feed
    {
        get => _feed;
        set
        {
            if (_feed == value)
                return;
            if (_feed is not null)
                _feed.FrameReady -= OnFrameReady;
            _feed = value;
            Clear();
            if (_feed is null)
                return;
            _feed.FrameReady += OnFrameReady;
            UpdateTargetSize();
        }
    }

    public void Clear()
    {
        _bitmap = null;
        InvalidateVisual();
    }

    private void UpdateTargetSize()
    {
        if (_feed is null || _feed.State == FeedState.Closed || ActualWidth < 1 || ActualHeight < 1)
            return;
        var dpi = VisualTreeHelper.GetDpi(this);
        _feed.Frames.SetTargetSize((int)(ActualWidth * dpi.DpiScaleX), (int)(ActualHeight * dpi.DpiScaleY));
    }

    private void OnFrameReady()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Render, _present);
    }

    private void Present()
    {
        Volatile.Write(ref _pending, 0);
        if (_feed is null || _feed.State is FeedState.Closed or FeedState.Idle || !IsVisible)
            return;
        var (width, height) = _feed.Frames.Size;
        if (width == 0 || height == 0)
            return;
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            InvalidateVisual();
        }

        _bitmap.Lock();
        try
        {
            if (_feed.Frames.CopyTo(_bitmap.BackBuffer, _bitmap.BackBufferStride, width, height))
            {
                _bitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
                PresentedFrames++;
            }
        }
        finally
        {
            _bitmap.Unlock();
        }
    }

    protected override void OnRender(DrawingContext context)
    {
        if (_bitmap is null)
            return;
        var scale = Math.Min(ActualWidth / _bitmap.PixelWidth, ActualHeight / _bitmap.PixelHeight);
        var width = _bitmap.PixelWidth * scale;
        var height = _bitmap.PixelHeight * scale;
        context.DrawImage(_bitmap, new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height));
    }
}
