using System;
using Glowline.Localization;
using Glowline.Services;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Glowline;

/// <summary>
/// The icon next to the clock: its menu and the notifications of Windows. It stands on its own so that the settings
/// window is only built when somebody opens it.
/// </summary>
public sealed class AppTray : IDisposable
{
    readonly WinForms.NotifyIcon _tray;
    readonly Drawing.Icon _icon;
    WinForms.ToolStripMenuItem _trayOpenItem = null!;
    WinForms.ToolStripMenuItem _traySettingsItem = null!;
    WinForms.ToolStripMenuItem _trayModeItem = null!;
    WinForms.ToolStripMenuItem _trayExitItem = null!;
    bool _updateNotified;

    public AppTray()
    {
        (_icon, _tray) = Build();
        Loc.LanguageChanged += OnLanguageChanged;
        if (App.Updates is not null) App.Updates.Changed += OnUpdateChanged;
    }

    /// <summary>A notification of Windows.</summary>
    public void Say(string text)
    {
        try
        {
            _tray.ShowBalloonTip(3500, "Glowline", text, WinForms.ToolTipIcon.None);
        }
        catch (Exception ex)
        {
            Log.Write("notice: " + ex.Message);
        }
    }

    void OnUpdateChanged(object? sender, EventArgs e) => App.Current.Dispatcher.BeginInvoke(() =>
    {
        if (App.Updates?.State is not { Phase: UpdatePhase.Ready } state || _updateNotified) return;
        _updateNotified = true;
        Say(Loc.F("UpdateReadyBalloon", state.Info?.Version.ToString(3) ?? ""));
    });

    void OnLanguageChanged(object? sender, EventArgs e) => App.Current.Dispatcher.BeginInvoke(() =>
    {
        _trayOpenItem.Text = Loc.T("TrayOpen");
        _traySettingsItem.Text = Loc.T("TraySettings");
        _trayModeItem.Text = Loc.T("TrayToggleMode");
        _trayExitItem.Text = Loc.T("TrayExit");
    });

    public void Dispose()
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        if (App.Updates is not null) App.Updates.Changed -= OnUpdateChanged;
        _tray.Visible = false;
        _tray.Dispose();
        _icon.Dispose();
    }

    (Drawing.Icon, WinForms.NotifyIcon) Build()
    {
        var icon = DrawIcon();
        var menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            BackColor = Drawing.Color.FromArgb(28, 28, 31),
            ForeColor = Drawing.Color.FromArgb(245, 245, 247),
            Renderer = new WinForms.ToolStripProfessionalRenderer(new DarkMenuColors()) { RoundedEdges = false },
        };
        _trayOpenItem = new WinForms.ToolStripMenuItem(Loc.T("TrayOpen"), null, (_, __) => App.ShowPrimaryWindow());
        _traySettingsItem = new WinForms.ToolStripMenuItem(Loc.T("TraySettings"), null, (_, __) => App.ShowSettings());
        _trayModeItem = new WinForms.ToolStripMenuItem(Loc.T("TrayToggleMode"), null,
            (_, __) => App.Primary?.ToggleWindowedMode());
        _trayExitItem = new WinForms.ToolStripMenuItem(Loc.T("TrayExit"), null, (_, __) => App.Quit());
        menu.Items.Add(_trayOpenItem);
        menu.Items.Add(_traySettingsItem);
        menu.Items.Add(_trayModeItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_trayExitItem);
        foreach (WinForms.ToolStripItem item in menu.Items)
            item.ForeColor = menu.ForeColor;

        var tray = new WinForms.NotifyIcon
        {
            Icon = icon,
            Text = "Glowline",
            Visible = true,
            ContextMenuStrip = menu,
        };
        tray.DoubleClick += (_, __) => App.ShowPrimaryWindow();
        return (icon, tray);
    }

    static Drawing.Icon DrawIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var background = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 8, 8, 10));
            using var path = new Drawing.Drawing2D.GraphicsPath();
            path.AddArc(0, 0, 13, 13, 180, 90);
            path.AddArc(19, 0, 13, 13, 270, 90);
            path.AddArc(19, 19, 13, 13, 0, 90);
            path.AddArc(0, 19, 13, 13, 90, 90);
            path.CloseFigure();
            g.FillPath(background, path);

            int[] heights = { 126, 252, 378, 252, 126 };
            var unit = 32.0 / 640.0;
            var barWidth = 46 * unit;
            var gap = 34 * unit;
            var left = (32 - (barWidth * 5 + gap * 4)) / 2;
            using var ink = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 245, 245, 247));
            using var accent = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 255, 59, 48));
            for (var i = 0; i < heights.Length; i++)
            {
                var height = heights[i] * unit;
                var x = left + i * (barWidth + gap);
                var y = (32 - height) / 2;
                g.FillRectangle(i == 2 ? accent : ink, (float)x, (float)y, (float)barWidth, (float)height);
            }
        }

        var handle = bmp.GetHicon();
        try
        {
            return (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(handle);
        }
    }

    sealed class DarkMenuColors : WinForms.ProfessionalColorTable
    {
        static readonly Drawing.Color Background = Drawing.Color.FromArgb(28, 28, 31);
        static readonly Drawing.Color Hover = Drawing.Color.FromArgb(45, 45, 50);

        public override Drawing.Color ToolStripDropDownBackground => Background;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color MenuItemBorder => Drawing.Color.Transparent;
        public override Drawing.Color MenuBorder => Drawing.Color.FromArgb(60, 60, 66);
        public override Drawing.Color ImageMarginGradientBegin => Background;
        public override Drawing.Color ImageMarginGradientMiddle => Background;
        public override Drawing.Color ImageMarginGradientEnd => Background;
        public override Drawing.Color SeparatorDark => Drawing.Color.FromArgb(52, 52, 58);
        public override Drawing.Color SeparatorLight => Background;
        public override Drawing.Color CheckBackground => Hover;
        public override Drawing.Color CheckSelectedBackground => Hover;
    }
}
