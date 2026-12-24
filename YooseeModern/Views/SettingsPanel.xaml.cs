using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YooseeModern.Core;

namespace YooseeModern.Views;

public partial class SettingsPanel : UserControl
{
    private AppSettings _settings = new();
    private bool _confirmLogout;
    private bool _opening;

    public SettingsPanel() => InitializeComponent();

    public event Action? Closed;
    public event Action? LogoutRequested;
    public event Action? LogFolderRequested;
    /// <summary>Uma preferência mudou e já está em vigor no objeto recebido em <see cref="Open"/>.</summary>
    public event Action? SettingsChanged;

    public void Open(AppSettings settings, string account)
    {
        _opening = true;
        _settings = settings;
        AccountText.Text = account;
        PauseSwitch.IsChecked = settings.PauseWhenMinimized;
        LogSwitch.IsChecked = settings.LogEnabled;
        _confirmLogout = false;
        LogoutButton.Content = "Sair da conta";
        if (ThemeButtons.Children.Count == 0)
            CreateThemeButtons();
        foreach (RadioButton button in ThemeButtons.Children)
            button.IsChecked = (string)button.Tag == ThemeManager.Current;
        _opening = false;
        Visibility = Visibility.Visible;
        CloseButton.Focus();
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        Closed?.Invoke();
    }

    private void CreateThemeButtons()
    {
        foreach (var (id, name) in ThemeManager.List())
        {
            var button = new RadioButton
            {
                Content = name,
                Tag = id,
                GroupName = "Theme",
                Style = (Style)FindResource("FlatButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 4)
            };
            button.Checked += (_, _) =>
            {
                if (_opening)
                    return;
                ThemeManager.Apply(id);
                _settings.Theme = id;
                SettingsChanged?.Invoke();
            };
            ThemeButtons.Children.Add(button);
        }
    }

    private void Switch_Changed(object sender, RoutedEventArgs e)
    {
        if (_opening)
            return;
        _settings.PauseWhenMinimized = PauseSwitch.IsChecked == true;
        _settings.LogEnabled = LogSwitch.IsChecked == true;
        SettingsChanged?.Invoke();
    }

    private void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_confirmLogout)
        {
            LogoutRequested?.Invoke();
            return;
        }
        _confirmLogout = true;
        LogoutButton.Content = "Clique de novo para sair";
    }

    private void AdvancedButton_Click(object sender, RoutedEventArgs e)
    {
        var show = AdvancedPanel.Visibility != Visibility.Visible;
        AdvancedPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AdvancedIcon.Text = show ? "\uE70D" : "\uE76C";
    }

    private void LogFolderButton_Click(object sender, RoutedEventArgs e) => LogFolderRequested?.Invoke();
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    private void Shade_MouseDown(object sender, MouseButtonEventArgs e) => Close();
}
