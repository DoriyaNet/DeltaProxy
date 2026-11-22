using System.IO;
using System.Windows;
using HarnessProxy.ViewModels;
using Forms = System.Windows.Forms;

namespace HarnessProxy;

/// <summary>系统托盘图标（WinForms NotifyIcon）。</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly MainViewModel _vm;
    private readonly Forms.ToolStripMenuItem _toggleItem;
    private readonly System.Drawing.Icon _idleIcon;
    private bool _balloonShown;

    public TrayIcon(MainViewModel vm, MainWindow window, Action exit)
    {
        _vm = vm;
        _idleIcon = LoadIcon();

        _toggleItem = new Forms.ToolStripMenuItem("一键加速", null, (_, _) => _ = vm.ToggleAsync());
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示主界面", null, (_, _) => window.ShowFromTray());
        menu.Items.Add(_toggleItem);
        menu.Items.Add("以代理模式启动 Antigravity", null, (_, _) => vm.LaunchWithProxyCommand.Execute(null));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出（并还原 hosts）", null, (_, _) => exit());

        _icon = new Forms.NotifyIcon
        {
            Icon = _idleIcon,
            Text = "HarnessProxy · 未加速",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) window.ShowFromTray();
        };

        vm.AcceleratingChanged += on =>
        {
            _toggleItem.Text = on ? "停止加速" : "一键加速";
            _icon.Text = on ? "HarnessProxy · 加速中" : "HarnessProxy · 未加速";
        };

        window.HiddenToTray += () =>
        {
            if (_balloonShown) return;
            _balloonShown = true;
            _icon.ShowBalloonTip(2500, "HarnessProxy", "程序已最小化到托盘，加速仍在后台运行。", Forms.ToolTipIcon.Info);
        };
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (info is not null)
            {
                using var s = info.Stream;
                return new System.Drawing.Icon(s, 32, 32);
            }
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
