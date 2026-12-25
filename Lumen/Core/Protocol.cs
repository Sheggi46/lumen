using System;

namespace Lumen.Core;

/// <summary>
/// Wire protocol shared with firmware/LumenController.ino.
/// frame = A5 5A CMD LEN PAYLOAD[LEN] CRC8(poly 0x07 over CMD, LEN, PAYLOAD)
/// </summary>
public static class Protocol
{
    public const byte Sync1 = 0xA5;
    public const byte Sync2 = 0x5A;
    public const byte Wake = 0xFF;
    public const byte CmdHello = 0x01;
    public const byte CmdSet = 0x02;
    public const byte CmdSave = 0x03;
    public const byte ResponseFlag = 0x80;
    public const int MaxPayload = 32;

    public static byte Crc8(byte crc, byte data)
    {
        crc ^= data;
        for (int i = 0; i < 8; i++)
            crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
        return crc;
    }

    public static byte[] Build(byte cmd, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPayload) throw new ArgumentOutOfRangeException(nameof(payload));
        var frame = new byte[payload.Length + 5];
        frame[0] = Sync1;
        frame[1] = Sync2;
        frame[2] = cmd;
        frame[3] = (byte)payload.Length;
        byte crc = Crc8(Crc8(0, cmd), (byte)payload.Length);
        for (int i = 0; i < payload.Length; i++)
        {
            frame[4 + i] = payload[i];
            crc = Crc8(crc, payload[i]);
        }
        frame[^1] = crc;
        return frame;
    }
}

public readonly record struct Frame(byte Cmd, byte[] Payload);

/// <summary>Byte-by-byte frame decoder (mirror of the firmware parser).</summary>
public sealed class FrameParser
{
    private enum S { Sync1, Sync2, Cmd, Len, Payload, Crc }

    private S _state = S.Sync1;
    private byte _cmd, _len;
    private int _pos;
    private readonly byte[] _buf = new byte[Protocol.MaxPayload];

    public void Reset() => _state = S.Sync1;

    public bool Feed(byte b, out Frame frame)
    {
        frame = default;
        switch (_state)
        {
            case S.Sync1:
                if (b == Protocol.Sync1) _state = S.Sync2;
                break;
            case S.Sync2:
                _state = b == Protocol.Sync2 ? S.Cmd : (b == Protocol.Sync1 ? S.Sync2 : S.Sync1);
                break;
            case S.Cmd:
                _cmd = b;
                _state = S.Len;
                break;
            case S.Len:
                if (b > Protocol.MaxPayload) { _state = S.Sync1; break; }
                _len = b;
                _pos = 0;
                _state = b == 0 ? S.Crc : S.Payload;
                break;
            case S.Payload:
                _buf[_pos++] = b;
                if (_pos >= _len) _state = S.Crc;
                break;
            case S.Crc:
                _state = S.Sync1;
                byte crc = Protocol.Crc8(Protocol.Crc8(0, _cmd), _len);
                for (int i = 0; i < _len; i++) crc = Protocol.Crc8(crc, _buf[i]);
                if (crc != b) return false;
                frame = new Frame(_cmd, _buf.AsSpan(0, _len).ToArray());
                return true;
        }
        return false;
    }
}
