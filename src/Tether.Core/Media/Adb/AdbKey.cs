using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Tether.Core.Media.Adb;

/// <summary>
/// An RSA key pair in the format the Android debug bridge uses for its
/// authentication handshake.
/// </summary>
/// <remarks>
/// <para>
/// The public half is the Android <c>RSAPublicKey</c> blob, all little endian:
/// </para>
/// <list type="bullet">
/// <item><description><c>uint32 modulusSizeWords</c> - the modulus length in 32 bit words, 64 for a 2048 bit key.</description></item>
/// <item><description><c>uint32 n0inv</c> - <c>-1 / modulus[0] mod 2^32</c>.</description></item>
/// <item><description><c>modulus</c> - the modulus as a little endian byte array.</description></item>
/// <item><description><c>rr</c> - the Montgomery value <c>R^2 mod modulus</c> as a little endian byte array.</description></item>
/// <item><description><c>uint32 exponent</c> - the public exponent, 65537.</description></item>
/// </list>
/// <para>
/// That is the layout the official adb writes into <c>adbkey.pub</c> and the one
/// <c>adbd</c> parses, so <see cref="PublicKeyBase64"/> can be sent as the
/// <c>AUTH</c> / <c>RSAPUBLICKEY</c> payload. The older blob that starts with a
/// version word is still understood when a key is loaded.
/// </para>
/// </remarks>
public sealed class AdbKey : IDisposable
{
    /// <summary>The size of a generated key, in bits.</summary>
    private const int KeyBits = 2048;

    /// <summary>The file name adb uses for the private key.</summary>
    private const string PrivateKeyFileName = "adbkey";

    /// <summary>The file name adb uses for the public key.</summary>
    private const string PublicKeyFileName = "adbkey.pub";

    /// <summary>The name of the folder that holds the adb keys inside the local app data.</summary>
    private const string LocalKeyFolder = "Tether";

    private readonly RSA _rsa;
    private readonly byte[] _blob;
    private readonly string _base64;
    private bool _disposed;

    /// <summary>
    /// Generates a brand new 2048 bit RSA key pair.
    /// </summary>
    /// <exception cref="CryptographicException">The key could not be generated.</exception>
    public AdbKey()
    {
        _rsa = RSA.Create(KeyBits);
        _blob = BuildBlob(_rsa);
        _base64 = Convert.ToBase64String(_blob);
    }

    private AdbKey(RSA rsa, byte[] blob)
    {
        _rsa = rsa;
        _blob = blob;
        _base64 = Convert.ToBase64String(blob);
    }

    /// <summary>
    /// Rebuilds a key pair from an existing private key and public key blob.
    /// </summary>
    /// <param name="privateKeyPkcs8">
    /// The private key, either PKCS#8 DER or PEM encoded.
    /// </param>
    /// <param name="publicKeyBlob">
    /// The matching Android <c>RSAPublicKey</c> blob. Both the current layout
    /// and the older one that starts with a version word are accepted.
    /// </param>
    /// <returns>The key pair.</returns>
    /// <exception cref="ArgumentNullException">One of the arguments is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// The private key is malformed or the blob does not belong to it.
    /// </exception>
    public static AdbKey FromExisting(byte[] privateKeyPkcs8, byte[] publicKeyBlob)
    {
        ArgumentNullException.ThrowIfNull(privateKeyPkcs8);
        ArgumentNullException.ThrowIfNull(publicKeyBlob);

        BlobParts parts = ParseBlob(publicKeyBlob, nameof(publicKeyBlob));

        RSA rsa = RSA.Create();
        try
        {
            ImportPrivateKey(rsa, privateKeyPkcs8);
            CheckMatches(rsa, parts);
        }
        catch
        {
            rsa.Dispose();
            throw;
        }

        return new AdbKey(rsa, BuildBlob(rsa));
    }

    /// <summary>
    /// Gets the Android <c>RSAPublicKey</c> blob of this key.
    /// </summary>
    /// <remarks>
    /// For a 2048 bit key the blob is 524 bytes long: 4 bytes modulus size,
    /// 4 bytes <c>n0inv</c>, 256 bytes modulus, 256 bytes <c>rr</c> and
    /// 4 bytes exponent.
    /// </remarks>
    public byte[] PublicKeyBlob => (byte[])_blob.Clone();

    /// <summary>
    /// Gets the public key as adb stores it in <c>adbkey.pub</c>: the base64
    /// encoded blob.
    /// </summary>
    public string PublicKeyBase64 => _base64;

    /// <summary>
    /// Signs an authentication challenge the way adb does: PKCS#1 v1.5 over
    /// the SHA-1 digest of the token. The result is the raw signature, it is
    /// sent as the <c>AUTH</c> / <c>SIGNATURE</c> payload.
    /// </summary>
    /// <param name="token">The challenge, usually the 20 byte token from the device.</param>
    /// <returns>The signature.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="token"/> is <c>null</c>.</exception>
    /// <exception cref="ObjectDisposedException">The key was disposed.</exception>
    /// <exception cref="CryptographicException">The token could not be signed.</exception>
    public byte[] SignToken(byte[] token)
    {
        ArgumentNullException.ThrowIfNull(token);
        ObjectDisposedException.ThrowIf(_disposed, this);

        return _rsa.SignData(token, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
    }

    /// <summary>
    /// Writes the key pair to <paramref name="directory"/> as <c>adbkey</c>
    /// (unencrypted PKCS#8) and <c>adbkey.pub</c>.
    /// </summary>
    /// <param name="directory">The target directory, created when it is missing.</param>
    /// <exception cref="ArgumentException"><paramref name="directory"/> is empty.</exception>
    /// <exception cref="ObjectDisposedException">The key was disposed.</exception>
    /// <exception cref="IOException">The files could not be written.</exception>
    public void Save(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ObjectDisposedException.ThrowIf(_disposed, this);

        Directory.CreateDirectory(directory);

        string privatePath = Path.Combine(directory, PrivateKeyFileName);
        string publicPath = Path.Combine(directory, PublicKeyFileName);

        File.WriteAllText(privatePath, _rsa.ExportPkcs8PrivateKeyPem(), Encoding.ASCII);
        File.WriteAllText(publicPath, _base64 + " " + UserInfo(), Encoding.ASCII);
    }

    /// <summary>
    /// Reads a key pair that was written by <see cref="Save"/>.
    /// </summary>
    /// <param name="directory">The directory holding <c>adbkey</c> and <c>adbkey.pub</c>.</param>
    /// <returns>The key pair.</returns>
    /// <exception cref="ArgumentException"><paramref name="directory"/> is empty.</exception>
    /// <exception cref="FileNotFoundException">One of the two files is missing.</exception>
    /// <exception cref="InvalidDataException">One of the two files is malformed.</exception>
    public static AdbKey Load(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);

        string privatePath = Path.Combine(directory, PrivateKeyFileName);
        string publicPath = Path.Combine(directory, PublicKeyFileName);

        if (!File.Exists(privatePath))
        {
            throw new FileNotFoundException(
                $"The ADB private key '{privatePath}' does not exist.", privatePath);
        }

        if (!File.Exists(publicPath))
        {
            throw new FileNotFoundException(
                $"The ADB public key '{publicPath}' does not exist.", publicPath);
        }

        byte[] privateKey = File.ReadAllBytes(privatePath);
        byte[] blob = ReadPublicKeyBlob(publicPath);

        return FromExisting(privateKey, blob);
    }

    /// <summary>
    /// Loads the key pair that should be used for the adb connection.
    /// </summary>
    /// <remarks>
    /// The key in the adb home directory (<c>%USERPROFILE%\.android</c>) is
    /// preferred, because a device that already knows it accepts the
    /// connection without asking the user. When it is not there, the key in
    /// <c>%LOCALAPPDATA%\Tether\adb</c> is used, and when that one is missing too
    /// a new key is generated and written there.
    /// </remarks>
    /// <returns>The key pair.</returns>
    public static AdbKey LoadDefault()
    {
        foreach (string directory in DefaultKeyDirectories())
        {
            if (!File.Exists(Path.Combine(directory, PrivateKeyFileName)) ||
                !File.Exists(Path.Combine(directory, PublicKeyFileName)))
            {
                continue;
            }

            try
            {
                return Load(directory);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException)
            {
                // A broken key in the adb home is not fatal, the next folder is tried.
            }
        }

        string target = LocalKeyDirectory();
        var generated = new AdbKey();
        try
        {
            generated.Save(target);
        }
        catch (IOException)
        {
            // The key stays usable even when it cannot be written down.
        }

        return generated;
    }

    /// <summary>Releases the key material.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _rsa.Dispose();
    }

    /// <summary>
    /// The folders that are searched for an existing key pair.
    /// </summary>
    private static IEnumerable<string> DefaultKeyDirectories()
    {
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android");
        yield return LocalKeyDirectory();
    }

    /// <summary>
    /// The folder where a generated key pair is kept.
    /// </summary>
    private static string LocalKeyDirectory()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            LocalKeyFolder,
            "adb");
    }

    /// <summary>
    /// The comment adb appends to the public key file.
    /// </summary>
    private static string UserInfo()
    {
        string user = Environment.UserName;
        string host = Environment.MachineName;

        foreach (char invalid in new[] { ' ', '\t', '\r', '\n' })
        {
            user = user.Replace(invalid, '_');
            host = host.Replace(invalid, '_');
        }

        return user + "@" + host;
    }

    /// <summary>
    /// Reads the public key file and returns the bare blob.
    /// </summary>
    private static byte[] ReadPublicKeyBlob(string path)
    {
        string text = File.ReadAllText(path, Encoding.ASCII).Trim();
        if (text.Length == 0)
        {
            throw new InvalidDataException($"The ADB public key '{path}' is empty.");
        }

        // adb appends " user@host" to the base64 text; only the key matters here.
        int separator = text.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
        string base64 = separator < 0 ? text : text[..separator];

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException(
                $"The ADB public key '{path}' is not valid base64.", ex);
        }

        // ParseBlob also accepts a four byte little endian length prefix.
        try
        {
            ParseBlob(decoded, "public key");
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(
                $"The ADB public key '{path}' is malformed: {ex.Message}", ex);
        }

        return decoded;
    }

    /// <summary>
    /// The parts of an Android public key blob.
    /// </summary>
    private readonly record struct BlobParts(uint SizeWords, byte[] Modulus, uint Exponent);

    /// <summary>
    /// Reads the parts of an Android public key blob.
    /// </summary>
    private static BlobParts ParseBlob(byte[] blob, string name)
    {
        if (blob.Length < 4)
        {
            throw new ArgumentException(
                "The ADB public key blob is too short.", name);
        }

        // A four byte little endian length prefix in front of the blob is tolerated.
        uint declared = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(0, 4));
        if (declared == blob.Length - 4)
        {
            blob = blob.AsSpan(4).ToArray();
        }

        if (blob.Length < 12)
        {
            throw new ArgumentException(
                "The ADB public key blob is too short.", name);
        }

        uint first = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(0, 4));

        // The current layout: modulus size, n0inv, modulus, rr, exponent.
        if (first > 0 && blob.Length == 12 + (8L * first))
        {
            return ReadParts(blob, 0, name);
        }

        // The older layout, with a version word in front of the modulus size.
        if (first == 1)
        {
            uint sizeWords = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(4, 4));
            if (sizeWords > 0 && blob.Length == 16 + (8L * sizeWords))
            {
                return ReadParts(blob, 4, name);
            }
        }

        throw new ArgumentException(
            "The ADB public key blob has an unknown layout.", name);
    }

    /// <summary>
    /// Reads the parts of a blob, <paramref name="offset"/> bytes in front of
    /// the modulus size.
    /// </summary>
    private static BlobParts ReadParts(byte[] blob, int offset, string name)
    {
        uint sizeWords = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(offset, 4));
        int modulusLength = (int)sizeWords * 4;
        int modulusOffset = offset + 8;

        if (modulusOffset + (2 * modulusLength) + 4 > blob.Length)
        {
            throw new ArgumentException(
                "The ADB public key blob has an unknown layout.", name);
        }

        uint exponent = BinaryPrimitives.ReadUInt32LittleEndian(
            blob.AsSpan(blob.Length - 4, 4));
        if (exponent is not (3 or 65537))
        {
            throw new ArgumentException(
                $"Unsupported ADB public key exponent {exponent}.", name);
        }

        byte[] modulus = blob.AsSpan(modulusOffset, modulusLength).ToArray();
        return new BlobParts(sizeWords, modulus, exponent);
    }

    /// <summary>
    /// Checks that the blob belongs to the private key.
    /// </summary>
    private static void CheckMatches(RSA rsa, BlobParts parts)
    {
        RSAParameters parameters = rsa.ExportParameters(includePrivateParameters: false);
        byte[]? modulus = parameters.Modulus;
        byte[]? exponent = parameters.Exponent;

        if (modulus is null || exponent is null)
        {
            throw new CryptographicException("The RSA public key is missing.");
        }

        byte[] expected = modulus;
        byte[] actual = parts.Modulus;
        Array.Reverse(actual);

        if (!expected.AsSpan().SequenceEqual(actual))
        {
            throw new ArgumentException(
                "The ADB public key blob does not match the private key.", "publicKeyBlob");
        }

        uint expectedExponent = ReadBigEndianUInt32(exponent);
        if (expectedExponent != parts.Exponent)
        {
            throw new ArgumentException(
                "The ADB public key blob does not match the private key.", "publicKeyBlob");
        }
    }

    /// <summary>
    /// Builds the Android public key blob of an RSA key.
    /// </summary>
    private static byte[] BuildBlob(RSA rsa)
    {
        RSAParameters parameters = rsa.ExportParameters(includePrivateParameters: false);
        byte[]? modulus = parameters.Modulus;
        byte[]? exponentBytes = parameters.Exponent;

        if (modulus is null || modulus.Length == 0 || modulus.Length % 4 != 0)
        {
            throw new CryptographicException(
                "The RSA modulus size is not supported by the Android key format.");
        }

        if (exponentBytes is null || exponentBytes.Length == 0)
        {
            throw new CryptographicException("The RSA public exponent is missing.");
        }

        int sizeWords = modulus.Length / 4;
        BigInteger n = ToBigInteger(modulus);

        // n0inv = -1 / modulus[0] mod 2^32
        BigInteger two32 = BigInteger.One << 32;
        BigInteger n0 = BigInteger.Remainder(n, two32);
        BigInteger inverse = ModInverse(n0, two32);
        BigInteger n0inv = BigInteger.Remainder(-inverse, two32);
        if (n0inv.Sign < 0)
        {
            n0inv += two32;
        }

        // rr = R^2 mod modulus with R = 2^(32 * sizeWords)
        BigInteger r = BigInteger.One << (32 * sizeWords);
        BigInteger rr = BigInteger.Remainder(r * r, n);

        byte[] blob = new byte[12 + (8 * sizeWords)];
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(0, 4), (uint)sizeWords);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4, 4), (uint)n0inv);
        WriteLittleEndian(blob.AsSpan(8, modulus.Length), modulus);
        WriteLittleEndian(
            blob.AsSpan(8 + modulus.Length, modulus.Length),
            ToBigEndianBytes(rr, modulus.Length));

        uint exponent = ReadBigEndianUInt32(exponentBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(blob.Length - 4, 4), exponent);

        return blob;
    }

    /// <summary>
    /// Imports an unencrypted PKCS#8 private key, either DER or PEM encoded.
    /// </summary>
    private static void ImportPrivateKey(RSA rsa, byte[] data)
    {
        if (data.Length == 0)
        {
            throw new ArgumentException("The ADB private key is empty.", "privateKeyPkcs8");
        }

        try
        {
            if (data[0] == (byte)'-')
            {
                rsa.ImportFromPem(Encoding.ASCII.GetString(data));
            }
            else
            {
                rsa.ImportPkcs8PrivateKey(data, out _);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            throw new ArgumentException(
                "The ADB private key is not a valid unencrypted PKCS#8 key.",
                "privateKeyPkcs8", ex);
        }
    }

    /// <summary>
    /// Reads a big endian byte array as a positive <see cref="BigInteger"/>.
    /// </summary>
    private static BigInteger ToBigInteger(byte[] bigEndian)
    {
        byte[] littleEndian = new byte[bigEndian.Length + 1];
        for (int i = 0; i < bigEndian.Length; i++)
        {
            littleEndian[i] = bigEndian[bigEndian.Length - 1 - i];
        }

        return new BigInteger(littleEndian);
    }

    /// <summary>
    /// Converts a positive <see cref="BigInteger"/> into a fixed length big endian byte array.
    /// </summary>
    private static byte[] ToBigEndianBytes(BigInteger value, int length)
    {
        byte[] littleEndian = value.ToByteArray();
        byte[] result = new byte[length];

        int copied = Math.Min(littleEndian.Length, length);
        for (int i = 0; i < copied; i++)
        {
            result[length - 1 - i] = littleEndian[i];
        }

        return result;
    }

    /// <summary>
    /// Writes a big endian byte array into a little endian destination.
    /// </summary>
    private static void WriteLittleEndian(Span<byte> destination, byte[] bigEndian)
    {
        for (int i = 0; i < bigEndian.Length; i++)
        {
            destination[i] = bigEndian[bigEndian.Length - 1 - i];
        }
    }

    /// <summary>
    /// Reads a big endian byte array as an unsigned 32 bit integer.
    /// </summary>
    private static uint ReadBigEndianUInt32(byte[] bigEndian)
    {
        uint value = 0;
        foreach (byte current in bigEndian)
        {
            value = (value << 8) | current;
        }

        return value;
    }

    /// <summary>
    /// Computes the modular inverse with the extended Euclidean algorithm.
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

        if (r0 != BigInteger.One)
        {
            throw new CryptographicException("The RSA modulus is not invertible modulo 2^32.");
        }

        BigInteger result = BigInteger.Remainder(t0, modulus);
        return result.Sign < 0 ? result + modulus : result;
    }
}
