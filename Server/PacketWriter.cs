using System.Buffers.Binary;
using System.Text;

namespace FourLeafServer;

/// <summary>Little-endian 패킷 조립 도우미 (CP949 문자열).</summary>
public sealed class PacketWriter
{
    private readonly MemoryStream _ms = new();
    private readonly Encoding _enc;

    public PacketWriter(Encoding enc, uint? op = null)
    {
        _enc = enc;
        if (op is uint o) U32(o);
    }

    public int Length => (int)_ms.Length;

    public PacketWriter U8(int v) { _ms.WriteByte((byte)v); return this; }
    public PacketWriter Bool(bool v) => U8(v ? 1 : 0);

    public PacketWriter U16(int v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v);
        _ms.Write(b);
        return this;
    }

    public PacketWriter I16(int v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(b, (short)Math.Clamp(v, short.MinValue, short.MaxValue));
        _ms.Write(b);
        return this;
    }

    public PacketWriter U32(uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        _ms.Write(b);
        return this;
    }

    public PacketWriter U32(int v) => U32(unchecked((uint)v));

    public PacketWriter Bytes(ReadOnlySpan<byte> data) { _ms.Write(data); return this; }

    /// <summary>고정 길이 문자열 (NUL 패딩, 마지막 1바이트는 항상 NUL).</summary>
    public PacketWriter Fixed(string? text, int size)
    {
        var buf = new byte[size];
        if (!string.IsNullOrEmpty(text) && size > 1)
        {
            byte[] b = _enc.GetBytes(text);
            Array.Copy(b, buf, Math.Min(b.Length, size - 1));
        }
        _ms.Write(buf);
        return this;
    }

    /// <summary>NUL 종료 문자열.</summary>
    public PacketWriter CStr(string? text)
    {
        if (!string.IsNullOrEmpty(text)) _ms.Write(_enc.GetBytes(text));
        _ms.WriteByte(0);
        return this;
    }

    /// <summary>[u8 len][bytes + NUL] — len 은 NUL 포함 길이.</summary>
    public PacketWriter LenStr(string? text, int maxBytes = 254)
    {
        byte[] b = string.IsNullOrEmpty(text) ? [] : _enc.GetBytes(text);
        int n = Math.Min(b.Length, maxBytes);
        _ms.WriteByte((byte)(n + 1));
        _ms.Write(b, 0, n);
        _ms.WriteByte(0);
        return this;
    }

    public byte[] ToArray() => _ms.ToArray();
}
