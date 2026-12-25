namespace Tether.Core.Media;

/// <summary>
/// The one page the tablet opens: the live desktop fills the screen and the
/// PC sound plays inside the same tab.
/// </summary>
/// <remarks>
/// <para>
/// The page is served at <c>/</c> and at <c>/audio</c>, so an old link, a
/// scanned code or the app all land on the same picture with sound. The
/// picture comes from <c>/stream</c> as multipart JPEG; the sound comes from
/// <c>/audio/stream</c> as a WAV header followed by 16 bit PCM frames.
/// </para>
/// <para>
/// When the PC turns the screen off, the page asks <c>/status</c> and shows a
/// sound-only view instead of a black picture. Sound and picture are two
/// independent switches at the PC, so the page has to follow the one that is
/// on instead of assuming both.
/// </para>
/// <para>
/// Everything is inline: no font, no script and no image is loaded from
/// another origin, so the page works on a tablet that has no internet at all.
/// Only features an old Android WebView already has are used: a plain
/// <c>img</c> for the picture, <c>fetch</c> with a <c>ReadableStream</c>
/// reader, the Web Audio API and a <c>ScriptProcessorNode</c>. There is no ES6
/// module, no arrow function and no <c>async</c>/<c>await</c>.
/// </para>
/// <para>
/// Browsers block sound until the person acts, so the page starts the audio on
/// a tap anywhere, on a silent <c>AudioContext</c> that is already allowed, or
/// when the Tether app taps the hidden start button for the person. When a
/// stream ends the page reconnects on its own.
/// </para>
/// </remarks>
public static class PlayerPage
{
    /// <summary>The complete page: picture, sound, volume and the two lines of state.</summary>
    public const string Html = PageStart + ImageTag + PageEnd;

    /// <summary>The picture element, on its own, so a helper and the page never drift apart.</summary>
    public const string ImageMarkup = ImageTag;

    /// <summary>
    /// The live picture. A plain image tag is used on purpose: the browser
    /// renders a multipart JPEG stream in it without any script. The load
    /// handler hides the waiting state and stamps the time, so the watchdog
    /// knows a frame really arrived; the error handler asks for the stream
    /// again a moment later, so the page recovers by itself.
    /// </summary>
    private const string ImageTag =
        """
        <img id="screen" src="/stream" alt="Tether - PC screen" onload="window.__tetherFrameAt=Date.now();var w=document.getElementById('wait');if(w&amp;&amp;!window.__tetherSoundOnly){w.className='hide';}" onerror="var i=this;if(!window.__tetherSoundOnly&amp;&amp;!document.hidden){setTimeout(function(){if(!window.__tetherSoundOnly&amp;&amp;!document.hidden)i.src='/stream?t='+Date.now();},2000);}">
        """;

    /// <summary>
    /// The head, the style, the stage and the overlays: the waiting state, the
    /// sound-only view, a two line badge at the top left, the reverse controls
    /// at the top right and the volume bar at the bottom.
    /// </summary>
    private const string PageStart =
        """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1, user-scalable=no, viewport-fit=cover">
        <meta name="theme-color" content="#0A0C12" media="(prefers-color-scheme: dark)">
        <meta name="theme-color" content="#F4F1F6" media="(prefers-color-scheme: light)">
        <script>(function(){try{var m=/[?&]theme=(dark|light)(?:&|$)/i.exec(location.search||'');if(m){document.documentElement.setAttribute('data-theme',m[1].toLowerCase());window.__tetherThemeLocked=true;}}catch(e){}})();</script>
        <title>Tether - PC screen and sound</title>
        <style>
        :root { color-scheme: dark light; }
        .mark { display: block; background: url(data:image/png;base64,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) center center no-repeat; background-size: contain; }
        :root {
          --bg: #0A0C12;
          --stage: #05070B;
          --card: linear-gradient(145deg, rgba(28, 32, 46, 0.86), rgba(18, 21, 32, 0.82));
          --card-sheet: rgba(10, 13, 20, 0.62);
          --ink: #F4F1F3;
          --muted: #B9B4C0;
          --faint: #8E8996;
          --rose: #D2688C;
          --rose-strong: #B8486C;
          --rose-deep: #963052;
          --rose-soft: #F3A9BF;
          --rose-glow: rgba(210, 104, 140, 0.72);
          --rose-bg: rgba(192, 84, 122, 0.24);
          --mint-bg: rgba(46, 158, 134, 0.14);
          --violet-bg: rgba(106, 95, 184, 0.12);
          --on-rose: #FFF6F8;
          --good: #5FE0BE;
          --warn: #F5C86B;
          --bad: #FF8D97;
          --chip: rgba(16, 20, 30, 0.78);
          --chip-btn: rgba(255, 255, 255, 0.10);
          --chip-btn-hover: rgba(255, 255, 255, 0.16);
          --track: rgba(255, 255, 255, 0.16);
          --thumb: #F7F4F6;
          --pill-live-bg: rgba(210, 104, 140, 0.16);
          --shadow-card: 0 22px 60px rgba(0, 0, 0, 0.48);
          --chip-shadow: 0 14px 40px rgba(0, 0, 0, 0.42);
          --chip-text-shadow: 0 1px 2px rgba(0, 0, 0, 0.45);
          --go-bg: linear-gradient(135deg, #D2688C, #B8486C, #963052);
          --go-ink: #FFF6F8;
        }
        @media (prefers-color-scheme: light) {
          :root:not([data-theme="dark"]) {
            --bg: #F4F1F6;
            --stage: #05070B;
            --card: linear-gradient(145deg, rgba(255, 255, 255, 0.94), rgba(248, 245, 251, 0.88));
            --card-sheet: rgba(235, 230, 242, 0.72);
            --ink: #1C1820;
            --muted: #5C5566;
            --faint: #8B8494;
            --rose: #C0547A;
            --rose-strong: #A83E62;
            --rose-deep: #8E2A4A;
            --rose-soft: #9C3558;
            --rose-glow: rgba(192, 84, 122, 0.50);
            --rose-bg: rgba(184, 72, 108, 0.15);
            --mint-bg: rgba(46, 158, 134, 0.10);
            --violet-bg: rgba(106, 95, 184, 0.08);
            --on-rose: #FFF6F8;
            --good: #12866B;
            --warn: #A06A00;
            --bad: #C0392B;
            --chip: rgba(255, 255, 255, 0.86);
            --chip-btn: rgba(28, 24, 32, 0.07);
            --chip-btn-hover: rgba(28, 24, 32, 0.12);
            --track: rgba(28, 24, 32, 0.14);
            --thumb: #FFFFFF;
            --pill-live-bg: rgba(192, 84, 122, 0.12);
            --shadow-card: 0 20px 54px rgba(28, 24, 32, 0.12);
            --chip-shadow: 0 12px 32px rgba(28, 24, 32, 0.12);
            --chip-text-shadow: none;
            --go-bg: linear-gradient(135deg, #D2688C, #B8486C, #963052);
            --go-ink: #FFF6F8;
          }
        }
        :root[data-theme="light"] {
          color-scheme: light;
          --bg: #F4F1F6;
          --stage: #05070B;
          --card: linear-gradient(145deg, rgba(255, 255, 255, 0.94), rgba(248, 245, 251, 0.88));
          --card-sheet: rgba(235, 230, 242, 0.72);
          --ink: #1C1820;
          --muted: #5C5566;
          --faint: #8B8494;
          --rose: #C0547A;
          --rose-strong: #A83E62;
          --rose-deep: #8E2A4A;
          --rose-soft: #9C3558;
          --rose-glow: rgba(192, 84, 122, 0.50);
          --rose-bg: rgba(184, 72, 108, 0.15);
          --mint-bg: rgba(46, 158, 134, 0.10);
          --violet-bg: rgba(106, 95, 184, 0.08);
          --on-rose: #FFF6F8;
          --good: #12866B;
          --warn: #A06A00;
          --bad: #C0392B;
          --chip: rgba(255, 255, 255, 0.86);
          --chip-btn: rgba(28, 24, 32, 0.07);
          --chip-btn-hover: rgba(28, 24, 32, 0.12);
          --track: rgba(28, 24, 32, 0.14);
          --thumb: #FFFFFF;
          --pill-live-bg: rgba(192, 84, 122, 0.12);
          --shadow-card: 0 20px 54px rgba(28, 24, 32, 0.12);
          --chip-shadow: 0 12px 32px rgba(28, 24, 32, 0.12);
          --chip-text-shadow: none;
          --go-bg: linear-gradient(135deg, #D2688C, #B8486C, #963052);
          --go-ink: #FFF6F8;
        }
        :root[data-theme="dark"] { color-scheme: dark; }
        * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
        html, body { height: 100%; margin: 0; padding: 0; background: var(--bg); overflow: hidden; }
        body { font-family: "Segoe UI Variable Text", -apple-system, "Segoe UI", Roboto, sans-serif; color: var(--ink); -webkit-text-size-adjust: 100%; }
        #stage { position: fixed; top: 0; right: 0; bottom: 0; left: 0; background: var(--stage); }
        #screen { position: absolute; top: 0; right: 0; bottom: 0; left: 0; z-index: 0; width: 100%; height: 100%; object-fit: contain; object-position: center center; background: var(--stage); image-rendering: -webkit-optimize-contrast; -webkit-transition: -webkit-transform 220ms cubic-bezier(0.22, 1, 0.36, 1); transition: transform 220ms cubic-bezier(0.22, 1, 0.36, 1); }
        #screen.panning { -webkit-transition: none; transition: none; }
        #camFlash { position: fixed; top: 0; right: 0; bottom: 0; left: 0; z-index: 11; background: #FFFFFF; pointer-events: none; opacity: 0; -webkit-transition: opacity 200ms ease-out; transition: opacity 200ms ease-out; }
        #camFlash.pop { opacity: 0.72; -webkit-transition: none; transition: none; }
        #laserDot { position: fixed; z-index: 6; width: 18px; height: 18px; margin: -9px 0 0 -9px; border-radius: 50%; background: radial-gradient(circle, #FFF6F8 0%, #FF4D7D 45%, rgba(210, 104, 140, 0) 76%); box-shadow: 0 0 18px 6px rgba(255, 77, 125, 0.72); pointer-events: none; opacity: 0; -webkit-transform: scale(0.6); transform: scale(0.6); -webkit-transition: opacity 150ms ease, -webkit-transform 150ms ease; transition: opacity 150ms ease, transform 150ms ease; }
        #laserDot.on { opacity: 1; -webkit-transform: scale(1); transform: scale(1); }
        .ico { width: 14px; height: 14px; display: inline-block; vertical-align: middle; fill: none; stroke: currentColor; stroke-width: 1.85; stroke-linecap: round; stroke-linejoin: round; -webkit-flex: none; flex: none; }
        .chip { position: fixed; z-index: 4; display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; padding: 8px 14px; border-radius: 16px; background: var(--chip); color: var(--ink); border: 0; box-shadow: var(--chip-shadow); -webkit-backdrop-filter: blur(26px) saturate(160%); backdrop-filter: blur(26px) saturate(160%); }
        #brand { top: 14px; left: 16px; padding: 8px 14px 8px 10px; }
        #brand .mark { width: 28px; height: 28px; margin-right: 10px; -webkit-flex: none; flex: none; }
        #brand .lines { display: -webkit-box; display: flex; -webkit-box-orient: vertical; flex-direction: column; line-height: 1.15; }
        #homeBtn { display: none; -webkit-box-align: center; align-items: center; -webkit-appearance: none; appearance: none; font: inherit; font-size: 11.5px; font-weight: 600; color: var(--ink); background: var(--chip-btn); border: 0; border-radius: 10px; padding: 6px 10px; margin-right: 10px; cursor: pointer; }
        #homeBtn .ico { margin-right: 5px; width: 13px; height: 13px; }
        #brand .name { font-size: 13.5px; font-weight: 700; letter-spacing: 0.04em; }
        #brand .state-row { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; margin-top: 2px; }
        #stateDot { width: 6px; height: 6px; border-radius: 50%; background: var(--warn); margin-right: 6px; -webkit-flex: none; flex: none; }
        #brand .state { font-size: 11px; color: var(--muted); }
        #brand .state.good { color: var(--good); }
        #brand .state.warn { color: var(--warn); }
        #brand .state.bad { color: var(--bad); }
        #send { top: 14px; right: 16px; padding: 7px 10px; }
        #send .cap { font-size: 9px; font-weight: 700; letter-spacing: 0.12em; color: var(--faint); margin: 0 8px 0 4px; }
        #send button { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-appearance: none; appearance: none; font: inherit; font-size: 11.5px; font-weight: 600; color: var(--ink); background: var(--chip-btn); border: 0; border-radius: 10px; padding: 6px 10px; cursor: pointer; }
        #send button .ico { margin-right: 5px; width: 13px; height: 13px; }
        #send button + button { margin-left: 6px; }
        #send button[aria-pressed="true"] { color: var(--on-rose); background: linear-gradient(135deg, var(--rose), var(--rose-strong)); box-shadow: 0 4px 14px rgba(184, 72, 108, 0.35); }
        #send #themeBtn, #send #sfxBtn, #send #cmdBtn, #send #zenBtn { padding: 6px 8px; }
        #send #themeBtn .ico, #send #sfxBtn .ico, #send #cmdBtn .ico, #send #zenBtn .ico { margin-right: 0; }
        #send #sfxBtn[aria-pressed="true"] { background: var(--chip-btn); color: var(--rose-soft); box-shadow: none; }
        #send #sfxBtn[aria-pressed="false"] { opacity: 0.52; }
        #send .sep { width: 1px; height: 18px; background: var(--track); margin: 0 7px; -webkit-flex: none; flex: none; }
        #screen.touch-on { touch-action: none; cursor: crosshair; }
        #screen.laser-on { touch-action: none; cursor: none; }
        #tapRing { position: fixed; z-index: 3; width: 30px; height: 30px; margin: -15px 0 0 -15px; border-radius: 50%; border: 2px solid var(--rose-soft); background: rgba(210, 104, 140, 0.22); pointer-events: none; opacity: 0; -webkit-transform: scale(0.5); transform: scale(0.5); -webkit-transition: opacity 260ms ease, -webkit-transform 260ms ease; transition: opacity 260ms ease, transform 260ms ease; }
        #tapRing.show { opacity: 1; -webkit-transform: scale(1.15); transform: scale(1.15); }
        #toast { position: fixed; z-index: 9; top: 68px; left: 50%; -webkit-transform: translateX(-50%) translateY(-6px); transform: translateX(-50%) translateY(-6px); padding: 8px 16px; border-radius: 999px; background: var(--chip); color: var(--ink); font-size: 12px; font-weight: 600; box-shadow: var(--chip-shadow); pointer-events: none; opacity: 0; -webkit-transition: opacity 200ms ease, -webkit-transform 220ms cubic-bezier(0.22, 1, 0.36, 1); transition: opacity 200ms ease, transform 220ms cubic-bezier(0.22, 1, 0.36, 1); white-space: nowrap; max-width: calc(100vw - 32px); overflow: hidden; text-overflow: ellipsis; }
        #toast.show { opacity: 1; -webkit-transform: translateX(-50%) translateY(0); transform: translateX(-50%) translateY(0); }
        .panel-pop { position: fixed; z-index: 7; background: var(--chip); color: var(--ink); border-radius: 20px; box-shadow: var(--shadow-card); -webkit-backdrop-filter: blur(28px) saturate(160%); backdrop-filter: blur(28px) saturate(160%); display: block; opacity: 0; visibility: hidden; pointer-events: none; -webkit-transform: translateY(-8px) scale(0.96); transform: translateY(-8px) scale(0.96); -webkit-transition: opacity 200ms ease, -webkit-transform 240ms cubic-bezier(0.22, 1, 0.36, 1), visibility 200ms; transition: opacity 200ms ease, transform 240ms cubic-bezier(0.22, 1, 0.36, 1), visibility 200ms; }
        .panel-pop.open { opacity: 1; visibility: visible; pointer-events: auto; -webkit-transform: translateY(0) scale(1); transform: translateY(0) scale(1); }
        #remotePop { top: 66px; right: 16px; width: 356px; max-width: calc(100vw - 32px); max-height: calc(100vh - 126px); overflow-y: auto; padding: 12px 14px 14px 14px; }
        #homeBtn, #send button, .pop-btn, .icon-btn, #kbKeys button, #kbSend, #kbClose, #padBtns button, #pinSubmit, #clipSendManual, #urlSendBtn, .deck-tab, .win-act, #quiet .resume, #quiet .q-sec, #go { -webkit-transition: -webkit-transform 170ms cubic-bezier(0.34, 1.56, 0.64, 1), background 160ms ease, box-shadow 180ms ease, color 160ms ease, opacity 160ms ease; transition: transform 170ms cubic-bezier(0.34, 1.56, 0.64, 1), background 160ms ease, box-shadow 180ms ease, color 160ms ease, opacity 160ms ease; }
        #homeBtn:hover, #send button:hover, .pop-btn:hover, .icon-btn:hover, #kbKeys button:hover, #kbClose:hover, #padBtns button:hover, .win-act:hover, #quiet .q-sec:hover { background: var(--chip-btn-hover); }
        #homeBtn:active, #send button:active, .pop-btn:active, .icon-btn:active, #kbKeys button:active, #kbSend:active, #kbClose:active, #padBtns button:active, #pinSubmit:active, #clipSendManual:active, #urlSendBtn:active, .deck-tab:active, .win-act:active, #quiet .resume:active, #quiet .q-sec:active { -webkit-transform: scale(0.92); transform: scale(0.92); }
        .deck-tabs { display: -webkit-box; display: flex; background: var(--card-sheet); border-radius: 13px; padding: 3px; margin-bottom: 12px; }
        .deck-tab { -webkit-flex: 1; flex: 1; display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-box-pack: center; justify-content: center; border: 0; background: transparent; color: var(--muted); font: inherit; font-size: 11px; font-weight: 600; padding: 7px 4px; border-radius: 10px; cursor: pointer; white-space: nowrap; }
        .deck-tab .ico { width: 12px; height: 12px; margin-right: 4px; }
        .deck-tab.on { color: var(--on-rose); background: linear-gradient(135deg, var(--rose), var(--rose-strong)); box-shadow: 0 4px 12px rgba(184, 72, 108, 0.34); }
        .deck-pane { display: none; }
        .deck-pane.on { display: block; -webkit-animation: paneIn 210ms cubic-bezier(0.22, 1, 0.36, 1); animation: paneIn 210ms cubic-bezier(0.22, 1, 0.36, 1); }
        @-webkit-keyframes paneIn { from { opacity: 0; -webkit-transform: translateY(5px); transform: translateY(5px); } to { opacity: 1; -webkit-transform: translateY(0); transform: translateY(0); } }
        @keyframes paneIn { from { opacity: 0; transform: translateY(5px); } to { opacity: 1; transform: translateY(0); } }
        .sys-grid { display: -webkit-box; display: flex; margin: -4px; }
        .sys-card { -webkit-flex: 1; flex: 1; margin: 4px; padding: 9px 10px; border-radius: 12px; background: var(--card-sheet); }
        .sys-head { display: -webkit-box; display: flex; -webkit-box-pack: justify; justify-content: space-between; -webkit-box-align: center; align-items: center; font-size: 10px; color: var(--muted); font-weight: 600; }
        .sys-val { font-family: "Cascadia Mono", Consolas, monospace; font-size: 11px; color: var(--ink); font-weight: 700; }
        .sys-bar { height: 5px; border-radius: 999px; background: var(--track); margin-top: 7px; overflow: hidden; }
        .sys-bar i { display: block; height: 100%; width: 0%; border-radius: 999px; background: linear-gradient(90deg, var(--rose), var(--rose-soft)); -webkit-transition: width 320ms cubic-bezier(0.22, 1, 0.36, 1); transition: width 320ms cubic-bezier(0.22, 1, 0.36, 1); }
        .sys-bar.mint i { background: linear-gradient(90deg, var(--good), #8BF2D7); }
        .sys-sub { font-size: 9.5px; color: var(--faint); margin-top: 5px; display: -webkit-box; display: flex; -webkit-box-pack: justify; justify-content: space-between; }
        #winList { max-height: 210px; overflow-y: auto; border-radius: 12px; background: var(--card-sheet); padding: 5px; }
        .win-row { padding: 7px 8px; border-radius: 9px; background: var(--chip-btn); margin-bottom: 5px; }
        .win-row:last-child { margin-bottom: 0; }
        .win-title { font-size: 11px; font-weight: 600; color: var(--ink); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; margin-bottom: 5px; }
        .win-acts { display: -webkit-box; display: flex; flex-wrap: wrap; margin: -2px; }
        .win-act { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-box-pack: center; justify-content: center; margin: 2px; padding: 4px 7px; border-radius: 7px; border: 0; background: var(--chip-btn); color: var(--ink); font: inherit; font-size: 10px; font-weight: 600; cursor: pointer; }
        .win-act .ico { width: 11px; height: 11px; margin-right: 3px; }
        .win-act.pri { color: var(--rose-soft); }
        .win-act.bad { color: var(--bad); }
        #urlRow { display: -webkit-box; display: flex; }
        #urlInput { -webkit-flex: 1; flex: 1; min-width: 0; padding: 8px 10px; border-radius: 10px; border: 0; background: var(--card-sheet); color: var(--ink); font: inherit; font-size: 11.5px; }
        #urlSendBtn { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; margin-left: 6px; padding: 8px 11px; border-radius: 10px; border: 0; background: var(--go-bg); color: var(--go-ink); font: inherit; font-size: 11px; font-weight: 600; cursor: pointer; white-space: nowrap; }
        #urlSendBtn .ico { width: 12px; height: 12px; margin-right: 4px; }
        .sens-row { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; }
        #padSens { -webkit-flex: 1; flex: 1; -webkit-appearance: none; appearance: none; height: 5px; border-radius: 999px; background: var(--track); cursor: pointer; }
        #padSens::-webkit-slider-thumb { -webkit-appearance: none; appearance: none; width: 14px; height: 14px; border-radius: 50%; background: var(--rose); border: 0; }
        #netStat { font-family: "Cascadia Mono", Consolas, monospace; font-size: 10px; color: var(--faint); margin-left: 8px; white-space: nowrap; }
        #srcSelect { width: 100%; padding: 7px 10px; border-radius: 10px; border: 0; background: var(--card-sheet); color: var(--ink); font: inherit; font-size: 11.5px; }
        #fileList { display: none; margin-top: 7px; max-height: 132px; overflow-y: auto; border-radius: 10px; background: var(--card-sheet); padding: 4px; }
        #fileList.open { display: block; }
        .f-row { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; padding: 5px 7px; border-radius: 8px; font-size: 11px; }
        .f-row a { -webkit-flex: 1; flex: 1; min-width: 0; color: var(--ink); text-decoration: none; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        .f-row .f-sz { font-family: "Cascadia Mono", Consolas, monospace; font-size: 9.5px; color: var(--faint); margin: 0 7px; -webkit-flex: none; flex: none; }
        .f-row .f-del { border: 0; background: var(--chip-btn); color: var(--bad); border-radius: 6px; padding: 2px 7px; font: inherit; font-size: 10px; font-weight: 700; cursor: pointer; }
        #pinOverlay { position: fixed; top: 0; right: 0; bottom: 0; left: 0; z-index: 12; display: none; -webkit-box-align: center; align-items: center; -webkit-box-pack: center; justify-content: center; background: rgba(6, 8, 14, 0.84); -webkit-backdrop-filter: blur(22px); backdrop-filter: blur(22px); padding: 20px; }
        #pinOverlay.open { display: -webkit-box; display: flex; }
        .pin-card { width: 320px; max-width: 100%; border-radius: 22px; padding: 24px 22px; background: var(--card); box-shadow: var(--shadow-card); text-align: center; }
        .pin-card .pt { font-size: 18px; font-weight: 700; color: var(--ink); }
        .pin-card .ps { font-size: 12px; color: var(--muted); margin-top: 6px; line-height: 1.45; }
        #pinInput { width: 100%; margin-top: 14px; padding: 11px 14px; border-radius: 12px; border: 0; background: var(--card-sheet); color: var(--ink); font-family: "Cascadia Mono", Consolas, monospace; font-size: 22px; font-weight: 700; letter-spacing: 0.35em; text-align: center; }
        #pinSubmit { width: 100%; margin-top: 12px; padding: 11px 16px; border-radius: 12px; border: 0; background: var(--go-bg); color: var(--go-ink); font: inherit; font-size: 13px; font-weight: 700; cursor: pointer; }
        #pinErr { font-size: 11px; color: var(--bad); min-height: 16px; margin-top: 8px; }
        .pop-sec { margin-bottom: 11px; }
        .pop-sec:last-child { margin-bottom: 0; }
        .pop-k { font-size: 9px; font-weight: 700; letter-spacing: 0.13em; color: var(--faint); margin-bottom: 6px; display: -webkit-box; display: flex; -webkit-box-pack: justify; justify-content: space-between; }
        .pop-row { display: -webkit-box; display: flex; flex-wrap: wrap; margin: -3px; }
        .pop-btn { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-box-pack: center; justify-content: center; -webkit-flex: 1 1 auto; flex: 1 1 auto; margin: 3px; min-width: 58px; padding: 8px 9px; border-radius: 10px; border: 0; background: var(--chip-btn); color: var(--ink); font: inherit; font-size: 11px; font-weight: 600; cursor: pointer; text-align: center; white-space: nowrap; }
        .pop-btn .ico { width: 13px; height: 13px; margin-right: 5px; }
        .pop-btn.on { color: var(--on-rose); background: linear-gradient(135deg, var(--rose), var(--rose-strong)); box-shadow: 0 4px 12px rgba(184, 72, 108, 0.34); }
        .pop-btn.warn { color: var(--warn); }
        .pop-btn.danger { color: var(--bad); }
        #clipManualRow { display: none; margin-top: 6px; }
        #clipManualRow.open { display: -webkit-box; display: flex; }
        #clipInput { -webkit-flex: 1; flex: 1; min-width: 0; padding: 7px 10px; border-radius: 10px; border: 0; background: var(--card-sheet); color: var(--ink); font: inherit; font-size: 12px; }
        #clipSendManual { margin-left: 6px; padding: 7px 12px; border-radius: 10px; border: 0; background: var(--go-bg); color: var(--go-ink); font: inherit; font-size: 11.5px; font-weight: 600; cursor: pointer; }
        #kbBar { left: 50%; -webkit-transform: translateX(-50%) translateY(10px) scale(0.96); transform: translateX(-50%) translateY(10px) scale(0.96); bottom: 108px; width: 680px; max-width: calc(100vw - 24px); padding: 11px 12px; }
        #kbBar.open { -webkit-transform: translateX(-50%) translateY(0) scale(1); transform: translateX(-50%) translateY(0) scale(1); }
        #kbForm { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; }
        #kbInput { -webkit-flex: 1; flex: 1; min-width: 0; padding: 9px 12px; border-radius: 12px; border: 0; background: var(--card-sheet); color: var(--ink); font: inherit; font-size: 13px; }
        #kbSend { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; margin-left: 8px; padding: 9px 14px; border-radius: 12px; border: 0; background: var(--go-bg); color: var(--go-ink); font: inherit; font-size: 12px; font-weight: 600; cursor: pointer; }
        #kbSend .ico { width: 13px; height: 13px; margin-right: 5px; }
        #kbClose { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; margin-left: 6px; padding: 9px 11px; border-radius: 12px; border: 0; background: var(--chip-btn); color: var(--ink); font: inherit; font-size: 12px; font-weight: 600; cursor: pointer; }
        #kbClose .ico { width: 13px; height: 13px; margin-right: 4px; }
        #kbKeys { display: -webkit-box; display: flex; overflow-x: auto; margin-top: 8px; padding-bottom: 2px; }
        #kbKeys button { -webkit-flex: none; flex: none; margin-right: 6px; padding: 6px 10px; border-radius: 9px; border: 0; background: var(--chip-btn); color: var(--ink); font: inherit; font-size: 11px; font-weight: 600; cursor: pointer; }
        #padOverlay { left: 50%; -webkit-transform: translateX(-50%) translateY(10px) scale(0.96); transform: translateX(-50%) translateY(10px) scale(0.96); bottom: 108px; width: 520px; max-width: calc(100vw - 24px); padding: 12px; }
        #padOverlay.open { -webkit-transform: translateX(-50%) translateY(0) scale(1); transform: translateX(-50%) translateY(0) scale(1); }
        #padSurface { height: 220px; border-radius: 14px; background: var(--card-sheet); touch-action: none; display: -webkit-box; display: flex; -webkit-box-orient: vertical; flex-direction: column; -webkit-box-align: center; align-items: center; -webkit-box-pack: center; justify-content: center; text-align: center; padding: 16px; -webkit-user-select: none; user-select: none; }
        #padSurface .pt { font-size: 13px; font-weight: 600; color: var(--ink); }
        #padSurface .ps { font-size: 11px; color: var(--muted); margin-top: 5px; }
        #padBtns { display: -webkit-box; display: flex; margin-top: 8px; }
        #padBtns button { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-box-pack: center; justify-content: center; -webkit-flex: 1; flex: 1; padding: 10px 8px; border-radius: 11px; border: 0; background: var(--chip-btn); color: var(--ink); font: inherit; font-size: 12px; font-weight: 600; cursor: pointer; }
        #padBtns button .ico { width: 13px; height: 13px; margin-right: 5px; }
        #padBtns button + button { margin-left: 8px; }
        #padBtns #padClose { -webkit-flex: 0 0 84px; flex: 0 0 84px; }
        #dock { left: 50%; -webkit-transform: translateX(-50%); transform: translateX(-50%); width: 680px; max-width: calc(100vw - 28px); bottom: 16px; padding: 11px 16px 12px 16px; border-radius: 20px; -webkit-box-orient: vertical; flex-direction: column; -webkit-box-align: stretch; align-items: stretch; }
        #brand, #send, #dock { -webkit-transition: opacity 320ms ease, -webkit-transform 320ms cubic-bezier(0.22, 1, 0.36, 1); transition: opacity 320ms ease, transform 320ms cubic-bezier(0.22, 1, 0.36, 1); }
        html.zen #brand, html.zen #send { opacity: 0 !important; pointer-events: none !important; -webkit-transform: translateY(-16px); transform: translateY(-16px); }
        html.zen #dock { opacity: 0 !important; pointer-events: none !important; -webkit-transform: translateX(-50%) translateY(20px); transform: translateX(-50%) translateY(20px); }
        #zenExit { position: fixed; z-index: 8; top: 14px; right: 16px; display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; padding: 7px 12px; border-radius: 999px; border: 0; background: var(--chip); color: var(--ink); font: inherit; font-size: 11px; font-weight: 600; box-shadow: var(--chip-shadow); -webkit-backdrop-filter: blur(22px); backdrop-filter: blur(22px); cursor: pointer; opacity: 0; visibility: hidden; pointer-events: none; -webkit-transition: opacity 220ms ease, -webkit-transform 180ms cubic-bezier(0.34, 1.56, 0.64, 1), visibility 220ms; transition: opacity 220ms ease, transform 180ms cubic-bezier(0.34, 1.56, 0.64, 1), visibility 220ms; }
        #zenExit .ico { width: 13px; height: 13px; margin-right: 5px; }
        html.zen #zenExit { opacity: 0.28; visibility: visible; pointer-events: auto; }
        html.zen #zenExit:hover, html.zen #zenExit:active { opacity: 1; }
        #inkCanvas { position: fixed; top: 0; right: 0; bottom: 0; left: 0; z-index: 2; width: 100%; height: 100%; pointer-events: none; touch-action: none; }
        #inkCanvas.active { pointer-events: auto; cursor: crosshair; }
        #inkBar { position: fixed; z-index: 8; top: 14px; left: 50%; -webkit-transform: translateX(-50%) translateY(-16px) scale(0.95); transform: translateX(-50%) translateY(-16px) scale(0.95); display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; padding: 6px 10px; border-radius: 999px; background: var(--chip); box-shadow: var(--shadow-card); -webkit-backdrop-filter: blur(26px) saturate(160%); backdrop-filter: blur(26px) saturate(160%); opacity: 0; visibility: hidden; pointer-events: none; -webkit-transition: opacity 200ms ease, -webkit-transform 240ms cubic-bezier(0.22, 1, 0.36, 1), visibility 200ms; transition: opacity 200ms ease, transform 240ms cubic-bezier(0.22, 1, 0.36, 1), visibility 200ms; }
        #inkBar.open { opacity: 1; visibility: visible; pointer-events: auto; -webkit-transform: translateX(-50%) translateY(0) scale(1); transform: translateX(-50%) translateY(0) scale(1); }
        .ink-dot { width: 20px; height: 20px; border-radius: 50%; border: 2px solid transparent; padding: 0; margin: 0 3px; cursor: pointer; -webkit-transition: -webkit-transform 160ms cubic-bezier(0.34, 1.56, 0.64, 1), border-color 140ms ease; transition: transform 160ms cubic-bezier(0.34, 1.56, 0.64, 1), border-color 140ms ease; }
        .ink-dot.on { border-color: var(--ink); -webkit-transform: scale(1.18); transform: scale(1.18); }
        .ink-act { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; border: 0; background: var(--chip-btn); color: var(--ink); font: inherit; font-size: 11px; font-weight: 600; padding: 5px 9px; border-radius: 999px; margin-left: 6px; cursor: pointer; }
        .ink-act .ico { width: 12px; height: 12px; margin-right: 4px; }
        .ink-act.done { background: linear-gradient(135deg, var(--rose), var(--rose-strong)); color: var(--on-rose); }
        #cmdOverlay { position: fixed; top: 0; right: 0; bottom: 0; left: 0; z-index: 11; display: -webkit-box; display: flex; -webkit-box-align: start; align-items: flex-start; -webkit-box-pack: center; justify-content: center; padding: 72px 16px 20px 16px; background: rgba(6, 8, 14, 0.56); -webkit-backdrop-filter: blur(12px); backdrop-filter: blur(12px); opacity: 0; visibility: hidden; pointer-events: none; -webkit-transition: opacity 180ms ease, visibility 180ms; transition: opacity 180ms ease, visibility 180ms; }
        #cmdOverlay.open { opacity: 1; visibility: visible; pointer-events: auto; }
        .cmd-box { width: 460px; max-width: 100%; border-radius: 20px; background: var(--chip); box-shadow: var(--shadow-card); -webkit-backdrop-filter: blur(30px) saturate(160%); backdrop-filter: blur(30px) saturate(160%); overflow: hidden; -webkit-transform: translateY(-10px) scale(0.97); transform: translateY(-10px) scale(0.97); -webkit-transition: -webkit-transform 220ms cubic-bezier(0.22, 1, 0.36, 1); transition: transform 220ms cubic-bezier(0.22, 1, 0.36, 1); }
        #cmdOverlay.open .cmd-box { -webkit-transform: translateY(0) scale(1); transform: translateY(0) scale(1); }
        .cmd-head { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; padding: 12px 14px; border-bottom: 1px solid var(--track); }
        .cmd-head .ico { width: 16px; height: 16px; color: var(--rose-soft); margin-right: 10px; }
        #cmdInput { -webkit-flex: 1; flex: 1; min-width: 0; border: 0; background: transparent; color: var(--ink); font: inherit; font-size: 14px; font-weight: 500; }
        .cmd-kbd { font-family: "Cascadia Mono", Consolas, monospace; font-size: 10px; color: var(--faint); background: var(--chip-btn); padding: 3px 6px; border-radius: 6px; margin-left: 8px; }
        #cmdList { max-height: 290px; overflow-y: auto; padding: 6px; }
        .cmd-item { width: 100%; display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; border: 0; background: transparent; color: var(--ink); font: inherit; font-size: 12.5px; font-weight: 600; padding: 9px 11px; border-radius: 11px; cursor: pointer; text-align: left; }
        .cmd-item .ico { width: 14px; height: 14px; margin-right: 10px; color: var(--rose-soft); }
        .cmd-item .cmd-sub { margin-left: auto; font-size: 10px; color: var(--faint); font-weight: 500; padding-left: 8px; }
        .cmd-item:hover, .cmd-item.sel { background: var(--pill-live-bg); color: var(--ink); }
        #pcVolRow { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; margin-top: 7px; padding: 7px 9px; border-radius: 11px; background: var(--card-sheet); }
        #pcMuteBtn { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-box-pack: center; justify-content: center; width: 26px; height: 26px; border-radius: 8px; border: 0; background: var(--chip-btn); color: var(--ink); cursor: pointer; padding: 0; margin-right: 8px; -webkit-flex: none; flex: none; }
        #pcMuteBtn.muted { color: var(--bad); }
        #pcVolSlider { -webkit-flex: 1; flex: 1; -webkit-appearance: none; appearance: none; height: 5px; border-radius: 999px; background: linear-gradient(90deg, var(--rose) 70%, var(--track) 70%); cursor: pointer; }
        #pcVolSlider::-webkit-slider-thumb { -webkit-appearance: none; appearance: none; width: 14px; height: 14px; border-radius: 50%; background: var(--thumb); box-shadow: 0 2px 6px rgba(0, 0, 0, 0.32); border: 0; }
        #pcVolTxt { font-family: "Cascadia Mono", Consolas, monospace; font-size: 10.5px; color: var(--muted); min-width: 34px; text-align: right; margin-left: 8px; }
        .vibe-btn { min-width: 68px; }
        html.idle:not(.sound-only) #brand, html.idle:not(.sound-only) #send, html.idle:not(.sound-only) #dock { opacity: 0.16; }
        html.idle:not(.sound-only) #send, html.idle:not(.sound-only) #dock { pointer-events: none; }
        html.sound-only #screen { visibility: hidden; }
        #dock, #send { text-shadow: var(--chip-text-shadow); }
        button:focus, input:focus { outline: none; }
        #row1 { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; }
        #row1 > * + * { margin-left: 12px; }
        #pill { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; font-size: 9.5px; font-weight: 700; letter-spacing: 0.12em; color: var(--rose); background: var(--pill-live-bg); padding: 4px 9px; border-radius: 999px; -webkit-flex: none; flex: none; }
        #dot { width: 6px; height: 6px; border-radius: 50%; background: var(--rose); box-shadow: 0 0 8px var(--rose-glow); margin-right: 6px; }
        #viz { -webkit-flex: 1; flex: 1; height: 24px; width: 100%; display: block; opacity: 0.96; }
        #vu { font-family: "Cascadia Mono", Consolas, monospace; font-size: 10px; color: var(--faint); font-variant-numeric: tabular-nums; -webkit-flex: none; flex: none; min-width: 46px; text-align: right; }
        #row2 { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; font-size: 11.5px; color: var(--muted); margin-top: 9px; }
        #row2 > * + * { margin-left: 10px; }
        .icon-btn { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-box-pack: center; justify-content: center; width: 28px; height: 28px; border-radius: 9px; border: 0; background: var(--chip-btn); color: var(--ink); padding: 0; cursor: pointer; -webkit-flex: none; flex: none; }
        #vol { -webkit-flex: 1; flex: 1; -webkit-appearance: none; appearance: none; height: 5px; border-radius: 999px; background: linear-gradient(90deg, var(--rose) 100%, var(--track) 100%); cursor: pointer; }
        #vol::-webkit-slider-thumb { -webkit-appearance: none; appearance: none; width: 15px; height: 15px; border-radius: 50%; background: var(--thumb); box-shadow: 0 2px 7px rgba(0, 0, 0, 0.34); border: 0; }
        #vol::-moz-range-thumb { width: 15px; height: 15px; border-radius: 50%; background: var(--thumb); box-shadow: 0 2px 7px rgba(0, 0, 0, 0.34); border: 0; }
        #voltxt { font-family: "Cascadia Mono", Consolas, monospace; font-size: 10.5px; color: var(--muted); min-width: 34px; text-align: right; font-variant-numeric: tabular-nums; }
        #mode { font-size: 10px; font-weight: 600; color: var(--muted); background: var(--chip-btn); padding: 3px 9px; border-radius: 999px; white-space: nowrap; }
        #wait, #quiet { position: fixed; top: 0; right: 0; bottom: 0; left: 0; z-index: 2; display: -webkit-box; display: flex; -webkit-box-orient: vertical; flex-direction: column; -webkit-box-pack: center; justify-content: center; -webkit-box-align: center; align-items: center; text-align: center; padding: 76px 20px 108px 20px; background: radial-gradient(circle at 14% 8%, var(--rose-bg), transparent 44%), radial-gradient(circle at 92% 94%, var(--mint-bg), transparent 42%), radial-gradient(circle at 90% 18%, var(--violet-bg), transparent 36%), radial-gradient(circle at 50% 42%, var(--rose-bg), transparent 60%), var(--bg); color: var(--muted); pointer-events: none; }
        #wait.hide { display: none; }
        .w-card, .q-card { width: 496px; max-width: calc(100vw - 32px); border-radius: 24px; padding: 28px 28px 22px 28px; background: var(--card); box-shadow: var(--shadow-card); -webkit-backdrop-filter: blur(28px) saturate(150%); backdrop-filter: blur(28px) saturate(150%); display: -webkit-box; display: flex; -webkit-box-orient: vertical; flex-direction: column; -webkit-box-align: center; align-items: center; }
        .w-card { width: 390px; padding: 32px 28px 28px 28px; }
        #wait .mark { width: 64px; height: 64px; opacity: 0.94; }
        #wait .title { font-size: 20px; font-weight: 600; letter-spacing: -0.02em; color: var(--ink); margin-top: 16px; }
        #wait .note { font-size: 12.5px; max-width: 310px; line-height: 1.55; margin-top: 8px; color: var(--muted); }
        .w-bar { width: 120px; height: 4px; border-radius: 999px; background: var(--track); margin-top: 20px; overflow: hidden; }
        .w-bar i { display: block; width: 48%; height: 100%; border-radius: 999px; background: linear-gradient(90deg, var(--rose), var(--rose-soft)); -webkit-animation: sweep 1.5s ease-in-out infinite alternate; animation: sweep 1.5s ease-in-out infinite alternate; }
        @-webkit-keyframes sweep { from { -webkit-transform: translateX(-15%); transform: translateX(-15%); } to { -webkit-transform: translateX(120%); transform: translateX(120%); } }
        @keyframes sweep { from { transform: translateX(-15%); } to { transform: translateX(120%); } }
        #quiet { display: none; pointer-events: auto; }
        #quiet.on { display: -webkit-box; display: flex; }
        .q-pill { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; padding: 5px 11px; border-radius: 999px; background: var(--pill-live-bg); font-size: 9.5px; font-weight: 700; letter-spacing: 0.14em; color: var(--rose-soft); }
        .q-pill .q-dot { width: 6px; height: 6px; border-radius: 50%; background: var(--good); margin-right: 7px; }
        #quiet .eq { display: -webkit-box; display: flex; -webkit-box-align: end; align-items: flex-end; -webkit-box-pack: center; justify-content: center; height: 58px; margin: 20px 0 16px 0; }
        #quiet .eq i { display: block; width: 7px; height: 22px; border-radius: 999px; margin: 0 3.5px; background: linear-gradient(180deg, var(--rose-soft), var(--rose), var(--rose-strong)); box-shadow: 0 4px 14px var(--rose-glow); -webkit-transition: height 90ms ease-out; transition: height 90ms ease-out; }
        #quiet .title { font-size: 24px; font-weight: 600; letter-spacing: -0.02em; color: var(--ink); margin: 0; }
        #quiet .note { font-size: 12.5px; max-width: 380px; line-height: 1.55; margin-top: 8px; color: var(--muted); }
        .q-actions { display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; -webkit-box-pack: center; justify-content: center; margin-top: 20px; }
        .q-actions > * + * { margin-left: 10px; }
        #quiet .resume { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-appearance: none; appearance: none; font: inherit; font-size: 12px; font-weight: 600; color: var(--on-rose); background: linear-gradient(135deg, var(--rose), var(--rose-strong), var(--rose-deep)); box-shadow: 0 8px 22px rgba(184, 72, 108, 0.34); border: 0; border-radius: 12px; padding: 10px 16px; cursor: pointer; }
        #quiet .resume .ico { margin-right: 7px; }
        #quiet .q-sec { display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-appearance: none; appearance: none; font: inherit; font-size: 12px; font-weight: 600; color: var(--ink); background: var(--chip-btn); border: 0; border-radius: 12px; padding: 10px 14px; cursor: pointer; }
        #quiet .q-sec .ico { margin-right: 6px; }
        .q-facts { width: 100%; display: -webkit-box; display: flex; -webkit-box-align: center; align-items: center; margin-top: 22px; padding: 11px 16px; border-radius: 16px; background: var(--card-sheet); text-align: left; }
        .q-fact { -webkit-flex: 1; flex: 1; min-width: 0; }
        .q-fact + .q-fact { margin-left: 12px; }
        .q-fact .k { font-size: 9px; font-weight: 700; letter-spacing: 0.12em; color: var(--faint); }
        .q-fact .v { font-size: 12.5px; font-weight: 600; color: var(--ink); margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; font-variant-numeric: tabular-nums; }
        #go { position: fixed; z-index: 5; left: 50%; bottom: 112px; -webkit-transform: translateX(-50%); transform: translateX(-50%); display: -webkit-inline-box; display: inline-flex; -webkit-box-align: center; align-items: center; -webkit-appearance: none; appearance: none; font: inherit; font-size: 13px; font-weight: 600; padding: 11px 20px; color: var(--go-ink); background: var(--go-bg); box-shadow: 0 10px 28px rgba(184, 72, 108, 0.38); border: 0; border-radius: 12px; cursor: pointer; }
        #go .ico { margin-right: 8px; }
        #go[hidden] { display: none; }
        .quiet { opacity: 0.55; }
        @media (prefers-reduced-motion: reduce) {
          .w-bar i, .deck-pane.on { -webkit-animation: none; animation: none; }
          #quiet .eq i, #brand, #send, #dock, #screen, .panel-pop, #toast, #laserDot, .sys-bar i, #send button, .pop-btn, .icon-btn, .deck-tab, .win-act, #zenExit, #inkBar, #cmdOverlay, .cmd-box { -webkit-transition: none; transition: none; }
        }
        @media (max-width: 580px) {
          #brand { top: 10px; left: 10px; padding: 7px 10px; }
          #brand .mark { width: 24px; height: 24px; }
          #send { top: 10px; right: 10px; padding: 6px 8px; max-width: calc(100vw - 120px); overflow-x: auto; }
          #send .cap { display: none; }
          #send button span { display: none; }
          #send button .ico { margin-right: 0; }
          #dock { width: calc(100vw - 20px); bottom: 10px; padding: 9px 12px 10px 12px; }
          .q-card { padding: 22px 18px 18px 18px; }
          #quiet .title { font-size: 20px; }
          #go { bottom: 104px; }
        }
        </style>
        </head>
        <body>
        <div id="stage" title="Double tap for fullscreen" ondblclick="if(window.__tetherTouchOn)return;if(!document.fullscreenElement){document.documentElement.requestFullscreen().catch(function(){});}else{document.exitFullscreen().catch(function(){});}">
        <div id="wait">
        <div class="w-card">
        <span class="mark" aria-hidden="true"></span>
        <div class="title">Waiting for the PC</div>
        <div class="note">Keep Tether open on the computer. Picture and sound start here automatically.</div>
        <div class="w-bar" aria-hidden="true"><i></i></div>
        </div>
        </div>
        <div id="quiet">
        <div class="q-card">
        <div class="q-pill"><span id="qDot" class="q-dot"></span><span id="qCap">SOUND ONLY</span></div>
        <div id="quietEq" class="eq" aria-hidden="true"><i></i><i></i><i></i><i></i><i></i><i></i><i></i><i></i><i></i></div>
        <div id="quietTitle" class="title">The PC sound is live</div>
        <div id="quietNote" class="note">Screen is turned off at the PC. Turn Screen back on and the picture returns here automatically.</div>
        <div class="q-actions">
        <button id="resumeScreen" class="resume" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M2 12s3.5-6 10-6 10 6 10 6-3.5 6-10 6-10-6-10-6z"/><circle cx="12" cy="12" r="3"/></svg><span>Turn PC screen on</span></button>
        <button id="muteQuietBtn" class="q-sec" type="button"><svg class="ico" viewBox="0 0 24 24"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.5 8.5a5 5 0 0 1 0 7"/><path d="M19 5a10 10 0 0 1 0 14"/></svg><span id="muteQuietLabel">Mute</span></button>
        </div>
        <div class="q-facts">
        <div class="q-fact"><div class="k">PC</div><div id="qHost" class="v">Local PC</div></div>
        <div class="q-fact"><div class="k">AUDIO</div><div id="qAudio" class="v">48 kHz</div></div>
        <div class="q-fact"><div class="k">DATA</div><div id="qData" class="v">0 KB/s</div></div>
        </div>
        </div>
        </div>
        """;

    /// <summary>The overlays, the reverse controls and the script.</summary>
    private const string PageEnd =
        """
        <div id="brand" class="chip">
        <button id="homeBtn" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M15 18l-6-6 6-6"/></svg><span>Home</span></button>
        <span class="mark" aria-hidden="true"></span>
        <div class="lines"><div class="name">Tether</div><div class="state-row"><span id="stateDot"></span><div id="state" class="state">Connecting to PC</div><span id="netStat"></span></div></div>
        </div>
        <div id="send" class="chip">
        <button id="touchBtn" type="button" aria-pressed="true" title="Touch screen to control PC mouse"><svg class="ico" viewBox="0 0 24 24"><path d="M4 4l7 16 2.6-6.2L20 11 4 4z"/></svg><span>Touch</span></button>
        <button id="kbBtn" type="button" aria-pressed="false" title="Type Arabic or English to PC"><svg class="ico" viewBox="0 0 24 24"><rect x="2" y="5" width="20" height="14" rx="2"/><line x1="6" y1="9" x2="6" y2="9.01"/><line x1="10" y1="9" x2="10" y2="9.01"/><line x1="14" y1="9" x2="14" y2="9.01"/><line x1="18" y1="9" x2="18" y2="9.01"/><line x1="7" y1="15" x2="17" y2="15"/></svg><span>KB</span></button>
        <button id="padBtn" type="button" aria-pressed="false" title="Wireless touchpad"><svg class="ico" viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="16" rx="2"/><line x1="3" y1="15" x2="21" y2="15"/><line x1="12" y1="15" x2="12" y2="20"/></svg><span>Pad</span></button>
        <button id="remoteBtn" type="button" aria-pressed="false" title="Media remote, clipboard, quality and PC actions"><svg class="ico" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><polygon points="10 8 16 12 10 16 10 8"/></svg><span>Remote</span></button>
        <span id="sendSep" class="sep"></span>
        <span id="sendCap" class="cap">TABLET TO PC</span>
        <button id="sendScreen" type="button" aria-pressed="false"><svg class="ico" viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="12" rx="2"/><line x1="8" y1="20" x2="16" y2="20"/><line x1="12" y1="16" x2="12" y2="20"/></svg><span>Screen</span></button>
        <button id="sendMic" type="button" aria-pressed="false"><svg class="ico" viewBox="0 0 24 24"><rect x="9" y="2" width="6" height="11" rx="3"/><path d="M5 10a7 7 0 0 0 14 0"/><line x1="12" y1="17" x2="12" y2="22"/></svg><span>Mic</span></button>
        <button id="cmdBtn" type="button" title="Command Palette (Ctrl+K)" aria-label="Open Command Palette"><svg class="ico" viewBox="0 0 24 24"><circle cx="11" cy="11" r="7"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg></button>
        <button id="zenBtn" type="button" aria-pressed="false" title="Zen Mode (3-finger tap)" aria-label="Toggle Zen Mode"><svg class="ico" viewBox="0 0 24 24"><path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94"/><path d="M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19"/><line x1="1" y1="1" x2="23" y2="23"/></svg></button>
        <button id="sfxBtn" type="button" aria-pressed="true" title="Toggle UI sound effects" aria-label="Toggle UI sound effects"><svg id="sfxIco" class="ico" viewBox="0 0 24 24"><path d="M12 3l1.9 5.1L19 10l-5.1 1.9L12 17l-1.9-5.1L5 10l5.1-1.9z"/><path d="M19 16l.8 2.2L22 19l-2.2.8L19 22l-.8-2.2L16 19l2.2-.8z"/></svg></button>
        <button id="themeBtn" type="button" title="Toggle light or dark theme" aria-label="Toggle theme"><svg id="themeIco" class="ico" viewBox="0 0 24 24"><path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z"/></svg></button>
        </div>
        <canvas id="inkCanvas" aria-hidden="true"></canvas>
        <div id="inkBar" role="toolbar" aria-label="Screen draw tools">
        <button class="ink-dot on" type="button" data-ink="#FF4D7D" style="background:#FF4D7D;" aria-label="Rose ink"></button>
        <button class="ink-dot" type="button" data-ink="#5FE0BE" style="background:#5FE0BE;" aria-label="Mint ink"></button>
        <button class="ink-dot" type="button" data-ink="#F5C86B" style="background:#F5C86B;" aria-label="Gold ink"></button>
        <button class="ink-dot" type="button" data-ink="#FFFFFF" style="background:#FFFFFF;" aria-label="White ink"></button>
        <button id="inkUndo" class="ink-act" type="button"><svg class="ico" viewBox="0 0 24 24"><polyline points="9 14 4 9 9 4"/><path d="M20 20v-7a4 4 0 0 0-4-4H4"/></svg>Undo</button>
        <button id="inkClear" class="ink-act" type="button"><svg class="ico" viewBox="0 0 24 24"><polyline points="3 6 5 6 21 6"/><path d="M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6"/></svg>Clear</button>
        <button id="inkDone" class="ink-act done" type="button"><svg class="ico" viewBox="0 0 24 24"><polyline points="20 6 9 17 4 12"/></svg>Done</button>
        </div>
        <button id="zenExit" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/><circle cx="12" cy="12" r="3"/></svg>Exit Zen</button>
        <div id="cmdOverlay" role="dialog" aria-modal="true" aria-label="Quick Command Palette">
        <div class="cmd-box">
        <div class="cmd-head"><svg class="ico" viewBox="0 0 24 24"><circle cx="11" cy="11" r="7"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg><input id="cmdInput" type="text" placeholder="Search apps, vibes, actions, or paste a web link..." autocomplete="off" autocorrect="off" autocapitalize="off"><span class="cmd-kbd">ESC</span></div>
        <div id="cmdList"></div>
        </div>
        </div>
        <div id="camFlash" aria-hidden="true"></div>
        <div id="laserDot" aria-hidden="true"></div>
        <div id="tapRing" aria-hidden="true"></div>
        <div id="toast" role="status" aria-live="polite"></div>
        <div id="remotePop" class="panel-pop">
        <div id="deckTabs" class="deck-tabs" role="tablist">
        <button class="deck-tab on" type="button" role="tab" data-tab="deck"><svg class="ico" viewBox="0 0 24 24"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/></svg><span>Deck</span></button>
        <button class="deck-tab" type="button" role="tab" data-tab="apps"><svg class="ico" viewBox="0 0 24 24"><rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/></svg><span>Apps</span></button>
        <button class="deck-tab" type="button" role="tab" data-tab="stream"><svg class="ico" viewBox="0 0 24 24"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.6 1.6 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.6 1.6 0 0 0-1.8-.3 1.6 1.6 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.6 1.6 0 0 0-1-1.5 1.6 1.6 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.6 1.6 0 0 0 .3-1.8 1.6 1.6 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.6 1.6 0 0 0 1.5-1 1.6 1.6 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.6 1.6 0 0 0 1.8.3h.1a1.6 1.6 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.6 1.6 0 0 0 1 1.5 1.6 1.6 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.6 1.6 0 0 0-.3 1.8v.1a1.6 1.6 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.6 1.6 0 0 0-1.5 1z"/></svg><span>Stream</span></button>
        <button class="deck-tab" type="button" role="tab" data-tab="drop"><svg class="ico" viewBox="0 0 24 24"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="17 8 12 3 7 8"/><line x1="12" y1="3" x2="12" y2="15"/></svg><span>Drop</span></button>
        </div>
        <div id="pane-deck" class="deck-pane on">
        <div class="pop-sec"><div class="pop-k"><span>VIBE MODES</span><span id="vibeBadge">Custom</span></div>
        <div class="pop-row"><button class="pop-btn vibe-btn" type="button" data-vibe="gaming"><svg class="ico" viewBox="0 0 24 24"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/></svg>Gaming</button><button class="pop-btn vibe-btn" type="button" data-vibe="cinema"><svg class="ico" viewBox="0 0 24 24"><rect x="2" y="4" width="20" height="16" rx="2"/><polygon points="10 9 15 12 10 15 10 9"/></svg>Cinema</button><button class="pop-btn vibe-btn" type="button" data-vibe="study"><svg class="ico" viewBox="0 0 24 24"><path d="M2 3h6a4 4 0 0 1 4 4v14a3 3 0 0 0-3-3H2z"/><path d="M22 3h-6a4 4 0 0 0-4 4v14a3 3 0 0 1 3-3h7z"/></svg>Study</button><button class="pop-btn vibe-btn" type="button" data-vibe="present"><svg class="ico" viewBox="0 0 24 24"><circle cx="12" cy="12" r="4"/><line x1="12" y1="2" x2="12" y2="5"/><line x1="12" y1="19" x2="12" y2="22"/><line x1="2" y1="12" x2="5" y2="12"/><line x1="19" y1="12" x2="22" y2="12"/></svg>Present</button></div></div>
        <div class="pop-sec"><div class="pop-k"><span>MEDIA &amp; PC VOLUME</span></div>
        <div class="pop-row"><button class="pop-btn" type="button" data-sc="media_prev"><svg class="ico" viewBox="0 0 24 24"><polygon points="19 20 9 12 19 4 19 20"/><line x1="5" y1="19" x2="5" y2="5"/></svg>Prev</button><button class="pop-btn" type="button" data-sc="media_play"><svg class="ico" viewBox="0 0 24 24"><polygon points="6 4 20 12 6 20 6 4"/></svg>Play</button><button class="pop-btn" type="button" data-sc="media_next"><svg class="ico" viewBox="0 0 24 24"><polygon points="5 4 15 12 5 20 5 4"/><line x1="19" y1="5" x2="19" y2="19"/></svg>Next</button></div>
        <div id="pcVolRow"><button id="pcMuteBtn" type="button" title="Mute PC speakers" aria-label="Mute PC speakers"><svg class="ico" viewBox="0 0 24 24"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.5 8.5a5 5 0 0 1 0 7"/></svg></button><input id="pcVolSlider" type="range" min="0" max="100" value="70" aria-label="PC master volume"><span id="pcVolTxt">--%</span></div></div>
        <div class="pop-sec"><div class="pop-k"><span>QUICK MACROS</span></div>
        <div class="pop-row"><button class="pop-btn" type="button" data-sc="alt_tab"><svg class="ico" viewBox="0 0 24 24"><rect x="3" y="5" width="12" height="10" rx="2"/><path d="M9 19h10a2 2 0 0 0 2-2V9"/></svg>Alt+Tab</button><button class="pop-btn" type="button" data-sc="win_d"><svg class="ico" viewBox="0 0 24 24"><rect x="2" y="4" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/></svg>Desktop</button><button class="pop-btn" type="button" data-sc="task_mgr"><svg class="ico" viewBox="0 0 24 24"><polyline points="22 12 18 12 15 21 9 3 6 12 2 12"/></svg>Tasks</button></div>
        <div class="pop-row" style="margin-top:4px;"><button class="pop-btn" type="button" data-sc="desk_left"><svg class="ico" viewBox="0 0 24 24"><polyline points="15 18 9 12 15 6"/></svg>Desk</button><button class="pop-btn" type="button" data-sc="desk_right"><svg class="ico" viewBox="0 0 24 24"><polyline points="9 18 15 12 9 6"/></svg>Desk</button><button class="pop-btn" type="button" data-sc="snip_tool"><svg class="ico" viewBox="0 0 24 24"><circle cx="6" cy="6" r="3"/><circle cx="6" cy="18" r="3"/><line x1="20" y1="4" x2="8.1" y2="15.9"/><line x1="14.5" y1="14.5" x2="20" y2="20"/></svg>Snip</button><button class="pop-btn" type="button" data-sc="f11"><svg class="ico" viewBox="0 0 24 24"><polyline points="15 3 21 3 21 9"/><polyline points="9 21 3 21 3 15"/></svg>F11</button></div>
        <div class="pop-row" style="margin-top:4px;"><button class="pop-btn" type="button" data-sc="browser_back"><svg class="ico" viewBox="0 0 24 24"><line x1="19" y1="12" x2="5" y2="12"/><polyline points="12 19 5 12 12 5"/></svg>Back</button><button class="pop-btn" type="button" data-sc="browser_refresh"><svg class="ico" viewBox="0 0 24 24"><polyline points="23 4 23 10 17 10"/><path d="M20.5 15a9 9 0 1 1-2.1-9.4L23 10"/></svg>Reload</button><button class="pop-btn" type="button" data-sc="browser_fwd"><svg class="ico" viewBox="0 0 24 24"><line x1="5" y1="12" x2="19" y2="12"/><polyline points="12 5 19 12 12 19"/></svg>Fwd</button></div>
        <div class="pop-row" style="margin-top:4px;"><button class="pop-btn" type="button" data-sc="new_tab"><svg class="ico" viewBox="0 0 24 24"><line x1="12" y1="5" x2="12" y2="19"/><line x1="5" y1="12" x2="19" y2="12"/></svg>New Tab</button><button class="pop-btn" type="button" data-sc="close_tab"><svg class="ico" viewBox="0 0 24 24"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>Close Tab</button><button class="pop-btn" type="button" data-sc="zoom_out"><svg class="ico" viewBox="0 0 24 24"><circle cx="11" cy="11" r="7"/><line x1="8" y1="11" x2="14" y2="11"/></svg>-</button><button class="pop-btn" type="button" data-sc="zoom_in"><svg class="ico" viewBox="0 0 24 24"><circle cx="11" cy="11" r="7"/><line x1="11" y1="8" x2="11" y2="14"/><line x1="8" y1="11" x2="14" y2="11"/></svg>+</button></div></div>
        <div class="pop-sec"><div class="pop-k"><span>OPEN LINK ON PC</span></div>
        <div id="urlRow"><input id="urlInput" type="url" placeholder="Paste web link to open on PC..."><button id="urlSendBtn" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"/><polyline points="15 3 21 3 21 9"/><line x1="10" y1="14" x2="21" y2="3"/></svg>Open</button></div></div>
        </div>
        <div id="pane-apps" class="deck-pane">
        <div class="pop-sec"><div class="pop-k"><span>PC LIVE HEALTH</span><span id="sysPwrVal">AC Power</span></div>
        <div class="sys-grid">
        <div class="sys-card"><div class="sys-head"><span>CPU</span><span id="sysCpuVal" class="sys-val">0%</span></div><div class="sys-bar"><i id="sysCpuBar"></i></div></div>
        <div class="sys-card"><div class="sys-head"><span>RAM</span><span id="sysRamVal" class="sys-val">0%</span></div><div class="sys-bar mint"><i id="sysRamBar"></i></div></div>
        </div></div>
        <div class="pop-sec"><div class="pop-k"><span>OPEN PC WINDOWS</span><button id="winRefreshBtn" class="win-act pri" type="button" style="margin:0;padding:2px 7px;"><svg class="ico" viewBox="0 0 24 24"><polyline points="23 4 23 10 17 10"/><path d="M20.5 15a9 9 0 1 1-2.1-9.4L23 10"/></svg>Refresh</button></div>
        <div id="winList"><div class="f-row" style="color:var(--faint);">Loading windows...</div></div></div>
        </div>
        <div id="pane-stream" class="deck-pane">
        <div class="pop-sec"><div class="pop-k"><span>CAPTURE SOURCE</span></div>
        <select id="srcSelect" aria-label="Capture screen or app window"><option value="monitor:0">Primary screen</option></select></div>
        <div class="pop-sec"><div class="pop-k"><span>LIVE QUALITY</span><span id="qActiveBadge">720p</span></div>
        <div class="pop-row"><button class="pop-btn" type="button" data-q="sharp"><svg class="ico" viewBox="0 0 24 24"><polygon points="12 2 15 8.5 22 9.3 17 14 18.2 21 12 17.8 5.8 21 7 14 2 9.3 9 8.5 12 2"/></svg>1080p</button><button class="pop-btn on" type="button" data-q="balanced"><svg class="ico" viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="14" rx="2"/></svg>720p</button><button class="pop-btn" type="button" data-q="smooth"><svg class="ico" viewBox="0 0 24 24"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/></svg>60fps</button><button class="pop-btn" type="button" data-q="low"><svg class="ico" viewBox="0 0 24 24"><path d="M5 12.5a10 10 0 0 1 14 0"/><path d="M8.5 16a5 5 0 0 1 7 0"/><line x1="12" y1="20" x2="12.01" y2="20"/></svg>Low</button></div>
        <div class="pop-row" style="margin-top:4px;"><button id="adaptBtn" class="pop-btn on" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M12 20V10"/><path d="M18 20V4"/><path d="M6 20v-4"/></svg><span class="lbl">Auto Wi-Fi: ON</span></button></div></div>
        <div class="pop-sec"><div class="pop-k"><span>TOUCH MODE</span><span id="tmBadge">Click</span></div>
        <div class="pop-row"><button class="pop-btn on" type="button" data-tm="click"><svg class="ico" viewBox="0 0 24 24"><path d="M4 4l7 16 2.6-6.2L20 11 4 4z"/></svg>Click</button><button class="pop-btn" type="button" data-tm="scroll"><svg class="ico" viewBox="0 0 24 24"><polyline points="7 8 12 3 17 8"/><polyline points="7 16 12 21 17 16"/><line x1="12" y1="3" x2="12" y2="21"/></svg>Scroll</button><button class="pop-btn" type="button" data-tm="laser"><svg class="ico" viewBox="0 0 24 24"><circle cx="12" cy="12" r="4"/><line x1="12" y1="2" x2="12" y2="5"/><line x1="12" y1="19" x2="12" y2="22"/><line x1="2" y1="12" x2="5" y2="12"/><line x1="19" y1="12" x2="22" y2="12"/></svg>Laser</button><button class="pop-btn" type="button" data-tm="draw"><svg class="ico" viewBox="0 0 24 24"><path d="M12 20h9"/><path d="M16.5 3.5a2.12 2.12 0 0 1 3 3L7 19l-4 1 1-4L16.5 3.5z"/></svg>Draw</button></div></div>
        <div class="pop-sec"><div class="pop-k"><span>SCREEN ZOOM</span><span id="zoomBadge">1x</span></div>
        <div class="pop-row"><button class="pop-btn on" type="button" data-z="1"><svg class="ico" viewBox="0 0 24 24"><circle cx="11" cy="11" r="7"/><line x1="21" y1="21" x2="16.6" y2="16.6"/></svg>1x</button><button class="pop-btn" type="button" data-z="1.5">1.5x</button><button class="pop-btn" type="button" data-z="2">2x</button><button class="pop-btn" type="button" data-z="2.5">2.5x</button></div></div>
        <div class="pop-sec"><div class="pop-k"><span>TRACKPAD SPEED</span><span id="padSensVal">1.5x</span></div>
        <div class="sens-row"><input id="padSens" type="range" min="8" max="25" value="15" aria-label="Trackpad speed"></div></div>
        </div>
        <div id="pane-drop" class="deck-pane">
        <div class="pop-sec"><div class="pop-k"><span>CAPTURE &amp; FILES</span><span id="fileBadge">0</span></div>
        <div class="pop-row"><button id="shotBtn" class="pop-btn" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z"/><circle cx="12" cy="13" r="4"/></svg>Shot</button><button id="fileSendBtn" class="pop-btn" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="17 8 12 3 7 8"/><line x1="12" y1="3" x2="12" y2="15"/></svg>Send</button><button id="filesToggleBtn" class="pop-btn" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/></svg>Files</button></div>
        <input id="filePick" type="file" style="display:none"><div id="fileList"></div></div>
        <div class="pop-sec"><div class="pop-k"><span>CLIPBOARD SYNC</span></div>
        <div class="pop-row"><button id="clipPullBtn" class="pop-btn" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><rect x="8" y="2" width="8" height="4" rx="1"/></svg>Copy PC</button><button id="clipPushBtn" class="pop-btn" type="button"><svg class="ico" viewBox="0 0 24 24"><line x1="22" y1="2" x2="11" y2="13"/><polygon points="22 2 15 22 11 13 2 9 22 2"/></svg>Send PC</button></div>
        <div id="clipManualRow"><input id="clipInput" type="text" placeholder="Paste text to send to PC"><button id="clipSendManual" type="button">Send</button></div></div>
        <div class="pop-sec"><div class="pop-k"><span>PC POWER</span></div>
        <div class="pop-row"><button class="pop-btn warn" type="button" data-sc="monitor_off"><svg class="ico" viewBox="0 0 24 24"><path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z"/></svg>Screen Off</button><button id="lockPcBtn" class="pop-btn danger" type="button"><svg class="ico" viewBox="0 0 24 24"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg><span class="lbl">Lock PC</span></button><button id="sleepPcBtn" class="pop-btn danger" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M18.4 6.6a9 9 0 1 1-12.8 0"/><line x1="12" y1="2" x2="12" y2="12"/></svg><span class="lbl">Sleep</span></button></div></div>
        </div>
        </div>
        <div id="pinOverlay" role="dialog" aria-modal="true" aria-label="Pairing PIN">
        <div class="pin-card"><div class="pt">Pairing PIN Required</div><div class="ps">Enter the PIN (4-6 digits) shown on Tether Desktop (Tablet tab).</div>
        <input id="pinInput" type="tel" inputmode="numeric" maxlength="6" placeholder="------" autocomplete="one-time-code">
        <button id="pinSubmit" type="button"><svg class="ico" viewBox="0 0 24 24" style="margin-right:6px;"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 9.9-1"/></svg>Unlock PC</button><div id="pinErr"></div></div>
        </div>
        <div id="kbBar" class="panel-pop">
        <div id="kbForm"><input id="kbInput" type="text" placeholder="Type Arabic or English text to PC..." autocomplete="off" autocorrect="off" autocapitalize="off"><button id="kbSend" type="button"><svg class="ico" viewBox="0 0 24 24"><line x1="22" y1="2" x2="11" y2="13"/><polygon points="22 2 15 22 11 13 2 9 22 2"/></svg>Send</button><button id="kbClose" type="button"><svg class="ico" viewBox="0 0 24 24"><polyline points="20 6 9 17 4 12"/></svg>Done</button></div>
        <div id="kbKeys"><button type="button" data-k="enter">Enter</button><button type="button" data-k="backspace">Bksp</button><button type="button" data-k="esc">Esc</button><button type="button" data-k="tab">Tab</button><button type="button" data-sc="alt_tab">Alt+Tab</button><button type="button" data-sc="win_d">Win+D</button><button type="button" data-sc="ctrl_c">Ctrl+C</button><button type="button" data-sc="ctrl_v">Ctrl+V</button><button type="button" data-sc="ctrl_x">Ctrl+X</button><button type="button" data-sc="ctrl_z">Ctrl+Z</button><button type="button" data-sc="ctrl_y">Ctrl+Y</button><button type="button" data-sc="ctrl_s">Ctrl+S</button><button type="button" data-sc="ctrl_f">Ctrl+F</button><button type="button" data-sc="emoji_picker">Emoji</button><button type="button" data-k="left">&larr;</button><button type="button" data-k="up">&uarr;</button><button type="button" data-k="down">&darr;</button><button type="button" data-k="right">&rarr;</button></div>
        </div>
        <div id="padOverlay" class="panel-pop">
        <div id="padSurface"><div class="pt">Wireless Touchpad</div><div class="ps">1 finger move &middot; Tap click &middot; 2 fingers scroll &middot; 2-finger tap right-click</div></div>
        <div id="padBtns"><button id="padLeft" type="button"><svg class="ico" viewBox="0 0 24 24"><path d="M4 4l7 16 2.6-6.2L20 11 4 4z"/></svg>Left Click</button><button id="padRight" type="button"><svg class="ico" viewBox="0 0 24 24"><rect x="6" y="3" width="12" height="18" rx="6"/><line x1="12" y1="3" x2="12" y2="10"/></svg>Right Click</button><button id="padClose" type="button"><svg class="ico" viewBox="0 0 24 24"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>Close</button></div>
        </div>
        <div id="dock" class="chip">
        <div id="row1"><div id="pill"><span id="dot"></span><span id="pillText">LIVE</span></div><canvas id="viz" width="520" height="24"></canvas><span id="vu">-inf dB</span></div>
        <div id="row2"><button id="muteBtn" class="icon-btn" type="button" title="Mute or unmute" aria-label="Mute"><svg class="ico" viewBox="0 0 24 24"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.5 8.5a5 5 0 0 1 0 7"/></svg></button><input id="vol" type="range" min="0" max="100" value="100" aria-label="Volume"><span id="voltxt">100%</span><span id="mode">Live</span><button id="fsBtn" class="icon-btn" type="button" title="Toggle full screen" aria-label="Full screen"><svg class="ico" viewBox="0 0 24 24"><polyline points="15 3 21 3 21 9"/><polyline points="9 21 3 21 3 15"/><line x1="21" y1="3" x2="14" y2="10"/><line x1="3" y1="21" x2="10" y2="14"/></svg></button></div>
        </div>
        <button id="go" type="button" hidden><svg class="ico" viewBox="0 0 24 24"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.5 8.5a5 5 0 0 1 0 7"/></svg><span>Click to start the sound</span></button>
        </div>
        <script>
        (function () {
          'use strict';

          var stateEl = document.getElementById('state');
          var stateDotEl = document.getElementById('stateDot');
          var waitEl = document.getElementById('wait');
          var quietEl = document.getElementById('quiet');
          var quietEqEl = document.getElementById('quietEq');
          var quietBars = quietEqEl ? quietEqEl.getElementsByTagName('i') : [];
          var quietCapEl = document.getElementById('qCap');
          var quietDotEl = document.getElementById('qDot');
          var quietTitleEl = document.getElementById('quietTitle');
          var quietNoteEl = document.getElementById('quietNote');
          var qHostEl = document.getElementById('qHost');
          var qAudioEl = document.getElementById('qAudio');
          var qDataEl = document.getElementById('qData');
          var buttonEl = document.getElementById('go');
          var vizCanvas = document.getElementById('viz');
          var vizCtx = vizCanvas && vizCanvas.getContext ? vizCanvas.getContext('2d') : null;
          var vuEl = document.getElementById('vu');
          var modeEl = document.getElementById('mode');
          var muteBtn = document.getElementById('muteBtn');
          var muteQuietBtn = document.getElementById('muteQuietBtn');
          var muteQuietLabel = document.getElementById('muteQuietLabel');
          var fsBtn = document.getElementById('fsBtn');
          var themeBtn = document.getElementById('themeBtn');
          var themeIco = document.getElementById('themeIco');

          var BARS = 36;
          var barTargets = new Float32Array(BARS);
          var barLevels = new Float32Array(BARS);
          var livePeak = 0;
          var liveRms = 0;
          var lastVolumeBeforeMute = 100;
          var reducedMotion = window.matchMedia ? window.matchMedia('(prefers-reduced-motion: reduce)').matches : false;

          var ctx = null;
          var gain = null;
          var player = null;
          var playerMode = 'none';
          var scriptNode = null;
          var pendingStart = null;
          var queue = [];
          var sources = [];
          var nextAt = 0;
          var scheduleCushion = 0.20;
          var scheduledUntil = 0;
          var fadeInFrames = 0;
          var MAX_SCHEDULE_CUSHION = 0.36;
          var queuedFrames = 0;
          var generation = 0;
          var stopped = false;
          var started = false;
          var playing = false;
          var attempt = 0;
          var screenOff = false;
          var soundOff = false;
          var firstStatusAt = Date.now();
          var audioAbort = null;
          var lastAudioDataAt = 0;
          var reconnectTimer = 0;
          var statusAbort = null;
          var statusInFlight = false;
          var statusStartedAt = 0;
          var lastBootId = '';
          var zeroClientTicks = 0;
          var lastScreenReloadAt = 0;
          var lastWakeAt = 0;
          var audioActive = false;
          var nativeBridge = window.TetherNative || null;
          var nativeAudio = Boolean(
            (nativeBridge && nativeBridge.setAudioVolume) ||
            /[?&]nativeAudio=1(?:&|$)/i.test(window.location.search || '')
          );

          var MAX_FRAMES = 12000;
          var MIN_CUSHION_FRAMES = 4800;
          var MAX_CUSHION_FRAMES = 9600;
          var CUSHION_STEP_FRAMES = 960;
          var BLOCK = 1024;
          var primed = false;
          var cushionFrames = MIN_CUSHION_FRAMES;
          // Counters for the local audio check: a healthy player has zero
          // underruns and zero dropped frames over a minute of sound.
          var audioStats = { blocks: 0, underruns: 0, partial: 0, dropped: 0, cushion: 0.20 };
          window.__tetherAudioStats = audioStats;
          // A dropout leaves the speaker at zero and the stream resumes on an
          // arbitrary sample; a short ramp makes that join inaudible instead
          // of a click.
          var resumeFade = 0;
          var FADE_FRAMES = 160;
          // Fractional read position of the browser-rate converter. It is
          // carried between network chunks, so chunked arrival never shifts
          // the pitch or drops a sliver of every chunk.
          var resample = { pos: 0, lastL: 0, lastR: 0 };

          function say(text, kind) {
            if (stateEl) {
              stateEl.textContent = text;
              stateEl.className = 'state' + (kind ? ' ' + kind : '');
            }
            if (stateDotEl) {
              stateDotEl.style.background = kind === 'good' ? 'var(--good)' : (kind === 'bad' ? 'var(--bad)' : 'var(--warn)');
            }
          }

          // The volume bar is a plain gain from silence to full scale. It
          // never boosts above 100%: a gain over 1 clips every loud passage
          // into harsh distortion and cannot make the sound any clearer.
          var volEl = document.getElementById('vol');
          var volTxt = document.getElementById('voltxt');

          function paintVolumeTrack(pct) {
            if (volEl) {
              volEl.style.background = 'linear-gradient(90deg, var(--rose) ' + pct + '%, var(--track) ' + pct + '%)';
            }
            var muted = pct <= 0;
            if (muteQuietLabel) muteQuietLabel.textContent = muted ? 'Unmute' : 'Mute';
            if (muteBtn) {
              muteBtn.innerHTML = muted
                ? '<svg class="ico" viewBox="0 0 24 24"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="23" y1="9" x2="17" y2="15"/><line x1="17" y1="9" x2="23" y2="15"/></svg>'
                : '<svg class="ico" viewBox="0 0 24 24"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.5 8.5a5 5 0 0 1 0 7"/></svg>';
            }
          }

          function volumeFraction() {
            var value = volEl ? Number(volEl.value) : 100;
            if (!isFinite(value)) value = 100;
            if (value < 0) value = 0;
            if (value > 100) value = 100;
            var rounded = Math.round(value);
            if (volTxt) volTxt.textContent = rounded + '%';
            paintVolumeTrack(rounded);
            return value / 100;
          }

          function applyVolume() {
            var level = volumeFraction();
            if (level > 0) lastVolumeBeforeMute = Math.round(level * 100);
            if (nativeAudio && nativeBridge && nativeBridge.setAudioVolume) {
              try { nativeBridge.setAudioVolume(level); } catch (e) {}
              return;
            }
            if (!gain) return;
            if (ctx && gain.gain.setTargetAtTime) {
              gain.gain.setTargetAtTime(level, ctx.currentTime, 0.015);
            } else {
              gain.gain.value = level;
            }
          }

          window.__tetherSyncVolume = function (pct) {
            if (!volEl) return;
            var v = Number(pct);
            if (!isFinite(v)) return;
            if (v < 0) v = 0;
            if (v > 100) v = 100;
            volEl.value = Math.round(v);
            volumeFraction();
          };

          window.__tetherNativeAudio = function (isLive, rmsVal, peakVal) {
            if (!nativeAudio) return;
            playing = isLive === true;
            var r = Number(rmsVal) || 0;
            var p = Number(peakVal) || 0;
            liveRms = r;
            livePeak = p;
            var t = Date.now() * 0.008;
            for (var b = 0; b < BARS; b++) {
              var center = 1 - Math.abs((b / (BARS - 1)) * 2 - 1) * 0.45;
              var ripple = 0.72 + 0.28 * Math.sin(t + b * 0.55);
              var target = Math.min(1, r * center * ripple * 1.15);
              if (target > barTargets[b]) barTargets[b] = target;
            }
            if (playing) {
              say(screenOff ? 'Sound only \u00b7 48 kHz' : 'Live \u00b7 Screen & sound', screenOff ? 'warn' : 'good');
              if (modeEl) modeEl.textContent = screenOff ? 'Sound only' : 'Live';
            }
          };

          function toggleMute() {
            if (!volEl) return;
            var cur = Number(volEl.value);
            if (cur > 0) {
              lastVolumeBeforeMute = Math.round(cur);
              volEl.value = 0;
            } else {
              volEl.value = lastVolumeBeforeMute > 5 ? lastVolumeBeforeMute : 100;
            }
            applyVolume();
          }

          if (volEl && volEl.addEventListener) {
            volEl.addEventListener('input', applyVolume);
            volEl.addEventListener('change', applyVolume);
            paintVolumeTrack(100);
          }
          if (muteBtn && muteBtn.addEventListener) muteBtn.addEventListener('click', toggleMute);
          if (muteQuietBtn && muteQuietBtn.addEventListener) muteQuietBtn.addEventListener('click', toggleMute);
          if (fsBtn && fsBtn.addEventListener) {
            fsBtn.addEventListener('click', function () {
              if (!document.fullscreenElement) {
                if (document.documentElement.requestFullscreen) document.documentElement.requestFullscreen().catch(function () {});
              } else if (document.exitFullscreen) {
                document.exitFullscreen().catch(function () {});
              }
            });
          }

          function trim() {
            while (queuedFrames > MAX_FRAMES && queue.length > 0) {
              if (queue.length === 1) {
                var single = queue[0];
                var drop = queuedFrames - MAX_FRAMES;
                if (drop > 0) { single.at += drop; queuedFrames -= drop; audioStats.dropped += drop; }
                break;
              }
              var oldest = queue.shift();
              queuedFrames -= oldest.frames - oldest.at;
              audioStats.dropped += oldest.frames - oldest.at;
            }
          }

          function pump(event) {
            var output = event.outputBuffer;
            var left = output.getChannelData(0);
            var right = output.getChannelData(1);
            var frames = left.length;

            // A short cushion absorbs Wi-Fi jitter before playback starts.
            // It starts at 100 ms and grows only when the sound really drops,
            // so a quiet network keeps the delay low.
            if (!primed) {
              if (queuedFrames < cushionFrames) return;
              primed = true;
              resumeFade = FADE_FRAMES;
            }

            var done = 0;
            while (done < frames && queue.length > 0) {
              var chunk = queue[0];
              var available = chunk.frames - chunk.at;
              var take = available < frames - done ? available : frames - done;
              for (var i = 0; i < take; i++) {
                var s = (chunk.at + i) * 2;
                var lv = chunk.data[s];
                var rv = chunk.data[s + 1];
                if (resumeFade > 0) {
                  var g = 1 - (resumeFade / FADE_FRAMES);
                  lv *= g;
                  rv *= g;
                  resumeFade--;
                }
                left[done + i] = lv;
                right[done + i] = rv;
              }
              chunk.at += take;
              done += take;
              queuedFrames -= take;
              if (chunk.at >= chunk.frames) queue.shift();
            }

            // A real dropout: wait for the cushion again instead of playing
            // one cracked block after another, and make the cushion a little
            // bigger so the same jitter does not drop the sound again.
            if (done === 0) {
              primed = false;
              audioStats.underruns++;
              if (cushionFrames < MAX_CUSHION_FRAMES) cushionFrames += CUSHION_STEP_FRAMES;
            } else if (done < frames) {
              // The block ended on silence; the next one fades in from zero.
              audioStats.partial++;
              resumeFade = FADE_FRAMES;
            }

            trim();
          }

          var vizColor = '#D2688C';
          var vizTip = '#F3A9BF';
          function isLightActive() {
            var attr = document.documentElement.getAttribute('data-theme');
            if (attr === 'light') return true;
            if (attr === 'dark') return false;
            return window.matchMedia ? window.matchMedia('(prefers-color-scheme: light)').matches : false;
          }
          function paintThemeIcon() {
            if (!themeIco) return;
            themeIco.innerHTML = isLightActive()
              ? '<path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z"/>'
              : '<circle cx="12" cy="12" r="4"/><line x1="12" y1="2" x2="12" y2="5"/><line x1="12" y1="19" x2="12" y2="22"/><line x1="4.9" y1="4.9" x2="7.1" y2="7.1"/><line x1="16.9" y1="16.9" x2="19.1" y2="19.1"/><line x1="2" y1="12" x2="5" y2="12"/><line x1="19" y1="12" x2="22" y2="12"/><line x1="4.9" y1="19.1" x2="7.1" y2="16.9"/><line x1="16.9" y1="7.1" x2="19.1" y2="4.9"/>';
          }
          function refreshVizColor() {
            if (!window.getComputedStyle) return;
            try {
              var cs = window.getComputedStyle(document.documentElement);
              var c = cs.getPropertyValue('--rose');
              var t = cs.getPropertyValue('--rose-soft');
              if (c && c.trim()) vizColor = c.trim();
              if (t && t.trim()) vizTip = t.trim();
            } catch (e) {}
            paintThemeIcon();
          }
          refreshVizColor();
          window.__tetherSetTheme = function (mode) {
            var root = document.documentElement;
            if (mode === 'light' || mode === 'dark') {
              root.setAttribute('data-theme', mode);
              window.__tetherThemeLocked = true;
            } else {
              root.removeAttribute('data-theme');
              window.__tetherThemeLocked = false;
            }
            refreshVizColor();
          };
          if (themeBtn && themeBtn.addEventListener) {
            themeBtn.addEventListener('click', function () {
              window.__tetherSetTheme(isLightActive() ? 'dark' : 'light');
            });
          }
          if (window.matchMedia) {
            try {
              var schemeQuery = window.matchMedia('(prefers-color-scheme: light)');
              if (schemeQuery.addEventListener) schemeQuery.addEventListener('change', refreshVizColor);
              else if (schemeQuery.addListener) schemeQuery.addListener(refreshVizColor);
            } catch (e) {}
          }

          var quietBase = [0.30, 0.50, 0.78, 0.62, 0.96, 0.70, 0.84, 0.46, 0.32];
          var quietPhases = [0.0, 0.7, 1.5, 2.2, 0.4, 1.9, 2.7, 1.1, 2.4];

          function drawRoundBar(ctx2d, x, y, w, h, r) {
            var rad = r < w * 0.5 ? r : w * 0.5;
            if (rad > h * 0.5) rad = h * 0.5;
            ctx2d.beginPath();
            ctx2d.moveTo(x + rad, y);
            ctx2d.lineTo(x + w - rad, y);
            ctx2d.quadraticCurveTo(x + w, y, x + w, y + rad);
            ctx2d.lineTo(x + w, y + h - rad);
            ctx2d.quadraticCurveTo(x + w, y + h, x + w - rad, y + h);
            ctx2d.lineTo(x + rad, y + h);
            ctx2d.quadraticCurveTo(x, y + h, x, y + h - rad);
            ctx2d.lineTo(x, y + rad);
            ctx2d.quadraticCurveTo(x, y, x + rad, y);
            ctx2d.closePath();
            ctx2d.fill();
          }

          function renderViz() {
            var nowSec = Date.now() * 0.0032;
            if (vizCtx && vizCanvas) {
              var w = vizCanvas.width;
              var h = vizCanvas.height;
              vizCtx.clearRect(0, 0, w, h);
              var gap = 4;
              var barWidth = (w - gap * (BARS - 1)) / BARS;
              var grad = vizCtx.createLinearGradient(0, 0, 0, h);
              grad.addColorStop(0, vizTip);
              grad.addColorStop(1, vizColor);
              vizCtx.fillStyle = grad;
              for (var b = 0; b < BARS; b++) {
                barLevels[b] += (barTargets[b] - barLevels[b]) * 0.38;
                barTargets[b] *= 0.89;
                var level = Math.max(0.10, barLevels[b]);
                var barHeight = Math.max(3, level * h);
                var x = b * (barWidth + gap);
                var y = h - barHeight;
                drawRoundBar(vizCtx, x, y, barWidth, barHeight, 2.5);
              }
              if (vuEl) {
                var db = livePeak > 0.005 ? Math.round(20 * Math.log10(livePeak)) : -60;
                vuEl.textContent = (db > -60 ? db + ' dB' : '-inf dB');
              }
            }
            if (screenOff && quietBars.length > 0) {
              var hasAudioSignal = liveRms > 0.012 && !soundOff;
              for (var qi = 0; qi < quietBars.length; qi++) {
                var qFrac;
                if (soundOff) {
                  qFrac = 0.22;
                } else if (hasAudioSignal) {
                  var idx = Math.min(BARS - 1, Math.floor((qi + 0.5) * BARS / quietBars.length));
                  qFrac = Math.max(0.24, Math.min(1, 0.22 + barLevels[idx] * 0.92));
                } else if (reducedMotion) {
                  qFrac = quietBase[qi % quietBase.length];
                } else {
                  var wave = Math.sin(nowSec + quietPhases[qi % quietPhases.length]);
                  qFrac = quietBase[qi % quietBase.length] * (0.68 + 0.32 * wave);
                }
                quietBars[qi].style.height = Math.round(12 + qFrac * 44) + 'px';
              }
            }
            if (window.requestAnimationFrame) window.requestAnimationFrame(renderViz);
            else window.setTimeout(renderViz, 40);
          }
          renderViz();

          function analyze(data, frames) {
            if (frames <= 0) return;
            var peak = 0;
            var sumSq = 0;
            var step = Math.max(1, Math.floor(frames / BARS));
            for (var b = 0; b < BARS; b++) {
              var bStart = b * step;
              var count = (bStart + step <= frames) ? step : (frames - bStart);
              if (count <= 0) continue;
              var bSum = 0;
              for (var k = 0; k < count; k++) {
                var v = Math.abs(data[(bStart + k) * 2]);
                bSum += v;
                if (v > peak) peak = v;
              }
              var target = Math.min(1, (bSum / count) * 3.1);
              if (target > barTargets[b]) barTargets[b] = target;
            }
            for (var j = 0; j < frames; j += 4) {
              var sample = data[j * 2];
              sumSq += sample * sample;
            }
            liveRms = Math.min(1, Math.sqrt(sumSq / Math.max(1, Math.floor(frames / 4))) * 2.8);
            livePeak = Math.min(1, peak * 1.5);
          }

          // Hands one decoded block to whichever player is alive. The worklet
          // and the scheduled buffer player both run on the audio thread; the
          // ScriptProcessor fallback queues blocks on the main thread.
          function deliver(data, frames) {
            if (frames <= 0) return;
            audioStats.blocks++;
            analyze(data, frames);
            if (playerMode === 'worklet' && player) {
              try {
                player.port.postMessage({ data: data, frames: frames }, [data.buffer]);
              } catch (e) {
                // Never queue a block whose buffer may already be detached.
              }
              return;
            }
            if (playerMode === 'schedule') {
              scheduleBlock(data, frames);
              return;
            }
            queue.push({ data: data, frames: frames, at: 0 });
            queuedFrames += frames;
            trim();
          }

          function dropSource(source) {
            var at = sources.indexOf(source);
            if (at >= 0) sources.splice(at, 1);
          }

          function stopScheduled() {
            for (var i = 0; i < sources.length; i++) {
              try { sources[i].stop(); } catch (e) {}
            }
            sources = [];
            nextAt = 0;
            scheduledUntil = 0;
          }

          // The secure-context worklet is not available on a plain LAN
          // address, so the normal player hands the audio thread one small
          // AudioBuffer per block and lets it start at an exact time. The
          // audio thread owns the clock, so a busy main thread cannot chop
          // the sound into crackles.
          function scheduleBlock(data, frames) {
            if (!ctx || ctx.state !== 'running') return;
            if (!ctx.createBuffer) {
              useScript();
              queue.push({ data: data, frames: frames, at: 0 });
              queuedFrames += frames;
              trim();
              return;
            }

            var now = ctx.currentTime;
            if (nextAt === 0) {
              nextAt = now + scheduleCushion;
              fadeInFrames = FADE_FRAMES;
            }
            if (nextAt < now + 0.004) {
              // The stream stalled long enough to run dry. Do not stop the
              // sources already handed to the audio thread: stopping them
              // would turn a short stall into a second, longer gap. Restart
              // the timeline from now, after a short fade in, and keep a
              // little more lead so the next stall does not reach the
              // speaker at all.
              audioStats.underruns++;
              if (scheduleCushion < MAX_SCHEDULE_CUSHION) scheduleCushion += 0.02;
              nextAt = now + 0.02;
              if (nextAt < scheduledUntil) nextAt = scheduledUntil;
              fadeInFrames = FADE_FRAMES;
            }
            if (nextAt > now + 0.90) {
              // Far too much lead: keep the delay bounded.
              audioStats.dropped += frames;
              return;
            }

            var buffer;
            try {
              buffer = ctx.createBuffer(2, frames, ctx.sampleRate);
              var left = buffer.getChannelData(0);
              var right = buffer.getChannelData(1);
              for (var i = 0; i < frames; i++) {
                var l = data[i * 2];
                var r = data[i * 2 + 1];
                if (fadeInFrames > 0) {
                  var g = 1 - (fadeInFrames / FADE_FRAMES);
                  l *= g;
                  r *= g;
                  fadeInFrames--;
                }
                left[i] = l;
                right[i] = r;
              }
            } catch (err) {
              useScript();
              return;
            }

            var source = ctx.createBufferSource();
            source.buffer = buffer;
            source.connect(gain);
            source.onended = function () { dropSource(source); };
            sources.push(source);
            source.start(nextAt);
            nextAt += frames / ctx.sampleRate;
            scheduledUntil = nextAt;
            audioStats.cushion = scheduleCushion;
          }

          // The native player runs on the WebView audio thread, so decoding a
          // picture, scrolling a page or a busy main thread never cuts the
          // sound. It is the same queue and the same fade as the fallback, but
          // it cannot be starved by the rest of the page.
          var WORKLET = [
            "class TetherPlayer extends AudioWorkletProcessor {",
            "  constructor() {",
            "    super();",
            "    this.queue = [];",
            "    this.frames = 0;",
            "    this.primed = false;",
            "    this.cushion = 4800;",
            "    this.fade = 0;",
            "    this.port.onmessage = (e) => {",
            "      var d = e.data;",
            "      if (!d) return;",
            "      if (d.reset) { this.queue = []; this.frames = 0; this.primed = false; return; }",
            "      if (!d.data || !d.frames) return;",
            "      this.queue.push({ data: d.data, frames: d.frames, at: 0 });",
            "      this.frames += d.frames;",
            "      while (this.frames > 12000 && this.queue.length > 0) {",
            "        var first = this.queue[0];",
            "        var drop = this.frames - 12000;",
            "        var left = first.frames - first.at;",
            "        if (left <= drop) { this.queue.shift(); this.frames -= left; }",
            "        else { first.at += drop; this.frames -= drop; break; }",
            "      }",
            "    };",
            "  }",
            "  process(inputs, outputs) {",
            "    var out = outputs[0];",
            "    var left = out[0];",
            "    var right = out.length > 1 ? out[1] : out[0];",
            "    var frames = left.length;",
            "    if (!this.primed) {",
            "      if (this.frames < this.cushion) return true;",
            "      this.primed = true;",
            "      this.fade = 160;",
            "    }",
            "    var done = 0;",
            "    while (done < frames && this.queue.length > 0) {",
            "      var chunk = this.queue[0];",
            "      var take = chunk.frames - chunk.at;",
            "      if (take > frames - done) take = frames - done;",
            "      var at = chunk.at * 2;",
            "      for (var i = 0; i < take; i++) {",
            "        var l = chunk.data[at + i * 2];",
            "        var r = chunk.data[at + i * 2 + 1];",
            "        if (this.fade > 0) {",
            "          var g = 1 - this.fade / 160;",
            "          l *= g;",
            "          r *= g;",
            "          this.fade--;",
            "        }",
            "        left[done + i] = l;",
            "        right[done + i] = r;",
            "      }",
            "      chunk.at += take;",
            "      done += take;",
            "      this.frames -= take;",
            "      if (chunk.at >= chunk.frames) this.queue.shift();",
            "    }",
            "    if (done === 0) {",
            "      this.primed = false;",
            "      if (this.cushion < 9600) this.cushion += 960;",
            "    } else if (done < frames) {",
            "      this.fade = 160;",
            "    }",
            "    return true;",
            "  }",
            "}",
            "registerProcessor('tether-player', TetherPlayer);"
          ].join('\n');

          function useScript() {
            playerMode = 'script';
            if (scriptNode || !ctx) return;
            try {
              scriptNode = ctx.createScriptProcessor(BLOCK, 1, 2);
              scriptNode.onaudioprocess = pump;
              scriptNode.connect(gain);
            } catch (err) {
              scriptNode = null;
            }
          }

          function flushStart() {
            if (!pendingStart) return;
            var begin = pendingStart;
            pendingStart = null;
            begin();
          }

          function startSchedule() {
            if (playerMode === 'worklet') return;
            playerMode = 'schedule';
            nextAt = 0;
            fadeInFrames = 0;
            flushStart();
          }

          function startPlayer() {
            var canWorklet = ctx && ctx.audioWorklet && ctx.audioWorklet.addModule &&
              window.AudioWorkletNode && window.Blob && window.URL && window.URL.createObjectURL;
            if (!canWorklet) {
              startSchedule();
              return;
            }

            var url = null;
            try {
              url = window.URL.createObjectURL(new Blob([WORKLET], { type: 'application/javascript' }));
            } catch (err) {
              startSchedule();
              return;
            }

            ctx.audioWorklet.addModule(url).then(function () {
              try { window.URL.revokeObjectURL(url); } catch (err) {}
              if (!ctx) return;
              try {
                player = new AudioWorkletNode(ctx, 'tether-player', {
                  numberOfInputs: 0,
                  numberOfOutputs: 1,
                  outputChannelCount: [2]
                });
                player.connect(gain);
                playerMode = 'worklet';
              } catch (err) {
                player = null;
                startSchedule();
              }
              flushStart();
            }).catch(function () {
              try { window.URL.revokeObjectURL(url); } catch (err) {}
              startSchedule();
            });
          }

          function syncPlayPrompt() {
            if (!buttonEl) return;
            if (nativeAudio) {
              buttonEl.hidden = true;
              return;
            }
            var needTap = !soundOff && (!started || (ctx && ctx.state !== 'running'));
            buttonEl.hidden = !needTap;
          }

          function resumeAudioContext() {
            if (!ctx) return;
            if ((ctx.state === 'suspended' || ctx.state === 'interrupted') && ctx.resume) {
              try {
                var p = ctx.resume();
                if (p && p.then) {
                  p.then(function () {
                    if (ctx && ctx.state === 'running') {
                      stopScheduled();
                      nextAt = 0;
                      fadeInFrames = FADE_FRAMES;
                      syncPlayPrompt();
                    }
                  }).catch(function () {});
                }
              } catch (e) {}
            }
          }

          function resetDeadContext() {
            if (!ctx || ctx.state !== 'closed') return;
            try { stopScheduled(); } catch (e) {}
            if (player) { try { player.disconnect(); } catch (e) {} player = null; }
            if (scriptNode) { try { scriptNode.disconnect(); } catch (e) {} scriptNode = null; }
            if (gain) { try { gain.disconnect(); } catch (e) {} gain = null; }
            ctx = null;
            playerMode = 'none';
          }

          function ensureContext() {
            resetDeadContext();
            if (ctx) {
              resumeAudioContext();
              syncPlayPrompt();
              return ctx;
            }
            var Ctor = window.AudioContext || window.webkitAudioContext;
            if (!Ctor) { say('this browser cannot play the sound', 'bad'); return null; }
            try {
              try { ctx = new Ctor({ sampleRate: 48000, latencyHint: 'playback' }); }
              catch (err) { ctx = new Ctor(); }
              ctx.onstatechange = function () {
                if (ctx && ctx.state === 'running') {
                  stopScheduled();
                  nextAt = 0;
                  fadeInFrames = FADE_FRAMES;
                }
                syncPlayPrompt();
              };
              gain = ctx.createGain();
              gain.gain.value = volumeFraction();
              window.__tetherGain = gain;
              gain.connect(ctx.destination);
              resumeAudioContext();
              startPlayer();
              syncPlayPrompt();
              return ctx;
            } catch (err) {
              ctx = null;
              say('the sound could not start', 'bad');
              return null;
            }
          }

          function textOf(bytes, offset, length) {
            var out = '';
            for (var i = 0; i < length; i++) out += String.fromCharCode(bytes[offset + i]);
            return out;
          }

          function parseHeader(bytes) {
            if (bytes.length < 12) return null;
            if (textOf(bytes, 0, 4) !== 'RIFF' || textOf(bytes, 8, 4) !== 'WAVE') return null;
            var view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
            var pos = 12;
            var channels = 0;
            var rate = 0;
            var bits = 0;
            while (pos + 8 <= bytes.length) {
              var id = textOf(bytes, pos, 4);
              var size = view.getUint32(pos + 4, true);
              if (id === 'fmt ') {
                if (pos + 24 > bytes.length) return null;
                channels = view.getUint16(pos + 10, true);
                rate = view.getUint32(pos + 12, true);
                bits = view.getUint16(pos + 22, true);
                pos = pos + 8 + size + (size % 2);
              } else if (id === 'data') {
                if (channels === 0 || rate === 0) return null;
                return { channels: channels, rate: rate, bits: bits, offset: pos + 8 };
              } else {
                pos = pos + 8 + size + (size % 2);
              }
            }
            return null;
          }

          function joinBytes(a, b) {
            var out = new Uint8Array(a.length + b.length);
            out.set(a, 0);
            out.set(b, a.length);
            return out;
          }

          function decode(bytes, format) {
            if (format.bits !== 16) { say('the PC sends an unsupported format', 'bad'); return; }
            var channels = format.channels;
            var frameSize = 2 * channels;
            var frames = Math.floor(bytes.length / frameSize);
            if (frames <= 0) return;
            var view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
            var out = new Float32Array(frames * 2);
            for (var f = 0; f < frames; f++) {
              var offset = f * frameSize;
              var l = view.getInt16(offset, true) / 32768;
              var r = channels > 1 ? view.getInt16(offset + 2, true) / 32768 : l;
              out[f * 2] = l;
              out[f * 2 + 1] = r;
            }
            var targetRate = (ctx && ctx.sampleRate) ? ctx.sampleRate : format.rate;
            if (targetRate !== format.rate && targetRate > 0) {
              var ratio = format.rate / targetRate;
              var pos = resample.pos;
              var capacity = Math.ceil(frames / ratio) + 2;
              var resampled = new Float32Array(capacity * 2);
              var count = 0;
              // One frame of lookahead stays in the stream: a chunk boundary
              // never forces an interpolation with a missing neighbour.
              while (pos + 1 < frames && count < capacity) {
                var idx = Math.floor(pos);
                var frac = pos - idx;
                var aL, aR;
                if (idx < 0) {
                  aL = resample.lastL;
                  aR = resample.lastR;
                } else {
                  aL = out[idx * 2];
                  aR = out[idx * 2 + 1];
                }
                var n = idx + 1;
                var bL = out[n * 2];
                var bR = out[n * 2 + 1];
                resampled[count * 2] = aL + (bL - aL) * frac;
                resampled[count * 2 + 1] = aR + (bR - aR) * frac;
                count++;
                pos += ratio;
              }
              resample.pos = pos - frames;
              resample.lastL = out[(frames - 1) * 2];
              resample.lastR = out[(frames - 1) * 2 + 1];
              if (count > 0) deliver(resampled, count);
            } else {
              deliver(out, frames);
            }
            var audioRunning = Boolean(ctx && ctx.state === 'running');
            if (!playing && audioRunning) {
              playing = true;
              attempt = 0;
              say(screenOff ? 'sound only, the screen is off' : 'screen and sound are live', 'good');
              if (modeEl) modeEl.textContent = screenOff ? 'sound only' : 'live';
              syncPlayPrompt();
            } else if (!audioRunning) {
              syncPlayPrompt();
            }
          }

          function makeFeeder() {
            var format = null;
            var pending = null;
            var rest = null;
            return {
              push: function (bytes) {
                if (!format) {
                  pending = pending ? joinBytes(pending, bytes) : bytes;
                  var parsed = parseHeader(pending);
                  if (!parsed) return;
                  format = parsed;
                  rest = pending.subarray(parsed.offset);
                  pending = null;
                  if (rest.length > 0) {
                    var carried = rest;
                    rest = null;
                    decode(carried, format);
                  }
                  return;
                }
                if (rest) { bytes = joinBytes(rest, bytes); rest = null; }
                var frameSize = 2 * format.channels;
                var usable = bytes.length - (bytes.length % frameSize);
                if (usable <= 0) { rest = bytes; return; }
                if (usable < bytes.length) rest = bytes.subarray(usable);
                decode(bytes.subarray(0, usable), format);
              }
            };
          }

          function abortAudioFetch() {
            audioActive = false;
            if (audioAbort) {
              var old = audioAbort;
              audioAbort = null;
              try { old.abort(); } catch (e) {}
            }
          }

          function clearReconnectTimer() {
            if (reconnectTimer) {
              window.clearTimeout(reconnectTimer);
              reconnectTimer = 0;
            }
          }

          function streamEnded(mine) {
            if (stopped || (mine && mine !== generation)) return;
            abortAudioFetch();
            playing = false;
            attempt = attempt < 5 ? attempt + 1 : 5;
            var delay = 500 * Math.pow(2, attempt - 1);
            if (delay > 4000) delay = 4000;
            say('waiting for the PC', 'warn');
            if (modeEl) modeEl.textContent = 'reconnecting';
            clearReconnectTimer();
            reconnectTimer = window.setTimeout(function () {
              reconnectTimer = 0;
              if (!stopped) connect();
            }, delay);
          }

          function readWithFetch(mine, feeder) {
            if (nativeAudio) return;
            abortAudioFetch();
            audioActive = true;
            var ctrl = window.AbortController ? new window.AbortController() : null;
            audioAbort = ctrl;
            var opts = ctrl ? { cache: 'no-store', signal: ctrl.signal } : { cache: 'no-store' };
            lastAudioDataAt = Date.now();
            window.fetch('/audio/stream?t=' + Date.now(), opts).then(function (response) {
              if (mine !== generation) {
                if (ctrl) { try { ctrl.abort(); } catch (e) {} }
                return;
              }
              if (!response.ok) throw new Error('the PC answered ' + response.status);
              if (!response.body || !response.body.getReader) throw new Error('the browser cannot read a live stream');
              lastAudioDataAt = Date.now();
              var reader = response.body.getReader();
              function step() {
                return reader.read().then(function (result) {
                  if (mine !== generation) { try { reader.cancel(); } catch (e) {} return; }
                  if (result.done) { streamEnded(mine); return; }
                  lastAudioDataAt = Date.now();
                  feeder.push(new Uint8Array(result.value));
                  return step();
                });
              }
              return step();
            }).catch(function () {
              if (mine !== generation) return;
              streamEnded(mine);
            });
          }

          function connect() {
            if (stopped || nativeAudio) return;
            clearReconnectTimer();
            abortAudioFetch();
            var mine = ++generation;
            lastAudioDataAt = Date.now();
            resample.pos = 0;
            resample.lastL = 0;
            resample.lastR = 0;
            primed = false;
            resumeFade = 0;
            queue = [];
            queuedFrames = 0;
            if (player) {
              try { player.port.postMessage({ reset: true }); } catch (e) {}
            }
            stopScheduled();
            fadeInFrames = 0;

            function begin() {
              if (stopped || mine !== generation) return;
              say(attempt > 0 ? 'reconnecting to the PC' : 'connecting to the PC', 'warn');
              if (window.fetch && window.ReadableStream) readWithFetch(mine, makeFeeder());
              else streamEnded(mine);
            }

            if (!ensureContext()) return;
            if (playerMode !== 'none') begin();
            else pendingStart = begin;
          }

          // Server sends live PCM or a 1 ms silent keepalive every 2 seconds while
          // PC sound is enabled. If nothing arrives for 6.5 s while the PC is
          // reachable, the TCP socket is half-open (tablet sleep / Wi-Fi blip):
          // abort cleanly so we never leak WebView's 6-socket HTTP pool, then reconnect.
          window.setInterval(function () {
            if (stopped || !started || nativeAudio) return;
            resumeAudioContext();
            if (!serverReachable || soundOff) return;
            if (lastAudioDataAt > 0 && Date.now() - lastAudioDataAt > 6500) {
              attempt = 0;
              connect();
            }
          }, 2000);

          window.__tetherAudioMode = function () {
            return nativeAudio ? 'native' : playerMode;
          };

          function start() {
            if (nativeAudio) {
              started = true;
              syncPlayPrompt();
              return;
            }
            if (started) {
              ensureContext();
              resumeAudioContext();
              syncPlayPrompt();
              if (!stopped && !soundOff && (!audioActive || Date.now() - lastAudioDataAt > 2500)) {
                attempt = 0;
                connect();
              }
              return;
            }
            started = true;
            attempt = 0;
            connect();
            syncPlayPrompt();
          }

          if (buttonEl && buttonEl.addEventListener) buttonEl.addEventListener('click', start);

          // The picture and the sound are two switches at the PC. The page
          // asks which one is on and shows the sound-only view when the
          // screen is off, so a paused screen never looks like a dead link.
          var serverReachable = true;
          var lastScreenOff = null;

          function reloadScreen(force) {
            var img = document.getElementById('screen');
            if (!img || document.hidden || screenOff) return;
            var now = Date.now();
            if (!force && now - lastScreenReloadAt < 2500) return;
            lastScreenReloadAt = now;
            img.src = '/stream?t=' + now;
          }

          function setRootFlag(name, on) {
            var root = document.documentElement;
            if (root.classList) {
              if (on) root.classList.add(name);
              else root.classList.remove(name);
              return;
            }
            var parts = (root.className || '').split(/\s+/);
            var out = [];
            for (var i = 0; i < parts.length; i++) {
              if (parts[i] && parts[i] !== name) out.push(parts[i]);
            }
            if (on) out.push(name);
            root.className = out.join(' ');
          }

          function formatKbRate(kbps) {
            var n = Number(kbps);
            if (!isFinite(n) || n < 1) return '0 KB/s';
            if (n < 1024) return Math.round(n) + ' KB/s';
            return (n / 1024).toFixed(1) + ' MB/s';
          }

          function applyScreenMode(off, sound, status) {
            screenOff = off;
            soundOff = !sound;
            window.__tetherSoundOnly = off;
            setRootFlag('sound-only', off);

            if (quietEl) quietEl.className = off ? 'on' : '';
            if (waitEl) waitEl.className = off ? 'hide' : (window.__tetherFrameAt ? 'hide' : '');

            if (status) {
              if (qHostEl && status.hostName) qHostEl.textContent = status.hostName;
              if (qAudioEl) qAudioEl.textContent = sound ? '48 kHz' : 'Off';
              if (qDataEl) qDataEl.textContent = formatKbRate(status.kbPerSecond);
            }

            if (off) {
              if (sound) {
                if (quietCapEl) quietCapEl.textContent = 'SOUND ONLY \u00b7 48 KHZ';
                if (quietDotEl) quietDotEl.style.background = 'var(--good)';
                if (quietTitleEl) quietTitleEl.textContent = 'The PC sound is live';
                if (quietNoteEl) quietNoteEl.textContent = 'Screen is paused at the PC. Audio continues in 48 kHz stereo.';
                say(playing ? 'Sound only \u00b7 48 kHz' : (started && ctx && ctx.state !== 'running' ? 'Tap anywhere to unmute sound' : 'Sound only \u00b7 starting'), 'warn');
                if (modeEl) modeEl.textContent = 'Sound only';
              } else {
                if (quietCapEl) quietCapEl.textContent = 'PAUSED ON PC';
                if (quietDotEl) quietDotEl.style.background = 'var(--warn)';
                if (quietTitleEl) quietTitleEl.textContent = 'Screen and sound are off';
                if (quietNoteEl) quietNoteEl.textContent = 'Turn on Screen or Sound on your PC, or tap below to resume video.';
                say('Paused on PC', 'warn');
                if (modeEl) modeEl.textContent = 'Paused';
              }
            } else if (sound) {
              var msg = playing ? 'Live \u00b7 Screen & sound' : (attempt > 0 ? 'Reconnecting to PC' : 'Connecting to PC');
              say(msg, playing ? 'good' : 'warn');
              if (modeEl) modeEl.textContent = playing ? 'Live' : 'Reconnecting';
            } else {
              say('Screen only \u00b7 Sound off', 'warn');
              if (modeEl) modeEl.textContent = 'Screen only';
            }
            syncPlayPrompt();
          }

          function pollStatus(forceNew) {
            if (!window.fetch) return;
            var now = Date.now();
            if (statusInFlight) {
              if (!forceNew && now - statusStartedAt < 4000) return;
              if (statusAbort) { try { statusAbort.abort(); } catch (e) {} statusAbort = null; }
            }
            statusInFlight = true;
            statusStartedAt = now;
            var ctrl = window.AbortController ? new window.AbortController() : null;
            statusAbort = ctrl;
            var timer = ctrl ? window.setTimeout(function () {
              try { ctrl.abort(); } catch (e) {}
            }, 3500) : 0;
            var opts = ctrl ? { cache: 'no-store', signal: ctrl.signal } : { cache: 'no-store' };

            window.fetch('/status', opts).then(function (response) {
              if (response.status === 401) {
                if (window.__tetherShowPin) window.__tetherShowPin(true);
                throw new Error('pin');
              }
              if (!response.ok) throw new Error('status');
              if (window.__tetherShowPin) window.__tetherShowPin(false);
              return response.json();
            }).then(function (status) {
              if (timer) window.clearTimeout(timer);
              statusInFlight = false;
              if (statusAbort === ctrl) statusAbort = null;

              var off = status.screen !== true;
              var recovered = !serverReachable;
              var screenCameBack = lastScreenOff === true && !off;
              var serverRestarted = Boolean(lastBootId && status.bootId && status.bootId !== lastBootId);
              if (status.bootId) lastBootId = status.bootId;

              serverReachable = true;
              lastScreenOff = off;
              if (nativeAudio && nativeBridge && nativeBridge.onPcSoundState) {
                try { nativeBridge.onPcSoundState(status.sound === true); } catch (e) {}
              }
              applyScreenMode(off, status.sound === true, status);
              if (!window.__tetherThemeLocked && (status.theme === 'dark' || status.theme === 'light')) {
                document.documentElement.setAttribute('data-theme', status.theme);
                refreshVizColor();
              }
              if (window.__tetherSyncProState) {
                window.__tetherSyncProState(status);
              }

              // Zero-false-positive MJPEG drop detector: if our <img> is truly
              // streaming, the PC reports clients >= 1. Seeing clients === 0 for
              // two ticks while screen is ON proves the TCP pipe died silently.
              if (!off && !document.hidden) {
                if (Number(status.clients) === 0) {
                  zeroClientTicks++;
                  if (zeroClientTicks >= 2) {
                    zeroClientTicks = 0;
                    reloadScreen(true);
                  }
                } else {
                  zeroClientTicks = 0;
                }
              } else {
                zeroClientTicks = 0;
              }

              if (serverRestarted) {
                if (!off) reloadScreen(true);
                if (started && !stopped && status.sound === true) {
                  attempt = 0;
                  connect();
                }
              } else {
                if (!off && (recovered || screenCameBack)) reloadScreen(true);
                if (recovered && started && !stopped && status.sound === true &&
                    (!playing || Date.now() - lastAudioDataAt > 3000)) {
                  attempt = 0;
                  connect();
                }
              }
            }).catch(function () {
              if (timer) window.clearTimeout(timer);
              statusInFlight = false;
              if (statusAbort === ctrl) statusAbort = null;
              serverReachable = false;
              zeroClientTicks = 0;
              if (!playing) say('Waiting for PC', 'warn');
            });
          }
          pollStatus(false);
          window.setInterval(function () { pollStatus(false); }, 2000);

          // Single coordinated recovery entry point invoked on tablet screen wake,
          // network reconnect, visibility resume, or native Android wake hook.
          function recoverStreams(forceScreen) {
            if (stopped) return;
            var now = Date.now();
            if (!forceScreen && now - lastWakeAt < 1200) return;
            lastWakeAt = now;

            if (ctx && ctx.state === 'closed') {
              resetDeadContext();
            }
            resumeAudioContext();

            // Never call start() without a user gesture unless autoplay is allowed;
            // otherwise Chrome/WebView creates a suspended AudioContext and silences sound.
            if (!started) {
              tryAutoStart();
            } else if (!soundOff && (!playing || now - lastAudioDataAt > 2500)) {
              attempt = 0;
              connect();
            }
            syncPlayPrompt();

            if (forceScreen && !document.hidden && !screenOff) {
              reloadScreen(false);
            }
            pollStatus(true);
          }

          window.__tetherWake = function () {
            recoverStreams(true);
          };

          // A healthy multipart JPEG fires onload only once in Chromium and
          // Android WebView, so we never poll-reload on a blind timer; we recover
          // on img.onerror, clients===0 drop proof, server restart, network online,
          // screen wake, or when the tab becomes visible again.
          if (document.addEventListener) {
            document.addEventListener('visibilitychange', function () {
              if (!document.hidden) recoverStreams(true);
            });
          }
          if (window.addEventListener) {
            window.addEventListener('online', function () { recoverStreams(true); });
            window.addEventListener('pageshow', function (ev) { if (ev && ev.persisted) recoverStreams(true); });
            window.addEventListener('focus', function () { recoverStreams(false); });
          }

          var resumeScreenBtn = document.getElementById('resumeScreen');
          if (resumeScreenBtn && resumeScreenBtn.addEventListener) {
            resumeScreenBtn.addEventListener('click', function () {
              if (!window.fetch) return;
              resumeScreenBtn.disabled = true;
              window.fetch('/control', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: '{"screen":true}'
              }).then(function (r) {
                resumeScreenBtn.disabled = false;
                if (r.ok) pollStatus();
                else say('update Tether on PC to v1.0 to toggle remotely', 'warn');
              }).catch(function () {
                resumeScreenBtn.disabled = false;
              });
            });
          }

          // The tablet can send its own screen and its own microphone to the
          // PC. Only the companion app has the native bridge; a plain browser
          // never shows these two buttons.
          var bridge = window.TetherNative;
          var homeBtn = document.getElementById('homeBtn');
          var sendScreen = document.getElementById('sendScreen');
          var sendMic = document.getElementById('sendMic');
          var sendChip = document.getElementById('send');
          var brandChip = document.getElementById('brand');

          function paintReverse(screen, mic) {
            if (sendScreen) sendScreen.setAttribute('aria-pressed', screen ? 'true' : 'false');
            if (sendMic) sendMic.setAttribute('aria-pressed', mic ? 'true' : 'false');
          }

          window.__tetherReverse = function (screen, mic) {
            paintReverse(screen === true, mic === true);
          };

          var sendCap = document.getElementById('sendCap');
          var sendSep = document.getElementById('sendSep');
          if (!bridge) {
            if (sendSep) sendSep.style.display = 'none';
            if (sendCap) sendCap.style.display = 'none';
            if (sendScreen) sendScreen.style.display = 'none';
            if (sendMic) sendMic.style.display = 'none';
          } else {
            if (homeBtn && bridge.showDashboard) {
              homeBtn.style.display = 'inline-flex';
              homeBtn.addEventListener('click', function () { bridge.showDashboard(); });
            }
            if (sendScreen && sendScreen.addEventListener) {
              sendScreen.addEventListener('click', function () {
                if (sendScreen.getAttribute('aria-pressed') === 'true') bridge.stopScreen();
                else bridge.startScreen();
              });
            }
            if (sendMic && sendMic.addEventListener) {
              sendMic.addEventListener('click', function () {
                if (sendMic.getAttribute('aria-pressed') === 'true') bridge.stopMic();
                else bridge.startMic();
              });
            }
          }

          // Pro Controls: Touch-to-Mouse, Unicode Keyboard, Wireless Touchpad,
          // Media Remote, Bidirectional Clipboard Sync, and Live Quality presets.
          var screenImg = document.getElementById('screen');
          var touchBtn = document.getElementById('touchBtn');
          var kbBtn = document.getElementById('kbBtn');
          var padBtn = document.getElementById('padBtn');
          var remoteBtn = document.getElementById('remoteBtn');
          var remotePop = document.getElementById('remotePop');
          var kbBar = document.getElementById('kbBar');
          var kbInput = document.getElementById('kbInput');
          var kbSend = document.getElementById('kbSend');
          var kbClose = document.getElementById('kbClose');
          var padOverlay = document.getElementById('padOverlay');
          var padSurface = document.getElementById('padSurface');
          var padLeft = document.getElementById('padLeft');
          var padRight = document.getElementById('padRight');
          var padClose = document.getElementById('padClose');
          var tapRing = document.getElementById('tapRing');
          var toastEl = document.getElementById('toast');
          var qActiveBadge = document.getElementById('qActiveBadge');
          var clipPullBtn = document.getElementById('clipPullBtn');
          var clipPushBtn = document.getElementById('clipPushBtn');
          var clipManualRow = document.getElementById('clipManualRow');
          var clipInput = document.getElementById('clipInput');
          var clipSendManual = document.getElementById('clipSendManual');
          var lockPcBtn = document.getElementById('lockPcBtn');
          var sleepPcBtn = document.getElementById('sleepPcBtn');
          var netStatEl = document.getElementById('netStat');
          var srcSelect = document.getElementById('srcSelect');
          var zoomBadge = document.getElementById('zoomBadge');
          var shotBtn = document.getElementById('shotBtn');
          var fileSendBtn = document.getElementById('fileSendBtn');
          var filePick = document.getElementById('filePick');
          var filesToggleBtn = document.getElementById('filesToggleBtn');
          var fileListEl = document.getElementById('fileList');
          var fileBadgeEl = document.getElementById('fileBadge');
          var pinOverlay = document.getElementById('pinOverlay');
          var pinInput = document.getElementById('pinInput');
          var pinSubmit = document.getElementById('pinSubmit');
          var pinErr = document.getElementById('pinErr');
          var sfxBtn = document.getElementById('sfxBtn');
          var camFlash = document.getElementById('camFlash');
          var laserDot = document.getElementById('laserDot');
          var deckTabs = document.getElementById('deckTabs');
          var urlInput = document.getElementById('urlInput');
          var urlSendBtn = document.getElementById('urlSendBtn');
          var sysCpuVal = document.getElementById('sysCpuVal');
          var sysCpuBar = document.getElementById('sysCpuBar');
          var sysRamVal = document.getElementById('sysRamVal');
          var sysRamBar = document.getElementById('sysRamBar');
          var sysPwrVal = document.getElementById('sysPwrVal');
          var winListEl = document.getElementById('winList');
          var winRefreshBtn = document.getElementById('winRefreshBtn');
          var adaptBtn = document.getElementById('adaptBtn');
          var tmBadge = document.getElementById('tmBadge');
          var padSens = document.getElementById('padSens');
          var padSensVal = document.getElementById('padSensVal');
          var cmdBtn = document.getElementById('cmdBtn');
          var cmdOverlay = document.getElementById('cmdOverlay');
          var cmdInput = document.getElementById('cmdInput');
          var cmdList = document.getElementById('cmdList');
          var zenBtn = document.getElementById('zenBtn');
          var zenExit = document.getElementById('zenExit');
          var vibeBadge = document.getElementById('vibeBadge');
          var pcMuteBtn = document.getElementById('pcMuteBtn');
          var pcVolSlider = document.getElementById('pcVolSlider');
          var pcVolTxt = document.getElementById('pcVolTxt');
          var inkCanvas = document.getElementById('inkCanvas');
          var inkCtx = inkCanvas && inkCanvas.getContext ? inkCanvas.getContext('2d') : null;
          var inkBar = document.getElementById('inkBar');
          var inkUndo = document.getElementById('inkUndo');
          var inkClear = document.getElementById('inkClear');
          var inkDone = document.getElementById('inkDone');

          var pcInputAllowed = true;
          var touchEnabled = true;
          var touchMode = 'click';
          var zenOn = false;
          var cmdOpen = false;
          var cmdItems = [];
          var cmdSel = 0;
          var cachedWindows = [];
          var pcMutedState = false;
          var pcVolDragging = false;
          var pcVolLastPost = 0;
          var inkColor = '#FF4D7D';
          var inkStrokes = [];
          var inkCur = null;
          var inkDrawing = false;
          var adaptiveOn = true;
          var padSensScale = 1.0;
          var activeDeckTab = 'deck';
          var toastTimer = 0;
          var ringTimer = 0;
          var lockArmedUntil = 0;
          var sleepArmedUntil = 0;
          var lastRttMs = 0;
          var zoomScale = 1;
          var panX = 0;
          var panY = 0;
          var isPanning = false;
          var pinRequiredOpen = false;
          var sfxEnabled = true;
          var uiSfxCtx = null;
          try {
            if (window.localStorage && window.localStorage.getItem('tether_sfx') === '0') sfxEnabled = false;
          } catch (e) {}
          if (sfxBtn) sfxBtn.setAttribute('aria-pressed', sfxEnabled ? 'true' : 'false');
          window.__tetherTouchOn = true;

          function hapticPulse(pattern) {
            if (!sfxEnabled) return;
            try { if (navigator.vibrate) navigator.vibrate(pattern); } catch (e) {}
          }

          function playUiSound(kind) {
            if (!sfxEnabled) return;
            if (kind === 'tap') hapticPulse(8);
            else if (kind === 'tab' || kind === 'open') hapticPulse(10);
            else if (kind === 'on') hapticPulse(14);
            else if (kind === 'off' || kind === 'close') hapticPulse(6);
            else if (kind === 'success') hapticPulse([12, 22, 16]);
            else if (kind === 'shutter') hapticPulse([18, 22, 12]);
            else if (kind === 'warn') hapticPulse([22, 28, 22]);
            try {
              var Ctor = window.AudioContext || window.webkitAudioContext;
              if (!Ctor) return;
              if (!uiSfxCtx) uiSfxCtx = new Ctor();
              if (uiSfxCtx.state === 'suspended' && uiSfxCtx.resume) uiSfxCtx.resume().catch(function () {});
              var now = uiSfxCtx.currentTime;
              var tone = function (f0, f1, dur, vol, type, delay) {
                var t = now + (delay || 0);
                var osc = uiSfxCtx.createOscillator();
                var g = uiSfxCtx.createGain();
                osc.type = type || 'sine';
                osc.frequency.setValueAtTime(f0, t);
                if (f1 !== f0) osc.frequency.exponentialRampToValueAtTime(Math.max(40, f1), t + dur);
                g.gain.setValueAtTime(0.0001, t);
                g.gain.linearRampToValueAtTime(vol, t + Math.min(0.008, dur * 0.25));
                g.gain.exponentialRampToValueAtTime(0.0001, t + dur);
                osc.connect(g);
                g.connect(uiSfxCtx.destination);
                osc.start(t);
                osc.stop(t + dur + 0.015);
              };
              if (kind === 'tap') { tone(620, 380, 0.026, 0.055, 'sine', 0); }
              else if (kind === 'tab') { tone(480, 720, 0.038, 0.06, 'triangle', 0); }
              else if (kind === 'on') { tone(520, 680, 0.045, 0.065, 'sine', 0); tone(780, 960, 0.055, 0.055, 'sine', 0.036); }
              else if (kind === 'off') { tone(640, 420, 0.05, 0.055, 'sine', 0); }
              else if (kind === 'open') { tone(440, 660, 0.058, 0.06, 'sine', 0); tone(880, 1020, 0.045, 0.035, 'triangle', 0.025); }
              else if (kind === 'close') { tone(560, 360, 0.045, 0.05, 'sine', 0); }
              else if (kind === 'success') { tone(587, 587, 0.05, 0.06, 'sine', 0); tone(880, 880, 0.06, 0.06, 'sine', 0.045); tone(1175, 1175, 0.09, 0.055, 'sine', 0.09); }
              else if (kind === 'shutter') { tone(1600, 260, 0.032, 0.09, 'triangle', 0); tone(1200, 180, 0.045, 0.08, 'square', 0.048); }
              else if (kind === 'warn') { tone(360, 260, 0.07, 0.07, 'triangle', 0); tone(300, 220, 0.08, 0.06, 'triangle', 0.075); }
            } catch (e) {}
          }

          function triggerCamFlash() {
            if (!camFlash || reducedMotion) return;
            camFlash.className = 'pop';
            window.setTimeout(function () { camFlash.className = ''; }, 55);
          }

          if (sfxBtn && sfxBtn.addEventListener) {
            sfxBtn.addEventListener('click', function () {
              sfxEnabled = !sfxEnabled;
              sfxBtn.setAttribute('aria-pressed', sfxEnabled ? 'true' : 'false');
              try { if (window.localStorage) window.localStorage.setItem('tether_sfx', sfxEnabled ? '1' : '0'); } catch (e) {}
              if (sfxEnabled) playUiSound('on');
              showToast(sfxEnabled ? 'UI sounds ON' : 'UI sounds muted');
            });
          }

          function selectDeckTab(name) {
            activeDeckTab = name || 'deck';
            var tabs = deckTabs ? deckTabs.querySelectorAll('.deck-tab') : [];
            for (var ti = 0; ti < tabs.length; ti++) {
              var on = tabs[ti].getAttribute('data-tab') === activeDeckTab;
              tabs[ti].className = on ? 'deck-tab on' : 'deck-tab';
            }
            var panes = remotePop ? remotePop.querySelectorAll('.deck-pane') : [];
            for (var pi = 0; pi < panes.length; pi++) {
              var match = panes[pi].id === ('pane-' + activeDeckTab);
              panes[pi].className = match ? 'deck-pane on' : 'deck-pane';
            }
            if (activeDeckTab === 'apps') loadWindows();
            else if (activeDeckTab === 'stream') loadSources();
            else if (activeDeckTab === 'drop') loadFileList();
          }

          if (deckTabs && deckTabs.addEventListener) {
            var tabBtns = deckTabs.querySelectorAll('.deck-tab');
            for (var tbi = 0; tbi < tabBtns.length; tbi++) {
              (function (tb) {
                tb.addEventListener('click', function () {
                  playUiSound('tab');
                  selectDeckTab(tb.getAttribute('data-tab'));
                });
              })(tabBtns[tbi]);
            }
          }

          function sendWindowAct(id, action, label) {
            if (!window.fetch) return;
            playUiSound(action === 'close' ? 'warn' : 'tap');
            window.fetch('/window', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ id: id, action: action })
            }).then(function (r) {
              if (r.ok) {
                playUiSound('success');
                showToast(label);
                if (action === 'close' || action === 'minimize') window.setTimeout(loadWindows, 320);
                if (action === 'capture') pollStatus(true);
              } else if (r.status === 403) {
                playUiSound('warn');
                showToast('View-only mode on PC');
              } else {
                showToast('Window action failed');
              }
            }).catch(function () { showToast('PC unreachable'); });
          }

          function loadWindows() {
            if (!winListEl || !window.fetch) return;
            window.fetch('/windows', { cache: 'no-store' }).then(function (r) {
              return r.ok ? r.json() : null;
            }).then(function (data) {
              winListEl.innerHTML = '';
              var wins = data && data.windows ? data.windows : [];
              if (wins.length === 0) {
                winListEl.innerHTML = '<div class="f-row" style="color:var(--faint);">No open app windows detected</div>';
                return;
              }
              for (var i = 0; i < wins.length; i++) {
                (function (w) {
                  var row = document.createElement('div');
                  row.className = 'win-row';
                  var title = document.createElement('div');
                  title.className = 'win-title';
                  title.textContent = w.title || 'Window';
                  var acts = document.createElement('div');
                  acts.className = 'win-acts';
                  var defs = [
                    { a: 'focus', lbl: 'Focus', cls: 'win-act pri', ico: '<polyline points="9 11 12 14 22 4"/>' },
                    { a: 'snap_left', lbl: 'Left', cls: 'win-act', ico: '<rect x="3" y="4" width="8" height="16" rx="1"/><rect x="13" y="4" width="8" height="16" rx="1" opacity="0.35"/>' },
                    { a: 'snap_right', lbl: 'Right', cls: 'win-act', ico: '<rect x="3" y="4" width="8" height="16" rx="1" opacity="0.35"/><rect x="13" y="4" width="8" height="16" rx="1"/>' },
                    { a: 'maximize', lbl: 'Max', cls: 'win-act', ico: '<rect x="4" y="4" width="16" height="16" rx="2"/>' },
                    { a: 'minimize', lbl: 'Min', cls: 'win-act', ico: '<line x1="5" y1="12" x2="19" y2="12"/>' },
                    { a: 'capture', lbl: 'Stream', cls: 'win-act pri', ico: '<polygon points="6 4 20 12 6 20 6 4"/>' },
                    { a: 'close', lbl: 'Close', cls: 'win-act bad', ico: '<line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/>' }
                  ];
                  for (var d = 0; d < defs.length; d++) {
                    (function (def) {
                      var b = document.createElement('button');
                      b.type = 'button';
                      b.className = def.cls;
                      b.innerHTML = '<svg class="ico" viewBox="0 0 24 24">' + def.ico + '</svg>' + def.lbl;
                      b.addEventListener('click', function () {
                        sendWindowAct(w.id, def.a, def.lbl + ': ' + (w.title || 'App'));
                      });
                      acts.appendChild(b);
                    })(defs[d]);
                  }
                  row.appendChild(title);
                  row.appendChild(acts);
                  winListEl.appendChild(row);
                })(wins[i]);
              }
            }).catch(function () {});
          }
          if (winRefreshBtn && winRefreshBtn.addEventListener) {
            winRefreshBtn.addEventListener('click', function () { playUiSound('tap'); loadWindows(); });
          }

          function sendUrlToPc() {
            if (!urlInput || !window.fetch) return;
            var raw = String(urlInput.value || '').trim();
            if (!raw) { showToast('Paste a link first'); return; }
            if (!/^https?:/i.test(raw)) raw = 'ht' + 'tps://' + raw;
            playUiSound('tap');
            window.fetch('/open-url', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ url: raw })
            }).then(function (r) {
              if (r.ok) {
                playUiSound('success');
                urlInput.value = '';
                showToast('Opened link on PC');
              } else if (r.status === 403) {
                playUiSound('warn');
                showToast('View-only mode on PC');
              } else {
                playUiSound('warn');
                showToast('Invalid web link');
              }
            }).catch(function () { showToast('PC unreachable'); });
          }
          if (urlSendBtn && urlSendBtn.addEventListener) urlSendBtn.addEventListener('click', sendUrlToPc);
          if (urlInput && urlInput.addEventListener) {
            urlInput.addEventListener('keydown', function (ev) {
              if (ev.key === 'Enter' || ev.keyCode === 13) { ev.preventDefault(); sendUrlToPc(); }
            });
          }

          if (adaptBtn && adaptBtn.addEventListener) {
            adaptBtn.addEventListener('click', function () {
              var next = !adaptiveOn;
              playUiSound(next ? 'on' : 'off');
              window.fetch('/control', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ adaptive: next })
              }).then(function (r) {
                if (r.ok) {
                  adaptiveOn = next;
                  showToast(next ? 'Auto Wi-Fi quality ON' : 'Auto Wi-Fi quality OFF');
                  pollStatus(true);
                }
              }).catch(function () {});
            });
          }

          if (padSens && padSens.addEventListener) {
            padSens.addEventListener('input', function () {
              var v = Number(padSens.value) || 15;
              padSensScale = v / 15;
              if (padSensVal) padSensVal.textContent = (v / 10).toFixed(1) + 'x';
            });
          }

          var pinAutoTried = false;
          window.__tetherShowPin = function (show) {
            pinRequiredOpen = show === true;
            if (pinRequiredOpen && !pinAutoTried && bridge && bridge.getPairingPin) {
              pinAutoTried = true;
              try {
                var savedPin = String(bridge.getPairingPin() || '').replace(/\D/g, '');
                if (savedPin.length >= 4 && savedPin.length <= 6 && pinInput) {
                  pinInput.value = savedPin;
                  submitPin();
                  return;
                }
              } catch (e) {}
            }
            if (!pinOverlay) return;
            var wasOpen = pinOverlay.className.indexOf('open') >= 0;
            pinOverlay.className = pinRequiredOpen ? 'open' : '';
            if (pinRequiredOpen && !wasOpen && pinInput) {
              pinInput.value = '';
              if (pinErr) pinErr.textContent = '';
              try { pinInput.focus(); } catch (e) {}
            }
          };

          function submitPin() {
            if (!pinInput || !window.fetch) return;
            var val = String(pinInput.value || '').replace(/\D/g, '');
            if (val.length < 4 || val.length > 6) {
              if (pinErr) pinErr.textContent = 'Enter 4-6 digits';
              return;
            }
            if (pinErr) pinErr.textContent = 'Checking...';
            window.fetch('/auth', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ pin: val })
            }).then(function (r) {
              if (r.ok) {
                if (pinErr) pinErr.textContent = '';
                window.__tetherShowPin(false);
                showToast('Unlocked');
                reloadScreen(true);
                pollStatus(true);
              } else if (r.status === 429) {
                if (pinErr) pinErr.textContent = 'Too many tries. Wait and retry.';
              } else {
                if (pinErr) pinErr.textContent = 'Wrong PIN. Try again.';
                pinInput.value = '';
                try { pinInput.focus(); } catch (e) {}
              }
            }).catch(function () {
              if (pinErr) pinErr.textContent = 'PC unreachable.';
            });
          }
          if (pinSubmit && pinSubmit.addEventListener) pinSubmit.addEventListener('click', submitPin);
          if (pinInput && pinInput.addEventListener) {
            pinInput.addEventListener('keydown', function (ev) {
              if (ev.key === 'Enter' || ev.keyCode === 13) { ev.preventDefault(); submitPin(); }
            });
          }

          function applyZoom(scale, nx, ny) {
            zoomScale = scale < 1 ? 1 : (scale > 2.5 ? 2.5 : scale);
            if (zoomScale <= 1.01) { zoomScale = 1; panX = 0; panY = 0; }
            else {
              var maxX = (window.innerWidth * (zoomScale - 1)) / 2;
              var maxY = (window.innerHeight * (zoomScale - 1)) / 2;
              panX = Math.max(-maxX, Math.min(maxX, nx));
              panY = Math.max(-maxY, Math.min(maxY, ny));
            }
            if (screenImg) {
              var tr = zoomScale > 1 ? ('translate(' + Math.round(panX) + 'px,' + Math.round(panY) + 'px) scale(' + zoomScale + ')') : '';
              screenImg.style.webkitTransform = tr;
              screenImg.style.transform = tr;
            }
            if (zoomBadge) zoomBadge.textContent = zoomScale + 'x';
            var zBtns = remotePop ? remotePop.querySelectorAll('[data-z]') : [];
            for (var zi = 0; zi < zBtns.length; zi++) {
              var on = Number(zBtns[zi].getAttribute('data-z')) === zoomScale;
              zBtns[zi].className = on ? 'pop-btn on' : 'pop-btn';
            }
          }

          function probePing() {
            if (!window.fetch || document.hidden || pinRequiredOpen) return;
            var t0 = window.performance && window.performance.now ? window.performance.now() : Date.now();
            window.fetch('/ping', { cache: 'no-store' }).then(function (r) {
              if (!r.ok) return;
              var t1 = window.performance && window.performance.now ? window.performance.now() : Date.now();
              lastRttMs = Math.max(1, Math.round(t1 - t0));
            }).catch(function () {});
          }
          probePing();
          window.setInterval(probePing, 4000);

          function loadSources() {
            if (!srcSelect || !window.fetch) return;
            window.fetch('/sources', { cache: 'no-store' }).then(function (r) {
              if (!r.ok) return null;
              return r.json();
            }).then(function (data) {
              if (!data || !data.sources) return;
              srcSelect.innerHTML = '';
              for (var i = 0; i < data.sources.length; i++) {
                var item = data.sources[i];
                var opt = document.createElement('option');
                opt.value = item.id;
                opt.textContent = (item.kind === 'window' ? '[App] ' : '[Screen] ') + item.label;
                if (item.id === data.activeId) opt.selected = true;
                srcSelect.appendChild(opt);
              }
            }).catch(function () {});
          }
          if (srcSelect && srcSelect.addEventListener) {
            srcSelect.addEventListener('change', function () {
              var id = srcSelect.value;
              if (!id) return;
              window.fetch('/control', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ source: id })
              }).then(function (r) {
                if (r.ok) { showToast('Switched capture source'); pollStatus(true); }
              }).catch(function () {});
            });
          }

          function formatSz(b) {
            var n = Number(b) || 0;
            if (n < 1024) return n + ' B';
            if (n < 1024 * 1024) return Math.round(n / 1024) + ' KB';
            return (n / (1024 * 1024)).toFixed(1) + ' MB';
          }

          function loadFileList() {
            if (!fileListEl || !window.fetch) return;
            window.fetch('/files', { cache: 'no-store' }).then(function (r) { return r.ok ? r.json() : null; }).then(function (data) {
              fileListEl.innerHTML = '';
              var files = data && data.files ? data.files : [];
              if (fileBadgeEl) fileBadgeEl.textContent = String(files.length);
              if (files.length === 0) {
                fileListEl.innerHTML = '<div class="f-row" style="color:var(--faint);">No shared files yet</div>';
                return;
              }
              for (var i = 0; i < files.length; i++) {
                (function (f) {
                  var row = document.createElement('div');
                  row.className = 'f-row';
                  var a = document.createElement('a');
                  a.href = '/files/download?name=' + encodeURIComponent(f.name);
                  a.setAttribute('download', f.name);
                  a.textContent = f.name;
                  var sz = document.createElement('span');
                  sz.className = 'f-sz';
                  sz.textContent = formatSz(f.size);
                  var del = document.createElement('button');
                  del.className = 'f-del';
                  del.type = 'button';
                  del.textContent = 'x';
                  del.title = 'Remove file';
                  del.addEventListener('click', function () {
                    window.fetch('/files/delete?name=' + encodeURIComponent(f.name), { method: 'POST' }).then(function (r) {
                      if (r.ok) { showToast('Removed ' + f.name); loadFileList(); pollStatus(true); }
                    }).catch(function () {});
                  });
                  row.appendChild(a);
                  row.appendChild(sz);
                  row.appendChild(del);
                  fileListEl.appendChild(row);
                })(files[i]);
              }
            }).catch(function () {});
          }

          if (shotBtn && shotBtn.addEventListener) {
            shotBtn.addEventListener('click', function () {
              shotBtn.disabled = true;
              playUiSound('shutter');
              triggerCamFlash();
              window.fetch('/screenshot', { method: 'POST' }).then(function (r) { return r.json(); }).then(function (d) {
                shotBtn.disabled = false;
                if (d && d.ok && d.name) {
                  showToast('Saved: ' + d.name);
                  if (fileListEl) { fileListEl.className = 'open'; loadFileList(); }
                  pollStatus(true);
                } else {
                  playUiSound('warn');
                  showToast('Screenshot unavailable');
                }
              }).catch(function () { shotBtn.disabled = false; playUiSound('warn'); showToast('Screenshot failed'); });
            });
          }
          if (fileSendBtn && filePick) {
            fileSendBtn.addEventListener('click', function () { filePick.value = ''; filePick.click(); });
            filePick.addEventListener('change', function () {
              var f = filePick.files && filePick.files[0];
              if (!f) return;
              showToast('Sending ' + f.name + '...');
              var enc = encodeURIComponent(f.name);
              window.fetch('/files/upload?name=' + enc, {
                method: 'POST',
                headers: { 'X-File-Name': enc, 'Content-Type': 'application/octet-stream' },
                body: f
              }).then(function (r) { return r.json(); }).then(function (d) {
                if (d && d.ok) {
                  showToast('Sent to PC: ' + d.name);
                  if (fileListEl && fileListEl.className.indexOf('open') >= 0) loadFileList();
                  pollStatus(true);
                } else {
                  showToast((d && d.error) ? d.error : 'Upload failed');
                }
              }).catch(function () { showToast('Upload failed'); });
            });
          }
          if (filesToggleBtn && fileListEl) {
            filesToggleBtn.addEventListener('click', function () {
              var open = fileListEl.className.indexOf('open') < 0;
              playUiSound(open ? 'open' : 'close');
              fileListEl.className = open ? 'open' : '';
              if (open) loadFileList();
            });
          }

          function showToast(msg) {
            if (!toastEl || !msg) return;
            toastEl.textContent = msg;
            toastEl.className = 'show';
            if (toastTimer) window.clearTimeout(toastTimer);
            toastTimer = window.setTimeout(function () { toastEl.className = ''; }, 2200);
          }

          function pulseTap(cx, cy) {
            if (!tapRing || reducedMotion) return;
            tapRing.style.left = cx + 'px';
            tapRing.style.top = cy + 'px';
            tapRing.className = 'show';
            if (ringTimer) window.clearTimeout(ringTimer);
            ringTimer = window.setTimeout(function () { tapRing.className = ''; }, 240);
          }

          function sendInput(payload, quiet) {
            if (!window.fetch) return;
            window.fetch('/input', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify(payload)
            }).then(function (r) {
              if (r.status === 403 && !quiet) showToast('View-only mode on PC');
            }).catch(function () {});
          }

          function syncTouchUi() {
            var active = touchEnabled && pcInputAllowed;
            window.__tetherTouchOn = active;
            if (touchBtn) touchBtn.setAttribute('aria-pressed', active ? 'true' : 'false');
            if (screenImg) {
              var cls = [];
              if (active) cls.push(touchMode === 'laser' ? 'laser-on' : 'touch-on');
              if (isPanning) cls.push('panning');
              screenImg.className = cls.join(' ');
            }
            if (laserDot && (!active || touchMode !== 'laser')) laserDot.className = '';
          }

          function setTouchMode(tm, quiet) {
            touchMode = tm || 'click';
            var tBtns = remotePop ? remotePop.querySelectorAll('[data-tm]') : [];
            for (var ti = 0; ti < tBtns.length; ti++) {
              tBtns[ti].className = tBtns[ti].getAttribute('data-tm') === touchMode ? 'pop-btn on' : 'pop-btn';
            }
            if (tmBadge) {
              tmBadge.textContent = touchMode === 'draw' ? 'Draw' : (touchMode === 'laser' ? 'Laser' : (touchMode === 'scroll' ? 'Scroll' : 'Click'));
            }
            if (inkCanvas) {
              if (touchMode === 'draw') {
                resizeInkCanvas();
                inkCanvas.className = 'active';
                if (inkBar) inkBar.className = 'open';
                closePanels(null);
              } else {
                inkCanvas.className = '';
                if (inkBar) inkBar.className = '';
              }
            }
            syncTouchUi();
            if (!quiet) {
              var lbl = touchMode === 'draw' ? 'Live Draw / Annotate' : (touchMode === 'laser' ? 'Laser Pointer' : (touchMode === 'scroll' ? '1-Finger Scroll' : 'Direct Click'));
              showToast('Touch mode: ' + lbl);
            }
          }

          function setZenMode(on) {
            zenOn = on === true;
            var rootCls = document.documentElement.className.replace(/\bzen\b/g, '').trim();
            document.documentElement.className = zenOn ? (rootCls ? rootCls + ' zen' : 'zen') : rootCls;
            if (zenBtn) zenBtn.setAttribute('aria-pressed', zenOn ? 'true' : 'false');
            if (zenOn) closePanels(null);
            playUiSound(zenOn ? 'on' : 'off');
            showToast(zenOn ? 'Zen Mode ON (3-finger tap to exit)' : 'Zen Mode OFF');
          }

          function applyVibe(mode, quiet) {
            var m = String(mode || '').toLowerCase();
            var ctrl = null;
            if (m === 'gaming') { ctrl = { quality: 'smooth', adaptive: true, sound: true }; setTouchMode('click', true); if (zenOn) setZenMode(false); }
            else if (m === 'cinema') { ctrl = { quality: 'sharp', sound: true }; setTouchMode('click', true); setZenMode(true); }
            else if (m === 'study') { ctrl = { quality: 'sharp', adaptive: true }; setTouchMode('scroll', true); if (zenOn) setZenMode(false); }
            else if (m === 'present') { ctrl = { quality: 'balanced', adaptive: true }; setTouchMode('laser', true); if (zenOn) setZenMode(false); }
            else return;

            var vBtns = remotePop ? remotePop.querySelectorAll('[data-vibe]') : [];
            for (var vi = 0; vi < vBtns.length; vi++) {
              vBtns[vi].className = vBtns[vi].getAttribute('data-vibe') === m ? 'pop-btn vibe-btn on' : 'pop-btn vibe-btn';
            }
            var nice = m.charAt(0).toUpperCase() + m.slice(1);
            if (vibeBadge) vibeBadge.textContent = nice;
            if (!quiet) { playUiSound('success'); showToast(nice + ' vibe active'); }
            if (window.fetch && ctrl) {
              window.fetch('/control', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(ctrl)
              }).then(function () { pollStatus(true); }).catch(function () {});
            }
          }

          function paintPcVol(vol, muted) {
            if (!pcVolSlider || !pcVolTxt) return;
            var v = Math.max(0, Math.min(100, Math.round(Number(vol) || 0)));
            pcVolSlider.value = String(v);
            pcVolSlider.style.background = 'linear-gradient(90deg, var(--rose) ' + v + '%, var(--track) ' + v + '%)';
            pcVolTxt.textContent = muted ? 'Mute' : (v + '%');
            if (pcMuteBtn) pcMuteBtn.className = muted ? 'muted' : '';
          }

          function postPcVol(payload) {
            if (!window.fetch) return;
            window.fetch('/volume', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify(payload)
            }).then(function (r) {
              if (r.status === 403) { playUiSound('warn'); showToast('View-only mode on PC'); return null; }
              return r.ok ? r.json() : null;
            }).then(function (d) {
              if (d && d.ok) {
                pcMutedState = d.muted === true;
                if (!pcVolDragging) paintPcVol(d.volume, pcMutedState);
              }
            }).catch(function () {});
          }

          if (pcVolSlider && pcVolSlider.addEventListener) {
            pcVolSlider.addEventListener('pointerdown', function () { pcVolDragging = true; });
            pcVolSlider.addEventListener('pointerup', function () { pcVolDragging = false; });
            pcVolSlider.addEventListener('touchstart', function () { pcVolDragging = true; }, { passive: true });
            pcVolSlider.addEventListener('touchend', function () { pcVolDragging = false; });
            pcVolSlider.addEventListener('input', function () {
              var v = Number(pcVolSlider.value) || 0;
              paintPcVol(v, false);
              var now = Date.now();
              if (now - pcVolLastPost >= 75) {
                pcVolLastPost = now;
                postPcVol({ volume: v });
              }
            });
            pcVolSlider.addEventListener('change', function () {
              pcVolDragging = false;
              var v = Number(pcVolSlider.value) || 0;
              paintPcVol(v, false);
              postPcVol({ volume: v });
            });
          }
          if (pcMuteBtn && pcMuteBtn.addEventListener) {
            pcMuteBtn.addEventListener('click', function () {
              pcMutedState = !pcMutedState;
              playUiSound(pcMutedState ? 'off' : 'on');
              paintPcVol(Number(pcVolSlider ? pcVolSlider.value : 0), pcMutedState);
              postPcVol({ muted: pcMutedState });
            });
          }

          function resizeInkCanvas() {
            if (!inkCanvas || !inkCtx) return;
            var dpr = Math.min(window.devicePixelRatio || 1, 2);
            var w = window.innerWidth || 1280;
            var h = window.innerHeight || 720;
            if (inkCanvas.width !== Math.round(w * dpr) || inkCanvas.height !== Math.round(h * dpr)) {
              inkCanvas.width = Math.round(w * dpr);
              inkCanvas.height = Math.round(h * dpr);
              inkCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
              redrawInk();
            }
          }

          function redrawInk() {
            if (!inkCanvas || !inkCtx) return;
            var w = window.innerWidth || 1280;
            var h = window.innerHeight || 720;
            inkCtx.clearRect(0, 0, w, h);
            for (var si = 0; si < inkStrokes.length; si++) {
              var s = inkStrokes[si];
              if (!s.pts || s.pts.length < 2) continue;
              inkCtx.save();
              inkCtx.strokeStyle = s.color;
              inkCtx.lineWidth = 4;
              inkCtx.lineCap = 'round';
              inkCtx.lineJoin = 'round';
              inkCtx.shadowColor = s.color;
              inkCtx.shadowBlur = 10;
              inkCtx.beginPath();
              inkCtx.moveTo(s.pts[0].x, s.pts[0].y);
              for (var pi = 1; pi < s.pts.length; pi++) {
                inkCtx.lineTo(s.pts[pi].x, s.pts[pi].y);
              }
              inkCtx.stroke();
              inkCtx.restore();
            }
          }

          if (inkCanvas && inkCanvas.addEventListener) {
            var startInk = function (cx, cy) {
              resizeInkCanvas();
              inkDrawing = true;
              inkCur = { color: inkColor, pts: [{ x: cx, y: cy }, { x: cx + 0.5, y: cy + 0.5 }] };
              inkStrokes.push(inkCur);
              redrawInk();
            };
            var moveInk = function (cx, cy) {
              if (!inkDrawing || !inkCur) return;
              inkCur.pts.push({ x: cx, y: cy });
              redrawInk();
            };
            var endInk = function () { inkDrawing = false; inkCur = null; };
            inkCanvas.addEventListener('touchstart', function (ev) {
              if (touchMode !== 'draw' || ev.touches.length !== 1) return;
              startInk(ev.touches[0].clientX, ev.touches[0].clientY);
              ev.preventDefault();
            }, { passive: false });
            inkCanvas.addEventListener('touchmove', function (ev) {
              if (!inkDrawing || ev.touches.length !== 1) return;
              moveInk(ev.touches[0].clientX, ev.touches[0].clientY);
              ev.preventDefault();
            }, { passive: false });
            inkCanvas.addEventListener('touchend', endInk);
            inkCanvas.addEventListener('mousedown', function (ev) {
              if (touchMode !== 'draw') return;
              startInk(ev.clientX, ev.clientY);
            });
            inkCanvas.addEventListener('mousemove', function (ev) {
              if (inkDrawing) moveInk(ev.clientX, ev.clientY);
            });
            window.addEventListener('mouseup', endInk);
            window.addEventListener('resize', resizeInkCanvas);
          }

          if (inkBar) {
            var inkDots = inkBar.querySelectorAll('.ink-dot');
            for (var idi = 0; idi < inkDots.length; idi++) {
              (function (dot) {
                dot.addEventListener('click', function () {
                  playUiSound('tap');
                  inkColor = dot.getAttribute('data-ink') || '#FF4D7D';
                  for (var j = 0; j < inkDots.length; j++) inkDots[j].className = inkDots[j] === dot ? 'ink-dot on' : 'ink-dot';
                });
              })(inkDots[idi]);
            }
          }
          if (inkUndo && inkUndo.addEventListener) {
            inkUndo.addEventListener('click', function () { playUiSound('tap'); inkStrokes.pop(); redrawInk(); });
          }
          if (inkClear && inkClear.addEventListener) {
            inkClear.addEventListener('click', function () { playUiSound('off'); inkStrokes = []; redrawInk(); });
          }
          if (inkDone && inkDone.addEventListener) {
            inkDone.addEventListener('click', function () { playUiSound('success'); setTouchMode('click', false); });
          }

          function buildCmdCatalog(q) {
            var query = String(q || '').trim().toLowerCase();
            var base = [
              { title: 'Vibe: Gaming (60fps + Sound)', sub: 'Vibe', ico: '<polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/>', run: function () { applyVibe('gaming', false); } },
              { title: 'Vibe: Cinema (1080p + Zen)', sub: 'Vibe', ico: '<rect x="2" y="4" width="20" height="16" rx="2"/><polygon points="10 9 15 12 10 15 10 9"/>', run: function () { applyVibe('cinema', false); } },
              { title: 'Vibe: Study (1080p + Scroll)', sub: 'Vibe', ico: '<path d="M2 3h6a4 4 0 0 1 4 4v14a3 3 0 0 0-3-3H2z"/><path d="M22 3h-6a4 4 0 0 0-4 4v14a3 3 0 0 1 3-3h7z"/>', run: function () { applyVibe('study', false); } },
              { title: 'Vibe: Present (Laser Pointer)', sub: 'Vibe', ico: '<circle cx="12" cy="12" r="4"/>', run: function () { applyVibe('present', false); } },
              { title: 'Draw / Annotate Live Screen', sub: 'Mode', ico: '<path d="M12 20h9"/><path d="M16.5 3.5a2.12 2.12 0 0 1 3 3L7 19l-4 1 1-4L16.5 3.5z"/>', run: function () { setTouchMode('draw', false); } },
              { title: zenOn ? 'Exit Zen Mode' : 'Enter Zen Mode (Hide HUD)', sub: 'View', ico: '<path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/><circle cx="12" cy="12" r="3"/>', run: function () { setZenMode(!zenOn); } },
              { title: 'Take Full-Res PC Screenshot', sub: 'Capture', ico: '<path d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z"/><circle cx="12" cy="13" r="4"/>', run: function () { if (shotBtn) shotBtn.click(); } },
              { title: 'Copy PC Clipboard to Tablet', sub: 'Clip', ico: '<path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/>', run: function () { if (clipPullBtn) clipPullBtn.click(); } },
              { title: 'Open Task Manager (Ctrl+Shift+Esc)', sub: 'Macro', ico: '<polyline points="22 12 18 12 15 21 9 3 6 12 2 12"/>', run: function () { sendInput({ type: 'shortcut', key: 'task_mgr' }, false); showToast('Task Manager'); } },
              { title: 'Show Desktop (Win+D)', sub: 'Macro', ico: '<rect x="2" y="4" width="20" height="14" rx="2"/>', run: function () { sendInput({ type: 'shortcut', key: 'win_d' }, false); showToast('Desktop'); } },
              { title: 'Mute / Unmute PC Speakers', sub: 'Audio', ico: '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/>', run: function () { if (pcMuteBtn) pcMuteBtn.click(); } },
              { title: 'Reset Zoom to 1x', sub: 'Zoom', ico: '<circle cx="11" cy="11" r="7"/>', run: function () { applyZoom(1, 0, 0); showToast('Zoom: 1x'); } },
              { title: 'Zoom In to 1.5x', sub: 'Zoom', ico: '<circle cx="11" cy="11" r="7"/>', run: function () { applyZoom(1.5, panX, panY); showToast('Zoom: 1.5x'); } },
              { title: 'Turn Off PC Monitor', sub: 'Power', ico: '<path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z"/>', run: function () { sendInput({ type: 'shortcut', key: 'monitor_off' }, false); showToast('Screen Off'); } }
            ];
            for (var wi = 0; wi < cachedWindows.length; wi++) {
              (function (w) {
                base.push({
                  title: 'Focus App: ' + (w.title || 'Window'),
                  sub: 'Window',
                  ico: '<rect x="3" y="3" width="18" height="18" rx="2"/>',
                  run: function () { sendWindowAct(w.id, 'focus', 'Focus: ' + (w.title || 'App')); }
                });
                base.push({
                  title: 'Stream Only: ' + (w.title || 'Window'),
                  sub: 'Capture',
                  ico: '<polygon points="6 4 20 12 6 20 6 4"/>',
                  run: function () { sendWindowAct(w.id, 'capture', 'Stream: ' + (w.title || 'App')); }
                });
              })(cachedWindows[wi]);
            }
            var out = [];
            if (query && query.indexOf('.') > 0 && query.indexOf(' ') < 0) {
              var rawUrl = /^https?:/i.test(query) ? query : ('ht' + 'tps://' + query);
              out.push({
                title: 'Open link on PC: ' + query,
                sub: 'URL',
                ico: '<path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"/><polyline points="15 3 21 3 21 9"/>',
                run: function () {
                  window.fetch('/open-url', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ url: rawUrl })
                  }).then(function (r) { showToast(r.ok ? 'Opened link on PC' : 'Invalid web link'); }).catch(function () {});
                }
              });
            }
            for (var i = 0; i < base.length; i++) {
              if (!query || (base[i].title + ' ' + base[i].sub).toLowerCase().indexOf(query) >= 0) {
                out.push(base[i]);
              }
            }
            return out;
          }

          function renderCmdList() {
            if (!cmdList) return;
            cmdItems = buildCmdCatalog(cmdInput ? cmdInput.value : '');
            if (cmdSel >= cmdItems.length) cmdSel = 0;
            cmdList.innerHTML = '';
            if (cmdItems.length === 0) {
              cmdList.innerHTML = '<div class="f-row" style="color:var(--faint);padding:10px;">No matching commands</div>';
              return;
            }
            for (var i = 0; i < cmdItems.length; i++) {
              (function (idx, item) {
                var b = document.createElement('button');
                b.type = 'button';
                b.className = idx === cmdSel ? 'cmd-item sel' : 'cmd-item';
                b.innerHTML = '<svg class="ico" viewBox="0 0 24 24">' + item.ico + '</svg><span></span><span class="cmd-sub"></span>';
                b.querySelector('span').textContent = item.title;
                b.querySelector('.cmd-sub').textContent = item.sub;
                b.addEventListener('click', function () {
                  closeCmdPalette();
                  playUiSound('tap');
                  item.run();
                });
                cmdList.appendChild(b);
              })(i, cmdItems[i]);
            }
          }

          function openCmdPalette() {
            if (!cmdOverlay) return;
            cmdOpen = true;
            cmdSel = 0;
            closePanels(null);
            playUiSound('open');
            cmdOverlay.className = 'open';
            if (cmdInput) { cmdInput.value = ''; try { cmdInput.focus(); } catch (e) {} }
            renderCmdList();
            if (window.fetch) {
              window.fetch('/windows', { cache: 'no-store' }).then(function (r) { return r.ok ? r.json() : null; }).then(function (d) {
                cachedWindows = (d && d.windows) ? d.windows : [];
                if (cmdOpen) renderCmdList();
              }).catch(function () {});
            }
          }

          function closeCmdPalette() {
            if (!cmdOverlay || !cmdOpen) return;
            cmdOpen = false;
            playUiSound('close');
            cmdOverlay.className = '';
          }

          if (cmdBtn && cmdBtn.addEventListener) cmdBtn.addEventListener('click', openCmdPalette);
          if (zenBtn && zenBtn.addEventListener) zenBtn.addEventListener('click', function () { setZenMode(!zenOn); });
          if (zenExit && zenExit.addEventListener) zenExit.addEventListener('click', function () { setZenMode(false); });
          if (cmdOverlay && cmdOverlay.addEventListener) {
            cmdOverlay.addEventListener('click', function (ev) { if (ev.target === cmdOverlay) closeCmdPalette(); });
          }
          if (cmdInput && cmdInput.addEventListener) {
            cmdInput.addEventListener('input', function () { cmdSel = 0; renderCmdList(); });
            cmdInput.addEventListener('keydown', function (ev) {
              var k = ev.key || '';
              if (k === 'Escape' || ev.keyCode === 27) { ev.preventDefault(); closeCmdPalette(); }
              else if (k === 'ArrowDown' || ev.keyCode === 40) { ev.preventDefault(); if (cmdItems.length) { cmdSel = (cmdSel + 1) % cmdItems.length; renderCmdList(); } }
              else if (k === 'ArrowUp' || ev.keyCode === 38) { ev.preventDefault(); if (cmdItems.length) { cmdSel = (cmdSel - 1 + cmdItems.length) % cmdItems.length; renderCmdList(); } }
              else if (k === 'Enter' || ev.keyCode === 13) {
                ev.preventDefault();
                if (cmdItems[cmdSel]) {
                  var chosen = cmdItems[cmdSel];
                  closeCmdPalette();
                  playUiSound('tap');
                  chosen.run();
                }
              }
            });
          }
          if (document.addEventListener) {
            document.addEventListener('keydown', function (ev) {
              if ((ev.ctrlKey || ev.metaKey) && String(ev.key || '').toLowerCase() === 'k') {
                ev.preventDefault();
                if (cmdOpen) closeCmdPalette(); else openCmdPalette();
              } else if ((ev.key === 'Escape' || ev.keyCode === 27) && cmdOpen) {
                closeCmdPalette();
              }
            });
          }

          function anyPanelOpen() {
            return pinRequiredOpen || cmdOpen ||
              (remotePop && remotePop.className.indexOf('open') >= 0) ||
              (kbBar && kbBar.className.indexOf('open') >= 0) ||
              (padOverlay && padOverlay.className.indexOf('open') >= 0);
          }

          function closePanels(except) {
            if (remotePop && except !== remotePop) { remotePop.className = 'panel-pop'; if (remoteBtn) remoteBtn.setAttribute('aria-pressed', 'false'); }
            if (kbBar && except !== kbBar) { kbBar.className = 'panel-pop'; if (kbBtn) kbBtn.setAttribute('aria-pressed', 'false'); }
            if (padOverlay && except !== padOverlay) { padOverlay.className = 'panel-pop'; if (padBtn) padBtn.setAttribute('aria-pressed', 'false'); }
          }

          function togglePanel(panel, btn, focusEl) {
            if (!panel) return;
            var opening = panel.className.indexOf('open') < 0;
            playUiSound(opening ? 'open' : 'close');
            closePanels(opening ? panel : null);
            panel.className = opening ? 'panel-pop open' : 'panel-pop';
            if (btn) btn.setAttribute('aria-pressed', opening ? 'true' : 'false');
            if (opening && focusEl) { try { focusEl.focus(); } catch (e) {} }
            wake();
          }

          window.__tetherSyncProState = function (st) {
            if (!st) return;
            pcInputAllowed = st.inputEnabled !== false;
            syncTouchUi();
            var q = (st.quality || 'balanced').toLowerCase();
            if (qActiveBadge) {
              var eq = st.effectiveQuality ? (' Q' + st.effectiveQuality) : '';
              qActiveBadge.textContent = (q === 'sharp' ? '1080p' : (q === 'smooth' ? '60fps' : (q === 'low' ? '540p' : '720p'))) + eq;
            }
            adaptiveOn = st.adaptiveQuality !== false;
            if (adaptBtn) {
              adaptBtn.className = adaptiveOn ? 'pop-btn on' : 'pop-btn';
              var albl = adaptBtn.querySelector('.lbl');
              if (albl) albl.textContent = adaptiveOn ? 'Auto Wi-Fi: ON' : 'Auto Wi-Fi: OFF';
            }
            if (fileBadgeEl && typeof st.fileCount === 'number') {
              fileBadgeEl.textContent = String(st.fileCount);
            }
            if (typeof st.cpuPct === 'number') {
              var c = Math.max(0, Math.min(100, Math.round(st.cpuPct)));
              if (sysCpuVal) sysCpuVal.textContent = c + '%';
              if (sysCpuBar) sysCpuBar.style.width = c + '%';
            }
            if (typeof st.ramPct === 'number') {
              var rm = Math.max(0, Math.min(100, Math.round(st.ramPct)));
              var gb = (typeof st.ramUsedGb === 'number' && typeof st.ramTotalGb === 'number' && st.ramTotalGb > 0)
                ? (' (' + st.ramUsedGb.toFixed(1) + '/' + st.ramTotalGb.toFixed(0) + 'G)') : '';
              if (sysRamVal) sysRamVal.textContent = rm + '%' + gb;
              if (sysRamBar) sysRamBar.style.width = rm + '%';
            }
            if (sysPwrVal) {
              if (typeof st.batteryPct === 'number' && st.batteryPct >= 0) {
                sysPwrVal.textContent = (st.onAc ? 'AC ' : 'Battery ') + st.batteryPct + '%';
              } else {
                sysPwrVal.textContent = st.onAc === false ? 'Battery' : 'AC Power';
              }
            }
            if (typeof st.pcVol === 'number' && st.pcVol >= 0 && !pcVolDragging) {
              pcMutedState = st.pcMuted === true;
              paintPcVol(st.pcVol, pcMutedState);
            }
            if (netStatEl) {
              var parts = [];
              if (st.fps >= 1) parts.push(Math.round(st.fps) + 'fps');
              if (lastRttMs > 0) parts.push(lastRttMs + 'ms');
              if (typeof st.cpuPct === 'number' && st.cpuPct > 0) parts.push('CPU ' + Math.round(st.cpuPct) + '%');
              else if (st.screenHeight) parts.push(st.screenHeight + 'p');
              netStatEl.textContent = parts.join(' \u00b7 ');
            }
            var qBtns = remotePop ? remotePop.querySelectorAll('[data-q]') : [];
            for (var i = 0; i < qBtns.length; i++) {
              var on = qBtns[i].getAttribute('data-q') === q;
              qBtns[i].className = on ? 'pop-btn on' : 'pop-btn';
            }
          };

          if (touchBtn && touchBtn.addEventListener) {
            touchBtn.addEventListener('click', function () {
              if (!pcInputAllowed) { playUiSound('warn'); showToast('Enable Remote control on PC first'); return; }
              touchEnabled = !touchEnabled;
              playUiSound(touchEnabled ? 'on' : 'off');
              syncTouchUi();
              showToast(touchEnabled ? 'Touch control ON' : 'Touch control OFF');
            });
          }
          if (kbBtn && kbBtn.addEventListener) {
            kbBtn.addEventListener('click', function () { togglePanel(kbBar, kbBtn, kbInput); });
          }
          if (kbClose && kbClose.addEventListener) {
            kbClose.addEventListener('click', function () { playUiSound('close'); closePanels(null); });
          }
          if (padBtn && padBtn.addEventListener) {
            padBtn.addEventListener('click', function () { togglePanel(padOverlay, padBtn, null); });
          }
          if (padClose && padClose.addEventListener) {
            padClose.addEventListener('click', function () { playUiSound('close'); closePanels(null); });
          }
          if (remoteBtn && remoteBtn.addEventListener) {
            remoteBtn.addEventListener('click', function () {
              var willOpen = remotePop && remotePop.className.indexOf('open') < 0;
              togglePanel(remotePop, remoteBtn, null);
              if (willOpen) {
                if (activeDeckTab === 'apps') loadWindows();
                else if (activeDeckTab === 'stream') loadSources();
                else if (activeDeckTab === 'drop') loadFileList();
              }
            });
          }

          function sendKbInput(withEnter) {
            if (!kbInput) return;
            var txt = kbInput.value;
            if (txt) {
              sendInput({ type: 'text', text: txt }, false);
              kbInput.value = '';
              if (withEnter) sendInput({ type: 'key', key: 'enter' }, true);
            } else if (withEnter) {
              sendInput({ type: 'key', key: 'enter' }, false);
            }
          }
          if (kbSend && kbSend.addEventListener) kbSend.addEventListener('click', function () { playUiSound('tap'); sendKbInput(false); });
          if (kbInput && kbInput.addEventListener) {
            kbInput.addEventListener('keydown', function (ev) {
              if (ev.key === 'Enter' || ev.keyCode === 13) {
                ev.preventDefault();
                sendKbInput(true);
              }
            });
          }

          // Wire shortcut, special key, quality, zoom, and touch-mode buttons inside #remotePop and #kbKeys
          var allBtns = document.querySelectorAll('#remotePop button, #kbKeys button');
          for (var bi = 0; bi < allBtns.length; bi++) {
            (function (el) {
              var sc = el.getAttribute('data-sc');
              var k = el.getAttribute('data-k');
              var q = el.getAttribute('data-q');
              var z = el.getAttribute('data-z');
              var tm = el.getAttribute('data-tm');
              var vb = el.getAttribute('data-vibe');
              if (vb) {
                el.addEventListener('click', function () {
                  applyVibe(vb, false);
                });
              } else if (sc) {
                el.addEventListener('click', function () {
                  playUiSound('tap');
                  sendInput({ type: 'shortcut', key: sc }, false);
                  showToast(el.textContent.trim());
                });
              } else if (k) {
                el.addEventListener('click', function () {
                  playUiSound('tap');
                  sendInput({ type: 'key', key: k }, false);
                });
              } else if (q) {
                el.addEventListener('click', function () {
                  playUiSound('tab');
                  window.fetch('/control', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ quality: q })
                  }).then(function (r) {
                    if (r.ok) { showToast('Quality: ' + el.textContent.trim()); pollStatus(true); }
                  }).catch(function () {});
                });
              } else if (z) {
                el.addEventListener('click', function () {
                  playUiSound('tab');
                  applyZoom(Number(z), panX, panY);
                  showToast('Zoom: ' + z + 'x');
                });
              } else if (tm) {
                el.addEventListener('click', function () {
                  playUiSound('on');
                  setTouchMode(tm, false);
                });
              }
            })(allBtns[bi]);
          }

          if (lockPcBtn && lockPcBtn.addEventListener) {
            lockPcBtn.addEventListener('click', function () {
              var lbl = lockPcBtn.querySelector('.lbl');
              var now = Date.now();
              if (now > lockArmedUntil) {
                playUiSound('warn');
                lockArmedUntil = now + 3200;
                if (lbl) lbl.textContent = 'Confirm Lock';
                window.setTimeout(function () {
                  if (Date.now() >= lockArmedUntil && lbl) lbl.textContent = 'Lock PC';
                }, 3300);
                return;
              }
              lockArmedUntil = 0;
              if (lbl) lbl.textContent = 'Lock PC';
              playUiSound('off');
              sendInput({ type: 'shortcut', key: 'lock_pc' }, false);
              showToast('Locking PC...');
            });
          }
          if (sleepPcBtn && sleepPcBtn.addEventListener) {
            sleepPcBtn.addEventListener('click', function () {
              var lbl = sleepPcBtn.querySelector('.lbl');
              var now = Date.now();
              if (now > sleepArmedUntil) {
                playUiSound('warn');
                sleepArmedUntil = now + 3200;
                if (lbl) lbl.textContent = 'Confirm Sleep';
                window.setTimeout(function () {
                  if (Date.now() >= sleepArmedUntil && lbl) lbl.textContent = 'Sleep';
                }, 3300);
                return;
              }
              sleepArmedUntil = 0;
              if (lbl) lbl.textContent = 'Sleep';
              playUiSound('off');
              sendInput({ type: 'shortcut', key: 'sleep_pc' }, false);
              showToast('Putting PC to sleep...');
            });
          }

          function copyLocally(text) {
            if (bridge && bridge.setClipboardText) {
              try { bridge.setClipboardText(text); return true; } catch (e) {}
            }
            if (navigator.clipboard && navigator.clipboard.writeText) {
              try { navigator.clipboard.writeText(text); return true; } catch (e) {}
            }
            try {
              var ta = document.createElement('textarea');
              ta.value = text;
              ta.style.position = 'fixed';
              ta.style.opacity = '0';
              document.body.appendChild(ta);
              ta.select();
              document.execCommand('copy');
              document.body.removeChild(ta);
              return true;
            } catch (e) { return false; }
          }

          function pushClipToPc(text) {
            window.fetch('/clipboard', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ text: text })
            }).then(function (r) {
              showToast(r.ok ? 'Clipboard sent to PC' : 'Could not write PC clipboard');
            }).catch(function () { showToast('Clipboard sync failed'); });
          }

          if (clipPullBtn && clipPullBtn.addEventListener) {
            clipPullBtn.addEventListener('click', function () {
              playUiSound('tap');
              window.fetch('/clipboard', { cache: 'no-store' }).then(function (r) { return r.json(); }).then(function (d) {
                var txt = (d && d.text) ? String(d.text) : '';
                if (!txt) { showToast('PC clipboard is empty'); return; }
                copyLocally(txt);
                playUiSound('success');
                showToast('Copied from PC (' + txt.length + ' chars)');
              }).catch(function () { showToast('Clipboard read failed'); });
            });
          }
          if (clipPushBtn && clipPushBtn.addEventListener) {
            clipPushBtn.addEventListener('click', function () {
              playUiSound('tap');
              if (bridge && bridge.getClipboardText) {
                try {
                  var nativeClip = String(bridge.getClipboardText() || '');
                  if (nativeClip) { pushClipToPc(nativeClip); return; }
                } catch (e) {}
              }
              if (navigator.clipboard && navigator.clipboard.readText) {
                navigator.clipboard.readText().then(function (txt) {
                  if (txt) pushClipToPc(txt);
                  else if (clipManualRow) { clipManualRow.className = 'open'; if (clipInput) clipInput.focus(); }
                }).catch(function () {
                  if (clipManualRow) { clipManualRow.className = 'open'; if (clipInput) clipInput.focus(); }
                });
              } else if (clipManualRow) {
                clipManualRow.className = 'open';
                if (clipInput) clipInput.focus();
              }
            });
          }
          if (clipSendManual && clipSendManual.addEventListener) {
            clipSendManual.addEventListener('click', function () {
              if (!clipInput || !clipInput.value) return;
              pushClipToPc(clipInput.value);
              clipInput.value = '';
              if (clipManualRow) clipManualRow.className = '';
            });
          }

          // Map touch coordinates onto the real rendered rectangle of object-fit:contain #screen
          function mapScreenPoint(clientX, clientY) {
            if (!screenImg) return null;
            var r = screenImg.getBoundingClientRect();
            if (!r || r.width <= 0 || r.height <= 0) return null;
            var nw = screenImg.naturalWidth || r.width;
            var nh = screenImg.naturalHeight || r.height;
            var imgRatio = nw / nh;
            var boxRatio = r.width / r.height;
            var drawW, drawH, offX, offY;
            if (imgRatio > boxRatio) {
              drawW = r.width;
              drawH = r.width / imgRatio;
              offX = r.left;
              offY = r.top + (r.height - drawH) / 2;
            } else {
              drawH = r.height;
              drawW = r.height * imgRatio;
              offX = r.left + (r.width - drawW) / 2;
              offY = r.top;
            }
            var nx = (clientX - offX) / drawW;
            var ny = (clientY - offY) / drawH;
            if (nx < 0) nx = 0; if (nx > 1) nx = 1;
            if (ny < 0) ny = 0; if (ny > 1) ny = 1;
            return { x: nx, y: ny };
          }

          // Direct Touch-to-Mouse on #screen (tap=click, dbltap=dblclick, longpress=right-click, drag, 2-finger pinch-zoom/scroll, 3-finger Zen)
          if (screenImg && screenImg.addEventListener) {
            var stTouch = { active: false, dragged: false, longFired: false, twoFinger: false, pinching: false, pinchDist0: 0, pinchScale0: 1, sx: 0, sy: 0, lx: 0, ly: 0, lastMoveAt: 0, longTimer: 0, lastTapAt: 0, lastTapX: 0, lastTapY: 0 };
            screenImg.addEventListener('touchstart', function (ev) {
              if (ev.touches.length === 3 && !anyPanelOpen()) {
                stTouch.active = false;
                stTouch.twoFinger = false;
                if (stTouch.longTimer) { window.clearTimeout(stTouch.longTimer); stTouch.longTimer = 0; }
                setZenMode(!zenOn);
                ev.preventDefault();
                return;
              }
              if (!window.__tetherTouchOn || screenOff || anyPanelOpen() || touchMode === 'draw') return;
              if (ev.touches.length === 2) {
                stTouch.twoFinger = true;
                stTouch.pinching = false;
                stTouch.active = false;
                if (stTouch.longTimer) { window.clearTimeout(stTouch.longTimer); stTouch.longTimer = 0; }
                var dx0 = ev.touches[0].clientX - ev.touches[1].clientX;
                var dy0 = ev.touches[0].clientY - ev.touches[1].clientY;
                stTouch.pinchDist0 = Math.sqrt(dx0 * dx0 + dy0 * dy0) || 1;
                stTouch.pinchScale0 = zoomScale;
                if (zoomScale > 1.01) { isPanning = true; syncTouchUi(); }
                stTouch.ly = (ev.touches[0].clientY + ev.touches[1].clientY) / 2;
                stTouch.lx = (ev.touches[0].clientX + ev.touches[1].clientX) / 2;
                ev.preventDefault();
                return;
              }
              if (ev.touches.length !== 1) return;
              var t = ev.touches[0];
              var pt = mapScreenPoint(t.clientX, t.clientY);
              if (!pt) return;
              stTouch.active = true;
              stTouch.dragged = false;
              stTouch.longFired = false;
              stTouch.twoFinger = false;
              stTouch.sx = t.clientX;
              stTouch.sy = t.clientY;
              stTouch.lx = t.clientX;
              stTouch.ly = t.clientY;
              if (touchMode === 'laser') {
                if (laserDot) { laserDot.style.left = t.clientX + 'px'; laserDot.style.top = t.clientY + 'px'; laserDot.className = 'on'; }
                sendInput({ type: 'move', x: pt.x, y: pt.y }, true);
                ev.preventDefault();
                return;
              }
              if (stTouch.longTimer) window.clearTimeout(stTouch.longTimer);
              if (touchMode === 'click') {
                stTouch.longTimer = window.setTimeout(function () {
                  if (stTouch.active && !stTouch.dragged) {
                    stTouch.longFired = true;
                    stTouch.active = false;
                    pulseTap(stTouch.sx, stTouch.sy);
                    playUiSound('tap');
                    sendInput({ type: 'rclick', x: pt.x, y: pt.y }, false);
                  }
                }, 480);
              }
              ev.preventDefault();
            }, { passive: false });

            screenImg.addEventListener('touchmove', function (ev) {
              if (!window.__tetherTouchOn || screenOff) return;
              var now = Date.now();
              if (stTouch.twoFinger && ev.touches.length === 2) {
                var my = (ev.touches[0].clientY + ev.touches[1].clientY) / 2;
                var mx = (ev.touches[0].clientX + ev.touches[1].clientX) / 2;
                var pdx = ev.touches[0].clientX - ev.touches[1].clientX;
                var pdy = ev.touches[0].clientY - ev.touches[1].clientY;
                var dist = Math.sqrt(pdx * pdx + pdy * pdy) || 1;
                if (!stTouch.pinching && Math.abs(dist - stTouch.pinchDist0) > 16) {
                  stTouch.pinching = true;
                  isPanning = true;
                  syncTouchUi();
                }
                if (stTouch.pinching) {
                  var nextScale = Math.round((stTouch.pinchScale0 * (dist / stTouch.pinchDist0)) * 20) / 20;
                  applyZoom(nextScale, panX + (mx - stTouch.lx), panY + (my - stTouch.ly));
                  stTouch.ly = my;
                  stTouch.lx = mx;
                } else if (zoomScale > 1.01) {
                  applyZoom(zoomScale, panX + (mx - stTouch.lx), panY + (my - stTouch.ly));
                  stTouch.ly = my;
                  stTouch.lx = mx;
                } else if (now - stTouch.lastMoveAt >= 36) {
                  var dy = Math.round((my - stTouch.ly) * 4);
                  var dx = Math.round((stTouch.lx - mx) * 4);
                  if (Math.abs(dy) >= 12 || Math.abs(dx) >= 12) {
                    sendInput({ type: 'scroll', dy: dy, dx: dx }, true);
                    stTouch.ly = my;
                    stTouch.lx = mx;
                    stTouch.lastMoveAt = now;
                  }
                }
                ev.preventDefault();
                return;
              }
              if (!stTouch.active || ev.touches.length !== 1) return;
              var t = ev.touches[0];
              if (touchMode === 'laser') {
                if (laserDot) { laserDot.style.left = t.clientX + 'px'; laserDot.style.top = t.clientY + 'px'; }
                if (now - stTouch.lastMoveAt >= 24) {
                  var lpt = mapScreenPoint(t.clientX, t.clientY);
                  if (lpt) sendInput({ type: 'move', x: lpt.x, y: lpt.y }, true);
                  stTouch.lastMoveAt = now;
                }
                ev.preventDefault();
                return;
              }
              if (touchMode === 'scroll') {
                if (!stTouch.dragged && (Math.abs(t.clientX - stTouch.sx) > 8 || Math.abs(t.clientY - stTouch.sy) > 8)) {
                  stTouch.dragged = true;
                }
                if (stTouch.dragged && now - stTouch.lastMoveAt >= 32) {
                  var sdy = Math.round((t.clientY - stTouch.ly) * 4.5);
                  var sdx = Math.round((stTouch.lx - t.clientX) * 4.5);
                  if (Math.abs(sdy) >= 10 || Math.abs(sdx) >= 10) {
                    sendInput({ type: 'scroll', dy: sdy, dx: sdx }, true);
                    stTouch.ly = t.clientY;
                    stTouch.lx = t.clientX;
                    stTouch.lastMoveAt = now;
                  }
                }
                ev.preventDefault();
                return;
              }
              if (!stTouch.dragged && (Math.abs(t.clientX - stTouch.sx) > 10 || Math.abs(t.clientY - stTouch.sy) > 10)) {
                stTouch.dragged = true;
                if (stTouch.longTimer) { window.clearTimeout(stTouch.longTimer); stTouch.longTimer = 0; }
                var startPt = mapScreenPoint(stTouch.sx, stTouch.sy);
                if (startPt) sendInput({ type: 'down', button: 'left', x: startPt.x, y: startPt.y }, true);
              }
              if (stTouch.dragged && now - stTouch.lastMoveAt >= 28) {
                var pt = mapScreenPoint(t.clientX, t.clientY);
                if (pt) sendInput({ type: 'move', x: pt.x, y: pt.y }, true);
                stTouch.lastMoveAt = now;
              }
              ev.preventDefault();
            }, { passive: false });

            screenImg.addEventListener('touchend', function (ev) {
              if (stTouch.longTimer) { window.clearTimeout(stTouch.longTimer); stTouch.longTimer = 0; }
              if (stTouch.twoFinger) {
                if (ev.touches.length === 0) {
                  stTouch.twoFinger = false;
                  if (isPanning) { isPanning = false; syncTouchUi(); }
                }
                return;
              }
              if (!stTouch.active) return;
              stTouch.active = false;
              if (touchMode === 'laser') {
                if (laserDot) laserDot.className = '';
                return;
              }
              var ch = ev.changedTouches && ev.changedTouches[0];
              if (!ch) return;
              var pt = mapScreenPoint(ch.clientX, ch.clientY);
              if (!pt) return;
              if (stTouch.dragged) {
                if (touchMode === 'click') sendInput({ type: 'up', button: 'left', x: pt.x, y: pt.y }, true);
                return;
              }
              if (stTouch.longFired) return;
              pulseTap(ch.clientX, ch.clientY);
              var now = Date.now();
              if (now - stTouch.lastTapAt < 280 && Math.abs(ch.clientX - stTouch.lastTapX) < 36 && Math.abs(ch.clientY - stTouch.lastTapY) < 36) {
                stTouch.lastTapAt = 0;
                sendInput({ type: 'dblclick', button: 'left', x: pt.x, y: pt.y }, false);
              } else {
                stTouch.lastTapAt = now;
                stTouch.lastTapX = ch.clientX;
                stTouch.lastTapY = ch.clientY;
                sendInput({ type: 'click', button: 'left', x: pt.x, y: pt.y }, false);
              }
            });
          }

          // Wireless Trackpad (#padSurface)
          if (padSurface && padSurface.addEventListener) {
            var tp = { active: false, moved: false, twoFinger: false, lx: 0, ly: 0, accX: 0, accY: 0, lastAt: 0, startedAt: 0 };
            padSurface.addEventListener('touchstart', function (ev) {
              tp.startedAt = Date.now();
              tp.moved = false;
              tp.accX = 0; tp.accY = 0;
              if (ev.touches.length === 2) {
                tp.twoFinger = true;
                tp.active = false;
                tp.lx = (ev.touches[0].clientX + ev.touches[1].clientX) / 2;
                tp.ly = (ev.touches[0].clientY + ev.touches[1].clientY) / 2;
              } else if (ev.touches.length === 1) {
                tp.twoFinger = false;
                tp.active = true;
                tp.lx = ev.touches[0].clientX;
                tp.ly = ev.touches[0].clientY;
              }
              ev.preventDefault();
            }, { passive: false });
            padSurface.addEventListener('touchmove', function (ev) {
              var now = Date.now();
              if (tp.twoFinger && ev.touches.length === 2) {
                var my = (ev.touches[0].clientY + ev.touches[1].clientY) / 2;
                var dy = my - tp.ly;
                if (Math.abs(dy) > 3) tp.moved = true;
                if (now - tp.lastAt >= 36 && Math.abs(dy) >= 4) {
                  sendInput({ type: 'scroll', dy: Math.round(dy * 5), dx: 0 }, true);
                  tp.ly = my;
                  tp.lastAt = now;
                }
                ev.preventDefault();
                return;
              }
              if (!tp.active || ev.touches.length !== 1) return;
              var t = ev.touches[0];
              var dx = t.clientX - tp.lx;
              var dy2 = t.clientY - tp.ly;
              tp.lx = t.clientX;
              tp.ly = t.clientY;
              if (Math.abs(dx) > 2 || Math.abs(dy2) > 2) tp.moved = true;
              var speed = Math.sqrt(dx * dx + dy2 * dy2);
              var mult = (speed > 14 ? 2.4 : (speed > 6 ? 1.8 : 1.35)) * padSensScale;
              tp.accX += dx * mult;
              tp.accY += dy2 * mult;
              if (now - tp.lastAt >= 26) {
                var sx = Math.round(tp.accX);
                var sy = Math.round(tp.accY);
                if (sx !== 0 || sy !== 0) {
                  sendInput({ type: 'relmove', dx: sx, dy: sy }, true);
                  tp.accX -= sx;
                  tp.accY -= sy;
                }
                tp.lastAt = now;
              }
              ev.preventDefault();
            }, { passive: false });
            padSurface.addEventListener('touchend', function (ev) {
              if (tp.twoFinger) {
                if (ev.touches.length === 0) {
                  if (!tp.moved && Date.now() - tp.startedAt < 320) sendInput({ type: 'rclick' }, false);
                  tp.twoFinger = false;
                }
                return;
              }
              if (tp.active) {
                tp.active = false;
                if (!tp.moved && Date.now() - tp.startedAt < 260) {
                  sendInput({ type: 'click', button: 'left' }, false);
                }
              }
            });
          }
          if (padLeft && padLeft.addEventListener) padLeft.addEventListener('click', function () { playUiSound('tap'); sendInput({ type: 'click', button: 'left' }, false); });
          if (padRight && padRight.addEventListener) padRight.addEventListener('click', function () { playUiSound('tap'); sendInput({ type: 'rclick' }, false); });
          syncTouchUi();
          try {
            var modeMatch = /[?&]mode=(gaming|cinema|study|present)(?:&|$)/i.exec(window.location.search || '');
            if (modeMatch) {
              window.setTimeout(function () { applyVibe(modeMatch[1].toLowerCase(), true); }, 250);
            }
          } catch (e) {}

          // A tap anywhere starts or unlocks the sound, so the person never has to hunt
          // for a button. The app on the tablet taps the hidden button itself.
          if (document.addEventListener) {
            document.addEventListener('pointerdown', function () { start(); }, true);
            document.addEventListener('touchend', function () { start(); }, true);
            document.addEventListener('click', function () { start(); }, true);
            document.addEventListener('keydown', function () { start(); }, true);
          }

          function tryAutoStart() {
            if (nativeAudio) {
              started = true;
              syncPlayPrompt();
              return;
            }
            if (started) {
              resumeAudioContext();
              syncPlayPrompt();
              return;
            }
            var Ctor = window.AudioContext || window.webkitAudioContext;
            if (!Ctor) return;
            try {
              var probe = new Ctor();
              if (probe.state === 'running') {
                if (probe.close) probe.close();
                start();
              } else {
                if (probe.close) probe.close();
                syncPlayPrompt();
              }
            } catch (e) {
              syncPlayPrompt();
            }
          }
          if (document.addEventListener) {
            document.addEventListener('DOMContentLoaded', tryAutoStart);
            window.addEventListener('load', tryAutoStart);
          } else {
            window.onload = tryAutoStart;
          }

          // The sound may be off at the PC: then no samples arrive and the
          // badge says so instead of pretending the tab is broken.
          window.setTimeout(function () {
            if (!playing && !started) say('tap the screen to start the sound', 'warn');
            else if (!playing && soundOff) say('sound is off at the PC', 'warn');
            else if (!playing) say('waiting for sound from the PC', 'warn');
          }, 9000);
          // The picture stays clean: the panels fade after a few quiet seconds
          // and come back on the first touch. A tap that wakes them does not
          // press a button underneath, because clicks right after wake are
          // swallowed for a brief moment.
          var idleTimer = 0;
          var wokeAt = 0;
          function wake() {
            var root = document.documentElement;
            var wasIdle = root.classList ? root.classList.contains('idle') : (root.className || '').indexOf('idle') >= 0;
            if (wasIdle) {
              setRootFlag('idle', false);
              wokeAt = Date.now();
            }
            if (idleTimer) window.clearTimeout(idleTimer);
            idleTimer = window.setTimeout(function () {
              if (!anyPanelOpen()) setRootFlag('idle', true);
            }, 3800);
          }
          function blockWakeClick(e) {
            if (wokeAt && Date.now() - wokeAt < 350) {
              if (e.preventDefault) e.preventDefault();
              if (e.stopPropagation) e.stopPropagation();
            }
          }
          var dockChip = document.getElementById('dock');
          if (brandChip && brandChip.addEventListener) brandChip.addEventListener('click', blockWakeClick, true);
          if (sendChip && sendChip.addEventListener) sendChip.addEventListener('click', blockWakeClick, true);
          if (dockChip && dockChip.addEventListener) dockChip.addEventListener('click', blockWakeClick, true);
          if (document.addEventListener) {
            document.addEventListener('pointerdown', wake, true);
            document.addEventListener('touchstart', wake, true);
            document.addEventListener('mousemove', wake, true);
            document.addEventListener('keydown', wake, true);
          }
          wake();
        })();
        </script>
        </body>
        </html>
        """;
}
