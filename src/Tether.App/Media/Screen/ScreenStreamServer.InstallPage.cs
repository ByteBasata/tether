using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Media.Http;

namespace Tether.App.Media.Screen;

public sealed partial class ScreenStreamServer
{
    /// <summary>Writes the companion APK file to the client for direct download.</summary>
    private static async Task WriteApkAsync(MediaHttpResponse response, CancellationToken token)
    {
        string apkPath = ResolveApkPath();
        if (File.Exists(apkPath))
        {
            await using var stream = new FileStream(apkPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            response.StatusCode = 200;
            response.ContentType = "application/vnd.android.package-archive";
            response.AddHeader("Content-Disposition", "attachment; filename=\"tether-tablet.apk\"");
            await response.WriteStreamAsync(stream, stream.Length, token).ConfigureAwait(false);
        }
        else
        {
            await WriteTextAsync(response, 404, "text/plain; charset=utf-8", "APK not found", token).ConfigureAwait(false);
        }
    }

    private const string InstallPageHtml = """
        <!DOCTYPE html>
        <html lang="en" dir="ltr">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1.0">
          <title>Tether Tablet Companion App</title>
          <style>
            :root {
              --bg: #0A0C12;
              --card: rgba(255, 255, 255, 0.08);
              --text: #F4F1F3;
              --muted: #B9B4C0;
              --rose: #C0547A;
              --rose-hover: #D26A8E;
              --ok: #5FE0BE;
              --ok-soft: rgba(95, 224, 190, 0.14);
            }
            @media (prefers-color-scheme: light) {
              :root {
                --bg: #F4F1F6;
                --card: #FFFFFF;
                --text: #1C1820;
                --muted: #5C5566;
                --rose: #B8486C;
                --rose-hover: #9C3558;
                --ok: #12866B;
                --ok-soft: rgba(18, 134, 107, 0.12);
              }
            }
            * { box-sizing: border-box; margin: 0; padding: 0; }
            body {
              background: var(--bg);
              color: var(--text);
              font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, "Cairo", sans-serif;
              display: flex;
              align-items: center;
              justify-content: center;
              min-height: 100vh;
              padding: 20px;
            }
            .card {
              background: var(--card);
              border: 0;
              border-radius: 24px;
              max-width: 440px;
              width: 100%;
              padding: 36px 28px;
              text-align: center;
              box-shadow: 0 12px 32px rgba(0,0,0,0.25);
            }
            .logo-wrap {
              display: inline-flex;
              align-items: center;
              justify-content: center;
              margin-bottom: 20px;
            }
            h1 { font-size: 24px; font-weight: 700; margin-bottom: 6px; }
            .subtitle { font-size: 13px; color: var(--muted); margin-bottom: 24px; line-height: 1.5; }
            .btn {
              display: block;
              width: 100%;
              padding: 15px 24px;
              background: var(--rose);
              color: #ffffff;
              font-size: 16px;
              font-weight: 600;
              text-decoration: none;
              border-radius: 14px;
              box-shadow: 0 4px 14px rgba(143,56,85,0.35);
              transition: background 0.15s ease, transform 0.1s ease;
            }
            .btn:hover { background: var(--rose-hover); }
            .btn:active { transform: scale(0.98); }
            .steps {
              margin-top: 28px;
              text-align: left;
              font-size: 12px;
              color: var(--muted);
              line-height: 1.8;
              padding-top: 20px;
            }
            .steps b { color: var(--text); }
            .badge {
              display: inline-block;
              font-size: 11px;
              color: var(--ok);
              background: var(--ok-soft);
              border: 0;
              border-radius: 8px;
              padding: 4px 10px;
              margin-top: 16px;
            }
          </style>
        </head>
        <body>
          <div class="card">
            <div class="logo-wrap">
              <svg width="56" height="56" viewBox="0 0 1024 1024" fill="none" aria-hidden="true">
                <rect x="430" y="182" width="300" height="660" rx="150" transform="rotate(-45 580 512)" stroke="#B8486C" stroke-width="76"/>
                <rect x="294" y="182" width="300" height="660" rx="150" transform="rotate(45 444 512)" stroke="currentColor" stroke-width="76" stroke-linejoin="round"/>
              </svg>
            </div>
            <h1>Tether Tablet Companion</h1>
            <p class="subtitle">The PC screen and sound in one full-screen page on the tablet</p>
            <a href="/tether-tablet.apk" class="btn" download>Download APK</a>
            <div class="badge">&#10003; Android 5.0 and later</div>
            <div class="steps">
              <div><b>1.</b> Tap Download to save the companion app.</div>
              <div><b>2.</b> Open the file and tap <b>Install</b>.</div>
              <div><b>3.</b> Open Tether on the tablet and tap <b>Find on network</b>.</div>
            </div>
          </div>
        </body>
        </html>
        """;

    private static string ResolveApkPath()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "tether-tablet.apk");
        if (File.Exists(beside)) return beside;

        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            string inArtifacts = Path.Combine(folder.FullName, "artifacts", "tether-tablet.apk");
            if (File.Exists(inArtifacts)) return inArtifacts;
            folder = folder.Parent;
        }

        return "";
    }
}
