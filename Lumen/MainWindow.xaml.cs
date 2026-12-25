using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Lumen.Controls;
using Lumen.Core;
using Lumen.Interop;
using Microsoft.Win32;

namespace Lumen;

public partial class MainWindow : Window
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int MinStepperMinutes = 5;

    private static readonly int[] PresetMinutes = { 15, 30, 45, 60, 90, 120, 180 };
    private static readonly string[] PresetColors =
    {
        "#FFFFFF", "#FF2A2A", "#FF6A00", "#FFB300", "#FFE600", "#7CFF2A",
        "#00FF88", "#00E5FF", "#0A6CFF", "#5B3BFF", "#B026FF", "#FF2DAA",
    };
    private static readonly Color IdleAccent = Color.FromRgb(0x9A, 0xA3, 0xB8);

    private readonly AppSettings _settings;
    private readonly DeviceLink _link;
    private readonly PowerTimer _timer = new();
    private readonly EffectEngine _engine = new(FanPreview.LedCount);
    private readonly TrayIcon _tray;
    private readonly DispatcherTimer _settingsSave;
    private readonly DispatcherTimer _deviceSave;
    private readonly DispatcherTimer _clockTick;
    private readonly DispatcherTimer _frameTimer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly RadialGradientBrush _auraA = MakeAura();
    private readonly RadialGradientBrush _auraB = MakeAura();
    private readonly RadialGradientBrush _auraC = MakeAura();
    private readonly SolidColorBrush _c1Brush = new();
    private readonly SolidColorBrush _c2Brush = new();

    private readonly List<RadioButton> _modeTiles = new();
    private readonly List<(GradientStop Stop, int Slot, double Alpha)> _tileStops = new();
    private readonly List<(RadioButton Button, string Hex)> _swatches = new();
    private readonly List<(RadioButton Button, int Minutes)> _presets = new();

    private bool _ready;
    private bool _exiting;
    private bool _animating;
    private bool _lightsOffByTimer;
    private int _slot;
    private int _page;
    private double _lastFrame;
    private Color _lastAccent;
    private string? _lastTrayText = "";
    private LinkStatus _linkStatus = LinkStatus.Searching;
    private DeviceInfo? _device;

    public MainWindow()
    {
        _settings = AppSettings.Load();
        _link = DeviceLink.CreateDefault(_settings.LastPort);

        InitializeComponent();

        AuraA.Fill = _auraA;
        AuraB.Fill = _auraB;
        AuraC.Fill = _auraC;

        _settingsSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _settingsSave.Tick += (_, _) => { _settingsSave.Stop(); _settings.Save(); };
        _deviceSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _deviceSave.Tick += (_, _) => { _deviceSave.Stop(); if (!_lightsOffByTimer) _link.RequestSave(); };
        _clockTick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTick.Tick += (_, _) => UpdateTimerUi();
        _frameTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
        _frameTimer.Tick += OnFrame;

        BuildModeTiles();
        BuildSwatches();
        BuildPresets();
        LoadControls();
        WireEvents();

        _tray = new TrayIcon();
        _tray.OpenRequested += ShowFromTray;
        _tray.TogglePowerRequested += () => SetPower(!EffectivePower);
        _tray.CancelTimerRequested += () => _timer.Cancel();
        _tray.ExitRequested += ExitApp;

        _timer.Ticked += UpdateTimerUi;
        _timer.Warning += OnTimerWarning;
        _timer.Elapsed += OnTimerElapsed;

        _link.StatusChanged += (status, info) => Dispatcher.BeginInvoke(() => OnLinkStatus(status, info));

        SourceInitialized += OnSourceInitialized;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) EnsureAnimating(); else StopAnimating();
            UpdateClockTicker();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) EnsureAnimating();
            UpdateClockTicker();
        };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _ready = true;
        UpdateModeUi();
        UpdateColorUi();
        UpdateTimerUi();
        OnLinkStatus(LinkStatus.Searching, null);
        PushState(persist: false);
        _link.Start();
    }

    private bool EffectivePower => _settings.Power && !_lightsOffByTimer;

    // ───────────────────────── Window plumbing ─────────────────────────

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);

        Dwm.HideNativeCaption(hwnd);
        // LUMEN_NOGLASS=1 forces the solid fallback (e.g. for remote desktop or capture tools).
        bool glassAllowed = Environment.GetEnvironmentVariable("LUMEN_NOGLASS") != "1";
        if (glassAllowed && source?.CompositionTarget != null && Dwm.TryApplyAcrylic(hwnd))
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }
        else
        {
            Dwm.TryRoundCorners(hwnd);
            Root.Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x18));
        }
        SystemPower.RefreshAutostartPath();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DEVICECHANGE) _link.NotifyDevicesChanged();
        return IntPtr.Zero;
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Dispatcher.BeginInvoke(() =>
        {
            // The board may have been reset by USB power loss: re-send the state.
            _link.NotifyDevicesChanged();
            _link.Resync();
        });
    }

    public void StartHidden()
    {
        new WindowInteropHelper(this).EnsureHandle();
        if (!_settings.TrayHintShown)
        {
            _tray.Notify("Lumen запущен", "Значок в трее — щёлкните, чтобы открыть.");
            _settings.TrayHintShown = true;
            ScheduleSettingsSave();
        }
    }

    public void ShowFromTray()
    {
        if (_exiting) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;    // reliable bring-to-front from the tray / second instance
        Topmost = false;
        EnsureAnimating();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            RequestClose();
        }
        base.OnClosing(e);
    }

    private void RequestClose()
    {
        if (_settings.CloseToTray || _timer.IsRunning)
        {
            Hide();
            if (_timer.IsRunning && !_settings.CloseToTray)
            {
                _tray.Notify("Таймер работает в фоне", "Lumen свёрнут в трей, чтобы таймер сработал. Выйти можно через меню значка.");
            }
            else if (!_settings.TrayHintShown)
            {
                _tray.Notify("Lumen работает в трее", "Подсветкой и таймером можно управлять через значок в трее.");
                _settings.TrayHintShown = true;
                ScheduleSettingsSave();
            }
            return;
        }
        ExitApp();
    }

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;

        _timer.Cancel();
        StopAnimating();
        _clockTick.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        FlushSaves();

        _tray.Dispose();
        _link.Dispose();      // finishes a pending SET/SAVE before closing the port
        Application.Current.Shutdown();
    }

    private void FlushSaves()
    {
        if (_settingsSave.IsEnabled) _settingsSave.Stop();
        _settings.Save();
        if (_deviceSave.IsEnabled)
        {
            _deviceSave.Stop();
            if (!_lightsOffByTimer) _link.RequestSave();
        }
    }

    // ───────────────────────── Building the UI ─────────────────────────

    private void BuildModeTiles()
    {
        foreach (var info in Modes.All)
        {
            var label = new TextBlock
            {
                Text = info.Name,
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var content = new StackPanel();
            content.Children.Add(BuildModeGlyph(info.Mode));
            content.Children.Add(label);

            var tile = new RadioButton
            {
                Style = (Style)FindResource("TileButton"),
                GroupName = "Mode",
                Content = content,
                Tag = info.Mode,
                ToolTip = info.Name,
            };
            System.Windows.Automation.AutomationProperties.SetName(tile, info.Name);
            _modeTiles.Add(tile);
            ModeGrid.Children.Add(tile);
        }
    }

    private FrameworkElement BuildModeGlyph(EffectMode mode)
    {
        var box = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipToBounds = true,
        };

        switch (mode)
        {
            case EffectMode.Static:
                box.Background = _c1Brush;
                break;

            case EffectMode.Breathe:
            {
                var b = new RadialGradientBrush();
                b.GradientStops.Add(TileStop(0, 0.0, 1.0));
                b.GradientStops.Add(TileStop(0, 0.6, 0.4));
                b.GradientStops.Add(TileStop(0, 1.0, 0.06));
                box.Background = b;
                break;
            }

            case EffectMode.Spectrum:
                box.Background = Rainbow(new Point(0.5, 0), new Point(0.5, 1));
                break;

            case EffectMode.Rainbow:
                box.Background = Rainbow(new Point(0, 0), new Point(1, 1));
                break;

            case EffectMode.Gradient:
            {
                var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                b.GradientStops.Add(TileStop(0, 0.05, 1));
                b.GradientStops.Add(TileStop(1, 0.95, 1));
                box.Background = b;
                break;
            }

            case EffectMode.Comet:
            {
                var b = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
                b.GradientStops.Add(TileStop(0, 0.0, 0.0));
                b.GradientStops.Add(TileStop(0, 0.55, 0.22));
                b.GradientStops.Add(TileStop(0, 0.9, 1.0));
                b.GradientStops.Add(new GradientStop(Colors.White, 1.0));
                box.Background = b;
                break;
            }

            case EffectMode.Twinkle:
            {
                var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                b.GradientStops.Add(TileStop(1, 0, 0.45));
                b.GradientStops.Add(TileStop(1, 1, 0.2));
                box.Background = b;
                var canvas = new Canvas();
                foreach (var (x, y, s) in new[] { (7.0, 9.0, 5.0), (24.0, 6.0, 4.0), (15.0, 23.0, 6.0), (28.0, 26.0, 3.5) })
                {
                    var star = new Ellipse { Width = s, Height = s, Fill = _c1Brush };
                    Canvas.SetLeft(star, x);
                    Canvas.SetTop(star, y);
                    canvas.Children.Add(star);
                }
                box.Child = canvas;
                break;
            }

            case EffectMode.Aurora:
            {
                var b = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(1, 0) };
                b.GradientStops.Add(TileStop(0, 0.0, 0.95));
                b.GradientStops.Add(TileStop(1, 0.5, 0.85));
                b.GradientStops.Add(TileStop(0, 1.0, 0.6));
                box.Background = b;
                break;
            }
        }
        return box;
    }

    private GradientStop TileStop(int slot, double offset, double alpha)
    {
        var stop = new GradientStop(Colors.Transparent, offset);
        _tileStops.Add((stop, slot, alpha));
        return stop;
    }

    private static LinearGradientBrush Rainbow(Point start, Point end)
    {
        var b = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        string[] hues = { "#FF2A2A", "#FFB300", "#7CFF2A", "#00E5FF", "#3B5BFF", "#C026FF", "#FF2A6A" };
        for (int i = 0; i < hues.Length; i++)
            b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(hues[i]), i / (double)(hues.Length - 1)));
        b.Freeze();
        return b;
    }

    private void BuildSwatches()
    {
        foreach (var hex in PresetColors)
        {
            var c = Rgb.Parse(hex, Rgb.White);
            var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            brush.Freeze();
            var b = new RadioButton
            {
                Style = (Style)FindResource("SwatchButton"),
                GroupName = "Swatch",
                Background = brush,
                ToolTip = hex,
            };
            b.Click += (_, _) => SetSlotColor(c, fromWheel: false);
            _swatches.Add((b, hex));
            Swatches.Children.Add(b);
        }
    }

    private void BuildPresets()
    {
        foreach (var minutes in PresetMinutes)
        {
            var chip = new RadioButton
            {
                Style = (Style)FindResource("ChipButton"),
                GroupName = "Preset",
                Content = FormatMinutes(minutes),
            };
            int m = minutes;
            chip.Click += (_, _) => SetTimerMinutes(m);
            _presets.Add((chip, minutes));
            PresetPanel.Children.Add(chip);
        }
    }

    private void LoadControls()
    {
        BrightnessSlider.IsSnapToTickEnabled = true;
        BrightnessSlider.TickFrequency = 1;
        SpeedSlider.IsSnapToTickEnabled = true;
        SpeedSlider.TickFrequency = 1;

        BrightnessSlider.Value = _settings.Brightness;
        BrightnessValue.Text = $"{_settings.Brightness}%";
        SpeedSlider.Value = _settings.Speed;
        SpeedValue.Text = $"{_settings.Speed}%";
        PowerToggle.IsChecked = EffectivePower;

        foreach (var tile in _modeTiles)
            tile.IsChecked = (EffectMode)tile.Tag == _settings.EffectMode;

        _slot = 0;
        Slot1.IsChecked = true;
        LedCountBox.Text = _settings.LedCount.ToString(CultureInfo.InvariantCulture);

        OptTray.IsChecked = _settings.CloseToTray;
        OptForce.IsChecked = _settings.ForceShutdown;
        OptAutostart.IsChecked = SystemPower.IsAutostartEnabled();

        ActShutdown.IsChecked = _settings.Action == TimerAction.Shutdown;
        ActSleep.IsChecked = _settings.Action == TimerAction.Sleep;
        ActLights.IsChecked = _settings.Action == TimerAction.LightsOff;

        NavLight.IsChecked = true;
    }

    private void WireEvents()
    {
        BrightnessSlider.ValueChanged += (_, e) =>
        {
            int v = (int)Math.Round(e.NewValue);
            if (v == _settings.Brightness) return;
            _settings.Brightness = v;
            BrightnessValue.Text = $"{v}%";
            PushState();
        };
        SpeedSlider.ValueChanged += (_, e) =>
        {
            int v = (int)Math.Round(e.NewValue);
            if (v == _settings.Speed) return;
            _settings.Speed = v;
            SpeedValue.Text = $"{v}%";
            PushState();
        };

        foreach (var tile in _modeTiles)
        {
            tile.Checked += (s, _) =>
            {
                var mode = (EffectMode)((RadioButton)s!).Tag;
                if ((int)mode == _settings.Mode) return;
                _settings.Mode = (int)mode;
                UpdateModeUi();
                PushState();
            };
        }

        Wheel.ColorPicked += (_, _) => SetSlotColor(Wheel.Color, fromWheel: true);
        Slot1.Checked += (_, _) => SelectSlot(0);
        Slot2.Checked += (_, _) => SelectSlot(1);

        HexBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { ApplyHex(); Keyboard.ClearFocus(); e.Handled = true; }
            else if (e.Key == Key.Escape) { UpdateColorUi(); Keyboard.ClearFocus(); e.Handled = true; }
        };
        HexBox.LostKeyboardFocus += (_, _) => ApplyHex();

        NavLight.Checked += (_, _) => ShowPage(0);
        NavTimer.Checked += (_, _) => ShowPage(1);
        NavSettings.Checked += (_, _) => ShowPage(2);

        ActShutdown.Checked += (_, _) => SetTimerAction(TimerAction.Shutdown);
        ActSleep.Checked += (_, _) => SetTimerAction(TimerAction.Sleep);
        ActLights.Checked += (_, _) => SetTimerAction(TimerAction.LightsOff);
        TimerMinus.Click += (_, _) => SetTimerMinutes(StepMinutes(_settings.TimerMinutes, -1));
        TimerPlus.Click += (_, _) => SetTimerMinutes(StepMinutes(_settings.TimerMinutes, +1));
        TimerButton.Click += (_, _) => ToggleTimer();

        LedMinus.Click += (_, _) => SetLedCount(_settings.LedCount - 1);
        LedPlus.Click += (_, _) => SetLedCount(_settings.LedCount + 1);
        LedCountBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { ApplyLedCountText(); Keyboard.ClearFocus(); e.Handled = true; }
            else if (e.Key == Key.Escape) { LedCountBox.Text = _settings.LedCount.ToString(CultureInfo.InvariantCulture); Keyboard.ClearFocus(); e.Handled = true; }
        };
        LedCountBox.LostKeyboardFocus += (_, _) => ApplyLedCountText();
        LedCountBox.PreviewTextInput += (_, e) => e.Handled = !int.TryParse(e.Text, out int _);
        DataObject.AddPastingHandler(LedCountBox, (_, e) => e.CancelCommand());
        ReconnectButton.Click += (_, _) => _link.Rescan();

        OptTray.Click += (_, _) => { _settings.CloseToTray = OptTray.IsChecked == true; ScheduleSettingsSave(); };
        OptForce.Click += (_, _) => { _settings.ForceShutdown = OptForce.IsChecked == true; ScheduleSettingsSave(); };
        OptAutostart.Click += (_, _) =>
        {
            bool want = OptAutostart.IsChecked == true;
            if (!SystemPower.SetAutostart(want)) OptAutostart.IsChecked = !want;
        };

        // Clicking the empty part of the window drops focus from text boxes (applies typed values).
        Root.MouseLeftButtonDown += (_, _) => Keyboard.ClearFocus();

        // The window has no system menu (see Dwm.HideNativeCaption), so handle Alt+F4 ourselves.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.System && e.SystemKey == Key.F4)
            {
                RequestClose();
                e.Handled = true;
            }
        };
    }

    // ───────────────────────── Lighting ─────────────────────────

    private LedState BuildState()
    {
        int max = _device?.MaxLeds > 0 ? _device.MaxLeds : 600;
        return new LedState(
            EffectivePower,
            _settings.EffectMode,
            LedState.BrightnessToByte(_settings.Brightness),
            LedState.SpeedToByte(_settings.Speed),
            Rgb.Parse(_settings.Color1, Rgb.White),
            Rgb.Parse(_settings.Color2, Rgb.White),
            (ushort)Math.Clamp(_settings.LedCount, 1, max));
    }

    private void PushState(bool persist = true)
    {
        if (!_ready) return;
        var state = BuildState();
        _engine.Target = state;
        _link.Submit(state);
        EnsureAnimating();
        if (persist)
        {
            ScheduleSettingsSave();
            if (!_lightsOffByTimer) Restart(_deviceSave);
        }
        UpdateTray();
    }

    private void ScheduleSettingsSave() => Restart(_settingsSave);

    private static void Restart(DispatcherTimer t)
    {
        t.Stop();
        t.Start();
    }

    private void Power_Click(object sender, RoutedEventArgs e) => SetPower(PowerToggle.IsChecked == true);

    private void SetPower(bool on)
    {
        _lightsOffByTimer = false;
        _settings.Power = on;
        PowerToggle.IsChecked = on;
        PushState();
    }

    private void UpdateModeUi()
    {
        var info = Modes.Get(_settings.EffectMode);
        ModeCaption.Text = info.Name;
        SpeedRow.IsEnabled = info.Animated;
        SpeedRow.Opacity = info.Animated ? 1 : 0.45;
        ColorDisabled.Visibility = info.UsesColor1 ? Visibility.Collapsed : Visibility.Visible;
        ColorBody.IsEnabled = info.UsesColor1;
        SlotPanel.Visibility = info.UsesColor2 ? Visibility.Visible : Visibility.Collapsed;
        Slot1Text.Text = info.Color1Label;
        Slot2Text.Text = info.Color2Label;
        if (!info.UsesColor2 && _slot == 1)
        {
            Slot1.IsChecked = true;   // raises SelectSlot(0)
            _slot = 0;
        }
        UpdateColorUi();
    }

    private void SelectSlot(int slot)
    {
        if (_slot == slot) return;
        _slot = slot;
        UpdateColorUi();
    }

    private Rgb SlotColor(int slot) =>
        Rgb.Parse(slot == 0 ? _settings.Color1 : _settings.Color2, Rgb.White);

    private void SetSlotColor(Rgb c, bool fromWheel)
    {
        if (_slot == 0) _settings.Color1 = c.ToHex();
        else _settings.Color2 = c.ToHex();
        if (!fromWheel) Wheel.SetColor(c);
        UpdateColorUi(updateWheel: false);
        PushState();
    }

    private void ApplyHex()
    {
        if (Rgb.TryParse(HexBox.Text, out var c))
        {
            if (c != SlotColor(_slot)) SetSlotColor(c, fromWheel: false);
            else UpdateColorUi(updateWheel: false);
        }
        else
        {
            UpdateColorUi(updateWheel: false);   // revert invalid input
        }
    }

    private void UpdateColorUi(bool updateWheel = true)
    {
        var c1 = SlotColor(0);
        var c2 = SlotColor(1);
        _c1Brush.Color = Color.FromRgb(c1.R, c1.G, c1.B);
        _c2Brush.Color = Color.FromRgb(c2.R, c2.G, c2.B);
        Slot1Dot.Fill = _c1Brush;
        Slot2Dot.Fill = _c2Brush;

        var current = _slot == 0 ? c1 : c2;
        CurrentSwatch.Background = _slot == 0 ? _c1Brush : _c2Brush;
        if (!HexBox.IsKeyboardFocused) HexBox.Text = current.ToHex();
        if (updateWheel) Wheel.SetColor(current);

        var hex = current.ToHex();
        foreach (var (button, preset) in _swatches)
            button.IsChecked = string.Equals(preset, hex, StringComparison.OrdinalIgnoreCase);

        foreach (var (stop, slot, alpha) in _tileStops)
        {
            var c = slot == 0 ? c1 : c2;
            stop.Color = Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B);
        }
    }

    private void SetLedCount(int value)
    {
        int max = _device?.MaxLeds > 0 ? _device.MaxLeds : 600;
        value = Math.Clamp(value, 1, max);
        LedCountBox.Text = value.ToString(CultureInfo.InvariantCulture);
        if (value == _settings.LedCount) return;
        _settings.LedCount = value;
        PushState();
    }

    private void ApplyLedCountText()
    {
        if (int.TryParse(LedCountBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) SetLedCount(v);
        else LedCountBox.Text = _settings.LedCount.ToString(CultureInfo.InvariantCulture);
    }

    // ───────────────────────── Preview animation ─────────────────────────

    // A ~30 fps timer instead of CompositionTarget.Rendering: Rendering keeps WPF's render
    // loop spinning at the monitor refresh rate even on frames we skip.
    private void EnsureAnimating()
    {
        if (_animating || !_ready || !IsVisible || WindowState == WindowState.Minimized) return;
        _animating = true;
        _lastFrame = _clock.Elapsed.TotalSeconds;
        _frameTimer.Start();
    }

    private void StopAnimating()
    {
        if (!_animating) return;
        _animating = false;
        _frameTimer.Stop();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            StopAnimating();
            return;
        }
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Min(now - _lastFrame, 0.1);
        _lastFrame = now;

        _engine.Step(dt);
        Fan.SetColors(_engine.Output);
        bool ambientSettled = StepAmbient(dt);

        // Static scene and finished colour transition: stop the timer, zero CPU until something changes.
        if (_engine.Settled && ambientSettled) StopAnimating();
    }

    // ───────────────────────── Ambient (window glow + accent) ─────────────────────────
    // Derived from the chosen colours and mode, NOT from each animation frame: repainting the
    // full-window glow, slider fills and the blurred power halo every frame cost ~20 % CPU.
    // On a change the colours glide to the new target in ~0.5 s and then stay still.

    private C3 _ambA, _ambB, _ambAccent;
    private double _ambVis = -1;

    private static readonly C3 RainbowA = new(0x2E, 0xC5, 0xFF);
    private static readonly C3 RainbowB = new(0xFF, 0x3D, 0xA8);
    private static readonly C3 RainbowAccent = new(0x9B, 0x7B, 0xFF);

    private void AmbientTarget(out C3 a, out C3 b, out C3 accent, out double vis)
    {
        var s = _engine.Target;
        vis = s.Power ? Math.Sqrt(s.Brightness / 255.0) : 0;
        var c1 = Normalize(C3.From(s.Color1));
        var c2 = Normalize(C3.From(s.Color2));
        switch (s.Mode)
        {
            case EffectMode.Spectrum:
            case EffectMode.Rainbow:
                a = RainbowA; b = RainbowB; accent = RainbowAccent;
                break;
            case EffectMode.Gradient:
            case EffectMode.Aurora:
            case EffectMode.Twinkle:
                a = c1; b = c2; accent = c1;
                break;
            default:
                a = c1; b = c1; accent = c1;
                break;
        }
        // Off (or brightness 0): neutral grey accent, no glow.
        double t = Math.Clamp(vis * 4, 0, 1);
        var idle = new C3(IdleAccent.R, IdleAccent.G, IdleAccent.B);
        accent = C3.Lerp(idle, accent, t);
    }

    private static C3 Normalize(C3 c)
    {
        double max = c.Max;
        return max < 6 ? new C3(IdleAccent.R, IdleAccent.G, IdleAccent.B) : c * (255 / max);
    }

    /// <summary>Moves the glow/accent toward their target. Returns true once they have arrived.</summary>
    private bool StepAmbient(double dt)
    {
        AmbientTarget(out var ta, out var tb, out var tAccent, out double tVis);
        if (_ambVis < 0)
        {
            _ambA = ta; _ambB = tb; _ambAccent = tAccent; _ambVis = 0;   // first frame: fade glow in
        }
        double k = 1 - Math.Pow(0.86, dt * 60);
        _ambA = C3.Lerp(_ambA, ta, k);
        _ambB = C3.Lerp(_ambB, tb, k);
        _ambAccent = C3.Lerp(_ambAccent, tAccent, k);
        _ambVis += (tVis - _ambVis) * k;

        bool done = Close(_ambA, ta) && Close(_ambB, tb) && Close(_ambAccent, tAccent) && Math.Abs(_ambVis - tVis) < 0.004;
        if (done) { _ambA = ta; _ambB = tb; _ambAccent = tAccent; _ambVis = tVis; }

        var accent = ToColor(_ambAccent);
        if (done || !Near(accent, _lastAccent))
        {
            if (accent != _lastAccent)
            {
                _lastAccent = accent;
                Theme.Instance.SetAccent(accent);
            }
            SetAura(_auraA, ToColor(_ambA), 0.46 * _ambVis);
            SetAura(_auraB, ToColor(_ambB), 0.38 * _ambVis);
            SetAura(_auraC, accent, 0.22 * _ambVis);
        }
        return done;
    }

    private static bool Close(C3 a, C3 b) =>
        Math.Abs(a.R - b.R) < 1 && Math.Abs(a.G - b.G) < 1 && Math.Abs(a.B - b.B) < 1;

    private static Color ToColor(C3 c) => Color.FromRgb(
        (byte)Math.Clamp(Math.Round(c.R), 0, 255), (byte)Math.Clamp(Math.Round(c.G), 0, 255), (byte)Math.Clamp(Math.Round(c.B), 0, 255));

    private static bool Near(Color a, Color b) =>
        Math.Abs(a.R - b.R) < 3 && Math.Abs(a.G - b.G) < 3 && Math.Abs(a.B - b.B) < 3 && a.A == b.A;

    private static RadialGradientBrush MakeAura()
    {
        var b = new RadialGradientBrush();
        b.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        b.GradientStops.Add(new GradientStop(Colors.Transparent, 0.45));
        b.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        return b;
    }

    private static void SetAura(RadialGradientBrush brush, Color c, double alpha)
    {
        byte a = (byte)Math.Clamp(Math.Round(alpha * 255), 0, 255);
        brush.GradientStops[0].Color = Color.FromArgb(a, c.R, c.G, c.B);
        brush.GradientStops[1].Color = Color.FromArgb((byte)(a * 0.45), c.R, c.G, c.B);
        brush.GradientStops[2].Color = Color.FromArgb(0, c.R, c.G, c.B);
    }

    // ───────────────────────── Navigation ─────────────────────────

    private void ShowPage(int index)
    {
        if (!_ready) return;
        var pages = new FrameworkElement[] { PageLight, PageTimer, PageSettings };
        bool changed = index != _page;
        _page = index;
        for (int i = 0; i < pages.Length; i++)
            pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        if (changed)
        {
            var page = pages[index];
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            if (page.RenderTransform is TranslateTransform tt)
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
        }

        double w = NavGrid.ActualWidth / 3;
        NavPillShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(index * w, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        if (index == 1) UpdateTimerUi();
        UpdateClockTicker();
    }

    private void NavGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        NavPillShift.BeginAnimation(TranslateTransform.XProperty, null);
        NavPillShift.X = _page * NavGrid.ActualWidth / 3;
    }

    private void StatusPill_Click(object sender, MouseButtonEventArgs e) => NavSettings.IsChecked = true;

    // ───────────────────────── Device link ─────────────────────────

    private void OnLinkStatus(LinkStatus status, DeviceInfo? info)
    {
        if (_exiting) return;
        _linkStatus = status;
        _device = status == LinkStatus.Connected ? info : null;

        StatusDot.BeginAnimation(OpacityProperty, null);
        StatusDot.Opacity = 1;

        switch (status)
        {
            case LinkStatus.Connected when info != null:
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58));
                StatusText.Text = $"Подключён · {info.Port}";
                DeviceTitle.Text = "Контроллер подключён";
                DeviceDetail.Text = $"{info.Port} · {info.BoardName} · прошивка v{info.FirmwareVersion} · до {info.MaxLeds} LED";
                DeviceIcon.Foreground = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58));
                if (_settings.LastPort != info.Port)
                {
                    _settings.LastPort = info.Port;
                    ScheduleSettingsSave();
                }
                if (info.MaxLeds > 0 && _settings.LedCount > info.MaxLeds) SetLedCount(info.MaxLeds);
                PushState(persist: false);
                if (!_lightsOffByTimer) _link.RequestSave();   // board remembers the app's look on its own
                break;

            case LinkStatus.Searching:
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x40));
                StatusText.Text = "Поиск контроллера…";
                DeviceTitle.Text = "Поиск контроллера…";
                DeviceDetail.Text = "Проверяю USB-порты";
                DeviceIcon.Foreground = (Brush)FindResource("TextSecondary");
                StatusDot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(700))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                });
                break;

            default:
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93));
                StatusText.Text = "Контроллер не подключён";
                DeviceTitle.Text = "Контроллер не найден";
                DeviceDetail.Text = "Подключите Arduino с прошивкой Lumen по USB — он определится сам. " +
                                    "Таймеры выключения и сна работают и без контроллера.";
                DeviceIcon.Foreground = (Brush)FindResource("TextTertiary");
                break;
        }
    }

    // ───────────────────────── Timer ─────────────────────────

    private void SetTimerAction(TimerAction action)
    {
        if (_settings.Action == action) return;
        _settings.TimerAction = (int)action;
        ScheduleSettingsSave();
        UpdateTimerUi();
    }

    private void SetTimerMinutes(int minutes)
    {
        minutes = Math.Clamp(minutes, AppSettings.MinTimerMinutes, AppSettings.MaxTimerMinutes);
        if (minutes != _settings.TimerMinutes)
        {
            _settings.TimerMinutes = minutes;
            ScheduleSettingsSave();
        }
        UpdateTimerUi();
    }

    private static int StepMinutes(int current, int direction)
    {
        int step = direction > 0 ? (current < 60 ? 5 : 15) : (current <= 60 ? 5 : 15);
        int next = direction > 0
            ? (current / step + 1) * step                       // snap up to the next multiple
            : (current % step == 0 ? current - step : current / step * step);
        return Math.Clamp(next, MinStepperMinutes, AppSettings.MaxTimerMinutes);
    }

    private void ToggleTimer()
    {
        if (_timer.IsRunning)
        {
            _timer.Cancel();
            return;
        }
        _timer.Start(TimeSpan.FromMinutes(_settings.TimerMinutes), _settings.Action);
    }

    private void OnTimerWarning(TimerAction action)
    {
        var text = action == TimerAction.Sleep
            ? "Компьютер уйдёт в сон через минуту."
            : "Компьютер выключится через минуту. Сохраните работу.";
        _tray.Notify("Lumen · таймер", text + " Отменить — в окне Lumen или в меню значка.", warning: true);
    }

    private void OnTimerElapsed(TimerAction action)
    {
        switch (action)
        {
            case TimerAction.LightsOff:
                _lightsOffByTimer = true;
                PowerToggle.IsChecked = false;
                PushState(persist: false);
                _tray.Notify("Подсветка выключена", "Сработал таймер. Включить — кнопкой питания в Lumen.");
                break;

            case TimerAction.Sleep:
                FlushSaves();
                Task.Run(() =>
                {
                    if (!SystemPower.Sleep(out var error))
                        Dispatcher.BeginInvoke(() => _tray.Notify("Не удалось перевести в сон", error ?? "", warning: true));
                });
                break;

            case TimerAction.Shutdown:
                FlushSaves();
                bool force = _settings.ForceShutdown;
                Task.Run(() =>
                {
                    if (!SystemPower.Shutdown(force, out var error))
                        Dispatcher.BeginInvoke(() => _tray.Notify("Не удалось выключить компьютер", error ?? "", warning: true));
                });
                break;
        }
        UpdateTimerUi();
    }

    private void UpdateTimerUi()
    {
        if (!_ready) return;
        bool running = _timer.IsRunning;
        var action = running ? _timer.Action : _settings.Action;

        if (running)
        {
            var remaining = _timer.Remaining;
            TimerBig.Text = FormatClock(remaining);
            TimerSub.Text = $"{ActionVerb(action)} в {DateTime.Now + remaining:HH:mm}";
            TimerRing.IsActive = true;
            TimerRing.Progress = _timer.Progress;
            TimerButton.Content = "Отменить таймер";
            TimerButton.Style = (Style)FindResource("DangerButton");
        }
        else
        {
            var total = TimeSpan.FromMinutes(_settings.TimerMinutes);
            TimerBig.Text = FormatClock(total);
            TimerSub.Text = $"{ActionVerb(action)} в {DateTime.Now + total:HH:mm}";
            TimerRing.IsActive = false;
            TimerRing.Progress = 1;
            TimerButton.Content = "Запустить таймер";
            TimerButton.Style = (Style)FindResource("PrimaryButton");
        }

        ActionGrid.IsEnabled = !running;
        PresetPanel.IsEnabled = !running;
        StepperRow.IsEnabled = !running;
        TimerBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        TimerMinutesText.Text = FormatMinutes(_settings.TimerMinutes);
        TimerMinus.IsEnabled = _settings.TimerMinutes > MinStepperMinutes;
        TimerPlus.IsEnabled = _settings.TimerMinutes < AppSettings.MaxTimerMinutes;
        foreach (var (chip, minutes) in _presets)
            chip.IsChecked = minutes == _settings.TimerMinutes;

        UpdateTray();
        UpdateClockTicker();
    }

    private void UpdateClockTicker()
    {
        // Only keeps the idle "fires at HH:mm" hint fresh while the timer page is on screen.
        bool need = !_exiting && !_timer.IsRunning && _page == 1 && IsVisible && WindowState != WindowState.Minimized;
        if (need && !_clockTick.IsEnabled) _clockTick.Start();
        else if (!need && _clockTick.IsEnabled) _clockTick.Stop();
    }

    private void UpdateTray()
    {
        if (_exiting || _tray == null) return;
        string? timerText = null;
        if (_timer.IsRunning)
        {
            var r = _timer.Remaining;
            timerText = $"{ActionVerb(_timer.Action)} в {DateTime.Now + r:HH:mm} (через {FormatShort(r)})";
        }
        string key = (EffectivePower ? "1" : "0") + timerText;
        if (key == _lastTrayText) return;
        _lastTrayText = key;
        _tray.Update(EffectivePower, timerText);
    }

    private static string ActionVerb(TimerAction a) => a switch
    {
        TimerAction.Sleep => "Сон",
        TimerAction.LightsOff => "Подсветка погаснет",
        _ => "Выключение",
    };

    private static string FormatClock(TimeSpan t)
    {
        long s = (long)Math.Ceiling(Math.Max(0, t.TotalSeconds));
        long h = s / 3600, m = s / 60 % 60, sec = s % 60;
        return h > 0 ? $"{h}:{m:00}:{sec:00}" : $"{m:00}:{sec:00}";
    }

    private static string FormatShort(TimeSpan t)
    {
        long minutes = (long)Math.Ceiling(Math.Max(0, t.TotalMinutes));
        if (minutes < 1) return "меньше минуты";
        long h = minutes / 60, m = minutes % 60;
        return h > 0 ? (m > 0 ? $"{h} ч {m} мин" : $"{h} ч") : $"{m} мин";
    }

    private static string FormatMinutes(int minutes)
    {
        int h = minutes / 60, m = minutes % 60;
        if (h == 0) return $"{m} мин";
        if (m == 0) return $"{h} ч";
        if (m == 30) return $"{h},5 ч";
        return $"{h} ч {m} мин";
    }
}
