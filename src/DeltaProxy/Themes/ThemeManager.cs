using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace DeltaProxy.Themes;

public static class ThemeManager
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmwcpRound = 2;
    private const int DwmsbtNone = 1;
    private const int DwmsbtTransientWindow = 3; // Acrylic frosted glass

    private const int WcaAccentPolicy = 19;
    private const int AccentDisabled = 0;
    private const int AccentEnableBlurBehind = 3;
    private const int AccentEnableAcrylicBlurBehind = 4;

    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    private const int GwlStyle = -16;
    private const int WsSysMenu = 0x00080000;
    private const uint SwpFrameChangedAndNoMoveSizeZOrderActivate = 0x0037;

    private const int WtaNonClient = 1;
    private const uint WtncaNoDrawAll = 0x0000000F; // NODRAWCAPTION | NODRAWICON | NOSYSMENU | NOMIRRORHELP

    private static bool _currentIsDark = true;

    public static bool IsWin11BackdropSupported =>
        Environment.OSVersion.Version.Major > 10 ||
        (Environment.OSVersion.Version.Major == 10 && Environment.OSVersion.Version.Build >= 22621);

    public static bool IsWin11 =>
        Environment.OSVersion.Version.Major > 10 ||
        (Environment.OSVersion.Version.Major == 10 && Environment.OSVersion.Version.Build >= 22000);

    public static void ApplyPalette(string theme)
    {
        var isDark = !string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
        _currentIsDark = isDark;

        var app = Application.Current;
        if (app is null) return;

        var uri = new Uri(
            isDark
                ? "pack://application:,,,/DeltaProxy;component/Themes/Dark.xaml"
                : "pack://application:,,,/DeltaProxy;component/Themes/Light.xaml",
            UriKind.Absolute);
        var dict = new ResourceDictionary { Source = uri };
        var merged = app.Resources.MergedDictionaries;

        // 保留索引 0 为当前调色板字典，索引 1 为 Theme.xaml 样式字典
        if (merged.Count > 0 && merged[0].Source is { } src &&
            (src.OriginalString.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
             src.OriginalString.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase)))
        {
            merged[0] = dict;
        }
        else
        {
            merged.Insert(0, dict);
        }

        if (app.MainWindow is { } win)
            ApplyWindowBackdrop(win, isDark);
    }

    public static void AttachWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        if (!IsWin11BackdropSupported && HwndSource.FromHwnd(hwnd) is { } source)
        {
            source.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (!_currentIsDark)
                {
                    // Win10 下拖动窗口时临时切到轻量 BlurBehind，避免 Acrylic 拖动掉帧
                    if (msg == WmEnterSizeMove)
                        SetWin10Accent(h, AccentEnableBlurBehind, 0x88F4F6FA);
                    else if (msg == WmExitSizeMove)
                        SetWin10Accent(h, AccentEnableAcrylicBlurBehind, 0x96F4F6FA);
                }
                return IntPtr.Zero;
            });
        }

        SuppressNativeCaptionButtons(hwnd);
        ApplyWindowBackdrop(window, _currentIsDark);
    }

    public static void ApplyWindowBackdrop(Window window, bool isDark)
    {
        try
        {
            var chrome = WindowChrome.GetWindowChrome(window);
            if (chrome is not null)
                chrome.GlassFrameThickness = isDark ? new Thickness(0, 0, 0, 1) : new Thickness(-1);

            window.Background = isDark ? Brushes.Black : Brushes.Transparent;
            try
            {
                var iconUri = new Uri(
                    isDark
                        ? "pack://application:,,,/DeltaProxy;component/Assets/app-dark.ico"
                        : "pack://application:,,,/DeltaProxy;component/Assets/app-light.ico",
                    UriKind.Absolute);
                window.Icon = BitmapFrame.Create(iconUri);
            }
            catch { }

            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            SuppressNativeCaptionButtons(hwnd);
            window.Dispatcher.BeginInvoke(() => SuppressNativeCaptionButtons(hwnd));

            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                target.BackgroundColor = isDark ? Colors.Black : Colors.Transparent;

            // Win11 圆角
            if (IsWin11)
            {
                int round = DwmwcpRound;
                DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
            }

            // 系统标题栏/边框暗亮模式
            int darkVal = isDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkVal, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref darkVal, sizeof(int));

            // 扩展客户区玻璃帧
            var margins = isDark
                ? new Margins { Left = 0, Right = 0, Top = 0, Bottom = 1 }
                : new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            if (IsWin11BackdropSupported)
            {
                int backdrop = isDark ? DwmsbtNone : DwmsbtTransientWindow;
                DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            }
            else
            {
                if (isDark)
                    SetWin10Accent(hwnd, AccentDisabled, 0);
                else
                    SetWin10Accent(hwnd, AccentEnableAcrylicBlurBehind, 0x96F4F6FA);
            }
        }
        catch
        {
            // 降级为纯色半透明层，不影响正常使用
        }
    }

    private static void SuppressNativeCaptionButtons(IntPtr hwnd)
    {
        try
        {
            var opts = new WtaOptions
            {
                Flags = WtncaNoDrawAll,
                Mask = WtncaNoDrawAll,
            };
            SetWindowThemeAttribute(hwnd, WtaNonClient, ref opts, (uint)Marshal.SizeOf<WtaOptions>());

            int style = GetWindowLong(hwnd, GwlStyle);
            if ((style & WsSysMenu) != 0)
            {
                SetWindowLong(hwnd, GwlStyle, style & ~WsSysMenu);
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpFrameChangedAndNoMoveSizeZOrderActivate);
            }
        }
        catch
        {
            // 忽略非关键系统 API 异常
        }
    }

    private static void SetWin10Accent(IntPtr hwnd, int accentState, uint gradientColor)
    {
        var accent = new AccentPolicy
        {
            AccentState = accentState,
            AccentFlags = accentState == AccentDisabled ? 0 : 2,
            GradientColor = gradientColor,
            AnimationId = 0,
        };
        int size = Marshal.SizeOf(accent);
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WcaAccentPolicy,
                SizeOfData = size,
                Data = ptr,
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WtaOptions
    {
        public uint Flags;
        public uint Mask;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("uxtheme.dll")]
    private static extern int SetWindowThemeAttribute(IntPtr hwnd, int attribute, ref WtaOptions options, uint size);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
