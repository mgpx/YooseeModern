using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using YooseeModern.Video;

namespace YooseeModern.Views;

/// <summary>Dias, trechos e reprodução das gravações do cartão de uma câmera.</summary>
public partial class PlaybackView : UserControl
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");
    private const double ZoomStep = 2;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private PlaybackController? _playback;
    private readonly MotionPhotos _photos = new();
    private object? _shownRows;
    private Motion? _pointed;
    private Motion? _shownPhoto;
    private DateOnly _month;
    private DateOnly _shownDay;
    private bool _refreshing;

    public PlaybackView()
    {
        InitializeComponent();
        _clock.Tick += (_, _) =>
        {
            _playback?.Tick();
            RefreshPosition();
        };
        Timeline.Picked += time => _playback?.PlayFrom(time);
        Timeline.MotionPicked += motion => _playback?.PlayMotion(motion);
        Timeline.MotionPointed += PointAt;
        Timeline.ViewChanged += RefreshView;
    }

    public event Action? CloseRequested;

    public void Open(PlaybackController playback)
    {
        Close();
        _playback = playback;
        _shownDay = playback.Day;
        _month = FirstOfMonth(playback.Day);
        CameraName.Text = playback.Device.Name;
        Surface.Feed = playback;
        playback.Changed += Refresh;
        _clock.Start();
        Visibility = Visibility.Visible;
        Refresh();
        Focus();
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        _clock.Stop();
        Surface.Feed = null;
        if (_playback is not null)
            _playback.Changed -= Refresh;
        _playback = null;
        _shownRows = null;
        Timeline.ShowDay();
        PointAt(null, 0);
        ShowPhoto(null);
        _photos.Clear();
        SpanList.ItemsSource = null;
    }

    /// <returns>Verdadeiro se a tecla foi usada.</returns>
    public bool HandleKey(Key key, bool repeated)
    {
        if (key == Key.Escape)
            CloseRequested?.Invoke();
        else if (key is Key.Left or Key.Right && Keyboard.FocusedElement is not ListBoxItem)
        {
            // Cada salto espera a câmera: segurar a tecla não os acumula.
            if (!repeated)
                _playback?.Skip(key == Key.Left ? -10_000 : 10_000);
        }
        else if (key == Key.M && !repeated)
            _playback?.SetMuted(!_playback.Muted);
        else if (key is Key.OemPlus or Key.Add)
            Timeline.Zoom(ZoomStep);
        else if (key is Key.OemMinus or Key.Subtract)
            Timeline.Zoom(1 / ZoomStep);
        else if (key is Key.D0 or Key.NumPad0)
            Timeline.ShowDay();
        else if (key is Key.N or Key.P)
        {
            if (!repeated)
                GoToMotion(key == Key.N);
        }
        else if (key == Key.Space && Keyboard.FocusedElement is not (ButtonBase or ListBoxItem))
        {
            if (!repeated)
                _playback?.TogglePause();
        }
        else
            return false;
        return true;
    }

    private void Refresh()
    {
        if (_playback is not { State: not PlaybackState.Closed } playback)
            return;
        _refreshing = true;
        if (_shownDay != playback.Day)
        {
            _shownDay = playback.Day;
            _month = FirstOfMonth(playback.Day);
        }
        var day = playback.Day.ToDateTime(TimeOnly.MinValue).ToString("dddd, d 'de' MMMM", Portuguese);
        DayText.Text = char.ToUpper(day[0], Portuguese) + day[1..];
        RefreshCalendar();
        RefreshSpans();

        var moving = playback.State is PlaybackState.Playing or PlaybackState.Loading;
        PlayIcon.Text = moving ? "\uE769" : "\uE768";
        PlayButton.ToolTip = (moving ? "Pausar" : "Tocar") + " (espaço)";
        AutomationProperties.SetName(PlayButton, moving ? "Pausar" : "Tocar");
        PlayButton.IsEnabled = playback.Recordings.Count > 0;
        BackwardButton.IsEnabled = ForwardButton.IsEnabled = playback.Position is not null;
        PreviousMotionButton.IsEnabled = NextMotionButton.IsEnabled = playback.Motions.Count > 0;
        FastButton.IsChecked = playback.Speed > 1;
        SoundButton.IsChecked = !playback.Muted;

        var (message, retry) = Message(playback);
        MessageText.Text = message;
        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        MessagePanel.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Surface.Visibility = message.Length > 0 ? Visibility.Hidden : Visibility.Visible;
        if (playback.State == PlaybackState.Idle)
            Surface.Clear();
        ShowPhoto(playback.Unrecorded);
        _refreshing = false;
        RefreshPosition();
    }

    private static (string Text, bool Retry) Message(PlaybackController playback) => playback switch
    {
        { DaysState: LoadState.Loading } => ("Procurando gravações no cartão...", false),
        { DaysState: LoadState.Failed } => ($"{playback.Device.Name} não respondeu. Verifique se ela está ligada e conectada.", true),
        { RecordingsState: LoadState.Loading } => ("Buscando as gravações do dia...", false),
        { RecordingsState: LoadState.Failed } => ("A câmera não enviou as gravações deste dia.", true),
        { Recordings.Count: 0, Days.Count: 0 } => ("Nenhuma gravação encontrada. Verifique se a câmera tem um cartão e se a gravação está ligada.", true),
        { Recordings.Count: 0 } => ("Nenhuma gravação neste dia. Os dias com gravação têm um ponto no calendário.", false),
        { Unrecorded: { } motion } => ($"O cartão não tem gravação do movimento das {Clock(motion.Start)}.", false),
        { State: PlaybackState.Idle } => ("Escolha um horário na linha do tempo ou um trecho da lista.", false),
        { State: PlaybackState.Loading } => ("Carregando a gravação...", false),
        { State: PlaybackState.Failed } => ("A reprodução foi interrompida.", true),
        { State: PlaybackState.Ended } => ("Fim das gravações deste dia.", false),
        _ => ("", false)
    };

    private void RefreshCalendar()
    {
        var playback = _playback!;
        MonthText.Text = _month.ToDateTime(TimeOnly.MinValue).ToString("MMMM yyyy", Portuguese);
        NextMonthButton.IsEnabled = _month < FirstOfMonth(playback.Today);
        var focused = (Keyboard.FocusedElement as RadioButton)?.Tag as DateOnly?;
        DayGrid.Children.Clear();
        foreach (var name in new[] { "D", "S", "T", "Q", "Q", "S", "S" })
            DayGrid.Children.Add(new TextBlock
            {
                Text = name, Style = (Style)FindResource("Quiet"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center
            });
        for (var blank = 0; blank < (int)_month.DayOfWeek; blank++)
            DayGrid.Children.Add(new Border());
        for (var day = _month; day.Month == _month.Month; day = day.AddDays(1))
        {
            var chosen = day;
            var recorded = playback.Days.Contains(day);
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = day.Day.ToString(), HorizontalAlignment = HorizontalAlignment.Center });
            var dot = new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, Margin = new Thickness(0, 1, 0, 0), Opacity = recorded ? 1 : 0 };
            content.Children.Add(dot);
            var button = new RadioButton
            {
                Content = content,
                Tag = day,
                GroupName = "RecordingDay",
                Style = (Style)FindResource("FlatButton"),
                Padding = new Thickness(2, 4, 2, 3),
                IsChecked = day == playback.Day,
                IsEnabled = day <= playback.Today && playback.DaysState == LoadState.Ready
            };
            dot.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = button });
            if (!recorded && day != playback.Day)
                button.SetResourceReference(ForegroundProperty, "TextMuted");
            AutomationProperties.SetName(button, day.ToDateTime(TimeOnly.MinValue).ToString("d 'de' MMMM", Portuguese) + (recorded ? ", com gravações" : ", sem gravações"));
            button.Checked += (_, _) =>
            {
                if (!_refreshing)
                    // Fora desta chamada, porque escolher o dia refaz o calendário.
                    Dispatcher.BeginInvoke(() => _playback?.SelectDay(chosen));
            };
            DayGrid.Children.Add(button);
            if (focused == day)
                button.Focus();
        }
    }

    private void RefreshSpans()
    {
        var playback = _playback!;
        var (start, end) = playback.DayRange(playback.Day);
        var motions = MotionsTab.IsChecked == true;
        object source = motions ? playback.Motions : playback.Spans;
        if (!ReferenceEquals(_shownRows, source))
        {
            _shownRows = source;
            SpanList.ItemsSource = motions
                ? playback.Motions.Select(item => new Row(item.Start, item.End, item)).ToArray()
                : playback.Spans.Select(span => new Row(span.Start, span.End, null, span.Type)).ToArray();
        }
        Timeline.Show(start, end, playback.Spans, playback.Motions);
        SpansTitle.Text = playback.DaysState != LoadState.Ready ? "" : motions ? MotionsTitle(playback)
            : playback.RecordingsState != LoadState.Ready ? ""
            : playback.Spans.Count == 1 ? "1 trecho" : $"{playback.Spans.Count} trechos";
    }

    private static string MotionsTitle(PlaybackController playback)
    {
        var count = playback.Motions.Count switch { 0 => "", 1 => "1 movimento", var many => $"{many} movimentos" };
        return playback.MotionState switch
        {
            MotionState.Loading => "Buscando movimentos...",
            MotionState.Failed => ("Não foi possível buscar o histórico de movimentos. " + (count.Length > 0 ? count + " pelo cartão." : "")).Trim(),
            MotionState.Expired => $"O histórico guarda {MotionEvents.DaysKept} dias. " + (count.Length > 0 ? count + " pelo cartão." : "Este dia é mais antigo."),
            _ => count.Length > 0 ? count : "Nenhum movimento neste dia"
        };
    }

    private void RefreshPosition()
    {
        var position = _playback?.Position;
        Timeline.MoveTo(position);
        PositionText.Text = position is { } time
            ? DateTimeOffset.FromUnixTimeMilliseconds(time).ToLocalTime().ToString("dd/MM  HH:mm:ss", Portuguese) : "";
        if (SpanList.ItemsSource is not Row[] rows)
            return;
        if (_playback is not { } playback || playback.State != PlaybackState.Playing && playback.Unrecorded is null)
            return;
        var current = MotionsTab.IsChecked == true ? Array.Find(rows, row => row.Motion == playback.CurrentMotion)
            : Array.FindLast(rows, row => row.Start <= position && position < row.End);
        if (current is null || ReferenceEquals(SpanList.SelectedItem, current))
            return;
        _refreshing = true;
        SpanList.SelectedItem = current;
        SpanList.ScrollIntoView(current);
        _refreshing = false;
    }

    private static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    private void ShowMonth(int change)
    {
        if (_playback is null)
            return;
        _month = _month.AddMonths(change);
        _refreshing = true;
        RefreshCalendar();
        _refreshing = false;
    }

    private void SpanList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && SpanList.SelectedItem is Row row)
            Play(row);
    }

    /// <summary>Clicar no item já escolhido o toca de novo.</summary>
    private void SpanList_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(SpanList, source) is ListBoxItem { IsSelected: true, DataContext: Row row })
            Play(row);
    }

    private void Play(Row row)
    {
        if (row.Motion is { } motion)
            _playback?.PlayMotion(motion);
        else
            _playback?.PlayFrom(row.Start);
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_playback is null || _refreshing)
            return;
        _refreshing = true;
        RefreshSpans();
        _refreshing = false;
        RefreshPosition();
    }

    private void GoToMotion(bool next)
    {
        if ((next ? _playback?.NextMotion : _playback?.PreviousMotion) is { } motion)
            _playback!.PlayMotion(motion);
    }

    /// <summary>Mostra horário e foto do movimento sob o mouse.</summary>
    private async void PointAt(Motion? motion, double x)
    {
        _pointed = motion;
        PhotoPopup.IsOpen = false;
        PhotoPreview.Source = null;
        PhotoPreview.Visibility = Visibility.Collapsed;
        if (motion is null)
            return;
        PhotoText.Text = $"Movimento às {Clock(motion.Start)}" + (motion.Recorded ? "" : ", sem gravação no cartão");
        PlacePopup(x, 40);
        PhotoPopup.IsOpen = true;
        if (motion.Photo is null)
            return;
        // Passar o mouse por várias marcas não deve baixar todas as fotos.
        await Task.Delay(150);
        if (_pointed != motion || await _photos.Get(motion.Photo) is not { } photo || _pointed != motion)
            return;
        PhotoPreview.Source = photo;
        PhotoPreview.Visibility = Visibility.Visible;
        PlacePopup(x, 170);
    }

    private void PlacePopup(double x, double height)
    {
        PhotoPopup.HorizontalOffset = Math.Clamp(x - 116, 0, Math.Max(0, Timeline.ActualWidth - 232));
        PhotoPopup.VerticalOffset = -height - 6;
    }

    /// <summary>No lugar do vídeo, a foto de um movimento que o cartão não tem.</summary>
    private async void ShowPhoto(Motion? motion)
    {
        if (_shownPhoto == motion)
            return;
        _shownPhoto = motion;
        MotionPhoto.Source = null;
        MotionPhoto.Visibility = Visibility.Collapsed;
        MessagePanel.VerticalAlignment = VerticalAlignment.Center;
        MessagePanel.Background = null;
        if (motion?.Photo is null || await _photos.Get(motion.Photo) is not { } photo || _shownPhoto != motion)
            return;
        MotionPhoto.Source = photo;
        MotionPhoto.Visibility = Visibility.Visible;
        MessagePanel.VerticalAlignment = VerticalAlignment.Bottom;
        MessagePanel.SetResourceReference(Panel.BackgroundProperty, "Glass");
    }

    private void RefreshView()
    {
        ZoomInButton.IsEnabled = Timeline.CanZoomIn;
        ZoomOutButton.IsEnabled = WholeDayButton.IsEnabled = Timeline.CanZoomOut;
        var (from, to) = Timeline.View;
        ViewText.Text = Timeline.CanZoomOut ? $"{Clock(from)[..5]} – {Clock(to)[..5]}" : "";
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Timeline.Zoom(ZoomStep);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Timeline.Zoom(1 / ZoomStep);
    private void WholeDay_Click(object sender, RoutedEventArgs e) => Timeline.ShowDay();
    private void PreviousMotion_Click(object sender, RoutedEventArgs e) => GoToMotion(false);
    private void NextMotion_Click(object sender, RoutedEventArgs e) => GoToMotion(true);

    private void PreviousMonth_Click(object sender, RoutedEventArgs e) => ShowMonth(-1);
    private void NextMonth_Click(object sender, RoutedEventArgs e) => ShowMonth(1);
    private void BackButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    private void PlayButton_Click(object sender, RoutedEventArgs e) => _playback?.TogglePause();
    private void Backward_Click(object sender, RoutedEventArgs e) => _playback?.Skip(-10_000);
    private void Forward_Click(object sender, RoutedEventArgs e) => _playback?.Skip(10_000);

    // Checked, e não Click: leitores de tela marcam a opção sem clicar.
    private void FastButton_Changed(object sender, RoutedEventArgs e)
    {
        if (!_refreshing)
            _playback?.SetSpeed(FastButton.IsChecked == true ? 4 : 1);
    }

    private void SoundButton_Changed(object sender, RoutedEventArgs e)
    {
        if (!_refreshing)
            _playback?.SetMuted(SoundButton.IsChecked != true);
    }

    private void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playback?.State == PlaybackState.Failed)
            _playback.TogglePause();
        else if (_playback is { Days.Count: 0 })
            _playback.Load();
        else
            _playback?.Reload();
    }

    private static string Clock(long time) => DateTimeOffset.FromUnixTimeMilliseconds(time).ToLocalTime().ToString("HH:mm:ss");

    private sealed class Row(long start, long end, Motion? motion, string type = "")
    {
        public long Start => start;
        public long End => end;
        public Motion? Motion => motion;
        public string Time => motion is null ? $"{Clock(start)} – {Clock(end)}" : Clock(start);
        public string Detail => motion is null ? Kind + " · " + Length : motion.Recorded ? Length : "Sem gravação";
        public string Name => $"{Time}, {Detail}";

        // Tipos vistos nas câmeras; os outros aparecem como vieram.
        private string Kind => type switch { "alarm" => "Movimento", "allday" => "Contínua", "" => "Gravação", _ => type };

        private string Length => TimeSpan.FromMilliseconds(end - start) is var length && length.TotalHours >= 1
            ? $"{(int)length.TotalHours} h {length.Minutes:00}" : length.TotalMinutes >= 1
            ? $"{(int)length.TotalMinutes} min" : $"{(int)length.TotalSeconds} s";
    }
}
