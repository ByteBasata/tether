using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using Tether.Core.Media.Adb;

namespace Tether.Media.Tests;

/// <summary>
/// Checks the Android authentication key: the public key blob layout, the
/// base64 text adb stores in <c>adbkey.pub</c>, the challenge signature and
/// the save/load round trip.
/// </summary>
public static class AdbKeyTests
{
    /// <summary>The size of a 2048 bit modulus, in bytes.</summary>
    private const int ModulusBytes = 256;

    /// <summary>The size of a 2048 bit modulus, in 32 bit words.</summary>
    private const int ModulusWords = ModulusBytes / 4;

    /// <summary>The length of the Android public key blob of a 2048 bit key.</summary>
    private const int ExpectedBlobLength = 4 + 4 + ModulusBytes + ModulusBytes + 4;

    /// <summary>Offset of the modulus inside the blob.</summary>
    private const int ModulusOffset = 4 + 4;

    /// <summary>
    /// Every check this class contributes to the media test run.
    /// </summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("adb key blob uses the Android RSAPublicKey layout", BlobLayout),
        ("adb key blob carries the right Montgomery parameters", MontgomeryParameters),
        ("adb key base64 matches what adb stores in adbkey.pub", Base64Framing),
        ("adb key signs the auth challenge with PKCS#1 v1.5 SHA-1", Signature),
        ("adb key survives a save and load round trip", SaveLoadRoundTrip),
        ("adb key loading reports missing or malformed files", LoadFailures),
        ("adb key still reads the older blob with a version word", LegacyBlob),
        ("two adb keys have different public keys", DifferentKeys),
        ("adb key default source prefers the adb home key", DefaultSource),
    };

    /// <summary>
    /// The blob of a 2048 bit key has 64 modulus words and exponent 65537.
    /// </summary>
    private static void BlobLayout()
    {
        using var key = new AdbKey();

        byte[] blob = key.PublicKeyBlob;

        Assert(blob.Length == ExpectedBlobLength,
            $"the blob should be {ExpectedBlobLength} bytes long but is {blob.Length} bytes long");

        uint sizeWords = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(0, 4));
        Assert(sizeWords == ModulusWords,
            $"the modulus size should be {ModulusWords} words but is {sizeWords} words");

        uint exponent = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(blob.Length - 4, 4));
        Assert(exponent == 65537, $"the exponent should be 65537 but is {exponent}");

        // The modulus must not be empty and must not be all zeroes.
        byte[] modulus = blob.AsSpan(ModulusOffset, ModulusBytes).ToArray();
        Assert(modulus.Any(value => value != 0), "the modulus should not be all zeroes");
    }

    /// <summary>
    /// The blob carries the Montgomery parameters adb expects.
    /// </summary>
    private static void MontgomeryParameters()
    {
        using var key = new AdbKey();

        byte[] blob = key.PublicKeyBlob;

        BigInteger modulus = ModulusFromBlob(blob);
        uint n0inv = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(4, 4));

        BigInteger two32 = BigInteger.One << 32;
        BigInteger expectedN0inv = BigInteger.Remainder(
            -ModInverse(BigInteger.Remainder(modulus, two32), two32), two32);
        if (expectedN0inv.Sign < 0)
        {
            expectedN0inv += two32;
        }

        Assert((BigInteger)n0inv == expectedN0inv,
            $"n0inv should be 0x{expectedN0inv:X} but is 0x{n0inv:X}");

        BigInteger r = BigInteger.One << (32 * ModulusWords);
        BigInteger expectedRr = BigInteger.Remainder(r * r, modulus);

        BigInteger rr = new BigInteger(PositiveLittleEndian(blob, ModulusOffset + ModulusBytes, ModulusBytes));
        Assert(rr == expectedRr, "rr should be R^2 mod modulus");
    }

    /// <summary>
    /// The base64 text decodes to exactly the blob, the way adb stores it.
    /// </summary>
    private static void Base64Framing()
    {
        using var key = new AdbKey();

        string base64 = key.PublicKeyBase64;
        byte[] decoded = Convert.FromBase64String(base64);

        Assert(decoded.Length == ExpectedBlobLength,
            $"the decoded text should be {ExpectedBlobLength} bytes long but is {decoded.Length} bytes long");
        Assert(decoded.AsSpan().SequenceEqual(key.PublicKeyBlob),
            "the decoded text should be the public key blob");

        // base64 -> bytes -> base64 is stable.
        Assert(Convert.ToBase64String(decoded) == base64,
            "encoding the decoded bytes again should give the same text");
    }

    /// <summary>
    /// The challenge signature verifies with the public key taken from the blob.
    /// </summary>
    private static void Signature()
    {
        using var key = new AdbKey();

        byte[] token = new byte[20];
        RandomNumberGenerator.Fill(token);

        byte[] signature = key.SignToken(token);
        Assert(signature.Length == ModulusBytes,
            $"the signature should be {ModulusBytes} bytes long but is {signature.Length} bytes long");

        using RSA publicKey = PublicKeyFromBlob(key.PublicKeyBlob);
        Assert(publicKey.VerifyData(token, signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1),
            "the signature should verify with the public key");

        // A different challenge must not verify.
        byte[] other = new byte[20];
        RandomNumberGenerator.Fill(other);
        Assert(!publicKey.VerifyData(other, signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1),
            "the signature should not verify for another token");
    }

    /// <summary>
    /// Saving and loading a key gives back the same key.
    /// </summary>
    private static void SaveLoadRoundTrip()
    {
        string directory = TemporaryDirectory();
        try
        {
            byte[] blob;
            string base64;
            using (var key = new AdbKey())
            {
                key.Save(directory);
                blob = key.PublicKeyBlob;
                base64 = key.PublicKeyBase64;
            }

            Assert(File.Exists(Path.Combine(directory, "adbkey")), "adbkey should have been written");
            Assert(File.Exists(Path.Combine(directory, "adbkey.pub")), "adbkey.pub should have been written");

            string publicText = File.ReadAllText(Path.Combine(directory, "adbkey.pub")).Trim();
            Assert(publicText.StartsWith(base64, StringComparison.Ordinal),
                "adbkey.pub should hold the base64 text of the public key");

            using AdbKey loaded = AdbKey.Load(directory);

            Assert(loaded.PublicKeyBlob.AsSpan().SequenceEqual(blob),
                "the loaded blob should be the same as the saved one");
            Assert(loaded.PublicKeyBase64 == base64,
                "the loaded base64 text should be the same as the saved one");

            // The loaded key still signs for the same public key.
            byte[] token = new byte[20];
            RandomNumberGenerator.Fill(token);
            byte[] signature = loaded.SignToken(token);
            using RSA publicKey = PublicKeyFromBlob(blob);
            Assert(publicKey.VerifyData(token, signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1),
                "the loaded key should sign for the saved public key");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    /// <summary>
    /// Loading fails loudly when the files are missing or broken.
    /// </summary>
    private static void LoadFailures()
    {
        string directory = TemporaryDirectory();
        try
        {
            bool thrown = false;
            try
            {
                AdbKey.Load(directory);
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or ArgumentException)
            {
                thrown = true;
            }

            Assert(thrown, "loading a directory without an adbkey should throw");

            using (var key = new AdbKey())
            {
                key.Save(directory);
            }

            File.WriteAllText(Path.Combine(directory, "adbkey.pub"), "this is not base64 !!");

            thrown = false;
            try
            {
                AdbKey.Load(directory);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
            {
                thrown = true;
            }

            Assert(thrown, "loading a malformed adbkey.pub should throw");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    /// <summary>
    /// A blob that starts with a version word is still understood.
    /// </summary>
    private static void LegacyBlob()
    {
        string directory = TemporaryDirectory();
        try
        {
            byte[] blob;
            using (var key = new AdbKey())
            {
                key.Save(directory);
                blob = key.PublicKeyBlob;
            }

            byte[] pkcs8;
            using (RSA rsa = RSA.Create())
            {
                rsa.ImportFromPem(File.ReadAllText(Path.Combine(directory, "adbkey")));
                pkcs8 = rsa.ExportPkcs8PrivateKey();
            }

            // The older blob starts with a version word.
            byte[] legacy = new byte[blob.Length + 4];
            BinaryPrimitives.WriteUInt32LittleEndian(legacy.AsSpan(0, 4), 1);
            blob.CopyTo(legacy, 4);
            Assert(legacy.Length == 528, "the legacy blob should be 528 bytes long");

            using (AdbKey loaded = AdbKey.FromExisting(pkcs8, legacy))
            {
                Assert(loaded.PublicKeyBlob.AsSpan().SequenceEqual(blob),
                    "the key rebuilt from the legacy blob should have the same public key");
            }

            // The same blob with a length prefix in front is understood as well.
            byte[] framed = new byte[legacy.Length + 4];
            BinaryPrimitives.WriteUInt32LittleEndian(framed.AsSpan(0, 4), (uint)legacy.Length);
            legacy.CopyTo(framed, 4);

            using (AdbKey loaded = AdbKey.FromExisting(pkcs8, framed))
            {
                Assert(loaded.PublicKeyBlob.AsSpan().SequenceEqual(blob),
                    "the key rebuilt from the length prefixed blob should have the same public key");
            }
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    /// <summary>
    /// Two freshly generated keys do not share a public key.
    /// </summary>
    private static void DifferentKeys()
    {
        using var first = new AdbKey();
        using var second = new AdbKey();

        Assert(!first.PublicKeyBlob.AsSpan().SequenceEqual(second.PublicKeyBlob),
            "two different keys should have different blobs");
        Assert(first.PublicKeyBase64 != second.PublicKeyBase64,
            "two different keys should have different base64 texts");
    }

    /// <summary>
    /// The default key source uses the key in the adb home when there is one.
    /// </summary>
    private static void DefaultSource()
    {
        string home = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android");

        using AdbKey key = AdbKey.LoadDefault();

        Assert(key.PublicKeyBlob.Length == ExpectedBlobLength,
            "the default key should have a proper public key blob");

        if (File.Exists(Path.Combine(home, "adbkey")) && File.Exists(Path.Combine(home, "adbkey.pub")))
        {
            using AdbKey homeKey = AdbKey.Load(home);
            Assert(homeKey.PublicKeyBlob.AsSpan().SequenceEqual(key.PublicKeyBlob),
                "the default key should be the one in the adb home");
        }
    }

    /// <summary>
    /// Reads the modulus of a blob as a positive integer.
    /// </summary>
    private static BigInteger ModulusFromBlob(byte[] blob)
    {
        return new BigInteger(PositiveLittleEndian(blob, ModulusOffset, ModulusBytes));
    }

    /// <summary>
    /// Reads a little endian range of a blob and turns it into a positive number.
    /// </summary>
    private static byte[] PositiveLittleEndian(byte[] blob, int offset, int length)
    {
        byte[] littleEndian = blob.AsSpan(offset, length).ToArray();
        byte[] result = new byte[littleEndian.Length + 1];
        littleEndian.CopyTo(result, 0);
        return result;
    }

    /// <summary>
    /// Rebuilds an RSA public key from an Android public key blob.
    /// </summary>
    private static RSA PublicKeyFromBlob(byte[] blob)
    {
        byte[] modulus = blob.AsSpan(ModulusOffset, ModulusBytes).ToArray();
        Array.Reverse(modulus);

        uint exponent = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(blob.Length - 4, 4));
        byte[] exponentBytes = new byte[4];
        for (int i = 0; i < 4; i++)
        {
            exponentBytes[3 - i] = (byte)(exponent >> (8 * i));
        }

        RSA rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Modulus = modulus,
            Exponent = exponentBytes,
        });
        return rsa;
    }

    /// <summary>
    /// The modular inverse of an odd number, modulo 2^32.
    /// </summary>
    private static BigInteger ModInverse(BigInteger value, BigInteger modulus)
    {
        BigInteger r0 = modulus;
        BigInteger r1 = BigInteger.Remainder(value, modulus);
        if (r1.Sign < 0)
        {
            r1 += modulus;
        }

        BigInteger t0 = BigInteger.Zero;
        BigInteger t1 = BigInteger.One;

        while (!r1.IsZero)
        {
            BigInteger quotient = r0 / r1;
            (r0, r1) = (r1, r0 - (quotient * r1));
            (t0, t1) = (t1, t0 - (quotient * t1));
        }

        BigInteger result = BigInteger.Remainder(t0, modulus);
        return result.Sign < 0 ? result + modulus : result;
    }

    /// <summary>
    /// Creates an empty directory below the temp folder.
    /// </summary>
    private static string TemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "swap-adbkey-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Removes a directory and everything in it.
    /// </summary>
    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test over.
        }
    }

    /// <summary>
    /// Fails the current test when the condition does not hold.
    /// </summary>
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
