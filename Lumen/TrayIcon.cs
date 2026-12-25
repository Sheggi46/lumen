using System;
using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Lumen;

/// <summary>Notification-area icon with a dark context menu.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _powerItem;
    private readonly Forms.ToolStripMenuItem _timerItem;
    private readonly Forms.ToolStripMenuItem _cancelTimerItem;
    private readonly Icon? _appIcon;

    public event Action? OpenRequested;
    public event Action? TogglePowerRequested;
    public event Action? CancelTimerRequested;
    public event Action? ExitRequested;

    public TrayIcon()
    {
        _appIcon = LoadIcon();

        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new DarkRenderer(),
            ShowImageMargin = false,
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Forms.Padding(4),
        };

        var open = Item("Открыть Lumen", () => OpenRequested?.Invoke());
        open.Font = new Font(menu.Font, System.Drawing.FontStyle.Bold);
        _powerItem = Item("Выключить подсветку", () => TogglePowerRequested?.Invoke());
        _timerItem = new Forms.ToolStripMenuItem("Таймер не запущен") { Enabled = false, Padding = new Forms.Padding(8, 6, 8, 6) };
        _cancelTimerItem = Item("Отменить таймер", () => CancelTimerRequested?.Invoke());
        _cancelTimerItem.Visible = false;
        var exit = Item("Выход", () => ExitRequested?.Invoke());

        menu.Items.AddRange(new Forms.ToolStripItem[]
        {
            open, new Forms.ToolStripSeparator(), _powerItem, _timerItem, _cancelTimerItem,
            new Forms.ToolStripSeparator(), exit,
        });

        _icon = new Forms.NotifyIcon
        {
            Icon = _appIcon ?? SystemIcons.Application,
            Text = "Lumen — RGB подсветка",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke();
        };
        _icon.BalloonTipClicked += (_, _) => OpenRequested?.Invoke();
    }

    private static Forms.ToolStripMenuItem Item(string text, Action onClick)
    {
        var item = new Forms.ToolStripMenuItem(text) { Padding = new Forms.Padding(8, 6, 8, 6) };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static Icon? LoadIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/lumen.ico"));
            if (info == null) return null;
            using var stream = info.Stream;
            return new Icon(stream, Forms.SystemInformation.SmallIconSize);
        }
        catch
        {
            return null;
        }
    }

    public void Update(bool lightsOn, string? timerText)
    {
        _powerItem.Text = lightsOn ? "Выключить подсветку" : "Включить подсветку";
        _timerItem.Text = timerText ?? "Таймер не запущен";
        _cancelTimerItem.Visible = timerText != null;
        var tip = timerText == null ? "Lumen — RGB подсветка" : "Lumen — " + timerText;
        _icon.Text = tip.Length > 63 ? tip[..63] : tip;   // NotifyIcon limit
    }

    public void Notify(string title, string text, bool warning = false)
    {
        try
        {
            _icon.ShowBalloonTip(5000, title, text, warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        }
        catch { }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _appIcon?.Dispose();
    }

    private sealed class DarkRenderer : Forms.ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) => RoundedEdges = false;

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(242, 242, 247) : Color.FromArgb(140, 140, 150);
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkColors : Forms.ProfessionalColorTable
    {
        private static readonly Color Back = Color.FromArgb(30, 30, 36);
        private static readonly Color Hover = Color.FromArgb(56, 56, 66);
        private static readonly Color Line = Color.FromArgb(62, 62, 72);

        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Hover;
        public override Color MenuItemPressedGradientEnd => Hover;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Back;
    }
}
