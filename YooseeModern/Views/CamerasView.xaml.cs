using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using YooseeModern.Core;
using YooseeModern.Video;

namespace YooseeModern.Views;

public partial class CamerasView : UserControl
{
    private readonly ObservableCollection<CameraRow> _rows = [];
    private readonly CameraTile[] _tiles;
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _barTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private WallController? _wall;
    private Point? _pressed;
    private bool _paused;
    private bool _sidebarHidden;
    private bool _fullScreen;

    public CamerasView()
    {
        InitializeComponent();
        _tiles = Enumerable.Range(0, CameraWall.MaxTiles).Select(CreateTile).ToArray();
        foreach (var layout in CameraWall.Layouts)
        {
            var button = new RadioButton
            {
                Content = layout.ToString(),
                Tag = layout,
                GroupName = "Layout",
                Style = (Style)FindResource("FlatButton"),
                FontFamily = (System.Windows.Media.FontFamily)FindResource("SignFont"),
                FontSize = 15,
                MinWidth = 36,
                ToolTip = layout == 1 ? "Uma câmera" : $"{layout} câmeras"
            };
            System.Windows.Automation.AutomationProperties.SetName(button, "Grade de " + layout);
            // Checked, e não Click: leitores de tela marcam a opção sem clicar.
            button.Checked += (_, _) =>
            {
                if (_wall is not null && _wall.Wall.Layout != layout)
                    _wall.SetLayout(layout);
            };
            LayoutButtons.Children.Add(button);
        }

        CollectionViewSource.GetDefaultView(_rows).Filter = item =>
            ((CameraRow)item).Name.Contains(SearchBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
        CameraList.ItemsSource = _rows;
        _noticeTimer.Tick += (_, _) => HideNotice();
        _barTimer.Tick += (_, _) => HideBarInFullScreen();
    }

    public event Action? SettingsRequested;
    public event Action? FullScreenToggled;
    public event Action? RetryRequested;
    public event Action? LoginRequested;
    public event Action? RecordingsRequested;
    public event Action<bool>? SidebarToggled;

    public void Attach(WallController wall)
    {
        _wall = wall;
        wall.Changed += Refresh;
        wall.Notice += ShowPassingNotice;
        Refresh();
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        Refresh();
    }

    public void SetSidebarHidden(bool hidden)
    {
        _sidebarHidden = hidden;
        ArrangeChrome();
    }

    public void SetFullScreen(bool fullScreen)
    {
        _fullScreen = fullScreen;
        ArrangeChrome();
        if (fullScreen)
            _barTimer.Start();
        else
            _barTimer.Stop();
    }

    public void ShowNotice(string text, bool canRetry = false, bool canLogin = false)
    {
        _noticeTimer.Stop();
        NoticeText.Text = text;
        NoticeRetryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
        NoticeLoginButton.Visibility = canLogin ? Visibility.Visible : Visibility.Collapsed;
        NoticeBar.Visibility = Visibility.Visible;
    }

    public void HideNotice()
    {
        _noticeTimer.Stop();
        NoticeBar.Visibility = Visibility.Collapsed;
    }

    public void ToggleExpanded()
    {
        if (_wall is null)
            return;
        // Com um só quadro, a câmera já ocupa a grade inteira.
        _wall.SetExpanded(!_wall.Wall.Expanded && _wall.Wall.Layout > 1);
    }

    private void ShowPassingNotice(string text)
    {
        ShowNotice(text);
        _noticeTimer.Start();
    }

    private CameraTile CreateTile(int slot)
    {
        var tile = new CameraTile(slot);
        tile.Picked += picked => _wall?.Select(picked);
        tile.ExpandToggled += ToggleExpanded;
        tile.RetryRequested += retried => _wall?.Retry(retried);
        tile.Dropped += (id, target) => _wall?.Place(id, target);
        Tiles.Children.Add(tile);
        return tile;
    }

    private void Refresh()
    {
        if (_wall is null)
            return;
        var wall = _wall.Wall;
        var (columns, rows) = wall.Expanded ? (1, 1) : CameraWall.Shape(wall.Layout);
        Tiles.Columns = columns;
        Tiles.Rows = rows;
        for (var slot = 0; slot < _tiles.Length; slot++)
        {
            var visible = slot < wall.Layout && (!wall.Expanded || slot == wall.Selected);
            _tiles[slot].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            _tiles[slot].Show(_wall.DeviceAt(slot), slot < wall.Layout ? _wall.FeedAt(slot) : null,
                slot == wall.Selected, _wall.SoundOn, _paused);
        }
        foreach (RadioButton button in LayoutButtons.Children)
            button.IsChecked = (int)button.Tag == wall.Layout;
        RefreshList();
        RefreshBar();
    }

    private void RefreshList()
    {
        var devices = _wall!.Devices;
        if (!_rows.Select(row => row.Id).SequenceEqual(devices.Select(device => device.DeviceId)))
        {
            _rows.Clear();
            foreach (var device in devices)
                _rows.Add(new CameraRow(device.DeviceId, device.Name));
        }
        foreach (var row in _rows)
        {
            var slot = _wall.Wall.IndexOf(row.Id);
            var open = slot >= 0 && slot < _wall.Wall.Layout;
            row.Status = (open, _wall.LastState(row.Id)) switch
            {
                (true, FeedState.Live) => $"Ao vivo no quadro {slot + 1}",
                (true, FeedState.Connecting) => "Conectando...",
                (_, FeedState.Offline) => "Offline",
                (true, _) => $"No quadro {slot + 1}",
                _ => "Fora da grade"
            };
        }
        RefreshEmptyList();
    }

    private void RefreshEmptyList()
    {
        var empty = _rows.Count == 0 ? "Nenhuma câmera nesta conta"
            : CollectionViewSource.GetDefaultView(_rows).IsEmpty ? "Nenhuma câmera com esse nome" : null;
        EmptyListText.Text = empty ?? "";
        EmptyListText.Visibility = empty is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshBar()
    {
        var wall = _wall!;
        var device = wall.DeviceAt(wall.Wall.Selected);
        var feed = wall.SelectedFeed;
        var live = feed?.CanControl == true;
        SelectedName.Text = device?.Name ?? "Nenhuma câmera selecionada";
        SelectedStatus.Text = device is null ? "Abra uma câmera para usar os controles"
            : live ? feed!.Quality == VideoQuality.High ? "Ao vivo em HD" : "Ao vivo"
            : feed?.State == FeedState.Offline ? "Offline. Os controles voltam quando ela reconectar"
            : _paused ? "Vídeo pausado"
            : "Conectando...";
        SelectedStatus.SetResourceReference(TextBlock.ForegroundProperty,
            feed?.State == FeedState.Offline ? "Failure" : "TextMuted");
        MoveButtons.IsEnabled = live;
        SoundButton.IsEnabled = live;
        SoundButton.IsChecked = wall.SoundOn;
        QualityButton.IsEnabled = live && wall.CanChooseQuality;
        QualityButton.IsChecked = wall.SelectedHighQuality;
        QualityButton.ToolTip = wall.CanChooseQuality ? "Mais nitidez, com mais uso de memória e internet" : "Uma câmera sozinha na tela já usa HD";
        RecordingsButton.IsEnabled = device is not null && wall.Online;
        ExpandButton.IsEnabled = device is not null && wall.Wall.Layout > 1;
        ExpandButton.Content = wall.Wall.Expanded ? "Voltar à grade" : "Ampliar";
        CloseButton.IsEnabled = device is not null;
        CloseAllButton.IsEnabled = device is not null;
    }

    private void ArrangeChrome()
    {
        Sidebar.Visibility = _sidebarHidden || _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        ShowSidebarButton.Visibility = _sidebarHidden ? Visibility.Visible : Visibility.Collapsed;
        TopBar.Visibility = _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        Tiles.Margin = _fullScreen ? new Thickness(0) : new Thickness(8, 0, 8, 8);
        ControlBar.Visibility = Visibility.Visible;
        Cursor = null;
    }

    private void HideBarInFullScreen()
    {
        _barTimer.Stop();
        if (!_fullScreen || ControlBar.IsMouseOver)
            return;
        // Os atalhos continuam valendo depois que o botão com foco some.
        if (ControlBar.IsKeyboardFocusWithin)
            Focus();
        ControlBar.Visibility = Visibility.Collapsed;
        Cursor = Cursors.None;
    }

    private Point _lastMouse;

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (!_fullScreen)
            return;
        // Mostrar a barra muda o layout e gera um movimento falso: só conta se o ponteiro andou.
        var position = PointToScreen(e.GetPosition(this));
        if (position == _lastMouse)
            return;
        _lastMouse = position;
        ShowBarInFullScreen();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_fullScreen && e.Key == Key.Tab)
            ShowBarInFullScreen();
    }

    private void ShowBarInFullScreen()
    {
        ControlBar.Visibility = Visibility.Visible;
        Cursor = null;
        _barTimer.Stop();
        _barTimer.Start();
    }

    private void Camera_Click(object sender, RoutedEventArgs e) => _wall?.Open(((CameraRow)((Button)sender).DataContext).Id);

    private void Camera_MouseDown(object sender, MouseButtonEventArgs e) => _pressed = e.GetPosition(this);

    private void Camera_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressed is not { } start || !CameraDrag.Moved(start, e.GetPosition(this)))
            return;
        _pressed = null;
        var button = (Button)sender;
        button.ReleaseMouseCapture();
        CameraDrag.Start(button, ((CameraRow)button.DataContext).Id);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        CollectionViewSource.GetDefaultView(_rows).Refresh();
        RefreshEmptyList();
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        SetSidebarHidden(!_sidebarHidden);
        SidebarToggled?.Invoke(_sidebarHidden);
    }

    private void Move_Click(object sender, RoutedEventArgs e) => _wall?.Move(int.Parse((string)((Button)sender).Tag));

    private void SoundButton_Changed(object sender, RoutedEventArgs e)
    {
        if (_wall is not null && SoundButton.IsChecked != _wall.SoundOn)
            _wall.ToggleSound();
    }

    private void QualityButton_Changed(object sender, RoutedEventArgs e)
    {
        if (_wall is not null && QualityButton.IsChecked != _wall.SelectedHighQuality)
            _wall.ToggleHighQuality();
    }

    private void ExpandButton_Click(object sender, RoutedEventArgs e) => ToggleExpanded();
    private void RecordingsButton_Click(object sender, RoutedEventArgs e) => RecordingsRequested?.Invoke();
    private void CloseButton_Click(object sender, RoutedEventArgs e) => _wall?.Close(_wall.Wall.Selected);
    private void CloseAllButton_Click(object sender, RoutedEventArgs e) => _wall?.CloseAll();
    private void SettingsButton_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void FullScreenButton_Click(object sender, RoutedEventArgs e) => FullScreenToggled?.Invoke();
    private void NoticeRetryButton_Click(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();
    private void NoticeLoginButton_Click(object sender, RoutedEventArgs e) => LoginRequested?.Invoke();
}

public sealed class CameraRow(string id, string name) : INotifyPropertyChanged
{
    private string _status = "";

    public string Id { get; } = id;
    public string Name { get; } = name;

    public string Status
    {
        get => _status;
        set
        {
            if (_status == value)
                return;
            _status = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
