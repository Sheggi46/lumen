using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Lumen.Core;

public enum LinkStatus { Searching, Connected, NotFound }

public sealed record DeviceInfo(string Port, int FirmwareVersion, int MaxLeds, int Board)
{
    public string BoardName => Board switch
    {
        1 => "Arduino (AVR)",
        2 => "ESP32",
        _ => "Контроллер",
    };
}

/// <summary>
/// Owns the serial connection on a dedicated background thread.
/// The UI only posts the latest desired state; intermediate states are coalesced,
/// so dragging a slider never floods the port and never blocks the UI.
/// </summary>
public sealed class DeviceLink : IDisposable
{
    public const int Baud = 115200;

    private readonly Func<IReadOnlyList<string>> _listPorts;
    private readonly Func<string, ISerialLine> _openPort;
    private readonly AutoResetEvent _signal = new(false);
    private readonly object _gate = new();
    private readonly Thread _thread;

    private LedState? _desired;
    private bool _saveRequested;
    private bool _forceScan = true;
    private bool _resync;
    private bool _devicesChanged;
    private volatile bool _stopping;
    private string? _preferredPort;

    // Timings (overridable for tests).
    public int WakeDelayMs { get; init; } = 25;
    public int ReplyTimeoutMs { get; init; } = 200;
    public int HelloTimeoutMs { get; init; } = 300;
    public int ProbeBudgetMs { get; init; } = 3000;
    public int IdlePollMs { get; init; } = 2000;
    public int RetryProbeMs { get; init; } = 15000;
    public int Attempts { get; init; } = 3;

    /// <summary>Raised on the worker thread.</summary>
    public event Action<LinkStatus, DeviceInfo?>? StatusChanged;

    public LinkStatus Status { get; private set; } = LinkStatus.Searching;
    public DeviceInfo? Device { get; private set; }

    public DeviceLink(Func<IReadOnlyList<string>> listPorts, Func<string, ISerialLine> openPort, string? preferredPort = null)
    {
        _listPorts = listPorts;
        _openPort = openPort;
        _preferredPort = preferredPort;
        _thread = new Thread(Run) { IsBackground = true, Name = "Lumen device link", Priority = ThreadPriority.BelowNormal };
    }

    public static DeviceLink CreateDefault(string? preferredPort) =>
        new(SerialLine.ListUsbPorts, port => SerialLine.Open(port, Baud), preferredPort);

    public void Start() => _thread.Start();

    public void Submit(LedState state)
    {
        lock (_gate) _desired = state;
        _signal.Set();
    }

    public void RequestSave()
    {
        lock (_gate) _saveRequested = true;
        _signal.Set();
    }

    /// <summary>Re-sends the current state (e.g. after system resume, when the board may have reset).</summary>
    public void Resync()
    {
        lock (_gate) _resync = true;
        _signal.Set();
    }

    /// <summary>Drops the current connection (if any) and searches again.</summary>
    public void Rescan()
    {
        lock (_gate) _forceScan = true;
        _signal.Set();
    }

    /// <summary>Hint from WM_DEVICECHANGE: something was plugged or unplugged.</summary>
    public void NotifyDevicesChanged()
    {
        lock (_gate) _devicesChanged = true;
        _signal.Set();
    }

    private void Run()
    {
        ISerialLine? line = null;
        LedState? sent = null;
        string[] knownPorts = Array.Empty<string>();
        long lastProbe = long.MinValue / 2;
        var parser = new FrameParser();

        // On Dispose (_stopping) a connected link still flushes a pending SET/SAVE, then exits.
        while (true)
        {
            try
            {
                if (line == null)
                {
                    if (_stopping) break;
                    bool force;
                    lock (_gate)
                    {
                        force = _forceScan;
                        _forceScan = false;
                        _devicesChanged = false;
                    }

                    var ports = SafeListPorts();
                    bool changed = !ports.SequenceEqual(knownPorts, StringComparer.OrdinalIgnoreCase);
                    long now = Environment.TickCount64;
                    if (force || changed || (ports.Length > 0 && now - lastProbe >= RetryProbeMs))
                    {
                        if (force || changed) Publish(LinkStatus.Searching, null);
                        knownPorts = ports;
                        lastProbe = now;
                        var (found, info) = Probe(ports, parser);
                        if (found != null && info != null)
                        {
                            line = found;
                            sent = null;
                            _preferredPort = info.Port;
                            Publish(LinkStatus.Connected, info);
                        }
                        else
                        {
                            Publish(LinkStatus.NotFound, null);
                        }
                    }

                    if (line == null)
                    {
                        _signal.WaitOne(IdlePollMs);
                        continue;
                    }
                }

                LedState? want;
                bool save, reconnect;
                lock (_gate)
                {
                    reconnect = _forceScan;
                    want = _desired;
                    if (_resync) { sent = null; _resync = false; }
                    save = _saveRequested;
                    if (!reconnect) _saveRequested = false;
                }

                if (reconnect && !_stopping)
                {
                    // _forceScan stays set, so the next iteration probes immediately.
                    CloseLine(ref line);
                    sent = null;
                    continue;
                }

                bool worked = false;
                if (want is { } w && w != sent)
                {
                    Exchange(line, parser, Protocol.CmdSet, w.ToPayload());
                    sent = w;
                    worked = true;
                }
                if (save)
                {
                    Exchange(line, parser, Protocol.CmdSave, Array.Empty<byte>());
                    worked = true;
                }

                if (!worked)
                {
                    if (_stopping) break;
                    bool signaled = _signal.WaitOne(IdlePollMs);
                    bool devicesChanged;
                    lock (_gate)
                    {
                        devicesChanged = _devicesChanged;
                        _devicesChanged = false;
                    }
                    if ((!signaled || devicesChanged) && Device is { } d &&
                        !SafeListPorts().Contains(d.Port, StringComparer.OrdinalIgnoreCase))
                        throw new IOException("Port disappeared");
                }
            }
            catch (Exception)
            {
                if (_stopping) break;
                bool hadLine = line != null;
                CloseLine(ref line);
                sent = null;
                knownPorts = Array.Empty<string>();   // forces a new probe if the port is still there
                if (hadLine)
                {
                    lock (_gate) _saveRequested = false;
                    Publish(LinkStatus.Searching, null);
                }
                _signal.WaitOne(300);
            }
        }

        CloseLine(ref line);
    }

    private (ISerialLine? line, DeviceInfo? info) Probe(string[] ports, FrameParser parser)
    {
        IEnumerable<string> order = ports;
        if (_preferredPort != null && ports.Contains(_preferredPort, StringComparer.OrdinalIgnoreCase))
            order = new[] { _preferredPort }.Concat(ports.Where(p => !p.Equals(_preferredPort, StringComparison.OrdinalIgnoreCase)));

        foreach (var port in order)
        {
            if (_stopping) break;
            ISerialLine? line = null;
            try
            {
                line = _openPort(port);
                var info = Hello(line, parser, port);
                if (info != null) return (line, info);
            }
            catch
            {
                // Busy, missing or not our device — try the next one.
            }
            line?.Dispose();
        }
        return (null, null);
    }

    private DeviceInfo? Hello(ISerialLine line, FrameParser parser, string port)
    {
        // Opening the port may reboot an Arduino (bootloader ~1-2 s), so keep asking for a while.
        long deadline = Environment.TickCount64 + ProbeBudgetMs;
        var frame = Protocol.Build(Protocol.CmdHello, ReadOnlySpan<byte>.Empty);
        while (Environment.TickCount64 < deadline && !_stopping)
        {
            Send(line, frame);
            var reply = ReadReply(line, parser, Protocol.CmdHello | Protocol.ResponseFlag, HelloTimeoutMs);
            if (reply is { } r && r.Payload.Length >= 7 && r.Payload[0] == 'L' && r.Payload[1] == 'U' && r.Payload[2] == 'M')
                return new DeviceInfo(port, r.Payload[3], r.Payload[4] | (r.Payload[5] << 8), r.Payload[6]);
        }
        return null;
    }

    private void Exchange(ISerialLine line, FrameParser parser, byte cmd, byte[] payload)
    {
        var frame = Protocol.Build(cmd, payload);
        for (int attempt = 0; attempt < Attempts; attempt++)
        {
            Send(line, frame);
            if (ReadReply(line, parser, (byte)(cmd | Protocol.ResponseFlag), ReplyTimeoutMs) != null) return;
        }
        throw new TimeoutException("Controller does not respond");
    }

    private void Send(ISerialLine line, byte[] frame)
    {
        line.DiscardInput();
        line.Write(new[] { Protocol.Wake });
        if (WakeDelayMs > 0) Thread.Sleep(WakeDelayMs);
        line.Write(frame);
    }

    private static Frame? ReadReply(ISerialLine line, FrameParser parser, byte expected, int timeoutMs)
    {
        parser.Reset();
        var buf = new byte[64];
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            int remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0) return null;
            int n = line.Read(buf, remaining);
            for (int i = 0; i < n; i++)
                if (parser.Feed(buf[i], out var f) && f.Cmd == expected)
                    return f;
        }
    }

    private string[] SafeListPorts()
    {
        try { return _listPorts().ToArray(); }
        catch { return Array.Empty<string>(); }
    }

    private void Publish(LinkStatus status, DeviceInfo? info)
    {
        if (Status == status && Equals(Device, info)) return;
        Status = status;
        Device = info;
        try { StatusChanged?.Invoke(status, info); }
        catch { /* never let a UI handler kill the link thread */ }
    }

    private static void CloseLine(ref ISerialLine? line)
    {
        try { line?.Dispose(); } catch { }
        line = null;
    }

    public void Dispose()
    {
        _stopping = true;
        _signal.Set();
        // The handle is left to the finalizer if the thread is still finishing a blocking call.
        if (!_thread.IsAlive || _thread.Join(3000)) _signal.Dispose();
    }
}
