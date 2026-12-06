using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using HarnessProxy.Themes;
using HarnessProxy.ViewModels;

namespace HarnessProxy;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _isCatalogTagsOpen;
    private int _catalogDrawerAnimSeq;

    public event Action? HiddenToTray;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        ProxyPasswordBox.Password = vm.ProxyPass;
        StateChanged += (_, _) => OnStateChanged();
        SourceInitialized += (_, _) => ThemeManager.AttachWindow(this);
        PreviewMouseDown += Window_PreviewMouseDown;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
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

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedPage) &&
            !string.Equals(_vm.SelectedPage, "catalog", StringComparison.OrdinalIgnoreCase))
        {
            SetCatalogTagsOpen(false, animate: false);
        }
    }

    private void CatalogSearchBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        SetCatalogTagsOpen(true);

    private void CatalogSearchBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isCatalogTagsOpen)
            SetCatalogTagsOpen(true);
    }

    private void CatalogSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SetCatalogTagsOpen(false);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void CatalogSearchCard_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
            SetCatalogTagsOpen(false);
    }

    private void CatalogQuickTag_Click(object sender, RoutedEventArgs e)
    {
        SetCatalogTagsOpen(false);
        Dispatcher.BeginInvoke(() =>
        {
            if (CatalogSearchBox.IsKeyboardFocused)
                CatalogSearchBox.CaretIndex = CatalogSearchBox.Text.Length;
        }, DispatcherPriority.Input);
    }

    private void CatalogClearSearch_Click(object sender, RoutedEventArgs e)
    {
        CatalogSearchBox.Focus();
        SetCatalogTagsOpen(true);
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsDescendantOf(e.OriginalSource as DependencyObject, CatalogSearchCard))
            return;

        if (_isCatalogTagsOpen)
            SetCatalogTagsOpen(false);

        if (CatalogSearchBox.IsKeyboardFocusWithin)
            Keyboard.ClearFocus();
    }

    private static bool IsDescendantOf(DependencyObject? source, DependencyObject ancestor)
    {
        var current = source;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
                return true;

            var parent = current is Visual or Visual3D ? VisualTreeHelper.GetParent(current) : null;
            current = parent ?? LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void SetCatalogTagsOpen(bool open, bool animate = true)
    {
        if (open == _isCatalogTagsOpen && animate)
            return;

        _isCatalogTagsOpen = open;
        int seq = ++_catalogDrawerAnimSeq;

        if (!animate)
        {
            CatalogTagsDrawer.BeginAnimation(HeightProperty, null);
            CatalogTagsDrawer.BeginAnimation(OpacityProperty, null);
            CatalogTagsTranslate.BeginAnimation(TranslateTransform.YProperty, null);

            if (open)
            {
                CatalogTagsDrawer.Visibility = Visibility.Visible;
                CatalogTagsDrawer.Height = double.NaN;
                CatalogTagsDrawer.Opacity = 1;
                CatalogTagsTranslate.Y = 0;
            }
            else
            {
                CatalogTagsDrawer.Height = 0;
                CatalogTagsDrawer.Opacity = 0;
                CatalogTagsTranslate.Y = -6;
                CatalogTagsDrawer.Visibility = Visibility.Collapsed;
            }
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (open)
        {
            bool wasVisible = CatalogTagsDrawer.Visibility == Visibility.Visible;
            double startHeight = wasVisible ? CatalogTagsDrawer.ActualHeight : 0;
            double startOpacity = wasVisible ? CatalogTagsDrawer.Opacity : 0;
            double startY = wasVisible ? CatalogTagsTranslate.Y : -6;

            CatalogTagsDrawer.BeginAnimation(HeightProperty, null);
            CatalogTagsDrawer.BeginAnimation(OpacityProperty, null);
            CatalogTagsTranslate.BeginAnimation(TranslateTransform.YProperty, null);

            CatalogTagsDrawer.Height = startHeight;
            CatalogTagsDrawer.Opacity = startOpacity;
            CatalogTagsTranslate.Y = startY;
            CatalogTagsDrawer.Visibility = Visibility.Visible;
            CatalogTagsDrawer.UpdateLayout();

            double availWidth = CatalogSearchStack.ActualWidth > 0
                ? CatalogSearchStack.ActualWidth
                : (CatalogSearchCard.ActualWidth > 24 ? CatalogSearchCard.ActualWidth - 24 : 500);
            CatalogTagsContent.Measure(new Size(availWidth, double.PositiveInfinity));
            double targetHeight = CatalogTagsContent.DesiredSize.Height;

            if (targetHeight <= 0)
            {
                CatalogTagsDrawer.Height = double.NaN;
                CatalogTagsDrawer.Opacity = 1;
                CatalogTagsTranslate.Y = 0;
                return;
            }

            var heightAnim = new DoubleAnimation(startHeight, targetHeight, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = ease
            };
            heightAnim.Completed += (_, _) =>
            {
                if (_catalogDrawerAnimSeq != seq || !_isCatalogTagsOpen) return;
                CatalogTagsDrawer.BeginAnimation(HeightProperty, null);
                CatalogTagsDrawer.Height = double.NaN;
            };

            var opacityAnim = new DoubleAnimation(startOpacity, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = ease
            };
            opacityAnim.Completed += (_, _) =>
            {
                if (_catalogDrawerAnimSeq != seq || !_isCatalogTagsOpen) return;
                CatalogTagsDrawer.BeginAnimation(OpacityProperty, null);
                CatalogTagsDrawer.Opacity = 1;
            };

            var slideAnim = new DoubleAnimation(startY, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = ease
            };
            slideAnim.Completed += (_, _) =>
            {
                if (_catalogDrawerAnimSeq != seq || !_isCatalogTagsOpen) return;
                CatalogTagsTranslate.BeginAnimation(TranslateTransform.YProperty, null);
                CatalogTagsTranslate.Y = 0;
            };

            CatalogTagsDrawer.BeginAnimation(HeightProperty, heightAnim);
            CatalogTagsDrawer.BeginAnimation(OpacityProperty, opacityAnim);
            CatalogTagsTranslate.BeginAnimation(TranslateTransform.YProperty, slideAnim);
        }
        else
        {
            if (CatalogTagsDrawer.Visibility != Visibility.Visible)
            {
                CatalogTagsDrawer.Height = 0;
                CatalogTagsDrawer.Opacity = 0;
                CatalogTagsTranslate.Y = -6;
                return;
            }

            double startHeight = CatalogTagsDrawer.ActualHeight;
            double startOpacity = CatalogTagsDrawer.Opacity;
            double startY = CatalogTagsTranslate.Y;

            CatalogTagsDrawer.BeginAnimation(HeightProperty, null);
            CatalogTagsDrawer.BeginAnimation(OpacityProperty, null);
            CatalogTagsTranslate.BeginAnimation(TranslateTransform.YProperty, null);

            CatalogTagsDrawer.Height = startHeight;
            CatalogTagsDrawer.Opacity = startOpacity;
            CatalogTagsTranslate.Y = startY;

            var heightAnim = new DoubleAnimation(startHeight, 0, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = ease
            };
            heightAnim.Completed += (_, _) =>
            {
                if (_catalogDrawerAnimSeq != seq || _isCatalogTagsOpen) return;
                CatalogTagsDrawer.BeginAnimation(HeightProperty, null);
                CatalogTagsDrawer.Height = 0;
                CatalogTagsDrawer.Visibility = Visibility.Collapsed;
            };

            var opacityAnim = new DoubleAnimation(startOpacity, 0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = ease
            };

            var slideAnim = new DoubleAnimation(startY, -6, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = ease
            };

            CatalogTagsDrawer.BeginAnimation(HeightProperty, heightAnim);
            CatalogTagsDrawer.BeginAnimation(OpacityProperty, opacityAnim);
            CatalogTagsTranslate.BeginAnimation(TranslateTransform.YProperty, slideAnim);
        }
    }
}
