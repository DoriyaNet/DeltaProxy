using System.Security.Principal;
using System.Threading;
using System.Windows;
using HarnessProxy.Core;
using HarnessProxy.ViewModels;

namespace HarnessProxy;

public partial class App : Application
{
    private Mutex? _mutex;
    private MainViewModel? _vm;
    private TrayIcon? _tray;
    private EventWaitHandle? _activateEvent;

    private const string MutexName = "Global\\HarnessProxy.SingleInstance";
    private const string ActivateEventName = "Global\\HarnessProxy.Activate";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, MutexName, out var isNew);
        if (!isNew)
        {
            // 已有实例：唤醒它
            try { EventWaitHandle.OpenExisting(ActivateEventName).Set(); } catch { }
            Shutdown();
            return;
        }

        if (!IsAdministrator())
        {
            MessageBox.Show("HarnessProxy 需要管理员权限来修改 hosts 文件并监听 443 端口。\n请右键选择「以管理员身份运行」。",
                "HarnessProxy", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error($"未处理的异常：{args.Exception}");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) => SafeRestore();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => SafeRestore();
        SessionEnding += (_, _) => SafeRestore();

        // 上次异常退出残留的 hosts 条目
        try
        {
            if (HostsManager.HasEntries())
            {
                HostsManager.Restore();
                Log.Warn("检测到上次未正常退出，已清理残留的 hosts 条目");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"清理残留 hosts 失败：{ex.Message}");
        }

        _vm = new MainViewModel();
        var window = new MainWindow(_vm);
        MainWindow = window;

        _tray = new TrayIcon(_vm, window, ExitApp);

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        var t = new Thread(() =>
        {
            while (_activateEvent.WaitOne())
                Dispatcher.BeginInvoke(window.ShowFromTray);
        }) { IsBackground = true };
        t.Start();

        bool isAutoStart = e.Args.Any(a => string.Equals(a, AutoStartManager.AutoStartArg, StringComparison.OrdinalIgnoreCase));
        Log.Info($"HarnessProxy {_vm.AppVersion} {(isAutoStart ? "已开机自动启动" : "已启动")}");

        if (_vm.StartMinimized && _vm.MinimizeToTray) { /* 仅托盘 */ }
        else window.Show();

        if (_vm.AutoAccelerateOnStart)
            _ = _vm.ToggleAsync(waitForProxySeconds: isAutoStart ? 30 : 0);
    }

    public void ExitApp()
    {
        SafeRestore();
        _tray?.Dispose();
        Shutdown();
    }

    private void SafeRestore()
    {
        try { _vm?.Shutdown(); } catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SafeRestore();
        _tray?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
