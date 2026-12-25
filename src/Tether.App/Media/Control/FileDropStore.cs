using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Media.Http;

namespace Tether.App.Media.Control;

/// <summary>One file sitting inside the Tether LAN File Drop folder.</summary>
public sealed record SharedFileEntry(string Name, long Size, DateTime ModifiedUtc);

/// <summary>
/// Pure LAN file drop store (inspired by LocalSend &amp; KDE Connect).
/// Saves incoming tablet files safely under <c>Downloads\Tether</c> without ever
/// allowing path traversal or overwriting existing user files.
/// </summary>
public sealed class FileDropStore
{
    /// <summary>Maximum size of one transferred file (256 MB).</summary>
    public const long MaxFileBytes = 256L * 1024 * 1024;

    private readonly string _rootDir;

    public FileDropStore(string? directory = null)
    {
        _rootDir = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Tether")
            : directory;
    }

    /// <summary>The folder where shared files live.</summary>
    public string DirectoryPath => _rootDir;

    /// <summary>Raised whenever the tablet uploads a new file into the folder.</summary>
    public event Action<SharedFileEntry>? FileReceived;

    /// <summary>Lists the most recent shared files (newest first, up to 40 entries).</summary>
    public IReadOnlyList<SharedFileEntry> ListFiles()
    {
        try
        {
            if (!Directory.Exists(_rootDir)) return Array.Empty<SharedFileEntry>();
            return new DirectoryInfo(_rootDir)
                .EnumerateFiles()
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(40)
                .Select(f => new SharedFileEntry(f.Name, f.Length, f.LastWriteTimeUtc))
                .ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<SharedFileEntry>();
        }
    }

    /// <summary>Copies a local PC file into the shared folder so the tablet can download it.</summary>
    public SharedFileEntry StageLocalFile(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            throw new FileNotFoundException("The file to share does not exist.", sourcePath);
        }

        Directory.CreateDirectory(_rootDir);
        string safeName = SanitizeFileName(Path.GetFileName(sourcePath));
        string targetPath = AllocateUniquePath(safeName);
        File.Copy(sourcePath, targetPath, overwrite: false);
        var info = new FileInfo(targetPath);
        return new SharedFileEntry(info.Name, info.Length, info.LastWriteTimeUtc);
    }

    /// <summary>Saves an in-memory payload (such as a full-resolution PC PNG screenshot) into the shared folder.</summary>
    public SharedFileEntry SaveBytes(string rawFileName, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaxFileBytes)
        {
            throw new InvalidOperationException("File exceeds the 256 MB LAN transfer limit.");
        }

        Directory.CreateDirectory(_rootDir);
        string safeName = SanitizeFileName(rawFileName);
        string targetPath = AllocateUniquePath(safeName);
        File.WriteAllBytes(targetPath, bytes);
        var info = new FileInfo(targetPath);
        var entry = new SharedFileEntry(info.Name, info.Length, info.LastWriteTimeUtc);
        try { FileReceived?.Invoke(entry); } catch { }
        return entry;
    }

    /// <summary>Deletes one file strictly inside the drop folder; returns false if missing or invalid.</summary>
    public bool DeleteFile(string? requestedName)
    {
        string? fullPath = TryResolveDownloadPath(requestedName);
        if (fullPath is null) return false;
        try
        {
            File.Delete(fullPath);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Streams an HTTP upload body directly to disk without buffering the whole file in RAM.</summary>
    public async Task<SharedFileEntry> SaveUploadAsync(
        string? rawFileName,
        MediaHttpBody body,
        CancellationToken token)
    {
        Directory.CreateDirectory(_rootDir);
        string safeName = SanitizeFileName(rawFileName);
        string finalPath = AllocateUniquePath(safeName);
        string tempPath = finalPath + ".part";

        long total = 0;
        try
        {
            await using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                while (!token.IsCancellationRequested)
                {
                    using var chunkLimit = CancellationTokenSource.CreateLinkedTokenSource(token);
                    chunkLimit.CancelAfter(TimeSpan.FromSeconds(15));
                    MediaHttpChunk? next = await body.ReadChunkAsync(chunkLimit.Token).ConfigureAwait(false);
                    if (next is null) break;

                    MediaHttpChunk piece = next.Value;
                    try
                    {
                        total += piece.Length;
                        if (total > MaxFileBytes)
                        {
                            throw new InvalidOperationException("File exceeds the 256 MB LAN transfer limit.");
                        }
                        await file.WriteAsync(piece.Buffer.AsMemory(0, piece.Length), token).ConfigureAwait(false);
                    }
                    finally
                    {
                        piece.Return();
                    }
                }
            }

            File.Move(tempPath, finalPath);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }

        var info = new FileInfo(finalPath);
        var entry = new SharedFileEntry(info.Name, info.Length, info.LastWriteTimeUtc);
        try { FileReceived?.Invoke(entry); } catch { }
        return entry;
    }

    /// <summary>Resolves a safe file path inside the drop folder for download, or null if invalid/missing.</summary>
    public string? TryResolveDownloadPath(string? requestedName)
    {
        if (string.IsNullOrWhiteSpace(requestedName)) return null;
        string trimmed = requestedName.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.Contains('/') || trimmed.Contains('\\')
            || Path.IsPathRooted(trimmed))
        {
            return null;
        }

        string candidate = Path.GetFullPath(Path.Combine(_rootDir, trimmed));
        string rootFull = Path.GetFullPath(_rootDir);
        if (!candidate.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return File.Exists(candidate) ? candidate : null;
    }

    /// <summary>Turns any untrusted client file name into a safe single-segment Windows file name.</summary>
    public static string SanitizeFileName(string? raw)
    {
        string name = (raw ?? string.Empty).Trim();
        try { name = Uri.UnescapeDataString(name); } catch { }

        int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (slash >= 0) name = name[(slash + 1)..];

        char[] invalid = Path.GetInvalidFileNameChars();
        var clean = new char[name.Length];
        int at = 0;
        foreach (char c in name)
        {
            if (c < 32 || Array.IndexOf(invalid, c) >= 0) continue;
            clean[at++] = c;
        }

        string result = new string(clean, 0, at).Trim().Trim('.');
        if (result.Length == 0)
        {
            result = "tablet-file-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".bin";
        }
        if (result.Length > 120)
        {
            string ext = Path.GetExtension(result);
            string stem = Path.GetFileNameWithoutExtension(result);
            int maxStem = Math.Max(1, 120 - ext.Length);
            result = stem[..Math.Min(stem.Length, maxStem)] + ext;
        }
        return result;
    }

    private string AllocateUniquePath(string safeName)
    {
        string path = Path.Combine(_rootDir, safeName);
        if (!File.Exists(path)) return path;

        string stem = Path.GetFileNameWithoutExtension(safeName);
        string ext = Path.GetExtension(safeName);
        for (int n = 1; n < 1000; n++)
        {
            string candidate = Path.Combine(_rootDir, stem + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + ext);
            if (!File.Exists(candidate)) return candidate;
        }

        return Path.Combine(_rootDir, stem + "-" + Guid.NewGuid().ToString("N")[..6] + ext);
    }
}
