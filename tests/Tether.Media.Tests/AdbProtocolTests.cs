using System;
using System.Collections.Generic;
using System.Text;
using Tether.Core.Media.Adb;

namespace Tether.Media.Tests;

/// <summary>
/// Checks for the ADB framing in <c>Tether.Core.Media.Adb.AdbProtocol</c>: the
/// header layout, the CRC-32 of the payload and the rules that reject a broken
/// message.
/// </summary>
public static class AdbProtocolTests
{
    /// <summary>
    /// The checks the media test runner executes.
    /// </summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("crc32 matches the zlib reference vectors", () =>
        {
            Check(AdbMessage.Crc32(Encoding.ASCII.GetBytes("123456789")) == 0xCBF43926u,
                "CRC32(\"123456789\") must be 0xCBF43926");
            Check(AdbMessage.Crc32(ReadOnlySpan<byte>.Empty) == 0u, "CRC32 of nothing must be 0");
            Check(AdbMessage.Crc32(Encoding.ASCII.GetBytes("a")) == 0xE8B7BE43u,
                "CRC32(\"a\") must be 0xE8B7BE43");
            Check(AdbMessage.Crc32(Encoding.ASCII.GetBytes("abc")) == 0x352441C2u,
                "CRC32(\"abc\") must be 0x352441C2");
            Check(AdbMessage.Crc32(Encoding.ASCII.GetBytes("The quick brown fox jumps over the lazy dog")) == 0x414FA339u,
                "CRC32 of the pangram must be 0x414FA339");
        }),

        ("the header carries the documented fields", () =>
        {
            var payload = Encoding.ASCII.GetBytes("device::ro.product.name=tablet;");
            var message = new AdbMessage(AdbCommand.Cnxn, 0x11223344, 0x55667788, payload);
            byte[] encoded = message.Encode();

            Check(encoded.Length == AdbMessage.HeaderLength + payload.Length, "the encoding is header plus payload");
            Check(encoded[0] == (byte)'C' && encoded[1] == (byte)'N' && encoded[2] == (byte)'X' && encoded[3] == (byte)'N',
                "the command travels as the four ASCII bytes CNXN");
            Check(ReadUInt32(encoded, 4) == 0x11223344, "arg0 is stored little-endian");
            Check(ReadUInt32(encoded, 8) == 0x55667788, "arg1 is stored little-endian");
            Check(ReadUInt32(encoded, 12) == (uint)payload.Length, "the header announces the payload length");
            Check(ReadUInt32(encoded, 16) == AdbMessage.Crc32(payload), "the header carries the CRC-32 of the payload");
            Check(ReadUInt32(encoded, 20) == (0x4e584e43u ^ 0xFFFFFFFFu), "the magic is the command xor 0xffffffff");
        }),

        ("every command travels as its ascii mnemonic", () =>
        {
            var expected = new (AdbCommand Command, string Mnemonic)[]
            {
                (AdbCommand.Cnxn, "CNXN"),
                (AdbCommand.Auth, "AUTH"),
                (AdbCommand.Open, "OPEN"),
                (AdbCommand.Okay, "OKAY"),
                (AdbCommand.Clse, "CLSE"),
                (AdbCommand.Write, "WRTE"),
                (AdbCommand.Sync, "SYNC"),
            };

            foreach ((AdbCommand command, string mnemonic) in expected)
            {
                byte[] encoded = new AdbMessage(command, 0, 0, Array.Empty<byte>()).Encode();
                string onTheWire = Encoding.ASCII.GetString(encoded, 0, 4);
                Check(onTheWire == mnemonic, command + " must travel as " + mnemonic + " but travelled as " + onTheWire);
                Check(AdbMessage.ToAsciiString(command) == mnemonic, command + " must render as " + mnemonic);
                Check(AdbMessage.TryParseCommand(Encoding.ASCII.GetBytes(mnemonic), out AdbCommand parsed) && parsed == command,
                    mnemonic + " must parse into its command");
            }
        }),

        ("a message survives a round trip through the wire", () =>
        {
            var payload = Encoding.ASCII.GetBytes("shell:pm list packages");
            var original = new AdbMessage(AdbCommand.Open, 7, 42, payload);
            byte[] encoded = original.Encode();

            Check(AdbMessage.TryRead(encoded, out AdbMessage decoded, out int consumed), "a complete message is decoded");
            Check(consumed == encoded.Length, "the consumed count is the header plus the payload");
            Check(decoded.Command == AdbCommand.Open && decoded.Arg0 == 7 && decoded.Arg1 == 42,
                "the command and both arguments survive the round trip");
            Check(decoded.Payload.SequenceEqual(payload), "the payload survives the round trip");
        }),

        ("a message without a payload survives a round trip", () =>
        {
            var original = new AdbMessage(AdbCommand.Clse, 1, 2, Array.Empty<byte>());
            byte[] encoded = original.Encode();

            Check(encoded.Length == AdbMessage.HeaderLength, "a message without a payload is only the header");
            Check(AdbMessage.TryRead(encoded, out AdbMessage decoded, out int consumed), "the header alone is a message");
            Check(consumed == AdbMessage.HeaderLength && decoded.Payload.Length == 0, "an empty payload stays empty");
            Check(decoded.Command == AdbCommand.Clse && decoded.Arg0 == 1 && decoded.Arg1 == 2, "the arguments survive");
        }),

        ("a wrong magic is rejected", () =>
        {
            byte[] encoded = new AdbMessage(AdbCommand.Cnxn, 0, 0, Array.Empty<byte>()).Encode();
            encoded[20] ^= 0xFF;

            Check(!AdbMessage.TryRead(encoded, out _, out int consumed), "a broken magic must not decode");
            Check(consumed == 0, "a rejected message consumes nothing");
        }),

        ("a truncated header is rejected", () =>
        {
            byte[] encoded = new AdbMessage(AdbCommand.Cnxn, 0, 0, Array.Empty<byte>()).Encode();

            for (int length = 0; length < AdbMessage.HeaderLength; length++)
            {
                Check(!AdbMessage.TryRead(encoded.AsSpan(0, length), out _, out _),
                    "a header of " + length + " bytes must not decode");
            }

            Check(!AdbMessage.TryRead(ReadOnlySpan<byte>.Empty, out _, out _), "an empty buffer must not decode");
        }),

        ("a truncated payload is not read yet", () =>
        {
            byte[] encoded = new AdbMessage(AdbCommand.Write, 0, 0, Encoding.ASCII.GetBytes("payload")).Encode();

            Check(!AdbMessage.TryRead(encoded.AsSpan(0, encoded.Length - 1), out _, out int consumed),
                "a message whose payload is incomplete must not decode");
            Check(consumed == 0, "an incomplete message consumes nothing");
            Check(AdbMessage.TryGetMessageLength(encoded, out int total) && total == encoded.Length,
                "the announced length tells the transport how many bytes are still missing");
        }),

        ("a corrupted payload fails the crc check", () =>
        {
            byte[] encoded = new AdbMessage(AdbCommand.Write, 0, 0, Encoding.ASCII.GetBytes("payload")).Encode();
            Check(ReadUInt32(encoded, 16) != 0, "the fixture has to carry a checksum to be worth corrupting");
            encoded[AdbMessage.HeaderLength] ^= 0x01;

            Check(!AdbMessage.TryRead(encoded, out _, out int consumed), "a payload that does not match its crc must not decode");
            Check(consumed == 0, "a corrupted message consumes nothing");
        }),

        ("a message without a checksum is still read", () =>
        {
            // The AOSP protocol skips the checksum once the connection runs the
            // checksum-skipping version, so an empty checksum field is not an error.
            byte[] encoded = new AdbMessage(AdbCommand.Write, 0, 0, Encoding.ASCII.GetBytes("payload")).Encode();
            encoded[16] = 0;
            encoded[17] = 0;
            encoded[18] = 0;
            encoded[19] = 0;

            Check(AdbMessage.TryRead(encoded, out AdbMessage decoded, out int consumed), "a message without a checksum decodes");
            Check(consumed == encoded.Length && decoded.Command == AdbCommand.Write, "the message survives the missing checksum");
            Check(Encoding.ASCII.GetString(decoded.Payload) == "payload", "the payload is handed over untouched");
        }),

        ("a device message with the legacy byte-sum checksum is read", () =>
{
    // Captured from a real device: the AUTH frame carries the plain sum of the
    // payload bytes in the checksum field, not a zlib CRC-32.
    byte[] token = { 0xD8, 0x67, 0x70, 0xAF, 0x5F, 0x5B, 0xA3, 0x21, 0x14, 0x8E,
                     0xAD, 0x80, 0x33, 0x80, 0x51, 0xDB, 0xD2, 0x09, 0xEC, 0x33 };
    byte[] frame = new byte[AdbMessage.HeaderLength + token.Length];
    Encoding.ASCII.GetBytes("AUTH").CopyTo(frame, 0);
    WriteUInt32(frame, 4, 1);                                   // arg0 = TOKEN
    WriteUInt32(frame, 8, 0);
    WriteUInt32(frame, 12, (uint)token.Length);
    uint sum = 0;
    foreach (var value in token) sum += value;
    WriteUInt32(frame, 16, sum);                               // the legacy checksum
    WriteUInt32(frame, 20, 0x48545541u ^ 0xFFFFFFFFu);        // magic
    token.CopyTo(frame, AdbMessage.HeaderLength);

    Check(AdbMessage.Crc32(token) != sum, "the device checksum is not a crc32");
    Check(AdbMessage.MatchesLegacyChecksum(token, sum), "the legacy checksum is recognised");
    Check(AdbMessage.TryRead(frame, out var message, out var consumed), "the device frame is read");
    Check(message.Command == AdbCommand.Auth && message.Arg0 == 1, "the device frame keeps its fields");
    Check(consumed == frame.Length, "the whole device frame is consumed");
    Check(!AdbMessage.MatchesLegacyChecksum(token, sum + 1), "a wrong legacy checksum is rejected");
}),("the magic helper agrees with the wire format", () =>
        {
            foreach (AdbCommand command in new[] { AdbCommand.Cnxn, AdbCommand.Auth, AdbCommand.Open, AdbCommand.Okay, AdbCommand.Clse, AdbCommand.Write, AdbCommand.Sync })
            {
                uint magic = AdbMessage.MagicFor(command);
                Check(AdbMessage.IsValidMagic(command, magic), "the magic of " + command + " must validate");
                Check(!AdbMessage.IsValidMagic(command, magic ^ 0xFFFFFFFFu), "the opposite magic must not validate");
            }
        }),

        ("the command bytes read and write as ascii", () =>
        {
            Span<byte> bytes = stackalloc byte[4];
            AdbMessage.WriteCommandBytes(bytes, AdbCommand.Cnxn);
            Check(bytes[0] == (byte)'C' && bytes[1] == (byte)'N' && bytes[2] == (byte)'X' && bytes[3] == (byte)'N',
                "CNXN must be written as four ASCII bytes");
            Check(AdbMessage.ReadCommandBytes(bytes) == 0x4e584e43u, "the command bytes must read back as the command value");
            Check(!AdbMessage.TryParseCommand(Encoding.ASCII.GetBytes("ZZZZ"), out _), "an unknown command must not parse");
            Check(!AdbMessage.TryParseCommand(Encoding.ASCII.GetBytes("OK"), out _), "a short command must not parse");
        }),

        ("the byte swapped spelling of a command is understood", () =>
        {
            // Some tools number the mnemonics the other way round. A header that is
            // consistent with itself is still accepted and mapped onto the command.
            uint swapped = 0x4f4b4159u; // "OKAY" read as a big-endian word
            var header = new byte[AdbMessage.HeaderLength];
            WriteUInt32(header, 0, swapped);
            WriteUInt32(header, 4, 3);
            WriteUInt32(header, 8, 4);
            WriteUInt32(header, 12, 0);
            WriteUInt32(header, 16, 0);
            WriteUInt32(header, 20, swapped ^ 0xFFFFFFFFu);

            Check(AdbMessage.TryRead(header, out AdbMessage decoded, out _), "a consistent header is read");
            Check(decoded.Command == AdbCommand.Okay, "the byte swapped OKAY is the OKAY command");
            Check(decoded.Arg0 == 3 && decoded.Arg1 == 4, "the arguments survive the mapping");
        }),
    };

    private static uint ReadUInt32(byte[] buffer, int offset) =>
        (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));

    private static void WriteUInt32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }
}

