using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace Unreal.Core;

/// <summary>
/// Custom Binary Reader with methods for Unreal Engine replay files
/// </summary>
public sealed class BinaryReader : FArchive
{
    public ReadOnlyMemory<byte> Bytes;
    private readonly byte[]? _byteArray;
    private readonly int _byteOffset;
    private byte[]? _pooledBuffer;
    private readonly int _length;
    private int _position;
    public override int Position { get => _position; protected set => Seek(value); }

    internal static readonly string[] UnrealNamesCache = InitUnrealNamesCache();

    private static string[] InitUnrealNamesCache()
    {
        var names = Enum.GetNames<UnrealNames>();
        var values = (int[])Enum.GetValuesAsUnderlyingType<UnrealNames>();
        var max = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] > max) max = values[i];
        }
        var cache = new string[max + 1];
        for (var i = 0; i < values.Length; i++)
        {
            cache[values[i]] = names[i];
        }
        return cache;
    }

    /// <summary>
    /// Initializes a new instance of the CustomBinaryReader class based on the specified stream.
    /// </summary>
    /// <param name="input">An stream.</param>
    /// <seealso cref="System.IO.BinaryReader"/>
    public BinaryReader(Stream input)
    {
        if (input.CanSeek)
        {
            var length = (int)input.Length;
            var bytes = GC.AllocateUninitializedArray<byte>(length);
            input.ReadExactly(bytes);
            Bytes = bytes;
            _byteArray = bytes;
            _byteOffset = 0;
            _length = length;
        }
        else
        {
            using var ms = new MemoryStream();
            input.CopyTo(ms);
            var arr = ms.ToArray();
            Bytes = arr;
            _byteArray = arr;
            _byteOffset = 0;
            _length = arr.Length;
        }
        _position = 0;
    }

    public BinaryReader(ReadOnlyMemory<byte> input)
    {
        Bytes = input;
        if (MemoryMarshal.TryGetArray(input, out var seg))
        {
            _byteArray = seg.Array;
            _byteOffset = seg.Offset;
        }
        _length = Bytes.Length;
        _position = 0;
    }

    public BinaryReader(byte[] pooledBuffer, int length, bool returnToPool)
    {
        ArgumentNullException.ThrowIfNull(pooledBuffer);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, pooledBuffer.Length);

        Bytes = pooledBuffer.AsMemory(0, length);
        _byteArray = pooledBuffer;
        _byteOffset = 0;
        _pooledBuffer = returnToPool ? pooledBuffer : null;
        _length = length;
        _position = 0;
    }

    public static BinaryReader FromStreamPooled(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.CanSeek)
        {
            var remaining = input.Length - input.Position;
            if (remaining <= 0)
            {
                return new BinaryReader(ReadOnlyMemory<byte>.Empty);
            }

            if (remaining <= int.MaxValue)
            {
                var length = (int)remaining;
                var buffer = ArrayPool<byte>.Shared.Rent(length);
                try
                {
                    input.ReadExactly(buffer, 0, length);
                    return new BinaryReader(buffer, length, returnToPool: true);
                }
                catch
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                    throw;
                }
            }
        }

        return new BinaryReader(input);
    }

    protected override void Dispose(bool disposing)
    {
        var buffer = Interlocked.Exchange(ref _pooledBuffer, null);
        if (buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        base.Dispose(disposing);
    }

    public BinaryReader(ReadOnlySpan<byte> input)
    {
        var arr = input.ToArray();
        Bytes = arr;
        _byteArray = arr;
        _byteOffset = 0;
        _length = arr.Length;
        _position = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadMemoryBacking(int byteCount, [NotNullWhen(true)] out byte[]? array, out int offset)
    {
        if (_byteArray is { } arr && _position + byteCount <= _length)
        {
            array = arr;
            offset = _byteOffset + _position;
            _position += byteCount;
            return true;
        }

        array = null;
        offset = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort ReadUInt16LE(byte[] array, int offset)
    {
        var v = Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), offset));
        return BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ReadUInt32LE(byte[] array, int offset)
    {
        var v = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), offset));
        return BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ReadUInt64LE(byte[] array, int offset)
    {
        var v = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), offset));
        return BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool AtEnd() => _position >= _length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool CanRead(int count) => _position + count < _length;

    public override T[] ReadArray<T>(Func<T> func1)
    {
        var count = ReadUInt32();
        var arr = new T[count];
        for (var i = 0; i < count; i++)
        {
            arr[i] = (func1.Invoke());
        }
        return arr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool ReadBoolean()
    {
        if (_byteArray is { } arr && (uint)_position < (uint)_length)
        {
            return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), _byteOffset + _position++) != 0;
        }
        return Bytes.Span[_position++] != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override byte ReadByte()
    {
        if (_byteArray is { } arr && (uint)_position < (uint)_length)
        {
            return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), _byteOffset + _position++);
        }
        return Bytes.Span[_position++];
    }

    public override T ReadByteAsEnum<T>()
    {
        var b = ReadByte();
        return Unsafe.As<byte, T>(ref b);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override ReadOnlySpan<byte> ReadBytes(int byteCount)
    {
        if (_byteArray is { } arr && (uint)byteCount <= (uint)(_length - _position))
        {
            var span = new ReadOnlySpan<byte>(arr, _byteOffset + _position, byteCount);
            _position += byteCount;
            return span;
        }

        var result = Bytes.Span.Slice(_position, byteCount);
        _position += byteCount;
        return result;
    }

    public override ReadOnlySpan<byte> ReadBytes(uint byteCount) => ReadBytes((int)byteCount);

    public override ReadOnlyMemory<byte> ReadMemory(int byteCount)
    {
        var result = Bytes.Slice(_position, byteCount);
        _position += byteCount;
        return result;
    }

    public override string ReadBytesToString(int count) => Convert.ToHexString(ReadBytes(count));

    public override string ReadFString()
    {
        var length = ReadInt32();

        if (length == 0)
        {
            return "";
        }

        var isUnicode = length < 0;
        if (isUnicode)
        {
            length = -2 * length;
        }

        var bytes = ReadBytes(length);
        if (!isUnicode)
        {
            if (bytes.Length > 0 && bytes[^1] == 0)
            {
                bytes = bytes[..^1];
            }
            return Encoding.Default.GetString(bytes).Trim(' ');
        }
        else
        {
            if (bytes.Length >= 2 && bytes[^1] == 0 && bytes[^2] == 0)
            {
                bytes = bytes[..^2];
            }
            return Encoding.Unicode.GetString(bytes).Trim(' ');
        }
    }

    public override string ReadFName()
    {
        var isHardcoded = ReadBoolean();
        if (isHardcoded)
        {
            var nameIndex = EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_CHANNEL_NAMES ? ReadUInt32() : ReadIntPacked();
            if (nameIndex < (uint)UnrealNamesCache.Length && UnrealNamesCache[nameIndex] != null)
            {
                return UnrealNamesCache[nameIndex];
            }
            return ((UnrealNames)nameIndex).ToString();
        }

        var inString = ReadFString();
        ReadInt32(); // inNumber

        return inString;
    }

    public override FTransform ReadFTransfrom() => new()
    {
        Rotation = ReadFQuat(),
        Translation = ReadFVector(),
        Scale3D = ReadFVector(),
    };

    public override FQuat ReadFQuat() => new()
    {
        X = ReadSingle(),
        Y = ReadSingle(),
        Z = ReadSingle(),
        W = ReadSingle()
    };

    public override FVector ReadFVector() => new(ReadSingle(), ReadSingle(), ReadSingle());

    public override string ReadGUID() => ReadBytesToString(16);

    public override string ReadGUID(int size) => ReadBytesToString(size);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override short ReadInt16()
    {
        if (_byteArray is { } arr && (uint)_position + 2U <= (uint)_length)
        {
            var v = (short)ReadUInt16LE(arr, _byteOffset + _position);
            _position += 2;
            return v;
        }
        var result = BinaryPrimitives.ReadInt16LittleEndian(Bytes.Span.Slice(_position, 2));
        _position += 2;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override int ReadInt32()
    {
        if (_byteArray is { } arr && (uint)_position + 4U <= (uint)_length)
        {
            var v = (int)ReadUInt32LE(arr, _byteOffset + _position);
            _position += 4;
            return v;
        }
        var result = BinaryPrimitives.ReadInt32LittleEndian(Bytes.Span.Slice(_position, 4));
        _position += 4;
        return result;
    }

    public override bool ReadInt32AsBoolean() => ReadUInt32() >= 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override long ReadInt64()
    {
        if (_byteArray is { } arr && (uint)_position + 8U <= (uint)_length)
        {
            var v = (long)ReadUInt64LE(arr, _byteOffset + _position);
            _position += 8;
            return v;
        }
        var result = BinaryPrimitives.ReadInt64LittleEndian(Bytes.Span.Slice(_position, 8));
        _position += 8;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override uint ReadIntPacked()
    {
        if (_byteArray is { } arr)
        {
            uint val = 0;
            var pos = _position;
            var offset = _byteOffset;
            ref var baseRef = ref MemoryMarshal.GetArrayDataReference(arr);
            for (var shift = 0; pos < _length && shift < 35; shift += 7)
            {
                var nextByte = Unsafe.Add(ref baseRef, offset + pos++);
                val |= (uint)(nextByte >> 1) << shift;
                if ((nextByte & 1) == 0)
                {
                    _position = pos;
                    return val;
                }
            }
        }

        uint value = 0;
        byte count = 0;
        var remaining = true;
        var span = Bytes.Span;

        while (remaining)
        {
            var nextByte = span[_position++];
            remaining = (nextByte & 1) == 1;            // Check 1 bit to see if theres more after this
            nextByte >>= 1;                             // Shift to get actual 7 bit value
            value += (uint)nextByte << (7 * count++);   // Add to total value
        }
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override sbyte ReadSByte() => (sbyte)ReadByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override float ReadSingle()
    {
        if (_byteArray is { } arr && (uint)_position + 4U <= (uint)_length)
        {
            var v = BitConverter.UInt32BitsToSingle(ReadUInt32LE(arr, _byteOffset + _position));
            _position += 4;
            return v;
        }
        var result = BinaryPrimitives.ReadSingleLittleEndian(Bytes.Span.Slice(_position, 4));
        _position += 4;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override double ReadDouble()
    {
        if (_byteArray is { } arr && (uint)_position + 8U <= (uint)_length)
        {
            var v = BitConverter.UInt64BitsToDouble(ReadUInt64LE(arr, _byteOffset + _position));
            _position += 8;
            return v;
        }
        var result = BinaryPrimitives.ReadDoubleLittleEndian(Bytes.Span.Slice(_position, 8));
        _position += 8;
        return result;
    }

    public override (T, U)[] ReadTupleArray<T, U>(Func<T> func1, Func<U> func2)
    {
        var count = ReadUInt32();
        var arr = new (T, U)[count];
        for (var i = 0; i < count; i++)
        {
            arr[i] = (func1.Invoke(), func2.Invoke());
        }
        return arr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override ushort ReadUInt16()
    {
        if (_byteArray is { } arr && (uint)_position + 2U <= (uint)_length)
        {
            var v = ReadUInt16LE(arr, _byteOffset + _position);
            _position += 2;
            return v;
        }
        var result = BinaryPrimitives.ReadUInt16LittleEndian(Bytes.Span.Slice(_position, 2));
        _position += 2;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override uint ReadUInt32()
    {
        if (_byteArray is { } arr && (uint)_position + 4U <= (uint)_length)
        {
            var v = ReadUInt32LE(arr, _byteOffset + _position);
            _position += 4;
            return v;
        }
        var result = BinaryPrimitives.ReadUInt32LittleEndian(Bytes.Span.Slice(_position, 4));
        _position += 4;
        return result;
    }

    public override bool ReadUInt32AsBoolean() => ReadUInt32() >= 1u;

    public override T ReadUInt32AsEnum<T>()
    {
        var val = ReadUInt32();
        return Unsafe.As<uint, T>(ref val);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override ulong ReadUInt64()
    {
        if (_byteArray is { } arr && (uint)_position + 8U <= (uint)_length)
        {
            var v = ReadUInt64LE(arr, _byteOffset + _position);
            _position += 8;
            return v;
        }
        var result = BinaryPrimitives.ReadUInt64LittleEndian(Bytes.Span.Slice(_position, 8));
        _position += 8;
        return result;
    }

    public override void Seek(int offset, SeekOrigin seekOrigin = SeekOrigin.Begin)
    {
        if (offset < 0 || offset > _length || (seekOrigin == SeekOrigin.Current && offset + _position > _length))
        {
            IsError = true;
            return;
        }

        _ = (seekOrigin switch
        {
            SeekOrigin.Begin => _position = offset,
            SeekOrigin.End => _position = _length - offset,
            SeekOrigin.Current => _position += offset,
            _ => _position = offset,
        });
    }

    public override void SkipBytes(uint byteCount) => SkipBytes((int)byteCount);

    public override void SkipBytes(int byteCount) => _position += byteCount;
}
