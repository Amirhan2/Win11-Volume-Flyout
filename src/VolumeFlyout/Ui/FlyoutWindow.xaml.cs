using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using VolumeFlyout.Interop;
using VolumeFlyout.Services;

namespace VolumeFlyout.Ui;

public partial class FlyoutWindow : Window
{
    private readonly TranslateTransform _slide;
    private readonly bool _acrylic;
    private int _animToken;
    private bool _prewarmed;

    // Акриловое окно не layered: fade недоступен, анимируем позицию самого окна.
    private int _leftPx;
    private int _baseTopPx;
    private int _windowTopPx;
    private double _scale = 1.0;
    private EventHandler? _windowAnimHandler;

    public FlyoutWindow(bool acrylic = false)
    {
        InitializeComponent();

        _acrylic = acrylic && WindowInterop.IsBackdropSupported;
        if (_acrylic)
        {
            AllowsTransparency = false;
            Background = Brushes.Transparent;

            CardRoot.Margin = new Thickness(0);
            CardBorder.Background = (Brush)FindResource("AcrylicTintBrush");
            CardBorder.BorderThickness = new Thickness(0);
            CardBorder.CornerRadius = new CornerRadius(0);
            CardBorder.Effect = null;
        }

        _slide = CardSlide;
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) => StopWindowAnim();
    }

    /// <summary>Курсор над карточкой или пользователь тащит слайдер.</summary>
    public bool IsPointerOver => CardRoot.IsMouseOver || Mouse.Captured is not null;

    /// <summary>
    /// Создаёт HWND и один раз прогоняет layout вне экрана, чтобы первый показ
    /// не тратил время на инициализацию WPF.
    /// </summary>
    public void Prewarm()
    {
        if (_prewarmed)
        {
            return;
        }

        _prewarmed = true;

        var handle = new WindowInteropHelper(this).EnsureHandle();
        WindowInterop.MakeNonActivatingOverlay(handle);

        Left = -20000;
        Top = -20000;

        // Window.Opacity < 1 делает окно layered, что ломает DWM-backdrop — для акрила не трогаем.
        if (!_acrylic)
        {
            Opacity = 0;
        }

        Show();
        UpdateLayout();
        Hide();

        if (!_acrylic)
        {
            Opacity = 1;
        }

        Log.Info($"Flyout prewarmed ({(_acrylic ? "acrylic" : "glass")}): {ActualWidth:F0}x{ActualHeight:F0} DIP");
    }

    public void ShowFlyout()
    {
        var token = ++_animToken;

        if (_acrylic)
        {
            StopWindowAnim();

            if (!IsVisible)
            {
                PositionOnTargetMonitor();
                _windowTopPx = _baseTopPx - (int)Math.Round(26 * _scale);
                WindowInterop.SetPositionPx(new WindowInteropHelper(this).Handle, _leftPx, _windowTopPx);
                Show();
            }

            AnimateWindowTo(_baseTopPx, 220, new CubicEase { EasingMode = EasingMode.EaseOut }, token, null);
            return;
        }

        if (!IsVisible)
        {
            PositionOnTargetMonitor();

            CardRoot.BeginAnimation(OpacityProperty, null);
            CardRoot.Opacity = 0;
            _slide.BeginAnimation(TranslateTransform.YProperty, null);
            _slide.Y = -10;

            Show();
        }

        AnimateIn();
    }

    public void HideFlyout()
    {
        if (!IsVisible)
        {
            return;
        }

        var token = ++_animToken;

        if (_acrylic)
        {
            var target = _baseTopPx - (int)Math.Round(30 * _scale);
            AnimateWindowTo(target, 240, new CubicEase { EasingMode = EasingMode.EaseIn }, token, Hide);
            return;
        }

        // Уходим как системный OSD: карточка ускоряясь улетает вверх и растворяется.
        var fade = new DoubleAnimation(CardRoot.Opacity, 0, TimeSpan.FromMilliseconds(200))
        {
            BeginTime = TimeSpan.FromMilliseconds(40),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.HoldEnd
        };

        fade.Completed += (_, _) =>
        {
            if (token != _animToken)
            {
                return;
            }

            Hide();

            CardRoot.BeginAnimation(OpacityProperty, null);
            CardRoot.Opacity = 1;
            _slide.BeginAnimation(TranslateTransform.YProperty, null);
            _slide.Y = 0;
        };

        CardRoot.BeginAnimation(OpacityProperty, fade);

        var fromY = _slide.Y;
        _slide.BeginAnimation(TranslateTransform.YProperty, null);
        _slide.Y = fromY;
        _slide.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(fromY, fromY - 30, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                FillBehavior = FillBehavior.HoldEnd
            });
    }

    private void AnimateIn()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fromOpacity = CardRoot.Opacity;
        CardRoot.BeginAnimation(OpacityProperty, null);
        CardRoot.Opacity = 1;

        if (fromOpacity < 0.999)
        {
            CardRoot.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(fromOpacity, 1, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop
                });
        }

        var fromY = _slide.Y;
        _slide.BeginAnimation(TranslateTransform.YProperty, null);
        _slide.Y = 0;

        if (Math.Abs(fromY) > 0.01)
        {
            _slide.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop
                });
        }
    }

    /// <summary>Скольжение самого окна (акриловый режим), покадрово через CompositionTarget.</summary>
    private void AnimateWindowTo(int targetPx, int durationMs, IEasingFunction ease, int token, Action? completed)
    {
        StopWindowAnim();

        var handle = new WindowInteropHelper(this).Handle;
        var fromPx = _windowTopPx;

        if (handle == IntPtr.Zero || fromPx == targetPx)
        {
            _windowTopPx = targetPx;
            completed?.Invoke();
            return;
        }

        var clock = Stopwatch.StartNew();

        void OnFrame(object? sender, EventArgs e)
        {
            if (token != _animToken)
            {
                StopWindowAnim();
                return;
            }

            var t = Math.Clamp(clock.Elapsed.TotalMilliseconds / durationMs, 0, 1);
            var y = fromPx + (int)Math.Round((targetPx - fromPx) * ease.Ease(t));

            if (y != _windowTopPx)
            {
                _windowTopPx = y;
                WindowInterop.SetPositionPx(handle, _leftPx, y);
            }

            if (t >= 1)
            {
                StopWindowAnim();
                completed?.Invoke();
            }
        }

        _windowAnimHandler = OnFrame;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopWindowAnim()
    {
        if (_windowAnimHandler is not null)
        {
            CompositionTarget.Rendering -= _windowAnimHandler;
            _windowAnimHandler = null;
        }
    }

    private void PositionOnTargetMonitor()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var work = WindowInterop.GetActiveWorkArea(out var scale);
        _scale = scale;

        var widthPx = (int)Math.Round(ActualWidth * scale);
        if (widthPx <= 0)
        {
            widthPx = (int)Math.Round(Width * scale);
        }

        _leftPx = (int)Math.Round(work.Left + (work.Width - widthPx) / 2.0);

        // Glass: окно начинается у верхней границы work area, а карточка стоит на 46 DIP ниже —
        // запас нужен, чтобы анимация ухода не обрезалась краем окна.
        // Acrylic: окно и есть карточка, отступ от края экрана 12 DIP.
        _baseTopPx = _acrylic
            ? (int)work.Top + (int)Math.Round(12 * scale)
            : (int)work.Top;
        _windowTopPx = _baseTopPx;

        WindowInterop.SetPositionPx(handle, _leftPx, _baseTopPx);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        WindowInterop.MakeNonActivatingOverlay(handle);

        var source = HwndSource.FromHwnd(handle);
        source?.AddHook(WndProc);

        if (_acrylic && source is not null && !WindowInterop.TryEnableAcrylic(handle, source))
        {
            // ОС отказала в backdrop — остаёмся читаемыми на плотном фоне.
            Log.Error("Acrylic backdrop refused, falling back to solid background");
            CardBorder.Background = (Brush)FindResource("CardBackgroundBrush");
        }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Клик по карточке не должен активировать окно и забирать фокус у игры.
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }

        return IntPtr.Zero;
    }

    private void OnMuteClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is FlyoutViewModel vm)
        {
            vm.RequestToggleMute();
        }
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is FlyoutViewModel vm)
        {
            vm.RequestTogglePlayPause();
        }
    }

    private void OnPrevClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is FlyoutViewModel vm)
        {
            vm.RequestSkipPrevious();
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is FlyoutViewModel vm)
        {
            vm.RequestSkipNext();
        }
    }

    private void OnProgressMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not FlyoutViewModel vm || vm.DurationSeconds <= 0 || !vm.CanSeek)
        {
            return;
        }

        if (sender is not FrameworkElement element)
        {
            return;
        }

        var ratio = Math.Clamp(e.GetPosition(element).X / Math.Max(1, element.ActualWidth), 0, 1);
        vm.RequestSeek(ratio * vm.DurationSeconds);
        e.Handled = true;
    }

    // Перетаскивание начинается с любого места трека, а не только с бегунка.
    private bool _draggingSlider;

    private void OnSliderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _draggingSlider = true;
        VolumeSlider.CaptureMouse();
        SetSliderFromPoint(e.GetPosition(VolumeSlider));
        e.Handled = true;
    }

    private void OnSliderMouseMove(object sender, MouseEventArgs e)
    {
        if (!_draggingSlider)
        {
            return;
        }

        SetSliderFromPoint(e.GetPosition(VolumeSlider));
        e.Handled = true;
    }

    private void OnSliderMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingSlider)
        {
            return;
        }

        _draggingSlider = false;
        VolumeSlider.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnSliderLostCapture(object sender, MouseEventArgs e)
    {
        _draggingSlider = false;
    }

    private void SetSliderFromPoint(Point point)
    {
        var width = VolumeSlider.ActualWidth;
        if (width <= 0)
        {
            return;
        }

        var ratio = Math.Clamp(point.X / width, 0, 1);
        VolumeSlider.Value = Math.Round(ratio * VolumeSlider.Maximum);
    }
}