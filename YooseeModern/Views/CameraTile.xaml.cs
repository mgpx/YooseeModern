using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using YooseeModern.Core;
using YooseeModern.Video;

namespace YooseeModern.Views;

/// <summary>Um quadro da grade.</summary>
public partial class CameraTile : UserControl
{
    private readonly int _slot;
    private bool _selected;
    private Point? _pressed;
    private string? _deviceId;

    public CameraTile(int slot)
    {
        InitializeComponent();
        _slot = slot;
        NumberText.Text = (slot + 1).ToString();
    }

    public event Action<int>? Picked;
    public event Action? ExpandToggled;
    public event Action<int>? RetryRequested;
    public event Action<string, int>? Dropped;

    public VideoSurface Video => Surface;

    public void Show(YooseeDevice? device, CameraFeed? feed, bool selected, bool sound, bool paused)
    {
        _deviceId = device?.DeviceId;
        Surface.Feed = feed;
        var live = feed?.State == FeedState.Live;
        Surface.Visibility = live ? Visibility.Visible : Visibility.Hidden;
        NamePlate.Visibility = device is null ? Visibility.Collapsed : Visibility.Visible;
        NameText.Text = device?.Name ?? "";
        MessagePanel.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.Visibility = feed?.State == FeedState.Offline ? Visibility.Visible : Visibility.Collapsed;
        MessageText.Text = device is null ? "Escolha uma câmera na lista ou arraste uma para cá"
            : feed?.State == FeedState.Offline ? $"{device.Name} está offline. Verifique a energia e o Wi\u2011Fi dela."
            : paused ? "Vídeo pausado"
            : "Conectando...";
        MessageText.SetResourceReference(TextBlock.ForegroundProperty,
            feed?.State == FeedState.Offline ? "Failure" : "TextMuted");

        NamePlate.SetResourceReference(Border.BackgroundProperty, selected ? "Selection" : "Panel");
        NameText.SetResourceReference(TextBlock.ForegroundProperty, selected ? "OnSelection" : "Text");
        NumberText.SetResourceReference(TextBlock.ForegroundProperty, selected ? "OnSelection" : "TextMuted");
        SoundIcon.Visibility = selected && sound && live ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(this, device is null ? $"Quadro {_slot + 1} vazio"
            : $"Quadro {_slot + 1}, {device.Name}{(selected ? ", selecionada" : "")}");
        SetSelected(selected);
    }

    private void SetSelected(bool selected)
    {
        if (_selected == selected)
            return;
        _selected = selected;
        var duration = SystemParameters.ClientAreaAnimation ? TimeSpan.FromMilliseconds(120) : TimeSpan.Zero;
        Light.BeginAnimation(OpacityProperty, new DoubleAnimation(selected ? 1 : 0, duration));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_deviceId is null)
            return;
        Picked?.Invoke(_slot);
        if (e.ClickCount == 2)
        {
            _pressed = null;
            ExpandToggled?.Invoke();
        }
        else
        {
            _pressed = e.GetPosition(this);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pressed is not { } start || _deviceId is not { } id)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
            _pressed = null;
        else if (CameraDrag.Moved(start, e.GetPosition(this)))
        {
            _pressed = null;
            CameraDrag.Start(this, id);
        }
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        var accepts = CameraDrag.Read(e) is { } id && id != _deviceId;
        e.Effects = accepts ? DragDropEffects.Move : DragDropEffects.None;
        DropMark.Visibility = accepts ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    protected override void OnDragLeave(DragEventArgs e) => DropMark.Visibility = Visibility.Collapsed;

    protected override void OnDrop(DragEventArgs e)
    {
        DropMark.Visibility = Visibility.Collapsed;
        if (CameraDrag.Read(e) is { } id && id != _deviceId)
            Dropped?.Invoke(id, _slot);
        e.Handled = true;
    }

    private void RetryButton_Click(object sender, RoutedEventArgs e) => RetryRequested?.Invoke(_slot);
}

/// <summary>Arrastar câmeras da lista para a grade ou entre quadros.</summary>
internal static class CameraDrag
{
    private const string Format = "YooseeModern.Camera";

    public static bool Moved(Point start, Point now) =>
        Math.Abs(now.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(now.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance;

    public static void Start(DependencyObject source, string id) =>
        DragDrop.DoDragDrop(source, new DataObject(Format, id, autoConvert: false), DragDropEffects.Move);

    public static string? Read(DragEventArgs e) => e.Data.GetData(Format) as string;
}
