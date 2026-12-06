using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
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
    private readonly Dictionary<string, (int Order, FrameworkElement Element)> _pages;
    private readonly Dictionary<string, RadioButton> _navButtons;
    private string _currentPageKey;
    private int _pageAnimSeq;
    private bool _navIndicatorInitialized;
    private bool _isCatalogTagsOpen;
    private int _catalogDrawerAnimSeq;

    public event Action? HiddenToTray;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();

        _pages = new Dictionary<string, (int Order, FrameworkElement Element)>(StringComparer.OrdinalIgnoreCase)
        {
            ["home"] = (0, PageHome),
            ["catalog"] = (1, PageCatalog),
            ["stats"] = (2, PageStats),
            ["logs"] = (3, PageLogs),
            ["settings"] = (4, PageSettings),
            ["about"] = (5, PageAbout),
        };
        _navButtons = new Dictionary<string, RadioButton>(StringComparer.OrdinalIgnoreCase)
        {
            ["home"] = NavHome,
            ["catalog"] = NavCatalog,
            ["stats"] = NavStats,
            ["logs"] = NavLogs,
            ["settings"] = NavSettings,
            ["about"] = NavAbout,
        };
        _currentPageKey = NormalizePageKey(_vm.SelectedPage);
        InitializePagesImmediate(_currentPageKey);

        ProxyPasswordBox.Password = vm.ProxyPass;
        StateChanged += (_, _) => OnStateChanged();
        SourceInitialized += (_, _) => ThemeManager.AttachWindow(this);
        Loaded += (_, _) =>
        {
            UpdateNavIndicator(_currentPageKey, animate: false);
            AnimateWindowEntrance();
        };
        NavHost.Loaded += (_, _) => UpdateNavIndicator(_currentPageKey, animate: false);
        NavHost.SizeChanged += (_, _) => UpdateNavIndicator(_currentPageKey, animate: false);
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
        AnimateWindowEntrance();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.SelectedPage):
            {
                var target = NormalizePageKey(_vm.SelectedPage);
                TransitionToPage(target);
                UpdateNavIndicator(target, animate: true);
                if (!string.Equals(target, "catalog", StringComparison.OrdinalIgnoreCase))
                    SetCatalogTagsOpen(false, animate: false);
                break;
            }
            case nameof(MainViewModel.SelectedCategory):
                AnimateServicesList();
                break;
            case nameof(MainViewModel.Theme):
                AnimateThemeSwitch();
                break;
            case nameof(MainViewModel.SearchResults):
                if (string.Equals(_currentPageKey, "catalog", StringComparison.OrdinalIgnoreCase) &&
                    _vm.SearchResults.Count > 0)
                {
                    AnimateCatalogResults();
                }
                break;
        }
    }

    private string NormalizePageKey(string? pageKey) =>
        !string.IsNullOrWhiteSpace(pageKey) && _pages.ContainsKey(pageKey) ? pageKey : "home";

    private void InitializePagesImmediate(string activeKey)
    {
        foreach (var (key, (_, el)) in _pages)
        {
            ClearPageAnimations(el);
            if (string.Equals(key, activeKey, StringComparison.OrdinalIgnoreCase))
            {
                el.Visibility = Visibility.Visible;
                el.Opacity = 1;
                el.IsHitTestVisible = true;
                Panel.SetZIndex(el, 2);
            }
            else
            {
                el.Visibility = Visibility.Collapsed;
                el.Opacity = 1;
                el.IsHitTestVisible = false;
                Panel.SetZIndex(el, 0);
            }
        }
    }

    private static void ClearPageAnimations(FrameworkElement el)
    {
        el.BeginAnimation(OpacityProperty, null);
        if (el.RenderTransform is TranslateTransform tt)
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            tt.X = 0;
            tt.Y = 0;
        }
    }

    private void TransitionToPage(string targetKey)
    {
        if (string.Equals(targetKey, _currentPageKey, StringComparison.OrdinalIgnoreCase))
            return;

        var oldKey = _currentPageKey;
        _currentPageKey = targetKey;

        if (!_pages.TryGetValue(oldKey, out var oldEntry) || !_pages.TryGetValue(targetKey, out var newEntry))
        {
            InitializePagesImmediate(targetKey);
            return;
        }

        int seq = ++_pageAnimSeq;
        int dir = newEntry.Order >= oldEntry.Order ? 1 : -1;

        foreach (var (key, (_, el)) in _pages)
        {
            if (string.Equals(key, oldKey, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
                continue;

            ClearPageAnimations(el);
            el.Visibility = Visibility.Collapsed;
            el.Opacity = 1;
            el.IsHitTestVisible = false;
            Panel.SetZIndex(el, 0);
        }

        var oldEl = oldEntry.Element;
        var newEl = newEntry.Element;

        // 旧页面淡出并轻微小幅反方向退场
        if (oldEl.Visibility == Visibility.Visible)
        {
            var oldTt = oldEl.RenderTransform as TranslateTransform;
            double oldStartOpacity = oldEl.Opacity;
            oldEl.BeginAnimation(OpacityProperty, null);
            oldEl.Opacity = oldStartOpacity;
            oldEl.IsHitTestVisible = false;
            Panel.SetZIndex(oldEl, 1);

            var outEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fadeOut = new DoubleAnimation(oldStartOpacity, 0, TimeSpan.FromMilliseconds(115))
            {
                EasingFunction = outEase
            };
            fadeOut.Completed += (_, _) =>
            {
                if (_pageAnimSeq != seq && string.Equals(_currentPageKey, oldKey, StringComparison.OrdinalIgnoreCase))
                    return;
                if (!string.Equals(_currentPageKey, oldKey, StringComparison.OrdinalIgnoreCase))
                {
                    ClearPageAnimations(oldEl);
                    oldEl.Visibility = Visibility.Collapsed;
                    oldEl.Opacity = 1;
                    Panel.SetZIndex(oldEl, 0);
                }
            };
            oldEl.BeginAnimation(OpacityProperty, fadeOut);

            if (oldTt is not null)
            {
                double curY = oldTt.Y;
                oldTt.BeginAnimation(TranslateTransform.YProperty, null);
                oldTt.Y = curY;
                var slideOut = new DoubleAnimation(curY, -dir * 10, TimeSpan.FromMilliseconds(140))
                {
                    EasingFunction = outEase
                };
                oldTt.BeginAnimation(TranslateTransform.YProperty, slideOut);
            }
        }

        // 新页面从方向侧滑入并淡入
        ClearPageAnimations(newEl);
        newEl.Visibility = Visibility.Visible;
        newEl.IsHitTestVisible = true;
        newEl.Opacity = 0;
        Panel.SetZIndex(newEl, 2);

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        fadeIn.Completed += (_, _) =>
        {
            if (_pageAnimSeq != seq) return;
            newEl.BeginAnimation(OpacityProperty, null);
            newEl.Opacity = 1;
        };
        newEl.BeginAnimation(OpacityProperty, fadeIn);

        if (newEl.RenderTransform is TranslateTransform newTt)
        {
            newTt.Y = dir * 16;
            var slideIn = new DoubleAnimation(dir * 16, 0, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }
            };
            slideIn.Completed += (_, _) =>
            {
                if (_pageAnimSeq != seq) return;
                newTt.BeginAnimation(TranslateTransform.YProperty, null);
                newTt.Y = 0;
            };
            newTt.BeginAnimation(TranslateTransform.YProperty, slideIn);
        }
    }

    private void UpdateNavIndicator(string pageKey, bool animate)
    {
        if (!_navButtons.TryGetValue(pageKey, out var btn) || !NavHost.IsLoaded || btn.ActualHeight <= 0)
            return;

        var topLeft = btn.TranslatePoint(new Point(0, 0), NavHost);
        double targetY = topLeft.Y + (btn.ActualHeight - NavActiveIndicator.Height) / 2.0;

        if (!animate || !_navIndicatorInitialized)
        {
            NavIndicatorTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            NavIndicatorScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            NavIndicatorTranslate.Y = targetY;
            NavIndicatorScale.ScaleY = 1.0;
            _navIndicatorInitialized = true;
            return;
        }

        double currentY = NavIndicatorTranslate.Y;
        NavIndicatorTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        NavIndicatorScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        NavIndicatorTranslate.Y = currentY;
        NavIndicatorScale.ScaleY = 1.0;

        var moveAnim = new DoubleAnimation(currentY, targetY, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }
        };
        moveAnim.Completed += (_, _) =>
        {
            NavIndicatorTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            NavIndicatorTranslate.Y = targetY;
        };
        NavIndicatorTranslate.BeginAnimation(TranslateTransform.YProperty, moveAnim);

        var stretchAnim = new DoubleAnimationUsingKeyFrames();
        stretchAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        stretchAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.3, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        stretchAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        stretchAnim.Completed += (_, _) =>
        {
            NavIndicatorScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            NavIndicatorScale.ScaleY = 1.0;
        };
        NavIndicatorScale.BeginAnimation(ScaleTransform.ScaleYProperty, stretchAnim);
    }

    private void AnimateWindowEntrance()
    {
        if (!IsLoaded) return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(190);

        WindowContentHost.BeginAnimation(OpacityProperty, null);
        WindowContentScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        WindowContentScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        WindowContentHost.Opacity = 0;
        WindowContentScale.ScaleX = 0.985;
        WindowContentScale.ScaleY = 0.985;

        var opacityAnim = new DoubleAnimation(0, 1, duration) { EasingFunction = ease };
        opacityAnim.Completed += (_, _) =>
        {
            WindowContentHost.BeginAnimation(OpacityProperty, null);
            WindowContentHost.Opacity = 1;
        };

        var scaleXAnim = new DoubleAnimation(0.985, 1.0, duration) { EasingFunction = ease };
        scaleXAnim.Completed += (_, _) =>
        {
            WindowContentScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            WindowContentScale.ScaleX = 1.0;
        };

        var scaleYAnim = new DoubleAnimation(0.985, 1.0, duration) { EasingFunction = ease };
        scaleYAnim.Completed += (_, _) =>
        {
            WindowContentScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            WindowContentScale.ScaleY = 1.0;
        };

        WindowContentHost.BeginAnimation(OpacityProperty, opacityAnim);
        WindowContentScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim);
        WindowContentScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim);
    }

    private void AnimateServicesList()
    {
        if (!IsLoaded || PageHome.Visibility != Visibility.Visible)
            return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        ServicesListHost.BeginAnimation(OpacityProperty, null);
        ServicesListTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        ServicesListHost.Opacity = 0.25;
        ServicesListTranslate.Y = 8;

        var fadeAnim = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        fadeAnim.Completed += (_, _) =>
        {
            ServicesListHost.BeginAnimation(OpacityProperty, null);
            ServicesListHost.Opacity = 1.0;
        };

        var slideAnim = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
        slideAnim.Completed += (_, _) =>
        {
            ServicesListTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            ServicesListTranslate.Y = 0;
        };

        ServicesListHost.BeginAnimation(OpacityProperty, fadeAnim);
        ServicesListTranslate.BeginAnimation(TranslateTransform.YProperty, slideAnim);
    }

    private void AnimateThemeSwitch()
    {
        if (!IsLoaded) return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        ThemeToggleRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        ThemeToggleRotate.Angle = -120;
        var spinAnim = new DoubleAnimation(-120, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease };
        spinAnim.Completed += (_, _) =>
        {
            ThemeToggleRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            ThemeToggleRotate.Angle = 0;
        };
        ThemeToggleRotate.BeginAnimation(RotateTransform.AngleProperty, spinAnim);

        PageHost.BeginAnimation(OpacityProperty, null);
        PageHost.Opacity = 0.78;
        var fadeAnim = new DoubleAnimation(0.78, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        fadeAnim.Completed += (_, _) =>
        {
            PageHost.BeginAnimation(OpacityProperty, null);
            PageHost.Opacity = 1.0;
        };
        PageHost.BeginAnimation(OpacityProperty, fadeAnim);
    }

    private void AnimateCatalogResults()
    {
        if (!IsLoaded || PageCatalog.Visibility != Visibility.Visible)
            return;

        CatalogResultsList.BeginAnimation(OpacityProperty, null);
        CatalogResultsList.Opacity = 0.65;
        var fadeAnim = new DoubleAnimation(0.65, 1.0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        fadeAnim.Completed += (_, _) =>
        {
            CatalogResultsList.BeginAnimation(OpacityProperty, null);
            CatalogResultsList.Opacity = 1.0;
        };
        CatalogResultsList.BeginAnimation(OpacityProperty, fadeAnim);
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
