using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Lumen.Core;

public enum TimerAction { Shutdown = 0, Sleep = 1, LightsOff = 2 }

/// <summary>
/// Countdown driven by the unbiased interrupt clock: time spent while the PC sleeps
/// is not counted, so a shutdown timer never fires the instant the PC wakes up.
/// The DispatcherTimer only ticks while a countdown is running.
/// </summary>
public sealed class PowerTimer
{
    public static readonly TimeSpan WarningLead = TimeSpan.FromSeconds(60);

    private readonly DispatcherTimer _tick;
    private ulong _end;
    private ulong _total;
    private bool _warned;

    public PowerTimer()
    {
        _tick = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
        _tick.Tick += OnTick;
    }

    public bool IsRunning { get; private set; }
    public TimerAction Action { get; private set; }
    public TimeSpan Total => TimeSpan.FromTicks((long)_total);

    public TimeSpan Remaining
    {
        get
        {
            if (!IsRunning) return TimeSpan.Zero;
            ulong now = Now();
            return now >= _end ? TimeSpan.Zero : TimeSpan.FromTicks((long)(_end - now));
        }
    }

    public double Progress => _total == 0 ? 0 : Math.Clamp(Remaining.Ticks / (double)_total, 0, 1);

    public event Action? Ticked;
    public event Action<TimerAction>? Elapsed;
    public event Action<TimerAction>? Warning;

    public void Start(TimeSpan duration, TimerAction action)
    {
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        _total = (ulong)duration.Ticks;
        _end = Now() + _total;
        Action = action;
        IsRunning = true;
        _warned = duration <= WarningLead;   // a 1-minute timer needs no separate warning
        _tick.Start();
        Ticked?.Invoke();
    }

    public void Cancel()
    {
        if (!IsRunning) return;
        IsRunning = false;
        _tick.Stop();
        Ticked?.Invoke();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!IsRunning) { _tick.Stop(); return; }
        var remaining = Remaining;
        if (!_warned && remaining <= WarningLead)
        {
            _warned = true;
            Warning?.Invoke(Action);
        }
        if (remaining == TimeSpan.Zero)
        {
            IsRunning = false;
            _tick.Stop();
            Ticked?.Invoke();
            Elapsed?.Invoke(Action);
            return;
        }
        Ticked?.Invoke();
    }

    private static ulong Now()
    {
        QueryUnbiasedInterruptTime(out ulong t);   // 100 ns units, excludes sleep/hibernate
        return t;
    }

    [DllImport("kernel32.dll")]
    private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);
}
