using System.Runtime.InteropServices;
using System.Windows.Threading;
using VolumeFlyout.Interop;
using VolumeFlyout.Services;

namespace VolumeFlyout.Input;

/// <summary>
/// Низкоуровневый хук клавиатуры: глотает клавиши громкости/медиа, чтобы штатный
/// OSD Windows не появлялся, и отдаёт их приложению. Включается опцией, по умолчанию выключен.
/// </summary>
public sealed class VolumeKeyHook : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private NativeMethods.LowLevelKeyboardProc? _proc;
    private IntPtr _hook;

    public VolumeKeyHook()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    /// <summary>Вернуть true — клавиша будет поглощена (вызывается в хуке, должно быть быстрым).</summary>
    public Func<uint, bool>? Intercept { get; set; }

    /// <summary>Поглощённая клавиша нажата (вызывается в UI-потоке, только keydown).</summary>
    public event Action<uint>? KeyPressed;

    public bool IsEnabled => _hook != IntPtr.Zero;

    public void SetEnabled(bool enabled)
    {
        if (enabled == IsEnabled)
        {
            return;
        }

        if (enabled)
        {
            _proc = HookCallback;
            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_KEYBOARD_LL, _proc, NativeMethods.GetModuleHandle(null), 0);

            if (_hook == IntPtr.Zero)
            {
                _proc = null;
                Log.Error($"SetWindowsHookEx failed, win32 error {Marshal.GetLastWin32Error()}");
            }
            else
            {
                Log.Info("Native OSD suppression enabled");
            }
        }
        else
        {
            NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            _proc = null;
            Log.Info("Native OSD suppression disabled");
        }
    }

    public void Dispose() => SetEnabled(false);

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            var isDown = msg is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
            var isUp = msg is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

            if (isDown || isUp)
            {
                var data = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                var intercept = Intercept;

                if (intercept is not null && intercept(data.vkCode))
                {
                    if (isDown)
                    {
                        var vk = data.vkCode;
                        _dispatcher.BeginInvoke(() => KeyPressed?.Invoke(vk));
                    }

                    // глотаем и keydown, и keyup — иначе штатный OSD увидит клавишу
                    return new IntPtr(1);
                }
            }
        }

        return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }
}