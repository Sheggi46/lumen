using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Lumen.Core;

public interface ISerialLine : IDisposable
{
    void Write(byte[] data);

    /// <summary>Reads available bytes, waiting up to <paramref name="timeoutMs"/> for the first one. Returns 0 on timeout.</summary>
    int Read(byte[] buffer, int timeoutMs);

    void DiscardInput();
}

/// <summary>
/// Minimal, allocation-free Win32 serial port. DTR/RTS are kept low so that
/// Arduino Nano / ESP32 boards are not reset or held in reset by the host.
/// </summary>
public sealed class SerialLine : ISerialLine
{
    private readonly SafeFileHandle _handle;

    private SerialLine(SafeFileHandle handle) => _handle = handle;

    public static SerialLine Open(string port, int baud)
    {
        var h = CreateFileW(@"\\.\" + port, GENERIC_READ | GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
            throw new IOException($"{port}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
        try
        {
            SetupComm(h, 1024, 1024);

            var dcb = new DCB { DCBlength = (uint)Marshal.SizeOf<DCB>() };
            if (!GetCommState(h, ref dcb)) throw LastError(port);
            dcb.BaudRate = (uint)baud;
            dcb.Flags = 1;          // fBinary; no parity check, no flow control, DTR/RTS disabled
            dcb.ByteSize = 8;
            dcb.Parity = 0;         // NOPARITY
            dcb.StopBits = 0;       // ONESTOPBIT
            if (!SetCommState(h, ref dcb)) throw LastError(port);

            // ReadFile returns at once if data is buffered, otherwise waits up to 20 ms for the first byte.
            var timeouts = new COMMTIMEOUTS
            {
                ReadIntervalTimeout = uint.MaxValue,
                ReadTotalTimeoutMultiplier = uint.MaxValue,
                ReadTotalTimeoutConstant = 20,
                WriteTotalTimeoutMultiplier = 0,
                WriteTotalTimeoutConstant = 500,
            };
            if (!SetCommTimeouts(h, ref timeouts)) throw LastError(port);

            EscapeCommFunction(h, CLRDTR);
            EscapeCommFunction(h, CLRRTS);
            PurgeComm(h, PURGE_RXCLEAR | PURGE_TXCLEAR);
            return new SerialLine(h);
        }
        catch
        {
            h.Dispose();
            throw;
        }
    }

    public void Write(byte[] data)
    {
        if (!WriteFile(_handle, data, data.Length, out int written, IntPtr.Zero))
            throw LastError("write");
        if (written != data.Length) throw new IOException("Serial write timed out");
    }

    public int Read(byte[] buffer, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
        while (true)
        {
            if (!ReadFile(_handle, buffer, buffer.Length, out int read, IntPtr.Zero))
                throw LastError("read");
            if (read > 0) return read;
            if (Environment.TickCount64 >= deadline) return 0;
        }
    }

    public void DiscardInput() => PurgeComm(_handle, PURGE_RXCLEAR);

    public void Dispose() => _handle.Dispose();

    /// <summary>
    /// USB serial ports (CH340, CP210x, FTDI, native CDC). The motherboard UART (\Device\Serial*)
    /// and Bluetooth virtual ports are skipped: probing them is pointless and BT ports can hang.
    /// </summary>
    public static string[] ListUsbPorts()
    {
        var result = new List<string>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (key == null) return Array.Empty<string>();
            foreach (var name in key.GetValueNames())
            {
                if (name.StartsWith(@"\Device\Serial", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Contains("Bth", StringComparison.OrdinalIgnoreCase)) continue;
                if (key.GetValue(name) is string port && port.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
                    result.Add(port.Trim());
            }
        }
        catch
        {
            // Registry not readable — treat as "no ports".
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result.ToArray();
    }

    private static IOException LastError(string what) =>
        new($"{what}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");

    // ───── Win32 ─────
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, OPEN_EXISTING = 3;
    private const uint PURGE_TXCLEAR = 0x0004, PURGE_RXCLEAR = 0x0008;
    private const uint CLRRTS = 4, CLRDTR = 6;

    [StructLayout(LayoutKind.Sequential)]
    private struct DCB
    {
        public uint DCBlength;
        public uint BaudRate;
        public uint Flags;
        public ushort wReserved;
        public ushort XonLim;
        public ushort XoffLim;
        public byte ByteSize;
        public byte Parity;
        public byte StopBits;
        public byte XonChar;
        public byte XoffChar;
        public byte ErrorChar;
        public byte EofChar;
        public byte EvtChar;
        public ushort wReserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COMMTIMEOUTS
    {
        public uint ReadIntervalTimeout;
        public uint ReadTotalTimeoutMultiplier;
        public uint ReadTotalTimeoutConstant;
        public uint WriteTotalTimeoutMultiplier;
        public uint WriteTotalTimeoutConstant;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle h, ref DCB dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle h, ref DCB dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle h, ref COMMTIMEOUTS t);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetupComm(SafeFileHandle h, uint inQueue, uint outQueue);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PurgeComm(SafeFileHandle h, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool EscapeCommFunction(SafeFileHandle h, uint func);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle h, byte[] buffer, int toRead, out int read, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle h, byte[] buffer, int toWrite, out int written, IntPtr overlapped);
}
