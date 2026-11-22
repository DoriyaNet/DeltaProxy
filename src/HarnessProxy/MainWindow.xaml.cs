using System.ComponentModel;
using System.Windows;
using HarnessProxy.Themes;
using HarnessProxy.ViewModels;

namespace HarnessProxy;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public event Action? HiddenToTray;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        ProxyPasswordBox.Password = vm.ProxyPass;
        StateChanged += (_, _) => OnStateChanged();
        SourceInitialized += (_, _) => ThemeManager.AttachWindow(this);
    }

    private void ProxyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e) =>
        _vm.ProxyPass = ProxyPasswordBox.Password;

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnStateChanged()
    {
        // 最大化时 WindowChrome 会让窗口超出屏幕边缘，补偿边距
        RootBorder.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_vm.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            HiddenToTray?.Invoke();
            return;
        }

        if (Application.Current is App app)
        {
            e.Cancel = true;
            app.ExitApp();
        }
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }
}
