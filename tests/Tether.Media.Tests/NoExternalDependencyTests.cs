using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tether.Media.Tests;

/// <summary>
/// The guard that keeps the media stack self-contained: Tether must not depend
/// on any external program.
/// </summary>
/// <remarks>
/// <para>
/// The media code used to lean on an <c>as2p-server.exe</c>, on the
/// <c>adb.exe</c> of Android Platform Tools and on an aFreeRDP viewer. All
/// three are gone - the audio engine, the ADB client and the screen streamer
/// are managed code inside this repository now.
/// </para>
/// <para>
/// A rule that only lives in a document rots the first time somebody takes a
/// shortcut. These checks therefore read the source tree instead of trusting
/// the code, so a change that reintroduces an external dependency fails the
/// build with a message that names the file and the line.
/// </para>
/// </remarks>
public static class NoExternalDependencyTests
{
    /// <summary>The name of the solution file that marks the repository root.</summary>
    private const string SolutionFileName = "Tether.slnx";

    /// <summary>
    /// Every token that points at an external program. A file in the media
    /// folders must not carry one of them outside a comment that says the
    /// dependency is gone.
    /// </summary>
    private static readonly string[] ForbiddenTokens =
    {
        "Process.Start",
        "ProcessStartInfo",
        "cmd.exe",
        "powershell",
        "adb.exe",
        "as2p-server",
        "aFreeRDP",
        "Platform Tools",
        "PlatformTools",
    };

    /// <summary>
    /// The words that turn a comment into a note about a removed dependency.
    /// </summary>
    private static readonly string[] RemovalMarkers =
    {
        "no longer",
        "not need",
        "not use",
        "not over",
        "does not",
        "do not",
        "never",
        "removed",
        "was",
        "previously",
        "legacy",
        "dead",
        "obsolete",
        "replac",
        "instead of",
        "no external",
        "in-process",
        "without",
        "nothing",
        "built-in",
    };

    /// <summary>The file extensions that would make the app depend on a binary.</summary>
    private static readonly string[] BinaryExtensions = { ".exe", ".apk" };

    /// <summary>Matches an MSBuild item, with either quote style.</summary>
    private static readonly Regex IncludeAttribute = new(
        "Include\\s*=\\s*[\"'](?<value>[^\"']*)[\"']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The checks the media test runner executes.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("the media code never names or starts an external dependency", () =>
        {
            string root = RequireRepositoryRoot();
            List<string> offenders = new();

            foreach (string file in MediaSourceFiles(root))
            {
                string[] lines = File.ReadAllLines(file);
                bool[] allowed = RemovalComments(lines);

                for (int index = 0; index < lines.Length; index++)
                {
                    string line = lines[index];
                    if (allowed[index]) continue;

                    List<string> tokens = ForbiddenTokens
                        .Where(token => line.Contains(token, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (tokens.Count == 0) continue;

                    offenders.Add(Relative(root, file) + ":" + (index + 1) + ": names "
                        + string.Join(", ", tokens.Select(token => "'" + token + "'"))
                        + " - " + line.Trim());
                }
            }

            if (offenders.Count > 0)
            {
                throw new InvalidOperationException(
                    "the media code still points at an external program (" + offenders.Count + "):"
                    + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", offenders)
                    + Environment.NewLine + "  the media stack is managed code - a comment may mention"
                    + " a removed dependency only when it says the dependency was removed.");
            }
        }),

        ("the app ships no payload folder with an executable or an APK", () =>
        {
            string root = RequireRepositoryRoot();
            string payload = Path.Combine(root, "src", "Tether.App", "payload");

            if (!Directory.Exists(payload)) return;

            List<string> offenders = Directory
                .EnumerateFiles(payload, "*", SearchOption.AllDirectories)
                .Where(file => BinaryExtensions.Any(extension =>
                    file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
                .Select(file => Relative(root, file))
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (offenders.Count > 0)
            {
                throw new InvalidOperationException(
                    "the payload folder still carries binaries (" + offenders.Count + "):"
                    + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", offenders)
                    + Environment.NewLine + "  the payload folder must not hold an .exe or an .apk -"
                    + " Tether brings its own engine and installs the tablet APKs itself.");
            }
        }),

        ("the app project copies no executable or APK into the output", () =>
        {
            string root = RequireRepositoryRoot();
            string project = Path.Combine(root, "src", "Tether.App", "Tether.App.csproj");

            if (!File.Exists(project))
            {
                throw new InvalidOperationException("project file not found: " + project);
            }

            string[] lines = File.ReadAllLines(project);
            List<string> offenders = new();

            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index];
                bool copies = line.Contains("CopyToOutputDirectory", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("CopyToPublishDirectory", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("CopyToOutput", StringComparison.OrdinalIgnoreCase);

                foreach (Match match in IncludeAttribute.Matches(line))
                {
                    string value = match.Groups["value"].Value;
                    bool binary = BinaryExtensions.Any(extension =>
                        value.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
                    bool payload = value.Contains("payload", StringComparison.OrdinalIgnoreCase);

                    if (!((binary && (payload || copies)) || (payload && copies))) continue;

                    offenders.Add(Relative(root, project) + ":" + (index + 1) + ": copies '"
                        + value + "' into the output - " + line.Trim());
                }
            }

            if (offenders.Count > 0)
            {
                throw new InvalidOperationException(
                    "the app project copies binaries into the output (" + offenders.Count + "):"
                    + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", offenders)
                    + Environment.NewLine + "  the output must stay free of .exe and .apk files -"
                    + " no <None Include=...payload...> rule may ship them.");
            }
        }),
    };

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    /// <summary>
    /// Walks up from the test binary until the directory that holds the
    /// solution file is found.
    /// </summary>
    /// <returns>The absolute path of the repository root.</returns>
    /// <exception cref="InvalidOperationException">The root cannot be found.</exception>
    private static string RequireRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);

        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, SolutionFileName))) return current.FullName;
            current = current.Parent;
        }

        throw new InvalidOperationException(
            "repository root not found: no directory above '" + AppContext.BaseDirectory
            + "' contains " + SolutionFileName + " - the guard cannot scan the source tree.");
    }

    /// <summary>
    /// Lists the C# files of the two media folders.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <returns>The absolute paths of the media source files.</returns>
    private static IEnumerable<string> MediaSourceFiles(string root)
    {
        string[] folders =
        {
            Path.Combine(root, "src", "Tether.Core", "Media"),
            Path.Combine(root, "src", "Tether.App", "Media"),
        };

        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder)) continue;

            foreach (string file in EnumerateCSharpFiles(folder)) yield return file;
        }
    }

    /// <summary>
    /// Lists the C# files of a folder, skipping the build output and the
    /// generated designer files.
    /// </summary>
    /// <param name="folder">The folder to walk.</param>
    /// <returns>The absolute paths of the source files.</returns>
    private static IEnumerable<string> EnumerateCSharpFiles(string folder)
    {
        foreach (string file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file)) continue;
            if (file.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)) continue;
            yield return file;
        }
    }

    /// <summary>
    /// Tells whether a path runs through a bin or an obj folder.
    /// </summary>
    /// <param name="path">The path to test.</param>
    /// <returns><c>true</c> when the path belongs to a build output.</returns>
    private static bool IsBuildOutput(string path)
    {
        string[] segments = path.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        return segments.Any(segment =>
            segment.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Marks the lines that sit in a comment which explicitly says the
    /// dependency was removed.
    /// </summary>
    /// <param name="lines">The lines of one file.</param>
    /// <returns>
    /// One flag per line. A flag is <c>true</c> only for a comment line whose
    /// comment block carries a removal marker, so a line of live code can
    /// never be excused by a marker that sits behind it.
    /// </returns>
    private static bool[] RemovalComments(string[] lines)
    {
        bool[] allowed = new bool[lines.Length];
        int index = 0;

        while (index < lines.Length)
        {
            if (!IsCommentLine(lines[index]))
            {
                index++;
                continue;
            }

            // Collect the whole run of comment lines, then look for a marker
            // in it as a whole: a doc comment often splits its sentence over
            // two lines.
            int start = index;
            while (index < lines.Length && IsCommentLine(lines[index])) index++;

            string block = string.Join(" ", lines[start..index]);
            bool mentionsRemoval = RemovalMarkers.Any(marker =>
                block.Contains(marker, StringComparison.OrdinalIgnoreCase));

            if (!mentionsRemoval) continue;

            for (int line = start; line < index; line++) allowed[line] = true;
        }

        return allowed;
    }

    /// <summary>
    /// Tells whether a line is nothing but a comment.
    /// </summary>
    /// <param name="line">The line to test.</param>
    /// <returns><c>true</c> when the whole line is a comment.</returns>
    private static bool IsCommentLine(string line)
    {
        string trimmed = line.TrimStart();

        return trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith("/*", StringComparison.Ordinal)
            || trimmed.StartsWith("*", StringComparison.Ordinal);
    }

    /// <summary>
    /// Renders a path relative to the repository root.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="path">The path to render.</param>
    /// <returns>The relative path, with the separators of the platform.</returns>
    private static string Relative(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return relative.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
    }
}
