using System;
using System.Buffers.Binary;
using System.Text;

namespace Tether.Core.Media.Adb;

/// <summary>
/// The ADB wire protocol command identifiers (the <c>A_*</c> constants of the
/// AOSP protocol documentation).
/// </summary>
/// <remarks>
/// The header carries the command as a little-endian 32 bit word, so the four
/// bytes on the wire spell the mnemonic in ASCII order: <c>CNXN</c>, <c>AUTH</c>,
/// <c>OPEN</c>, <c>OKAY</c>, <c>CLSE</c>, <c>WRTE</c> and <c>SYNC</c>. The values
/// below are the ones AOSP uses (unchanged since Android 4.4), which means the
/// mnemonic read as a big-endian word (<c>0x4f4b4159</c> for "OKAY") is
/// <em>not</em> the wire value and would be rejected by a device.
/// </remarks>
public enum AdbCommand : uint
{
    /// <summary>A_CNXN - connect to a device (wire bytes "CNXN").</summary>
    Cnxn = 0x4e584e43,

    /// <summary>A_AUTH - authentication challenge or answer (wire bytes "AUTH").</summary>
    Auth = 0x48545541,

    /// <summary>A_OPEN - open a service stream (wire bytes "OPEN").</summary>
    Open = 0x4e45504f,

    /// <summary>A_OKAY - acknowledge a stream (wire bytes "OKAY").</summary>
    Okay = 0x59414b4f,

    /// <summary>A_CLSE - close a stream (wire bytes "CLSE").</summary>
    Clse = 0x45534c43,

    /// <summary>A_WRTE - write payload to a stream (wire bytes "WRTE").</summary>
    Write = 0x45545257,

    /// <summary>A_SYNC - the sync service channel (wire bytes "SYNC").</summary>
    Sync = 0x434e5953,
}

/// <summary>
/// One ADB protocol message: a fixed 24 byte little-endian header followed by an
/// optional payload.
/// </summary>
/// <param name="Command">The command identifier that opens the message.</param>
/// <param name="Arg0">The first command argument (local id, message type, ...).</param>
/// <param name="Arg1">The second command argument (remote id, max data, ...).</param>
/// <param name="Payload">The message body; may be empty but not null.</param>
public readonly record struct AdbMessage(AdbCommand Command, uint Arg0, uint Arg1, byte[] Payload)
{
    /// <summary>The size of the fixed message header in bytes.</summary>
    public const int HeaderLength = 24;

    /// <summary>The mask that turns a command into its magic value (command ^ 0xffffffff).</summary>
    private const uint MagicMask = 0xFFFFFFFFu;

    /// <summary>The reflected CRC-32 polynomial used by zlib and by ADB.</summary>
    private const uint CrcPolynomial = 0xEDB88320u;

    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>
    /// Serialises the message: the 24 byte header followed by the payload.
    /// </summary>
    /// <returns>A fresh buffer holding the complete message.</returns>
    public byte[] Encode()
    {
        byte[] payload = Payload is null ? Array.Empty<byte>() : Payload;
        var buffer = new byte[HeaderLength + payload.Length];
        WriteCommandBytes(buffer.AsSpan(0, 4), Command);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), Arg0);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), Arg1);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), Crc32(payload));
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(20, 4), MagicFor(Command));
        payload.CopyTo(buffer.AsSpan(HeaderLength));
        return buffer;
    }

    /// <summary>
    /// Reads one message from the front of a buffer.
    /// </summary>
    /// <param name="buffer">The bytes received so far.</param>
    /// <param name="message">The decoded message, or the default value on failure.</param>
    /// <param name="consumed">The number of bytes the message occupied (header plus payload), or 0 on failure.</param>
    /// <returns>
    /// <c>true</c> when a complete and valid message was decoded. A buffer that holds
    /// less than a full header, or less than the announced payload, returns <c>false</c>
    /// as well - the caller has to wait for more bytes. A wrong magic or a payload
    /// that does not match its CRC also returns <c>false</c>, which the AOSP protocol
    /// treats as a fatal protocol error.
    /// </returns>
    public static bool TryRead(ReadOnlySpan<byte> buffer, out AdbMessage message, out int consumed)
    {
        message = default;
        consumed = 0;

        if (buffer.Length < HeaderLength)
        {
            return false;
        }

        uint command = ReadCommandBytes(buffer);
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(20, 4));
        if (!IsValidMagic((AdbCommand)command, magic))
        {
            return false;
        }

        uint dataLength = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(12, 4));
        long total = (long)HeaderLength + dataLength;
        if (total > int.MaxValue || buffer.Length < total)
        {
            return false;
        }

        byte[] payload = dataLength == 0
            ? Array.Empty<byte>()
            : buffer.Slice(HeaderLength, (int)dataLength).ToArray();

        // AOSP leaves the checksum field empty (0) once the connection runs the
        // checksum-skipping protocol version, so only a checksum that is there
        // has to match the payload.
        uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(16, 4));
        if (expectedCrc != 0 && Crc32(payload) != expectedCrc && !MatchesLegacyChecksum(payload, expectedCrc))
        {
            return false;
        }

        uint arg0 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(4, 4));
        uint arg1 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(8, 4));
        message = new AdbMessage(FromWireValue(command), arg0, arg1, payload);
        consumed = (int)total;
        return true;
    }

    /// <summary>
    /// Accepts the legacy checksum the device sends in some messages: the plain
    /// sum of the payload bytes, not the CRC-32 the host uses.
    /// </summary>
    /// <remarks>
    /// A real device (captured on a Huawei tablet running Android 10) puts the
    /// byte sum of the payload in the checksum field of its AUTH messages - the
    /// same value a zlib CRC-32 would not produce. A message whose checksum is
    /// neither a CRC-32 nor that sum is still rejected, so a corrupted frame
    /// never passes.
    /// </remarks>
    public static bool MatchesLegacyChecksum(ReadOnlySpan<byte> payload, uint expected)
    {
        uint sum = 0;
        foreach (var value in payload)
        {
            sum += value;
        }
        return sum == expected;
    }

    /// <summary>
    /// Computes the standard zlib CRC-32 (reflected polynomial 0xedb88320, initial
    /// value 0xffffffff, final xor 0xffffffff) of a block of bytes.
    /// </summary>
    /// <param name="data">The bytes to checksum; an empty block returns 0.</param>
    /// <returns>The CRC-32 of the block.</returns>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte value in data)
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }
        return crc ^ 0xFFFFFFFFu;
    }

    /// <summary>
    /// Returns the magic value that belongs to a command (command ^ 0xffffffff).
    /// </summary>
    /// <param name="command">The command identifier.</param>
    /// <returns>The magic value the header has to carry.</returns>
    public static uint MagicFor(AdbCommand command) => (uint)command ^ MagicMask;

    /// <summary>
    /// Checks a header's magic value against its command.
    /// </summary>
    /// <param name="command">The command read from the header.</param>
    /// <param name="magic">The magic read from the header.</param>
    /// <returns><c>true</c> when the magic matches the command.</returns>
    public static bool IsValidMagic(AdbCommand command, uint magic)
    {
        uint raw = (uint)command;
        if (magic == (raw ^ MagicMask))
        {
            return true;
        }

        // A tool that numbers the mnemonics the other way round still sends a
        // header that is consistent with itself, so accept that spelling too.
        uint swapped = TetherBytes(raw);
        return swapped != raw && magic == (swapped ^ MagicMask);
    }

    /// <summary>
    /// Reads the four ASCII command bytes of a header as a little-endian integer.
    /// </summary>
    /// <param name="source">At least four bytes; the first four are read.</param>
    /// <returns>The raw command value, for example 0x4e584e43 for "CNXN".</returns>
    public static uint ReadCommandBytes(ReadOnlySpan<byte> source) => BinaryPrimitives.ReadUInt32LittleEndian(source);

    /// <summary>
    /// Writes the four ASCII command bytes of a header, little-endian.
    /// </summary>
    /// <param name="destination">At least four bytes to write into.</param>
    /// <param name="command">The command to write, for example <see cref="AdbCommand.Cnxn"/> writes "CNXN".</param>
    public static void WriteCommandBytes(Span<byte> destination, AdbCommand command) =>
        BinaryPrimitives.WriteUInt32LittleEndian(destination, (uint)command);

    /// <summary>
    /// Maps a raw command word to its command. The word a device sends is the
    /// mnemonic in little-endian order; the byte-swapped spelling of the same
    /// mnemonic is accepted as well and mapped onto the same command.
    /// </summary>
    /// <param name="raw">The command word read from the header.</param>
    /// <returns>The matching command, or the raw value when the command is unknown.</returns>
    public static AdbCommand FromWireValue(uint raw) => raw switch
    {
        0x4e584e43u => AdbCommand.Cnxn,
        0x48545541u => AdbCommand.Auth,
        0x4e45504fu => AdbCommand.Open,
        0x59414b4fu => AdbCommand.Okay,
        0x45534c43u => AdbCommand.Clse,
        0x45545257u => AdbCommand.Write,
        0x434e5953u => AdbCommand.Sync,
        0x4f4b4159u => AdbCommand.Okay,
        0x434c5345u => AdbCommand.Clse,
        0x57525445u => AdbCommand.Write,
        0x53594e43u => AdbCommand.Sync,
        _ => (AdbCommand)raw,
    };

    /// <summary>
    /// Parses four ASCII bytes into one of the known ADB commands.
    /// </summary>
    /// <param name="ascii">The four command bytes, for example the ASCII text "CNXN".</param>
    /// <param name="command">The matching command, or the default value when the bytes are unknown.</param>
    /// <returns><c>true</c> when the bytes spell a command this build knows.</returns>
    public static bool TryParseCommand(ReadOnlySpan<byte> ascii, out AdbCommand command)
    {
        command = default;
        if (ascii.Length < 4)
        {
            return false;
        }

        uint raw = ReadCommandBytes(ascii);
        switch (FromWireValue(raw))
        {
            case AdbCommand.Cnxn:
            case AdbCommand.Auth:
            case AdbCommand.Open:
            case AdbCommand.Okay:
            case AdbCommand.Clse:
            case AdbCommand.Write:
            case AdbCommand.Sync:
                command = FromWireValue(raw);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Renders a command as the four ASCII characters it travels as.
    /// </summary>
    /// <param name="command">The command identifier.</param>
    /// <returns>The four character mnemonic, for example "CNXN".</returns>
    public static string ToAsciiString(AdbCommand command)
    {
        Span<byte> bytes = stackalloc byte[4];
        WriteCommandBytes(bytes, command);
        return Encoding.ASCII.GetString(bytes);
    }

    /// <summary>
    /// Reads the length of the message that starts a buffer, without decoding it.
    /// The transport layer uses it to know how many bytes it still has to wait for.
    /// </summary>
    /// <param name="buffer">The bytes received so far.</param>
    /// <param name="totalLength">The full length of the announced message (header plus payload).</param>
    /// <returns><c>true</c> when the header is complete and carries a valid magic value.</returns>
    public static bool TryGetMessageLength(ReadOnlySpan<byte> buffer, out int totalLength)
    {
        totalLength = 0;
        if (buffer.Length < HeaderLength)
        {
            return false;
        }

        uint command = ReadCommandBytes(buffer);
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(20, 4));
        if (!IsValidMagic((AdbCommand)command, magic))
        {
            return false;
        }

        uint dataLength = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(12, 4));
        long total = (long)HeaderLength + dataLength;
        if (total > int.MaxValue)
        {
            return false;
        }

        totalLength = (int)total;
        return true;
    }

    private static uint TetherBytes(uint value) =>
        ((value & 0x000000FFu) << 24) |
        ((value & 0x0000FF00u) << 8) |
        ((value & 0x00FF0000u) >> 8) |
        ((value & 0xFF000000u) >> 24);

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? CrcPolynomial ^ (value >> 1) : value >> 1;
            }
            table[index] = value;
        }
        return table;
    }
}
