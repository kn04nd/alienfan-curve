using System.Drawing;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FanCurve;

/// <summary>Tray icon showing the hottest temperature; double-click opens the panel.</summary>
public sealed class TrayContext : ApplicationContext
{
    readonly NotifyIcon _icon;
    readonly FanController _controller;
    readonly System.Windows.Forms.Timer _timer;
    IntPtr _hIcon;

    public TrayContext(FanController controller, Action open, Action exit)
    {
        _controller = controller;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open dashboard", null, (_, _) => open());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit (hand fans back to BIOS)", null, (_, _) => exit());
        _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true, Text = "FanCurve", Icon = SystemIcons.Application };
        _icon.DoubleClick += (_, _) => open();

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionEnding += OnSessionEnding;

        _timer = new System.Windows.Forms.Timer { Interval = 2000 };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) _controller.Reapply();
    }

    void OnSessionEnding(object? sender, SessionEndingEventArgs e) => _controller.Restore();

    void Refresh()
    {
        var s = _controller.State;
        if (s is null) return;
        var temps = string.Join("  ", s.Sensors.Select(x => $"{x.Name} {x.Temp}°"));
        var rpms = string.Join("  ", s.Fans.Select(f => $"{f.Rpm}"));
        var text = $"{temps}\nRPM {rpms}";
        _icon.Text = text.Length > 127 ? text[..127] : text;

        int hottest = s.Sensors.Max(x => x.Temp) ?? 0;
        SetIcon(hottest, s.Failsafe);
    }

    void SetIcon(int temp, bool alert)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var bg = alert || temp >= 90 ? Color.FromArgb(214, 60, 60)
                : temp >= 75 ? Color.FromArgb(230, 140, 30)
                : Color.FromArgb(40, 120, 214);
            using var brush = new SolidBrush(bg);
            g.FillEllipse(brush, 0, 0, 31, 31);
            using var font = new Font("Segoe UI", temp >= 100 ? 11 : 14, FontStyle.Bold, GraphicsUnit.Pixel);
            var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(temp.ToString(), font, Brushes.White, new RectangleF(0, 1, 32, 32), fmt);
        }
        var h = bmp.GetHicon();
        _icon.Icon = Icon.FromHandle(h);
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
        _hIcon = h;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
            _timer.Dispose();
            _icon.Visible = false;
            _icon.Dispose();
            if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);
}
