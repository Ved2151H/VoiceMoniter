using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using H.NotifyIcon;

namespace SoundGuard.Services;

/// <summary>H.NotifyIcon system tray icon, context menu and tooltip.</summary>
public sealed class TrayService : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly MenuItem _pauseItem;
    private bool _disposed;

    public TrayService(Action onOpen, Action onTogglePause, Action onPreview, Action onExit)
    {
        _icon = new TaskbarIcon
        {
            ToolTipText = "SoundGuard",
            NoLeftClickDelay = true,
        };

        ApplyIcon();
        ThemeService.Changed += ApplyIcon;

        Style? menuStyle = Application.Current?.TryFindResource("DarkContextMenuStyle") as Style;
        Style? itemStyle = Application.Current?.TryFindResource("DarkMenuItemStyle") as Style;
        Style? separatorStyle = Application.Current?.TryFindResource("DarkMenuSeparatorStyle") as Style;

        var menu = new ContextMenu();
        if (menuStyle != null) menu.Style = menuStyle;

        MenuItem openItem = MakeItem("Open SoundGuard", onOpen, itemStyle, bold: true);
        _pauseItem = MakeItem("Pause monitoring", onTogglePause, itemStyle);
        MenuItem previewItem = MakeItem("Preview notification", onPreview, itemStyle);
        MenuItem exitItem = MakeItem("Exit", onExit, itemStyle);

        var separator = new Separator();
        if (separatorStyle != null) separator.Style = separatorStyle;

        menu.Items.Add(openItem);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(previewItem);
        menu.Items.Add(separator);
        menu.Items.Add(exitItem);

        _icon.ContextMenu = menu;
        _icon.TrayLeftMouseUp += (_, _) => SafeInvoke(onOpen);
        _icon.TrayMouseDoubleClick += (_, _) => SafeInvoke(onOpen);

        try
        {
            _icon.ForceCreate(false);
        }
        catch { }
    }

    private void ApplyIcon()
    {
        if (_disposed) return;
        try
        {
            _icon.IconSource = ThemeService.CreateAppIcon();
        }
        catch { }
    }

    private static MenuItem MakeItem(string header, Action action, Style? style, bool bold = false)
    {
        var item = new MenuItem { Header = header };
        if (style != null) item.Style = style;
        if (bold) item.FontWeight = FontWeights.SemiBold;
        item.Click += (_, _) => SafeInvoke(action);
        return item;
    }

    private static void SafeInvoke(Action action)
    {
        try { action(); } catch { }
    }

    public void SetTooltip(string text)
    {
        if (_disposed) return;
        if (!string.Equals(_icon.ToolTipText, text, StringComparison.Ordinal))
        {
            _icon.ToolTipText = text;
        }
    }

    public void SetPaused(bool paused)
    {
        if (_disposed) return;
        string header = paused ? "Resume monitoring" : "Pause monitoring";
        if (!Equals(_pauseItem.Header, header)) _pauseItem.Header = header;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ThemeService.Changed -= ApplyIcon;
        try { _icon.Dispose(); } catch { }
    }
}
