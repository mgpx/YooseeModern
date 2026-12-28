using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using YooseeModern.Video;

namespace YooseeModern.Views;

/// <summary>
/// Um dia de gravações em uma linha; clicar toca a partir daquele horário. A roda do mouse aproxima,
/// e arrastar (ou Shift com a roda) move a parte visível.
/// </summary>
public sealed class RecordingTimeline : FrameworkElement
{
    private const double LabelHeight = 20;
    /// <summary>Distância, em pontos, em que o mouse pega uma marca.</summary>
    private const double Reach = 5;
    private IReadOnlyList<RecordingSpan> _spans = [];
    private IReadOnlyList<Motion> _motions = [];
    private Motion? _pointed;
    private readonly TimeWindow _window = new();
    private (double X, long From)? _press;
    private bool _dragging;
    private long? _position;
    private double? _hover;

    public RecordingTimeline()
    {
        Height = 62;
        Cursor = Cursors.Hand;
        ToolTip = null;
    }

    public event Action<long>? Picked;
    /// <summary>A parte visível do dia mudou.</summary>
    public event Action? ViewChanged;
    public event Action<Motion>? MotionPicked;
    /// <summary>Movimento sob o mouse, ou nulo, e a posição horizontal dele.</summary>
    public event Action<Motion?, double>? MotionPointed;

    public bool CanZoomIn => !_window.IsClosest;
    public bool CanZoomOut => !_window.IsWholeDay;
    public (long From, long To) View => (_window.From, _window.To);

    /// <summary>Aproxima ou afasta em torno do vídeo, se ele está à vista, ou do meio.</summary>
    public void Zoom(double factor) =>
        ZoomAt(factor, _position is { } position && _window.Contains(position) ? position : _window.From + _window.Length / 2);

    public void ShowDay()
    {
        _window.ShowDay();
        Moved();
    }

    public void Show(long start, long end, IReadOnlyList<RecordingSpan> spans, IReadOnlyList<Motion> motions)
    {
        _window.SetDay(start, end);
        (_spans, _motions) = (spans, motions);
        if (_pointed is not null && !motions.Contains(_pointed))
            Point(null);
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void MoveTo(long? position)
    {
        if (_position == position)
            return;
        _position = position;
        var from = _window.From;
        if (!_dragging)
            _window.Follow(position);
        if (_window.From != from)
            Moved();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        var bar = new Rect(0, 0, ActualWidth, Math.Max(0, ActualHeight - LabelHeight));
        context.DrawRectangle(Brush("Glass"), null, new Rect(RenderSize));
        if (_window.Length <= 0 || ActualWidth < 1)
            return;

        foreach (var span in _spans)
        {
            if (span.End <= _window.From || span.Start >= _window.To)
                continue;
            var left = Math.Clamp(X(span.Start), 0, ActualWidth);
            var right = Math.Clamp(X(span.End), 0, ActualWidth);
            // Um minuto ocupa menos de um ponto na tela: garante que o trecho apareça.
            context.DrawRectangle(Brush("TextMuted"), null, new Rect(left, bar.Height * 0.55, Math.Max(1.5, right - left), bar.Height * 0.3));
        }
        // A altura também separa movimento de gravação, para não depender só da cor.
        foreach (var motion in _motions)
        {
            if (motion.End < _window.From || motion.Start >= _window.To)
                continue;
            var left = Math.Clamp(X(motion.Start), 0, ActualWidth);
            var width = Math.Max(2, Math.Clamp(X(motion.End), 0, ActualWidth) - left);
            var mark = new Rect(left, 2, width, bar.Height - 4);
            if (motion.Recorded)
                context.DrawRectangle(Brush("Motion"), null, mark);
            else
                // Sem gravação no cartão: só a metade de cima.
                context.DrawRectangle(Brush("Motion"), null, new Rect(left, 2, width, bar.Height * 0.4));
        }

        var step = _window.Step(ActualWidth);
        var line = new Pen(Brush("PanelRaised"), 1);
        // Conta a partir da meia-noite local, para os horários caírem em números redondos.
        var midnight = new DateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(_window.From).LocalDateTime.Date).ToUnixTimeMilliseconds();
        for (var time = midnight + (_window.From - midnight + step - 1) / step * step; time < _window.To; time += step)
        {
            var x = Math.Round(X(time));
            context.DrawLine(line, new Point(x, bar.Bottom - 5), new Point(x, bar.Bottom));
            var text = Label(DateTimeOffset.FromUnixTimeMilliseconds(time).ToLocalTime().ToString("HH:mm"), "TextMuted");
            if (x + 3 + text.Width <= ActualWidth)
                context.DrawText(text, new Point(x + 3, bar.Bottom + 2));
        }
        if (!_window.IsWholeDay)
        {
            // Onde a parte visível fica no dia.
            var (first, last) = _window.Share;
            context.DrawRectangle(Brush("Selection"), null,
                new Rect(first * ActualWidth, ActualHeight - 2, Math.Max(4, (last - first) * ActualWidth), 2));
        }

        if (_position is { } position && _window.Contains(position))
        {
            var x = X(position);
            context.DrawRectangle(Brush("Text"), null, new Rect(x - 1, 0, 2, bar.Height));
        }
        if (_hover is { } mouse)
        {
            var text = Label(DateTimeOffset.FromUnixTimeMilliseconds(Time(mouse)).ToLocalTime().ToString(_window.Length <= 7_200_000 ? "HH:mm:ss" : "HH:mm"), "Text");
            var x = Math.Clamp(mouse - text.Width / 2, 4, Math.Max(4, ActualWidth - text.Width - 4));
            context.DrawRectangle(Brush("PanelRaised"), null, new Rect(x - 4, bar.Top, text.Width + 8, text.Height + 2));
            context.DrawText(text, new Point(x, bar.Top + 1));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _hover = e.GetPosition(this).X;
        if (_press is { } press && (_dragging || !_window.IsWholeDay && Math.Abs(_hover.Value - press.X) > Reach))
        {
            _dragging = true;
            Cursor = Cursors.SizeWE;
            _window.MoveTo(press.From - (long)((_hover.Value - press.X) / ActualWidth * _window.Length));
            Moved();
            return;
        }
        Point(MotionAt(_hover.Value));
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        Point(null);
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_dragging || _window.Length <= 0 || ActualWidth < 1)
            return;
        e.Handled = true;
        var turns = e.Delta / 120.0;
        if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            _window.MoveTo(_window.From - (long)(turns * _window.Length / 8));
            Moved();
        }
        else
            ZoomAt(Math.Pow(1.4, turns), Time(e.GetPosition(this).X));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_window.Length <= 0 || ActualWidth < 1)
            return;
        _press = (e.GetPosition(this).X, _window.From);
        CaptureMouse();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _press = null;
        _dragging = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var clicked = _press is not null && !_dragging;
        ReleaseMouseCapture();
        // Depois de arrastar, soltar o botão não toca nada.
        if (!clicked)
            return;
        var x = e.GetPosition(this).X;
        if (MotionAt(x) is { } motion)
            MotionPicked?.Invoke(motion);
        else
            Picked?.Invoke(Time(x));
    }

    private void ZoomAt(double factor, long anchor)
    {
        _window.Zoom(factor, anchor);
        Moved();
    }

    private void Moved()
    {
        // As marcas mudaram de lugar: a foto volta quando o mouse se mexer.
        Point(null);
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    private void Point(Motion? motion)
    {
        if (_pointed == motion)
            return;
        _pointed = motion;
        MotionPointed?.Invoke(motion, motion is null ? 0 : X(motion.Start));
    }

    private Motion? MotionAt(double x)
    {
        if (_window.Length <= 0 || ActualWidth < 1)
            return null;
        // Marcas longas valem na largura toda; entre as próximas, a mais perto do mouse.
        return _motions.Select(motion => (motion, distance: x < X(motion.Start) ? X(motion.Start) - x : Math.Max(0, x - X(motion.End))))
            .Where(item => item.distance <= Reach).OrderBy(item => item.distance)
            .ThenBy(item => Math.Abs(x - X(item.motion.Start))).Select(item => item.motion).FirstOrDefault();
    }

    private double X(long time) => (double)(time - _window.From) / _window.Length * ActualWidth;
    private long Time(double x) => _window.From + (long)(Math.Clamp(x / ActualWidth, 0, 0.99999) * _window.Length);
    private Brush Brush(string key) => (Brush)FindResource(key);

    private FormattedText Label(string text, string color) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface("Segoe UI"), 11, Brush(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
