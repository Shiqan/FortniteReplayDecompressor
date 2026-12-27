using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace Unreal.Core;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Core/Public/Serialization/BitArchive.h
/// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Core/Private/Serialization/BitArchive.cpp
/// </summary>
public class BitReader : FBitArchive
{
    private ReadOnlyMemory<byte> _buffer;
    private bool _bufferMaterialized = true;
    protected ReadOnlyMemory<byte> Buffer
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (!_bufferMaterialized && _byteArray is { } arr)
            {
                _buffer = new ReadOnlyMemory<byte>(arr, _byteOffset, _byteLen);
                _bufferMaterialized = true;
            }
            return _buffer;
        }
        set
        {
            _buffer = value;
            _bufferMaterialized = true;
            _byteLen = value.Length;
            if (MemoryMarshal.TryGetArray(value, out var seg))
            {
                _byteArray = seg.Array;
                _byteOffset = seg.Offset;
            }
            else
            {
                _byteArray = null;
                _byteOffset = 0;
            }
        }
    }
    private byte[]? _byteArray;
    private int _byteOffset;
    private int _byteLen;
    private byte[]? _reusableBuffer;
    private protected int _pos;
    private protected int _lastBit;

    public override int Position
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _pos;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected set => _pos = value;
    }

    private int CurrentByte => _pos >> 3;

    public int LastBit
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _lastBit;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private set => _lastBit = value;
    }

    public override int MarkPosition { get; protected set; }

    [InlineArray(5)]
    private struct TempLastBitBuffer
    {
        private int _element0;
    }

    private TempLastBitBuffer _tempLastBit;
    private VectorCacheEntry[]? _vectorCache;

    private struct VectorCacheEntry
    {
        public ulong X;
        public ulong Y;
        public ulong Z;
        public uint KeyMeta;
        public FVector? Value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ReadUInt64LE(byte[] array, int offset)
    {
        var v = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), offset));
        return BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ReadUInt32LE(byte[] array, int offset)
    {
        var v = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), offset));
        return BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort ReadUInt16LE(byte[] array, int offset)
    {
        var v = Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), offset));
        return BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ulong ReadTailUInt64(int curByte)
    {
        if (_byteArray is { } arr)
        {
            var avail = Math.Min(8, _byteLen - curByte);
            ulong raw = 0;
            ref var start = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), _byteOffset + curByte);
            for (var i = 0; i < avail; i++)
            {
                raw |= (ulong)Unsafe.Add(ref start, i) << (i * 8);
            }
            return raw;
        }
        else
        {
            var span = _buffer.Span;
            var avail = Math.Min(8, _byteLen - curByte);
            ulong raw = 0;
            for (var i = 0; i < avail; i++)
            {
                raw |= (ulong)span[curByte + i] << (i * 8);
            }
            return raw;
        }
    }


    public BitReader()
    {

    }

    public BitReader(ReadOnlyMemory<byte> input)
    {
        Buffer = input;
        LastBit = Buffer.Length * 8;
    }

    public BitReader(ReadOnlyMemory<byte> input, int bitCount)
    {
        Buffer = input;
        LastBit = bitCount;
    }

    /// <summary>
    /// Initializes a new instance of the BitReader class based on the specified bytes.
    /// </summary>
    /// <param name="input">The input bytes.</param>
    public BitReader(ReadOnlySpan<byte> input)
    {
        Buffer = input.ToArray();
        LastBit = Buffer.Length * 8;
    }

    /// <summary>
    /// Initializes a new instance of the BitReader class based on the specified bytes.
    /// </summary>
    /// <param name="input">The input bool[].</param>
    /// <param name="bitCount">Set last bit position.</param>
    public BitReader(ReadOnlySpan<byte> input, int bitCount)
    {
        Buffer = input.ToArray();
        LastBit = bitCount;
    }

    public void FillBuffer(ReadOnlyMemory<byte> input)
    {
        Buffer = input;
        LastBit = Buffer.Length * 8;
        Position = 0;
        IsError = false;
    }

    public void FillBuffer(ReadOnlyMemory<byte> input, int bitCount)
    {
        Buffer = input;
        LastBit = bitCount;
        Position = 0;
        IsError = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void FillBufferDirect(byte[] array, int offset, int length, int bitCount)
    {
        _bufferMaterialized = false;
        _byteArray = array;
        _byteOffset = offset;
        _byteLen = length;
        _lastBit = bitCount;
        _pos = 0;
        IsError = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void UpdateDirectBuffer(byte[] array, int length, int bitCount)
    {
        _bufferMaterialized = false;
        _byteArray = array;
        _byteOffset = 0;
        _byteLen = length;
        _lastBit = bitCount;
    }

    /// <summary>
    /// Fill the buffer and reset this BitReader. Useful when created with the empty constructor.
    /// </summary>
    public void FillBuffer(ReadOnlySpan<byte> input)
    {
        if (_reusableBuffer == null || _reusableBuffer.Length < input.Length)
        {
            _reusableBuffer = new byte[Math.Max(input.Length * 2, 2048)];
        }
        input.CopyTo(_reusableBuffer);
        Buffer = _reusableBuffer.AsMemory(0, input.Length);
        LastBit = input.Length * 8;
        Position = 0;
        IsError = false;
    }

    /// <summary>
    /// Fill the buffer and reset this BitReader. Useful when created with the empty constructor.
    /// </summary>
    public void FillBuffer(ReadOnlySpan<byte> input, int bitCount)
    {
        if (_reusableBuffer == null || _reusableBuffer.Length < input.Length)
        {
            _reusableBuffer = new byte[Math.Max(input.Length * 2, 2048)];
        }
        input.CopyTo(_reusableBuffer);
        Buffer = _reusableBuffer.AsMemory(0, input.Length);
        LastBit = bitCount;
        Position = 0;
        IsError = false;
    }

    /// <summary>
    /// Reads <paramref name="bitCount"/> bits directly from <paramref name="source"/> into this reader's reusable buffer without allocating.
    /// </summary>
    public void FillBitsFrom(FBitArchive source, int bitCount)
    {
        if (bitCount <= 0 || !source.CanRead(bitCount))
        {
            IsError = bitCount < 0 || source.IsError;
            Buffer = ReadOnlyMemory<byte>.Empty;
            LastBit = 0;
            Position = 0;
            return;
        }

        var requiredBytes = (bitCount + 7) / 8;
        if (_reusableBuffer == null || _reusableBuffer.Length < requiredBytes)
        {
            _reusableBuffer = new byte[Math.Max(requiredBytes * 2, 2048)];
        }

        source.ReadBits(_reusableBuffer.AsSpan(0, requiredBytes), bitCount);
        Buffer = _reusableBuffer.AsMemory(0, requiredBytes);
        LastBit = bitCount;
        Position = 0;
        IsError = source.IsError;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool AtEnd() => _pos >= _lastBit;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool CanRead(int count) => _pos + count <= _lastBit;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadContentBlockActorFast(out bool bHasRepLayout, out uint payload)
    {
        var pos = _pos;
        var curByte = pos >> 3;
        if (_byteArray is { } arr && !IsError && curByte + 8 <= _byteLen)
        {
            var raw = ReadUInt64LE(arr, _byteOffset + curByte) >> (pos & 7);
            if ((raw & 2UL) != 0)
            {
                if ((raw & 4UL) == 0 && pos + 10 <= _lastBit)
                {
                    bHasRepLayout = (raw & 1UL) != 0;
                    payload = (uint)(raw >> 3) & 0x7Fu;
                    _pos = pos + 10;
                    return true;
                }

                if ((raw & 4UL) != 0 && (raw & 1024UL) == 0 && pos + 18 <= _lastBit)
                {
                    bHasRepLayout = (raw & 1UL) != 0;
                    payload = ((uint)(raw >> 3) & 0x7Fu) | (((uint)(raw >> 11) & 0x7Fu) << 7);
                    _pos = pos + 18;
                    return true;
                }
            }
        }

        bHasRepLayout = false;
        payload = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool PeekBit()
    {
        var pos = _pos;
        var bit = pos & 7;
        var byteIdx = pos >> 3;
        if (_byteArray is { } arr)
        {
            return (Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), _byteOffset + byteIdx) & (1 << bit)) != 0;
        }
        return (_buffer.Span[byteIdx] & (1 << bit)) != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadThreeBitsFast(out uint value)
    {
        var pos = _pos;
        var curByte = pos >> 3;
        if (_byteArray is { } arr && !IsError && curByte + 8 <= _byteLen && pos + 3 <= _lastBit)
        {
            value = (uint)(ReadUInt64LE(arr, _byteOffset + curByte) >> (pos & 7)) & 7u;
            _pos = pos + 3;
            return true;
        }

        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadFourBitsFast(out uint value)
    {
        var pos = _pos;
        var curByte = pos >> 3;
        if (_byteArray is { } arr && !IsError && curByte + 8 <= _byteLen && pos + 4 <= _lastBit)
        {
            value = (uint)(ReadUInt64LE(arr, _byteOffset + curByte) >> (pos & 7)) & 0xFu;
            _pos = pos + 4;
            return true;
        }

        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool ReadBit()
    {
        var pos = _pos;
        if (((uint)pos >= (uint)_lastBit) | IsError)
        {
            IsError = true;
            return false;
        }

        _pos = pos + 1;
        if (_byteArray is { } arr)
        {
            return ((Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), _byteOffset + (pos >> 3)) >> (pos & 7)) & 1) != 0;
        }

        return ((_buffer.Span[pos >> 3] >> (pos & 7)) & 1) != 0;
    }

    public override T[] ReadArray<T>(Func<T> func1)
    {
        ArgumentNullException.ThrowIfNull(func1);

        var count = ReadUInt32();
        if (IsError || count == 0)
        {
            return [];
        }

        if ((ulong)count > (ulong)GetBitsLeft())
        {
            IsError = true;
            return [];
        }

        var arr = new T[count];
        for (var i = 0; i < count; i++)
        {
            arr[i] = func1.Invoke();
            if (IsError)
            {
                break;
            }
        }

        return arr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override int ReadBitsToInt(int bitCount)
    {
        var pos = _pos;
        if (bitCount < 0 || pos + bitCount > _lastBit)
        {
            IsError = true;
            return 0;
        }
        if (bitCount == 0) return 0;

        var curByte = pos >> 3;
        var shift = pos & 7;
        var mask = bitCount == 64 ? ~0UL : (1UL << bitCount) - 1UL;
        if (_byteArray is { } arr && curByte + 8 <= _byteLen && (bitCount <= 57 || shift == 0))
        {
            var val = ReadUInt64LE(arr, _byteOffset + curByte);
            _pos = pos + bitCount;
            return (int)((val >> shift) & mask);
        }

        if (bitCount <= 57 || shift == 0)
        {
            var val = ReadTailUInt64(curByte);
            _pos = pos + bitCount;
            return (int)((val >> shift) & mask);
        }

        var result = 0;
        for (var i = 0; i < bitCount; i++)
        {
            if (IsError)
            {
                return 0;
            }

            if (ReadBit())
            {
                result |= (1 << i);
            }
        }
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override ulong ReadBitsToLong(int bitCount)
    {
        var pos = _pos;
        if (bitCount < 0 || pos + bitCount > _lastBit)
        {
            IsError = true;
            return 0;
        }
        if (bitCount == 0) return 0;

        var curByte = pos >> 3;
        var shift = pos & 7;
        var mask = bitCount == 64 ? ~0UL : (1UL << bitCount) - 1UL;
        if (_byteArray is { } arr && curByte + 8 <= _byteLen && (bitCount <= 57 || shift == 0))
        {
            var val = ReadUInt64LE(arr, _byteOffset + curByte);
            _pos = pos + bitCount;
            return (val >> shift) & mask;
        }

        if (bitCount <= 57 || shift == 0)
        {
            var val = ReadTailUInt64(curByte);
            _pos = pos + bitCount;
            return (val >> shift) & mask;
        }

        var result = 0UL;
        for (var i = 0; i < bitCount; i++)
        {
            if (ReadBit())
            {
                result |= (1UL << i);
            }
        }

        return result;
    }

    public override void ReadBits(Span<byte> destination, int bitCount)
    {
        if (!CanRead(bitCount) || bitCount < 0)
        {
            IsError = true;
            return;
        }

        var bitCountUsedInByte = Position & 7;
        var byteCount = bitCount / 8;
        var extraBits = bitCount % 8;
        var span = Buffer.Span;
        var currentByte = CurrentByte;

        if (bitCountUsedInByte == 0)
        {
            if (byteCount > 0)
            {
                span.Slice(currentByte, byteCount).CopyTo(destination);
                Position += (byteCount * 8);
            }
            if (extraBits > 0)
            {
                destination[byteCount] = (byte)(span[CurrentByte] & ((1 << extraBits) - 1));
                Position += extraBits;
            }
            return;
        }

        var neededBytes = (bitCount + 7) / 8;
        destination[..neededBytes].Clear();

        var bitCountLeftInByte = 8 - bitCountUsedInByte;
        var shiftDelta = (1 << bitCountUsedInByte) - 1;
        for (var i = 0; i < byteCount; i++)
        {
            destination[i] = (byte)(
                (span[currentByte + i] >> bitCountUsedInByte) |
                ((span[currentByte + i + 1] & shiftDelta) << bitCountLeftInByte)
            );
        }
        Position += (byteCount * 8);

        bitCount %= 8;
        for (var i = 0; i < bitCount; i++)
        {
            var bit = (Buffer.Span[CurrentByte] & (1 << (Position & 7))) > 0;
            Position++;
            if (bit)
            {
                destination[neededBytes - 1] |= (byte)(1 << i);
            }
        }
    }

    public override ReadOnlySpan<byte> ReadBits(int bitCount)
    {
        if (!CanRead(bitCount) || bitCount < 0)
        {
            IsError = true;
            return [];
        }

        var bitCountUsedInByte = Position & 7;
        var byteCount = bitCount / 8;
        var extraBits = bitCount % 8;
        if (bitCountUsedInByte == 0 && extraBits == 0)
        {
            var byteResult = Buffer.Span.Slice(CurrentByte, byteCount);
            Position += bitCount;
            return byteResult;
        }

        Span<byte> result = new byte[(bitCount + 7) / 8];
        ReadBits(result, bitCount);
        return result;
    }

    public override ReadOnlySpan<byte> ReadBits(uint bitCount) => ReadBits((int)bitCount);

    public override bool ReadBoolean() => ReadBit();

    public override byte PeekByte()
    {
        var result = ReadByte();
        Position -= 8;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override byte ReadByte()
    {
        var pos = _pos;
        var bitCountUsedInByte = pos & 7;
        var cur = pos >> 3;
        _pos = pos + 8;

        if (_byteArray is { } arr)
        {
            var offsetCur = _byteOffset + cur;
            if (bitCountUsedInByte == 0)
            {
                return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), offsetCur);
            }

            if (cur + 2 <= _byteLen)
            {
                return (byte)(ReadUInt16LE(arr, offsetCur) >> bitCountUsedInByte);
            }

            return (byte)((arr[offsetCur] >> bitCountUsedInByte) | ((arr[offsetCur + 1] & ((1 << bitCountUsedInByte) - 1)) << (8 - bitCountUsedInByte)));
        }

        var span = _buffer.Span;
        return (bitCountUsedInByte == 0)
            ? span[cur]
            : (byte)((span[cur] >> bitCountUsedInByte) | ((span[cur + 1] & ((1 << bitCountUsedInByte) - 1)) << (8 - bitCountUsedInByte)));
    }

    public override T ReadByteAsEnum<T>()
    {
        var b = ReadByte();
        return Unsafe.As<byte, T>(ref b);
    }

    public void ReadBytes(Span<byte> destination)
    {
        var byteCount = destination.Length;
        var pos = _pos;
        if (byteCount < 0 || pos + (byteCount * 8) > _lastBit)
        {
            IsError = true;
            destination.Clear();
            return;
        }

        var bitCountUsedInByte = pos & 7;
        var currentByte = pos >> 3;

        if (_byteArray is { } arr)
        {
            var off = _byteOffset + currentByte;
            if (bitCountUsedInByte == 0)
            {
                new ReadOnlySpan<byte>(arr, off, byteCount).CopyTo(destination);
            }
            else
            {
                var bitCountLeftInByte = 8 - bitCountUsedInByte;
                var mask = (1 << bitCountUsedInByte) - 1;
                ref var src = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), off);
                for (var i = 0; i < byteCount; i++)
                {
                    destination[i] = (byte)((Unsafe.Add(ref src, i) >> bitCountUsedInByte) | ((Unsafe.Add(ref src, i + 1) & mask) << bitCountLeftInByte));
                }
            }
        }
        else
        {
            var span = Buffer.Span;
            if (bitCountUsedInByte == 0)
            {
                span.Slice(currentByte, byteCount).CopyTo(destination);
            }
            else
            {
                var bitCountLeftInByte = 8 - bitCountUsedInByte;
                var mask = (1 << bitCountUsedInByte) - 1;
                for (var i = 0; i < byteCount; i++)
                {
                    destination[i] = (byte)((span[currentByte + i] >> bitCountUsedInByte) | ((span[currentByte + 1 + i] & mask) << bitCountLeftInByte));
                }
            }
        }

        _pos = pos + (byteCount * 8);
    }

    public override ReadOnlySpan<byte> ReadBytes(int byteCount)
    {
        if (!CanRead(byteCount * 8) || byteCount < 0)
        {
            IsError = true;
            return [];
        }

        var bitCountUsedInByte = Position & 7;
        if (bitCountUsedInByte == 0)
        {
            var result = Buffer.Span.Slice(CurrentByte, byteCount);
            Position += (byteCount * 8);
            return result;
        }

        var output = new byte[byteCount];
        ReadBytes(output);
        return output;
    }

    public override ReadOnlySpan<byte> ReadBytes(uint byteCount) => ReadBytes((int)byteCount);

    public override ReadOnlyMemory<byte> ReadMemory(int byteCount)
    {
        if (!CanRead(byteCount * 8) || byteCount < 0)
        {
            IsError = true;
            return ReadOnlyMemory<byte>.Empty;
        }

        if ((Position & 7) == 0)
        {
            var result = Buffer.Slice(CurrentByte, byteCount);
            Position += (byteCount * 8);
            return result;
        }

        var output = new byte[byteCount];
        ReadBytes(output);
        return output;
    }

    public override string ReadBytesToString(int count)
    {
        if (count < 0 || (long)count * 8 > _lastBit - _pos)
        {
            IsError = true;
            return "";
        }

        if (count == 0)
        {
            return "";
        }

        if ((_pos & 7) == 0)
        {
            var span = _byteArray is { } arr
                ? new ReadOnlySpan<byte>(arr, _byteOffset + (_pos >> 3), count)
                : Buffer.Span.Slice(_pos >> 3, count);
            _pos += count * 8;
            return Convert.ToHexString(span);
        }

        if (count <= 64)
        {
            Span<byte> scratch = stackalloc byte[count];
            ReadBytes(scratch);
            return Convert.ToHexString(scratch);
        }

        var rented = ArrayPool<byte>.Shared.Rent(count);
        try
        {
            var span = rented.AsSpan(0, count);
            ReadBytes(span);
            return Convert.ToHexString(span);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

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

        if (length < 0 || (long)length * 8 > _lastBit - _pos)
        {
            IsError = true;
            return "";
        }

        if ((_pos & 7) == 0)
        {
            var bytes = _byteArray is { } arr
                ? new ReadOnlySpan<byte>(arr, _byteOffset + (_pos >> 3), length)
                : Buffer.Span.Slice(_pos >> 3, length);
            _pos += length * 8;
            return DecodeFString(bytes, isUnicode);
        }

        if (length <= 256)
        {
            Span<byte> scratch = stackalloc byte[length];
            ReadBytes(scratch);
            return DecodeFString(scratch, isUnicode);
        }

        var rented = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var span = rented.AsSpan(0, length);
            ReadBytes(span);
            return DecodeFString(span, isUnicode);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string DecodeFString(ReadOnlySpan<byte> bytes, bool isUnicode)
    {
        if (!isUnicode)
        {
            if (bytes.Length > 0 && bytes[^1] == 0)
            {
                bytes = bytes[..^1];
            }
            return Encoding.Default.GetString(bytes).Trim(' ');
        }

        if (bytes.Length >= 2 && bytes[^1] == 0 && bytes[^2] == 0)
        {
            bytes = bytes[..^2];
        }
        return Encoding.Unicode.GetString(bytes).Trim(' ');
    }

    public override string ReadFName()
    {
        var isHardcoded = ReadBit();
        if (isHardcoded)
        {
            uint nameIndex;
            if (EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_CHANNEL_NAMES)
            {
                nameIndex = ReadUInt32();
            }
            else
            {
                nameIndex = ReadIntPacked();
            }

            if (nameIndex < (uint)BinaryReader.UnrealNamesCache.Length && BinaryReader.UnrealNamesCache[nameIndex] != null)
            {
                return BinaryReader.UnrealNamesCache[nameIndex];
            }
            return ((UnrealNames)nameIndex).ToString();
        }

        var inString = ReadFString();
        var inNumber = ReadInt32();

        return inString;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SkipFName()
    {
        var pos = _pos;
        var curByte = pos >> 3;
        if (_byteArray is { } arr && !IsError && curByte + 8 <= _byteLen && EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_CHANNEL_NAMES)
        {
            var raw = ReadUInt64LE(arr, _byteOffset + curByte) >> (pos & 7);
            if ((raw & 1UL) != 0 && (raw & 2UL) == 0 && pos + 9 <= _lastBit)
            {
                _pos = pos + 9;
                return;
            }
        }

        var isHardcoded = ReadBit();
        if (isHardcoded)
        {
            if (EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_CHANNEL_NAMES)
            {
                _ = ReadUInt32();
            }
            else
            {
                _ = ReadIntPacked();
            }

            return;
        }

        var length = ReadInt32();
        if (length != 0)
        {
            var byteCount = length < 0 ? -2 * length : length;
            if (byteCount < 0 || (long)byteCount * 8 > _lastBit - _pos)
            {
                IsError = true;
                return;
            }

            _pos += byteCount * 8;
        }

        _ = ReadInt32();
    }

    public override FTransform ReadFTransfrom() => new()
    {
        Rotation = ReadFQuat(),
        Translation = ReadFVector(),
        Scale3D = ReadFVector()
    };

    public override string ReadGUID() => ReadBytesToString(16);

    public override string ReadGUID(int size) => ReadBytesToString(size);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override uint ReadSerializedInt(int maxValue)
    {
        if (maxValue <= 1)
        {
            return 0;
        }

        var pos = _pos;
        var curByte = pos >> 3;
        if (_byteArray is { } arr && !IsError && curByte + 8 <= _byteLen)
        {
            var raw = (uint)(ReadUInt64LE(arr, _byteOffset + curByte) >> (pos & 7));
            var uMax = (uint)maxValue;
            var lowBits = BitOperations.Log2(uMax);
            var topBit = 1U << lowBits;
            var val = raw & (topBit - 1U);
            var needExtra = val + topBit < uMax;
            var extraFlag = Unsafe.As<bool, byte>(ref needExtra);
            var bitsRead = lowBits + extraFlag;
            if (pos + bitsRead <= _lastBit)
            {
                _pos = pos + bitsRead;
                return val | ((raw & topBit) & (uint)-extraFlag);
            }
        }

        return ReadSerializedIntSlow(maxValue);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private uint ReadSerializedIntSlow(int maxValue)
    {
        uint value = 0;
        for (uint mask = 1; (value + mask) < maxValue; mask *= 2)
        {
            if (ReadBit())
            {
                value |= mask;
            }
        }

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override short ReadInt16()
    {
        var pos = _pos;
        if (pos + 16 > _lastBit)
        {
            IsError = true;
            return 0;
        }

        var curByte = pos >> 3;
        var shift = pos & 7;
        if (_byteArray is { } arr)
        {
            if (shift == 0)
            {
                _pos = pos + 16;
                return (short)ReadUInt16LE(arr, _byteOffset + curByte);
            }
            if (curByte + 4 <= _byteLen)
            {
                _pos = pos + 16;
                return (short)(ReadUInt32LE(arr, _byteOffset + curByte) >> shift);
            }
        }

        if (shift == 0)
        {
            var res = BinaryPrimitives.ReadInt16LittleEndian(_buffer.Span.Slice(curByte, 2));
            _pos = pos + 16;
            return res;
        }
        Span<byte> bytes = stackalloc byte[2];
        ReadBytes(bytes);
        return BinaryPrimitives.ReadInt16LittleEndian(bytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override int ReadInt32()
    {
        var pos = _pos;
        if (pos + 32 > _lastBit)
        {
            IsError = true;
            return 0;
        }

        var curByte = pos >> 3;
        var shift = pos & 7;
        if (_byteArray is { } arr)
        {
            if (shift == 0)
            {
                _pos = pos + 32;
                return (int)ReadUInt32LE(arr, _byteOffset + curByte);
            }
            if (curByte + 8 <= _byteLen)
            {
                _pos = pos + 32;
                return (int)(ReadUInt64LE(arr, _byteOffset + curByte) >> shift);
            }
        }

        if (shift == 0)
        {
            var res = BinaryPrimitives.ReadInt32LittleEndian(_buffer.Span.Slice(curByte, 4));
            _pos = pos + 32;
            return res;
        }
        Span<byte> bytes = stackalloc byte[4];
        ReadBytes(bytes);
        return BinaryPrimitives.ReadInt32LittleEndian(bytes);
    }

    public override bool ReadInt32AsBoolean() => ReadInt32() == 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override long ReadInt64()
    {
        var pos = _pos;
        if (pos + 64 > _lastBit)
        {
            IsError = true;
            return 0;
        }

        var curByte = pos >> 3;
        var shift = pos & 7;
        if (_byteArray is { } arr)
        {
            if (shift == 0)
            {
                _pos = pos + 64;
                return (long)ReadUInt64LE(arr, _byteOffset + curByte);
            }
            if (curByte + 9 <= _byteLen)
            {
                var off = _byteOffset + curByte;
                var lo = ReadUInt64LE(arr, off) >> shift;
                var hi = (ulong)Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), off + 8) << (64 - shift);
                _pos = pos + 64;
                return (long)(lo | hi);
            }
        }

        if (shift == 0)
        {
            var res = BinaryPrimitives.ReadInt64LittleEndian(_buffer.Span.Slice(curByte, 8));
            _pos = pos + 64;
            return res;
        }
        Span<byte> bytes = stackalloc byte[8];
        ReadBytes(bytes);
        return BinaryPrimitives.ReadInt64LittleEndian(bytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override uint ReadIntPacked()
    {
        var pos = _pos;
        var curByte = pos >> 3;
        var bitsLeft = _lastBit - pos;
        if (_byteArray is { } arr && (uint)bitsLeft >= 8u)
        {
            if (curByte + 8 <= _byteLen)
            {
                var raw = ReadUInt64LE(arr, _byteOffset + curByte) >> (pos & 7);
                uint b0 = (byte)raw;
                if ((b0 & 1) == 0)
                {
                    _pos = pos + 8;
                    return b0 >> 1;
                }

                return ReadIntPackedMultiByte(pos, bitsLeft, raw, b0 >> 1);
            }

            if (curByte + 2 <= _byteLen)
            {
                var b0 = (byte)(ReadUInt16LE(arr, _byteOffset + curByte) >> (pos & 7));
                if ((b0 & 1) == 0)
                {
                    _pos = pos + 8;
                    return (uint)b0 >> 1;
                }
            }
            else if ((pos & 7) == 0 && curByte < _byteLen)
            {
                var b0 = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), _byteOffset + curByte);
                if ((b0 & 1) == 0)
                {
                    _pos = pos + 8;
                    return (uint)b0 >> 1;
                }
            }
        }

        return ReadIntPackedSlow();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private uint ReadIntPackedMultiByte(int pos, int bitsLeft, ulong raw, uint fastVal)
    {
        if (bitsLeft >= 16)
        {
            uint b1 = (byte)(raw >> 8);
            fastVal |= (b1 >> 1) << 7;
            if ((b1 & 1) == 0)
            {
                _pos = pos + 16;
                return fastVal;
            }
            if (bitsLeft >= 24)
            {
                uint b2 = (byte)(raw >> 16);
                fastVal |= (b2 >> 1) << 14;
                if ((b2 & 1) == 0)
                {
                    _pos = pos + 24;
                    return fastVal;
                }
                if (bitsLeft >= 32)
                {
                    uint b3 = (byte)(raw >> 24);
                    fastVal |= (b3 >> 1) << 21;
                    if ((b3 & 1) == 0)
                    {
                        _pos = pos + 32;
                        return fastVal;
                    }
                    if (bitsLeft >= 40)
                    {
                        uint b4 = (byte)(raw >> 32);
                        fastVal |= (b4 >> 1) << 28;
                        _pos = pos + 40;
                        return fastVal;
                    }
                }
            }
        }

        return ReadIntPackedSlow();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private uint ReadIntPackedSlow()
    {
        var pos = _pos;
        var curByte = pos >> 3;

        if ((pos & 7) == 0)
        {
            var span = Buffer.Span;
            var srcIndex = pos >> 3;
            uint val = 0;
            for (int it = 0, shift = 0; it < 5; ++it, shift += 7)
            {
                if (!CanRead(8))
                {
                    IsError = true;
                    break;
                }
                _pos += 8;
                var b = span[srcIndex++];
                val |= (uint)((b >> 1) << shift);
                if ((b & 1) == 0)
                {
                    break;
                }
            }
            return val;
        }

        var bitCountUsedInByte = pos & 7;
        var bitCountLeftInByte = 8 - bitCountUsedInByte;
        var srcMaskByte0 = (byte)((1U << bitCountLeftInByte) - 1U);
        var srcMaskByte1 = (byte)((1U << bitCountUsedInByte) - 1U);
        var nextByteIdx = curByte + 1;
        var bufSpan = Buffer.Span;

        uint value = 0;
        for (int it = 0, shiftCount = 0; it < 5; ++it, shiftCount += 7)
        {
            if (!CanRead(8))
            {
                IsError = true;
                break;
            }

            if (nextByteIdx >= _byteLen)
            {
                nextByteIdx = curByte;
            }

            _pos += 8;

            var readByte = (byte)(((bufSpan[curByte] >> bitCountUsedInByte) & srcMaskByte0) | ((bufSpan[nextByteIdx] & srcMaskByte1) << (bitCountLeftInByte & 7)));
            value = (uint)((readByte >> 1) << shiftCount) | value;
            curByte++;
            nextByteIdx++;

            if ((readByte & 1) == 0)
            {
                break;
            }
        }
        return value;
    }

    public override FQuat ReadFQuat() => new()
    {
        X = ReadSingle(),
        Y = ReadSingle(),
        Z = ReadSingle(),
        W = ReadSingle()
    };

    public override FVector ReadFVector()
    {
        if (EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_PACKED_VECTOR_LWC_SUPPORT)
        {
            return new FVector(ReadDouble(), ReadDouble(), ReadDouble());
        }
        else
        {
            return new FVector(ReadSingle(), ReadSingle(), ReadSingle());
        }
    }

    public override FVector ReadPackedVector(int scaleFactor, int maxBits)
    {
        if (EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_PACKED_VECTOR_LWC_SUPPORT && EngineNetworkVersion != EngineNetworkVersionHistory.HISTORY_21_AND_VIEWPITCH_ONLY_DO_NOT_USE)
        {
            return ReadQuantizedVector(scaleFactor);
        }

        return ReadPackedVectorLegacy(scaleFactor, maxBits);
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/commit/db095ed4a590f2ae0f42a2fbf9e22678fbb1fb9f#diff-2641717376a3189c7cc27e9e28c26b72ce57d5d3efcf4a26b6beb0dd92eaaa0f
    /// </summary>
    private FVector ReadQuantizedVector(int scaleFactor)
    {
        var pos = _pos;
        var curByte = pos >> 3;
        if (_byteArray is { } arr && !IsError && curByte + 8 <= _byteLen && pos + 7 <= _lastBit)
        {
            var raw = ReadUInt64LE(arr, _byteOffset + curByte) >> (pos & 7);
            var fastBitCount = (int)(raw & 63U);
            if (fastBitCount > 0)
            {
                var totalBits = 7 + (fastBitCount * 3);
                if (pos + totalBits <= _lastBit)
                {
                    var fastExtraInfo = (raw >> 6) & 1UL;
                    var signBit = 1UL << (fastBitCount - 1);
                    var mask = (1UL << fastBitCount) - 1UL;
                    ulong X;
                    ulong Y;
                    ulong Z;

                    if (totalBits <= 57)
                    {
                        raw >>= 7;
                        X = raw & mask;
                        Y = (raw >> fastBitCount) & mask;
                        Z = (raw >> (fastBitCount * 2)) & mask;
                        _pos = pos + totalBits;
                    }
                    else if (fastBitCount <= 28 && (((pos + 7 + fastBitCount) >> 3) + 8 <= _byteLen))
                    {
                        X = (raw >> 7) & mask;
                        var posY = pos + 7 + fastBitCount;
                        var rawYZ = ReadUInt64LE(arr, _byteOffset + (posY >> 3)) >> (posY & 7);
                        Y = rawYZ & mask;
                        Z = (rawYZ >> fastBitCount) & mask;
                        _pos = pos + totalBits;
                    }
                    else
                    {
                        _pos = pos + 7;
                        X = ReadBitsToLong(fastBitCount);
                        Y = ReadBitsToLong(fastBitCount);
                        Z = ReadBitsToLong(fastBitCount);
                    }

                    if ((X | Y | Z) == 0 && fastBitCount == 1)
                    {
                        if (scaleFactor == 1) return FVector.ZeroBits1Scale1;
                        if (scaleFactor == 10) return FVector.ZeroBits1Scale10;
                        if (scaleFactor == 100) return FVector.ZeroBits1Scale100;
                    }

                    if (fastBitCount <= 16)
                    {
                        var keyMeta = (uint)fastBitCount | ((uint)scaleFactor << 8) | ((uint)fastExtraInfo << 24);
                        var cache = _vectorCache ??= new VectorCacheEntry[512];
                        var slot = (int)((X ^ (Y * 0x9E3779B97F4A7C15UL) ^ (Z * 0xBF58476D1CE4E5B9UL) ^ keyMeta) & 511);
                        ref var entry = ref cache[slot];
                        if (entry.KeyMeta == keyMeta && entry.X == X && entry.Y == Y && entry.Z == Z && entry.Value is { } cachedVec)
                        {
                            return cachedVec;
                        }

                        double cX = (long)(X ^ signBit) - (long)signBit;
                        double cY = (long)(Y ^ signBit) - (long)signBit;
                        double cZ = (long)(Z ^ signBit) - (long)signBit;

                        if (fastExtraInfo > 0)
                        {
                            cX /= scaleFactor;
                            cY /= scaleFactor;
                            cZ /= scaleFactor;
                        }

                        var newVec = new FVector(cX, cY, cZ)
                        {
                            Bits = fastBitCount,
                            ScaleFactor = scaleFactor,
                        };
                        entry.X = X;
                        entry.Y = Y;
                        entry.Z = Z;
                        entry.KeyMeta = keyMeta;
                        entry.Value = newVec;
                        return newVec;
                    }

                    double fX = (long)(X ^ signBit) - (long)signBit;
                    double fY = (long)(Y ^ signBit) - (long)signBit;
                    double fZ = (long)(Z ^ signBit) - (long)signBit;

                    if (fastExtraInfo > 0)
                    {
                        fX /= scaleFactor;
                        fY /= scaleFactor;
                        fZ /= scaleFactor;
                    }

                    return new FVector(fX, fY, fZ)
                    {
                        Bits = fastBitCount,
                        ScaleFactor = scaleFactor,
                    };
                }
            }
        }

        return ReadQuantizedVectorSlow(scaleFactor);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private FVector ReadQuantizedVectorSlow(int scaleFactor)
    {
        var componentBitCountAndExtraInfo = ReadSerializedInt(1 << 7);
        var componentBitCount = (int)(componentBitCountAndExtraInfo & 63U);
        var extraInfo = componentBitCountAndExtraInfo >> 6;

        if (componentBitCount > 0U)
        {
            var X = ReadBitsToLong(componentBitCount);
            var Y = ReadBitsToLong(componentBitCount);
            var Z = ReadBitsToLong(componentBitCount);

            var signBit = 1UL << componentBitCount - 1;

            double fX = (long)(X ^ signBit) - (long)signBit;
            double fY = (long)(Y ^ signBit) - (long)signBit;
            double fZ = (long)(Z ^ signBit) - (long)signBit;

            if (extraInfo > 0)
            {
                fX /= scaleFactor;
                fY /= scaleFactor;
                fZ /= scaleFactor;
            }

            return new FVector(fX, fY, fZ)
            {
                Bits = componentBitCount,
                ScaleFactor = scaleFactor,
            };
        }
        else if (extraInfo == 0)
        {
            double X = ReadSingle();
            double Y = ReadSingle();
            double Z = ReadSingle();

            return new FVector(X, Y, Z)
            {
                Bits = 32,
                ScaleFactor = scaleFactor,
            };
        }
        else
        {
            var X = ReadDouble();
            var Y = ReadDouble();
            var Z = ReadDouble();

            return new FVector(X, Y, Z)
            {
                Bits = 64,
                ScaleFactor = scaleFactor,
            };
        }
    }

    private FVector ReadPackedVectorLegacy(int scaleFactor, int maxBits)
    {
        var bits = ReadSerializedInt(maxBits);

        if (IsError)
        {
            return new FVector(0, 0, 0);
        }

        var bias = 1 << ((int)bits + 1);
        var max = 1 << ((int)bits + 2);

        var dx = ReadSerializedInt(max);
        var dy = ReadSerializedInt(max);
        var dz = ReadSerializedInt(max);

        if (IsError)
        {
            return new FVector(0, 0, 0);
        }

        var x = (dx - bias) / scaleFactor;
        var y = (dy - bias) / scaleFactor;
        var z = (dz - bias) / scaleFactor;

        return new FVector(x, y, z);
    }

    public override FRotator ReadRotation()
    {
        var pos = _pos;
        var curByte = pos >> 3;
        if (_byteArray is { } arr && !IsError && curByte + 8 <= _byteLen)
        {
            var raw = ReadUInt64LE(arr, _byteOffset + curByte) >> (pos & 7);
            if ((raw & 7UL) == 0 && pos + 3 <= _lastBit)
            {
                _pos = pos + 3;
                return FRotator.Zero;
            }

            if ((raw & 0x403UL) == 2UL && pos + 11 <= _lastBit)
            {
                _pos = pos + 11;
                return FRotator.FromInts(0, ((byte)(raw >> 2)) * 360 / 256, 0);
            }

            var pitch = 0;
            var yaw = 0;
            var roll = 0;
            int bits;

            if ((raw & 1UL) != 0)
            {
                pitch = ((byte)(raw >> 1)) * 360 / 256;
                bits = 9;
            }
            else
            {
                bits = 1;
            }

            if (((raw >> bits) & 1UL) != 0)
            {
                yaw = ((byte)(raw >> (bits + 1))) * 360 / 256;
                bits += 9;
            }
            else
            {
                bits += 1;
            }

            if (((raw >> bits) & 1UL) != 0)
            {
                roll = ((byte)(raw >> (bits + 1))) * 360 / 256;
                bits += 9;
            }
            else
            {
                bits += 1;
            }

            if (pos + bits <= _lastBit)
            {
                _pos = pos + bits;
                return FRotator.FromInts(pitch, yaw, roll);
            }
        }

        return ReadRotationSlow();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private FRotator ReadRotationSlow()
    {
        float pitch = 0;
        float yaw = 0;
        float roll = 0;

        if (ReadBit()) // Pitch
        {
            pitch = ReadByte() * 360 / 256;
        }

        if (ReadBit())
        {
            yaw = ReadByte() * 360 / 256;
        }

        if (ReadBit())
        {
            roll = ReadByte() * 360 / 256;
        }

        if (IsError)
        {
            return FRotator.Zero;
        }

        return new FRotator(pitch, yaw, roll);
    }

    public override FRotator ReadRotationShort()
    {
        var pos = _pos;
        var curByte = pos >> 3;
        if (_byteArray is { } arr && !IsError && curByte + 8 <= _byteLen)
        {
            var raw = ReadUInt64LE(arr, _byteOffset + curByte) >> (pos & 7);
            if ((raw & 7UL) == 0 && pos + 3 <= _lastBit)
            {
                _pos = pos + 3;
                return FRotator.Zero;
            }

            // Fast path for level-horizon pawn rotation: Pitch=0 (bit 0), Yaw=1 (bit 1), Yaw (bits 2..17), Roll=0 (bit 18)
            if ((raw & 0x40003UL) == 2UL && pos + 19 <= _lastBit)
            {
                _pos = pos + 19;
                return FRotator.FromInts(0, ((ushort)(raw >> 2)) * 360 / 65536, 0);
            }

            var pitch = 0;
            var yaw = 0;
            var roll = 0;
            int bits;

            if ((raw & 1UL) != 0)
            {
                pitch = ((ushort)(raw >> 1)) * 360 / 65536;
                bits = 17;
            }
            else
            {
                bits = 1;
            }

            if (((raw >> bits) & 1UL) != 0)
            {
                yaw = ((ushort)(raw >> (bits + 1))) * 360 / 65536;
                bits += 17;
            }
            else
            {
                bits += 1;
            }

            if (((raw >> bits) & 1UL) != 0)
            {
                roll = ((ushort)(raw >> (bits + 1))) * 360 / 65536;
                bits += 17;
            }
            else
            {
                bits += 1;
            }

            if (pos + bits <= _lastBit)
            {
                _pos = pos + bits;
                return FRotator.FromInts(pitch, yaw, roll);
            }
        }

        return ReadRotationShortSlow();
    }

    private FRotator ReadRotationShortSlow()
    {
        float pitch = 0;
        float yaw = 0;
        float roll = 0;

        if (ReadBit())
        {
            pitch = ReadUInt16() * 360 / 65536;
        }

        if (ReadBit())
        {
            yaw = ReadUInt16() * 360 / 65536;
        }

        if (ReadBit())
        {
            roll = ReadUInt16() * 360 / 65536;
        }

        if (IsError)
        {
            return new FRotator(0, 0, 0);
        }

        return new FRotator(pitch, yaw, roll);
    }

    public override sbyte ReadSByte() => (sbyte)ReadByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override float ReadSingle()
    {
        var pos = _pos;
        if (pos + 32 > _lastBit)
        {
            IsError = true;
            return 0;
        }

        var curByte = pos >> 3;
        var shift = pos & 7;
        if (_byteArray is { } arr)
        {
            if (shift == 0)
            {
                _pos = pos + 32;
                return BitConverter.UInt32BitsToSingle(ReadUInt32LE(arr, _byteOffset + curByte));
            }
            if (curByte + 8 <= _byteLen)
            {
                _pos = pos + 32;
                return BitConverter.UInt32BitsToSingle((uint)(ReadUInt64LE(arr, _byteOffset + curByte) >> shift));
            }
        }

        if (shift == 0)
        {
            var res = BinaryPrimitives.ReadSingleLittleEndian(_buffer.Span.Slice(curByte, 4));
            _pos = pos + 32;
            return res;
        }
        Span<byte> bytes = stackalloc byte[4];
        ReadBytes(bytes);
        return BinaryPrimitives.ReadSingleLittleEndian(bytes);
    }

    public override (T, U)[] ReadTupleArray<T, U>(Func<T> func1, Func<U> func2)
    {
        ArgumentNullException.ThrowIfNull(func1);
        ArgumentNullException.ThrowIfNull(func2);

        var count = ReadUInt32();
        if (IsError || count == 0)
        {
            return [];
        }

        if ((ulong)count > (ulong)GetBitsLeft())
        {
            IsError = true;
            return [];
        }

        var arr = new (T, U)[count];
        for (var i = 0; i < count; i++)
        {
            arr[i] = (func1.Invoke(), func2.Invoke());
            if (IsError)
            {
                break;
            }
        }

        return arr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override ushort ReadUInt16()
    {
        var pos = _pos;
        if (pos + 16 > _lastBit)
        {
            IsError = true;
            return 0;
        }

        var curByte = pos >> 3;
        var shift = pos & 7;
        if (_byteArray is { } arr)
        {
            if (shift == 0)
            {
                _pos = pos + 16;
                return ReadUInt16LE(arr, _byteOffset + curByte);
            }
            if (curByte + 4 <= _byteLen)
            {
                _pos = pos + 16;
                return (ushort)(ReadUInt32LE(arr, _byteOffset + curByte) >> shift);
            }
        }

        if (shift == 0)
        {
            var res = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.Span.Slice(curByte, 2));
            _pos = pos + 16;
            return res;
        }
        Span<byte> bytes = stackalloc byte[2];
        ReadBytes(bytes);
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override uint ReadUInt32()
    {
        var pos = _pos;
        if (pos + 32 > _lastBit)
        {
            IsError = true;
            return 0;
        }

        var curByte = pos >> 3;
        var shift = pos & 7;
        if (_byteArray is { } arr)
        {
            if (shift == 0)
            {
                _pos = pos + 32;
                return ReadUInt32LE(arr, _byteOffset + curByte);
            }
            if (curByte + 8 <= _byteLen)
            {
                _pos = pos + 32;
                return (uint)(ReadUInt64LE(arr, _byteOffset + curByte) >> shift);
            }
        }

        if (shift == 0)
        {
            var res = BinaryPrimitives.ReadUInt32LittleEndian(_buffer.Span.Slice(curByte, 4));
            _pos = pos + 32;
            return res;
        }
        Span<byte> bytes = stackalloc byte[4];
        ReadBytes(bytes);
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes);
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
        var pos = _pos;
        if (pos + 64 > _lastBit)
        {
            IsError = true;
            return 0;
        }

        var curByte = pos >> 3;
        var shift = pos & 7;
        if (_byteArray is { } arr)
        {
            if (shift == 0)
            {
                _pos = pos + 64;
                return ReadUInt64LE(arr, _byteOffset + curByte);
            }
            if (curByte + 9 <= _byteLen)
            {
                var off = _byteOffset + curByte;
                var lo = ReadUInt64LE(arr, off) >> shift;
                var hi = (ulong)Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), off + 8) << (64 - shift);
                _pos = pos + 64;
                return lo | hi;
            }
        }

        if (shift == 0)
        {
            var res = BinaryPrimitives.ReadUInt64LittleEndian(_buffer.Span.Slice(curByte, 8));
            _pos = pos + 64;
            return res;
        }
        Span<byte> bytes = stackalloc byte[8];
        ReadBytes(bytes);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override double ReadDouble()
    {
        var pos = _pos;
        if (pos + 64 > _lastBit)
        {
            IsError = true;
            return 0;
        }

        var curByte = pos >> 3;
        var shift = pos & 7;
        if (_byteArray is { } arr)
        {
            if (shift == 0)
            {
                _pos = pos + 64;
                return BitConverter.UInt64BitsToDouble(ReadUInt64LE(arr, _byteOffset + curByte));
            }
            if (curByte + 9 <= _byteLen)
            {
                var off = _byteOffset + curByte;
                var lo = ReadUInt64LE(arr, off) >> shift;
                var hi = (ulong)Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(arr), off + 8) << (64 - shift);
                _pos = pos + 64;
                return BitConverter.UInt64BitsToDouble(lo | hi);
            }
        }

        if (shift == 0)
        {
            var res = BinaryPrimitives.ReadDoubleLittleEndian(_buffer.Span.Slice(curByte, 8));
            _pos = pos + 64;
            return res;
        }
        Span<byte> bytes = stackalloc byte[8];
        ReadBytes(bytes);
        return BinaryPrimitives.ReadDoubleLittleEndian(bytes);
    }

    public override void Seek(int offset, SeekOrigin seekOrigin = SeekOrigin.Begin)
    {
        if (offset < 0 || offset > _lastBit || (seekOrigin == SeekOrigin.Current && offset + _pos > _lastBit))
        {
            IsError = true;
            return;
        }

        _ = (seekOrigin switch
        {
            SeekOrigin.Begin => _pos = offset,
            SeekOrigin.End => _pos = _lastBit - offset,
            SeekOrigin.Current => _pos += offset,
            _ => _pos = offset,
        });
    }

    public override void SkipBytes(uint byteCount) => SkipBytes((int)byteCount);

    public override void SkipBytes(int byteCount) => Seek(byteCount * 8, SeekOrigin.Current);

    public override void SkipBits(int numbits) => Seek(numbits, SeekOrigin.Current);

    public override void SkipBits(uint numbits) => SkipBits((int)numbits);

    public override void Mark() => MarkPosition = Position;

    public override void Pop() => Position = MarkPosition;

    public override int GetBitsLeft() => LastBit - Position;

    public override void AppendDataFromChecked(ReadOnlySpan<byte> data, int bitCount)
    {
        LastBit += bitCount;

        // this works only because partial bunches are enforced to be byte aligned
        var combined = new byte[Buffer.Length + data.Length];
        Buffer.CopyTo(combined);
        data.CopyTo(combined.AsSpan(Buffer.Length));

        Buffer = combined;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int SetReceivePropsTempEnd(int size)
    {
        var saved = _lastBit;
        var setPosition = _pos + size;
        if (size < 0 || setPosition > saved)
        {
            IsError = true;
            return saved;
        }

        _lastBit = setPosition;
        return saved;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void RestoreReceivePropsTempEnd(int savedLastBit, out bool isError, out int bitsLeft)
    {
        isError = IsError;
        var curEnd = _lastBit;
        bitsLeft = isError ? 0 : curEnd - _pos;
        _pos = curEnd;
        _lastBit = savedLastBit;
        IsError = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override void SetTempEnd(int size, FBitArchiveEndIndex index)
    {
        var setPosition = _pos + size;
        _tempLastBit[(int)index] = _lastBit;
        if (size < 0 || setPosition > _lastBit)
        {
            IsError = true;
            return;
        }

        _lastBit = setPosition;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override void RestoreTempEnd(FBitArchiveEndIndex index)
    {
        _pos = _lastBit;
        _lastBit = _tempLastBit[(int)index];
        IsError = false;
    }
}
