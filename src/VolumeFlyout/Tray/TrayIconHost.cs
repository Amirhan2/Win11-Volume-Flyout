using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using H.NotifyIcon;
using VolumeFlyout.Interop;
using VolumeFlyout.Services;

namespace VolumeFlyout.Tray;

public sealed class TrayIconHost : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly MenuItem _autoStartItem;
    private readonly MenuItem _glassItem;
    private readonly MenuItem _acrylicItem;
    private readonly MenuItem _hideOsdItem;
    private readonly HwndSource _messageWindow;
    private readonly uint _taskbarCreatedMessage;

    public TrayIconHost(StartupService startup, SettingsStore settings)
    {
        var showItem = new MenuItem { Header = "Показать" };
        showItem.Click += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);

        _glassItem = new MenuItem
        {
            Header = "Плотная карточка",
            IsCheckable = true,
            IsChecked = !settings.Current.IsAcrylic
        };
        _glassItem.Click += (_, _) => SetAppearance(acrylic: false);

        _acrylicItem = new MenuItem
        {
            Header = "Акрил",
            IsCheckable = true,
            IsChecked = settings.Current.IsAcrylic,
            IsEnabled = WindowInterop.IsBackdropSupported
        };
        if (!_acrylicItem.IsEnabled)
        {
            _acrylicItem.ToolTip = "Нужна Windows 11 22H2 или новее";
        }

        _acrylicItem.Click += (_, _) => SetAppearance(acrylic: true);

        var appearanceItem = new MenuItem { Header = "Оформление" };
        appearanceItem.Items.Add(_glassItem);
        appearanceItem.Items.Add(_acrylicItem);

        _hideOsdItem = new MenuItem
        {
            Header = "Скрывать системный индикатор",
            IsCheckable = true,
            IsChecked = settings.Current.HideNativeOsd,
            ToolTip = "Перехватывать клавиши громкости и медиа, чтобы стандартный оверлей Windows не появлялся"
        };
        _hideOsdItem.Click += (_, _) => HideOsdChanged?.Invoke(this, _hideOsdItem.IsChecked);

        _autoStartItem = new MenuItem
        {
            Header = "Автозапуск",
            IsCheckable = true,
            IsChecked = startup.IsEnabled
        };
        _autoStartItem.Click += (_, _) => startup.SetEnabled(_autoStartItem.IsChecked);

        var exitItem = new MenuItem { Header = "Выход" };
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        var menu = new ContextMenu();
        menu.Items.Add(showItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(appearanceItem);
        menu.Items.Add(_hideOsdItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);

        _icon = new TaskbarIcon
        {
            ToolTipText = "Volume Flyout",
            ContextMenu = menu
        };

        var icon = LoadTrayIcon();
        if (icon is not null)
        {
            _icon.Icon = icon;
        }

        _icon.TrayMouseDoubleClick += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);

        try
        {
            _icon.ForceCreate();
        }
        catch (Exception ex)
        {
            Log.Error("TrayIcon.ForceCreate", ex);
        }

        // Explorer перезапустился (или вышел из сна) — иконку надо создать заново.
        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        _messageWindow = new HwndSource(new HwndSourceParameters("VolumeFlyoutTrayMessages")
        {
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE
        });
        _messageWindow.AddHook(OnTrayMessage);
    }

    public event EventHandler? ShowRequested;

    public event EventHandler? ExitRequested;

    public event EventHandler<bool>? AppearanceChanged;

    public event EventHandler<bool>? HideOsdChanged;

    /// <summary>Пересоздать иконку (после сна/сбоя explorer).</summary>
    public void RefreshIcon()
    {
        try
        {
            _icon.ForceCreate();
        }
        catch (Exception ex)
        {
            Log.Error("TrayIcon.RefreshIcon", ex);
        }
    }

    public void Dispose()
    {
        _messageWindow.RemoveHook(OnTrayMessage);
        _messageWindow.Dispose();

        try
        {
            _icon.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("TrayIcon.Dispose", ex);
        }
    }

    private void SetAppearance(bool acrylic)
    {
        _glassItem.IsChecked = !acrylic;
        _acrylicItem.IsChecked = acrylic;
        AppearanceChanged?.Invoke(this, acrylic);
    }

    private IntPtr OnTrayMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0 && (uint)msg == _taskbarCreatedMessage)
        {
            Log.Info("TaskbarCreated — recreating tray icon");
            RefreshIcon();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static Icon? LoadTrayIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("Assets/tray.ico", UriKind.Relative));
            if (info is null)
            {
                Log.Error("tray.ico not found in resources");
                return null;
            }

            using var stream = info.Stream;
            return new Icon(stream);
        }
        catch (Exception ex)
        {
            Log.Error("LoadTrayIcon", ex);
            return null;
        }
    }
}