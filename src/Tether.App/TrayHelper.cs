using System.Drawing;
using System.Windows.Forms;

namespace Tether.App;

/// <summary>The Tether tray presence: reopen the window or leave for good.</summary>
public sealed class TrayHelper : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private bool _disposed;

    public TrayHelper(Action onShow, Action onExit, bool dark)
    {
        _menu = new ContextMenuStrip
        {
            Renderer = new TetherMenuRenderer(dark),
            ForeColor = Text(dark),
            Font = new Font("Segoe UI", 9f),
        };
        AddItem(_menu, "Open Tether", onShow, dark);
        _menu.Items.Add(new ToolStripSeparator());
        AddItem(_menu, "Exit", onExit, dark);

        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "AppIcon.ico");
        var logoIcon = System.IO.File.Exists(iconPath) ? new Icon(iconPath) : SystemIcons.Application;

        _icon = new NotifyIcon
        {
            Icon = logoIcon,
            Text = "Tether",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _icon.DoubleClick += (_, _) => onShow();
    }

    /// <summary>A Windows notification from the running media stack.</summary>
    public void Notify(string text, bool warning = false)
    {
        try
        {
            _icon.ShowBalloonTip(5000, "Tether", text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }
        catch
        {
            // A notification is cosmetic; it never breaks a stream.
        }
    }

    /// <summary>Repaints the tray menu after the palette changed.</summary>
    public void ApplyTheme(bool dark)
    {
        if (_disposed) return;

        _menu.Renderer = new TetherMenuRenderer(dark);
        _menu.ForeColor = Text(dark);
        foreach (ToolStripItem item in _menu.Items) item.ForeColor = Text(dark);
        _menu.Refresh();
    }

    private static Color Text(bool dark) =>
        dark ? Color.FromArgb(0xE7, 0xE5, 0xE2) : Color.FromArgb(0x1C, 0x18, 0x20);

    private static void AddItem(ContextMenuStrip menu, string text, Action onClick, bool dark)
    {
        var item = new ToolStripMenuItem(text) { ForeColor = Text(dark) };
        item.Click += (_, _) => onClick();
        menu.Items.Add(item);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }

    private sealed class TetherMenuRenderer : ToolStripProfessionalRenderer
    {
        public TetherMenuRenderer(bool dark) : base(new TetherMenuColors(dark)) { }
    }

    private sealed class TetherMenuColors : ProfessionalColorTable
    {
        private readonly Color _bg;
        private readonly Color _hover;
        private readonly Color _line;

        public TetherMenuColors(bool dark)
        {
            _bg = dark ? Color.FromArgb(0x22, 0x22, 0x22) : Color.FromArgb(0xFB, 0xFA, 0xFD);
            _hover = dark ? Color.FromArgb(0x3A, 0x3A, 0x3A) : Color.FromArgb(0xEC, 0xE8, 0xF0);
            _line = dark ? Color.FromArgb(0x2A, 0x2A, 0x2A) : Color.FromArgb(0xDF, 0xDA, 0xE6);
        }

        public override Color ToolStripDropDownBackground => _bg;
        public override Color ImageMarginGradientBegin => _bg;
        public override Color ImageMarginGradientMiddle => _bg;
        public override Color ImageMarginGradientEnd => _bg;
        public override Color MenuBorder => _line;
        public override Color MenuItemBorder => _line;
        public override Color MenuItemSelected => _hover;
        public override Color MenuItemSelectedGradientBegin => _hover;
        public override Color MenuItemSelectedGradientEnd => _hover;
        public override Color MenuItemPressedGradientBegin => _hover;
        public override Color MenuItemPressedGradientEnd => _hover;
        public override Color SeparatorDark => _line;
        public override Color SeparatorLight => _line;
    }
}
