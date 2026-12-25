using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.App.Media.Control;
using Tether.App.Media.Reverse;
using Tether.Core.Media.Http;

namespace Tether.App.Media.Screen;

public sealed partial class ScreenStreamServer
{
    /// <summary>Verifies an optional 4-digit pairing PIN and issues an HttpOnly session cookie.</summary>
    private async Task HandleAuthAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (request.Path.Equals("/auth/status", StringComparison.OrdinalIgnoreCase))
        {
            string json = JsonSerializer.Serialize(new
            {
                pinRequired = _pinGuard.Enabled,
                authorized = _pinGuard.IsAuthorized(request),
            });
            await WriteTextAsync(response, 200, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
            return;
        }

        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST only", token).ConfigureAwait(false);
            return;
        }

        string submittedPin = string.Empty;
        if (request.Body is not null && request.HasBody)
        {
            byte[] raw = await request.Body.ReadAllAsync(1024, token).ConfigureAwait(false);
            try
            {
                using JsonDocument doc = JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    submittedPin = ReadString(doc.RootElement, "pin");
                }
            }
            catch (JsonException)
            {
                await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}", token).ConfigureAwait(false);
                return;
            }
        }

        if (_pinGuard.TryAuthenticate(request.RemoteAddress, submittedPin, out bool rateLimited, out string sessionToken))
        {
            if (!string.IsNullOrEmpty(sessionToken))
            {
                response.AddHeader("Set-Cookie", PinGuard.AuthCookieName + "=" + sessionToken + "; Path=/; HttpOnly; SameSite=Strict");
            }
            await WriteTextAsync(response, 200, "application/json; charset=utf-8", "{\"ok\":true}", token).ConfigureAwait(false);
            return;
        }

        if (rateLimited)
        {
            response.AddHeader("Retry-After", _pinGuard.RetryAfterSeconds(request.RemoteAddress).ToString(CultureInfo.InvariantCulture));
            await WriteTextAsync(response, 429, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"too many attempts\"}", token).ConfigureAwait(false);
            return;
        }

        await WriteTextAsync(response, 401, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid pin\"}", token).ConfigureAwait(false);
    }

    /// <summary>Applies a small LAN-only control update from the tablet companion.</summary>
    private async Task HandleControlAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST only", token).ConfigureAwait(false);
            return;
        }

        if (request.Body is null || !request.HasBody)
        {
            await WriteTextAsync(response, 400, "text/plain; charset=utf-8", "empty control body", token).ConfigureAwait(false);
            return;
        }

        byte[] raw = await request.Body.ReadAllAsync(2048, token).ConfigureAwait(false);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                await WriteTextAsync(response, 400, "text/plain; charset=utf-8", "expected json object", token).ConfigureAwait(false);
                return;
            }

            if (root.TryGetProperty("screen", out JsonElement screenProp) &&
                (screenProp.ValueKind == JsonValueKind.True || screenProp.ValueKind == JsonValueKind.False))
            {
                bool on = screenProp.GetBoolean();
                if (OnRemoteScreenToggle is not null) OnRemoteScreenToggle(on);
                else if (on) Start();
                else Stop();
            }

            if (root.TryGetProperty("sound", out JsonElement soundProp) &&
                (soundProp.ValueKind == JsonValueKind.True || soundProp.ValueKind == JsonValueKind.False))
            {
                bool on = soundProp.GetBoolean();
                if (OnRemoteSoundToggle is not null) OnRemoteSoundToggle(on);
                else if (on) _audio?.Start();
                else _audio?.Stop();
            }

            if (root.TryGetProperty("micRoute", out JsonElement routeProp) &&
                routeProp.ValueKind == JsonValueKind.String)
            {
                string route = (routeProp.GetString() ?? "off").Trim().ToLowerInvariant();
                if (route is "off" or "cable" or "speakers")
                {
                    if (OnRemoteMicRoute is not null)
                    {
                        OnRemoteMicRoute(route);
                    }
                    else
                    {
                        _reverse.Mic.SetRoute(route switch
                        {
                            "cable" => TabletMicOutput.VirtualCable,
                            "speakers" => TabletMicOutput.Speakers,
                            _ => TabletMicOutput.Off,
                        });
                    }
                }
            }

            if (root.TryGetProperty("source", out JsonElement sourceProp) &&
                sourceProp.ValueKind == JsonValueKind.String)
            {
                string sourceId = (sourceProp.GetString() ?? string.Empty).Trim();
                if (sourceId.Length > 0)
                {
                    if (OnRemoteSourceSelect is not null)
                    {
                        OnRemoteSourceSelect(sourceId);
                    }
                    else
                    {
                        _capture.SetSourceById(sourceId);
                    }
                }
            }

            if (root.TryGetProperty("quality", out JsonElement qualityProp) &&
                qualityProp.ValueKind == JsonValueKind.String)
            {
                string preset = (qualityProp.GetString() ?? string.Empty).Trim().ToLowerInvariant();
                if (preset is "sharp" or "balanced" or "smooth" or "low")
                {
                    if (OnRemoteQualityChange is not null)
                    {
                        OnRemoteQualityChange(preset);
                    }
                    else
                    {
                        _capture.SetQualityPreset(preset);
                    }
                }
            }

            if (root.TryGetProperty("adaptive", out JsonElement adaptProp) &&
                (adaptProp.ValueKind == JsonValueKind.True || adaptProp.ValueKind == JsonValueKind.False))
            {
                bool on = adaptProp.GetBoolean();
                if (OnRemoteAdaptiveToggle is not null) OnRemoteAdaptiveToggle(on);
                else _capture.AdaptiveQualityEnabled = on;
            }
        }
        catch (JsonException)
        {
            await WriteTextAsync(response, 400, "text/plain; charset=utf-8", "invalid json", token).ConfigureAwait(false);
            return;
        }

        await WriteTextAsync(response, 200, "application/json; charset=utf-8", BuildStatusJson(), token).ConfigureAwait(false);
    }

    /// <summary>Executes touch-to-mouse, trackpad, Unicode text, special keys, and media/system shortcuts.</summary>
    private async Task HandleInputAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST only", token).ConfigureAwait(false);
            return;
        }

        if (request.Body is null || !request.HasBody)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"empty body\"}", token).ConfigureAwait(false);
            return;
        }

        byte[] raw = await request.Body.ReadAllAsync(4096, token).ConfigureAwait(false);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out JsonElement typeProp) ||
                typeProp.ValueKind != JsonValueKind.String)
            {
                await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"missing type\"}", token).ConfigureAwait(false);
                return;
            }

            string type = (typeProp.GetString() ?? string.Empty).Trim().ToLowerInvariant();

            if (type == "shortcut")
            {
                string key = ReadString(root, "key");
                bool isMedia = key.ToLowerInvariant() is "media_play" or "media_next" or "media_prev" or "vol_up" or "vol_down" or "vol_mute";
                if (!isMedia && !_remoteControl.InputEnabled)
                {
                    await WriteTextAsync(response, 403, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"view-only\"}", token).ConfigureAwait(false);
                    return;
                }

                bool ok = _remoteControl.ExecuteShortcut(key);
                await WriteTextAsync(response, ok ? 200 : 400, "application/json; charset=utf-8",
                    ok ? "{\"ok\":true}" : "{\"ok\":false,\"error\":\"unknown shortcut\"}", token).ConfigureAwait(false);
                return;
            }

            if (!_remoteControl.InputEnabled)
            {
                await WriteTextAsync(response, 403, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"view-only\"}", token).ConfigureAwait(false);
                return;
            }

            bool handled;
            switch (type)
            {
                case "move":
                {
                    double? x = ReadDouble(root, "x");
                    double? y = ReadDouble(root, "y");
                    handled = x.HasValue && y.HasValue && _remoteControl.MoveAbsolute(x.Value, y.Value);
                    break;
                }
                case "relmove":
                {
                    int dx = (int)Math.Round(ReadDouble(root, "dx") ?? 0);
                    int dy = (int)Math.Round(ReadDouble(root, "dy") ?? 0);
                    handled = _remoteControl.MoveRelative(dx, dy);
                    break;
                }
                case "down":
                case "up":
                case "click":
                case "dblclick":
                case "rclick":
                {
                    string action = type == "rclick" ? "click" : type;
                    string button = type == "rclick" ? "right" : ReadString(root, "button", "left");
                    double? x = ReadDouble(root, "x");
                    double? y = ReadDouble(root, "y");
                    handled = _remoteControl.MouseButton(action, button, x, y);
                    break;
                }
                case "scroll":
                {
                    int dy = (int)Math.Round(ReadDouble(root, "dy") ?? 0);
                    int dx = (int)Math.Round(ReadDouble(root, "dx") ?? 0);
                    handled = _remoteControl.Scroll(dy, dx);
                    break;
                }
                case "text":
                {
                    string text = ReadString(root, "text");
                    handled = text.Length > 0 && _remoteControl.SendUnicodeText(text);
                    break;
                }
                case "key":
                {
                    string key = ReadString(root, "key");
                    bool ctrl = ReadBool(root, "ctrl");
                    bool alt = ReadBool(root, "alt");
                    bool shift = ReadBool(root, "shift");
                    bool win = ReadBool(root, "win");
                    handled = _remoteControl.SendSpecialKey(key, ctrl, alt, shift, win);
                    break;
                }
                default:
                    await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"unknown input type\"}", token).ConfigureAwait(false);
                    return;
            }

            await WriteTextAsync(response, handled ? 200 : 400, "application/json; charset=utf-8",
                handled ? "{\"ok\":true}" : "{\"ok\":false}", token).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}", token).ConfigureAwait(false);
        }
    }

    /// <summary>Bidirectional Unicode clipboard sync over LAN (GET reads PC clipboard, POST writes it).</summary>
    private static async Task HandleClipboardAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            string text = ClipboardBridge.ReadText();
            string json = JsonSerializer.Serialize(new { text });
            await WriteTextAsync(response, 200, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
            return;
        }

        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "GET or POST only", token).ConfigureAwait(false);
            return;
        }

        if (request.Body is null || !request.HasBody)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"empty body\"}", token).ConfigureAwait(false);
            return;
        }

        byte[] raw = await request.Body.ReadAllAsync(131072, token).ConfigureAwait(false);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("text", out JsonElement textProp) ||
                textProp.ValueKind != JsonValueKind.String)
            {
                await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"missing text\"}", token).ConfigureAwait(false);
                return;
            }

            string text = textProp.GetString() ?? string.Empty;
            bool ok = ClipboardBridge.WriteText(text);
            string json = JsonSerializer.Serialize(new { ok, length = text.Length });
            await WriteTextAsync(response, ok ? 200 : 503, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}", token).ConfigureAwait(false);
        }
    }

    /// <summary>Captures a full-resolution PNG screenshot of the active source into Downloads\Tether.</summary>
    private async Task HandleScreenshotAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST only", token).ConfigureAwait(false);
            return;
        }

        byte[]? png = await Task.Run(() => _capture.CaptureScreenshotPng(), token).ConfigureAwait(false);
        if (png is null || png.Length == 0)
        {
            await WriteTextAsync(response, 503, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"screen unavailable\"}", token).ConfigureAwait(false);
            return;
        }

        string fileName = "screenshot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".png";
        SharedFileEntry saved = _files.SaveBytes(fileName, png);
        string json = JsonSerializer.Serialize(new { ok = true, name = saved.Name, size = saved.Size });
        await WriteTextAsync(response, 200, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
    }

    /// <summary>Lists open desktop app windows for the remote Window Manager.</summary>
    private async Task HandleWindowsListAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "GET only", token).ConfigureAwait(false);
            return;
        }

        IReadOnlyList<CaptureSourceItem> sources = CaptureSourceCatalog.ListSources();
        var windows = new List<object>();
        string activeCaptureId = _capture.SourceId;
        foreach (CaptureSourceItem s in sources)
        {
            if (s.Kind != CaptureSourceKind.Window) continue;
            windows.Add(new
            {
                id = s.Id,
                title = s.Label,
                app = s.Detail,
                capturing = s.Id.Equals(activeCaptureId, StringComparison.OrdinalIgnoreCase),
            });
        }

        string json = JsonSerializer.Serialize(new { windows });
        await WriteTextAsync(response, 200, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
    }

    /// <summary>Focuses, minimizes, maximizes, snaps, closes, or captures a specific open PC window.</summary>
    private async Task HandleWindowActionAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST only", token).ConfigureAwait(false);
            return;
        }

        if (request.Body is null || !request.HasBody)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"empty body\"}", token).ConfigureAwait(false);
            return;
        }

        byte[] raw = await request.Body.ReadAllAsync(2048, token).ConfigureAwait(false);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}", token).ConfigureAwait(false);
                return;
            }

            string id = ReadString(root, "id").Trim();
            string action = ReadString(root, "action", "focus").Trim().ToLowerInvariant();
            bool knownAction = action is "focus" or "minimize" or "maximize" or "restore" or "snap_left" or "snap_right" or "close" or "capture";
            if (!knownAction || string.IsNullOrWhiteSpace(id))
            {
                await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid window action\"}", token).ConfigureAwait(false);
                return;
            }
            if (action == "capture")
            {
                bool switched = OnRemoteSourceSelect is not null ? OnRemoteSourceSelect(id) : _capture.SetSourceById(id);
                await WriteTextAsync(response, switched ? 200 : 404, "application/json; charset=utf-8",
                    switched ? "{\"ok\":true}" : "{\"ok\":false,\"error\":\"window not found\"}", token).ConfigureAwait(false);
                return;
            }

            if (!_remoteControl.InputEnabled)
            {
                await WriteTextAsync(response, 403, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"view-only\"}", token).ConfigureAwait(false);
                return;
            }

            CaptureSourceItem? found = CaptureSourceCatalog.FindById(id);
            if (found is null || found.Kind != CaptureSourceKind.Window || found.WindowHandle == 0)
            {
                await WriteTextAsync(response, 404, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"window not found\"}", token).ConfigureAwait(false);
                return;
            }

            bool ok = _remoteControl.ControlWindow(found.WindowHandle, action);
            await WriteTextAsync(response, ok ? 200 : 400, "application/json; charset=utf-8",
                ok ? "{\"ok\":true}" : "{\"ok\":false,\"error\":\"action failed\"}", token).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}", token).ConfigureAwait(false);
        }
    }

    /// <summary>Opens a strictly validated http/https URL in the PC's default web browser.</summary>
    private async Task HandleOpenUrlAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST only", token).ConfigureAwait(false);
            return;
        }

        if (!_remoteControl.InputEnabled)
        {
            await WriteTextAsync(response, 403, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"view-only\"}", token).ConfigureAwait(false);
            return;
        }

        if (request.Body is null || !request.HasBody)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"empty body\"}", token).ConfigureAwait(false);
            return;
        }

        byte[] raw = await request.Body.ReadAllAsync(4096, token).ConfigureAwait(false);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}", token).ConfigureAwait(false);
                return;
            }

            string url = ReadString(doc.RootElement, "url").Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            {
                await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"http or https URL required\"}", token).ConfigureAwait(false);
                return;
            }

            bool ok = _remoteControl.OpenUrlOnPc(parsed.AbsoluteUri);
            await WriteTextAsync(response, ok ? 200 : 503, "application/json; charset=utf-8",
                ok ? "{\"ok\":true}" : "{\"ok\":false,\"error\":\"could not open URL\"}", token).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}", token).ConfigureAwait(false);
        }
    }

    /// <summary>Lists files available in Downloads\Tether for the tablet to browse or download.</summary>
    private async Task HandleFilesListAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "GET only", token).ConfigureAwait(false);
            return;
        }

        IReadOnlyList<SharedFileEntry> entries = _files.ListFiles();
        var list = new List<object>(entries.Count);
        foreach (SharedFileEntry e in entries)
        {
            list.Add(new
            {
                name = e.Name,
                size = e.Size,
                modifiedUtc = e.ModifiedUtc.ToString("O", CultureInfo.InvariantCulture),
            });
        }

        string json = JsonSerializer.Serialize(new { folder = _files.DirectoryPath, files = list });
        await WriteTextAsync(response, 200, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
    }

    /// <summary>Streams an uploaded file from the tablet straight to Downloads\Tether.</summary>
    private async Task HandleFileUploadAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST only", token).ConfigureAwait(false);
            return;
        }

        if (request.Body is null || !request.HasBody)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"empty upload\"}", token).ConfigureAwait(false);
            return;
        }

        string? rawName = request.Header("X-File-Name");
        if (string.IsNullOrWhiteSpace(rawName))
        {
            rawName = ReadQueryParam(request.Query, "name");
        }

        try
        {
            SharedFileEntry saved = await _files.SaveUploadAsync(rawName, request.Body, token).ConfigureAwait(false);
            string json = JsonSerializer.Serialize(new { ok = true, name = saved.Name, size = saved.Size });
            await WriteTextAsync(response, 200, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            string json = JsonSerializer.Serialize(new { ok = false, error = ex.Message });
            await WriteTextAsync(response, 413, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
        }
    }

    /// <summary>Streams a shared file from Downloads\Tether to the tablet without buffering it in RAM.</summary>
    private async Task HandleFileDownloadAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "GET only", token).ConfigureAwait(false);
            return;
        }

        string? requested = ReadQueryParam(request.Query, "name");
        string? fullPath = _files.TryResolveDownloadPath(requested);
        if (fullPath is null)
        {
            await WriteTextAsync(response, 404, "text/plain; charset=utf-8", "file not found", token).ConfigureAwait(false);
            return;
        }

        string fileName = Path.GetFileName(fullPath);
        string asciiFallback = BuildAsciiHeaderFileName(fileName);
        string encodedUtf8 = Uri.EscapeDataString(fileName);

        await using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        response.StatusCode = 200;
        response.ContentType = "application/octet-stream";
        response.AddHeader("Content-Disposition", $"attachment; filename=\"{asciiFallback}\"; filename*=UTF-8''{encodedUtf8}");
        await response.WriteStreamAsync(file, file.Length, token).ConfigureAwait(false);
    }

    /// <summary>Reads or sets the Windows PC master volume (0..100) and mute state.</summary>
    private async Task HandleVolumeAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            PcVolumeSnapshot cur = _volume.Read(forceRefresh: true);
            string json = JsonSerializer.Serialize(new { ok = cur.Available, volume = cur.Volume, muted = cur.Muted });
            await WriteTextAsync(response, 200, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
            return;
        }

        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "GET or POST only", token).ConfigureAwait(false);
            return;
        }

        if (!_remoteControl.InputEnabled)
        {
            await WriteTextAsync(response, 403, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"view-only\"}", token).ConfigureAwait(false);
            return;
        }

        if (request.Body is null || !request.HasBody)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"empty body\"}", token).ConfigureAwait(false);
            return;
        }

        byte[] raw = await request.Body.ReadAllAsync(1024, token).ConfigureAwait(false);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}", token).ConfigureAwait(false);
                return;
            }

            int? vol = null;
            if (root.TryGetProperty("volume", out JsonElement vEl))
            {
                if (vEl.ValueKind != JsonValueKind.Number || !vEl.TryGetDouble(out double dv) || double.IsNaN(dv) || double.IsInfinity(dv))
                {
                    await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid volume\"}", token).ConfigureAwait(false);
                    return;
                }
                vol = Math.Clamp((int)Math.Round(dv), 0, 100);
            }

            bool? muted = null;
            if (root.TryGetProperty("muted", out JsonElement mEl))
            {
                if (mEl.ValueKind == JsonValueKind.True) muted = true;
                else if (mEl.ValueKind == JsonValueKind.False) muted = false;
                else
                {
                    await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid muted\"}", token).ConfigureAwait(false);
                    return;
                }
            }

            if (!vol.HasValue && !muted.HasValue)
            {
                await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"missing volume or muted\"}", token).ConfigureAwait(false);
                return;
            }

            PcVolumeSnapshot updated = _volume.Set(vol, muted);
            string json = JsonSerializer.Serialize(new { ok = updated.Available, volume = updated.Volume, muted = updated.Muted });
            await WriteTextAsync(response, updated.Available ? 200 : 503, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteTextAsync(response, 400, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}", token).ConfigureAwait(false);
        }
    }

    /// <summary>Safely deletes one file inside Downloads\Tether (never allows traversal).</summary>
    private async Task HandleFileDeleteAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
            !request.Method.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
        {
            await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST or DELETE only", token).ConfigureAwait(false);
            return;
        }

        string? requested = ReadQueryParam(request.Query, "name");
        if (string.IsNullOrWhiteSpace(requested) && request.Body is not null && request.HasBody)
        {
            byte[] raw = await request.Body.ReadAllAsync(1024, token).ConfigureAwait(false);
            try
            {
                using JsonDocument doc = JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    requested = ReadString(doc.RootElement, "name");
                }
            }
            catch (JsonException) { }
        }

        bool deleted = _files.DeleteFile(requested);
        if (!deleted)
        {
            await WriteTextAsync(response, 404, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"file not found\"}", token).ConfigureAwait(false);
            return;
        }

        await WriteTextAsync(response, 200, "application/json; charset=utf-8", "{\"ok\":true}", token).ConfigureAwait(false);
    }

    private static string ReadString(JsonElement obj, string prop, string fallback = "") =>
        obj.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? fallback)
            : fallback;

    private static double? ReadDouble(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v)
            ? v
            : null;

    private static bool ReadBool(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.True;

    private static string? ReadQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return null;
        string[] pairs = query.Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (string pair in pairs)
        {
            int eq = pair.IndexOf('=');
            string k = eq >= 0 ? pair[..eq] : pair;
            if (!k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            string rawVal = eq >= 0 ? pair[(eq + 1)..] : string.Empty;
            rawVal = rawVal.Replace('+', ' ');
            try { return Uri.UnescapeDataString(rawVal); } catch { return rawVal; }
        }
        return null;
    }

    private static string BuildAsciiHeaderFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (c >= 32 && c < 127 && c != '"' && c != '\\' && c != ';') sb.Append(c);
            else if (c == ' ') sb.Append(' ');
            else sb.Append('_');
        }
        return sb.Length > 0 ? sb.ToString() : "file.bin";
    }
}
