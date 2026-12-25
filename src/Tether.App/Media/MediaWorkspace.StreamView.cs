namespace Tether.App.Media;

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tether.App.Media.Control;
using Tether.App.Media.Reverse;
using Tether.App.Media.Screen;
using Tether.App.Theme;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Clipboard = System.Windows.Clipboard;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using ThemeMode = Tether.App.Theme.ThemeMode;

/// <summary>
/// The shell header, Stream page, live desktop hero, sources/link/facts cards
/// and reverse tablet-screen preview + fullscreen viewer.
/// </summary>
public sealed partial class MediaWorkspace
{
    /// <summary>Opens the tablet page; the screenshot flag uses it.</summary>
    public void ShowDeviceTab() => SelectPage(tablet: true);

    /// <summary>Shows the stream page or the tablet page.</summary>
    private void SelectPage(bool tablet)
    {
        if (_onTabletPage != tablet) TetherSoundFx.Play(TetherCue.TabSwitch);
        _onTabletPage = tablet;
        _pageHost.Content = tablet ? _tabletScroll : _streamPage;
        _pageTitle.Text = tablet ? "Tablet" : "Stream";
        _pageSubtitle.Text = tablet
            ? "Scan, install, and keep the device link ready."
            : "The desktop, live on the tablet. Every number is a reading from this session.";
        SetTabState(_streamTab, active: !tablet);
        SetTabState(_tabletTab, active: tablet);
        SyncPreviewState();

        // One authored moment: the new page settles in from just below,
        // already visible, instead of appearing in a single frame.
        var move = _pageHost.RenderTransform as TranslateTransform ?? new TranslateTransform();
        _pageHost.RenderTransform = move;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _pageHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
    }

    private static void SetTabState(Button tab, bool active)
    {
        tab.Tag = active ? "active" : null;
        tab.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
    }

    private void BuildLayout()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        root.Children.Add(BuildTabs());

        Grid.SetRow(_pageHost, 1);
        root.Children.Add(_pageHost);

        _feedback.Margin = new Thickness(0);
        _feedbackBar.Child = _feedback;
        _feedbackBar.CornerRadius = new CornerRadius(14);
        _feedbackBar.Padding = new Thickness(14, 8, 14, 9);
        _feedbackBar.Margin = new Thickness(0, 10, 0, 0);
        _feedbackBar.SetResourceReference(Border.BackgroundProperty, "TetherSheetBrush");
        Grid.SetRow(_feedbackBar, 2);
        root.Children.Add(_feedbackBar);

        BuildStreamPage();
        BuildTabletPage();

        _tabletScroll.Content = _tabletPage;
        _tabletScroll.SetResourceReference(StyleProperty, "TetherScrollViewer");
        _tabletScroll.Padding = new Thickness(0, 0, 12, 12);

        SelectPage(tablet: false);

        Content = root;
    }

    private FrameworkElement BuildTabs()
    {
        var header = new Grid { Margin = new Thickness(2, 0, 0, 18) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _pageTitle.SetResourceReference(StyleProperty, "TetherPageTitle");
        words.Children.Add(_pageTitle);
        _pageSubtitle.SetResourceReference(StyleProperty, "TetherMuted");
        _pageSubtitle.Margin = new Thickness(0, 5, 0, 0);
        words.Children.Add(_pageSubtitle);
        Grid.SetColumn(words, 0);
        header.Children.Add(words);

        // The palette switch: sun, moon, or follow Windows. It sits beside the
        // page tabs because it changes the whole shell, not one page.
        var themeTrack = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(4),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        themeTrack.SetResourceReference(Border.BackgroundProperty, "TetherChipBrush");

        var themeRow = new StackPanel { Orientation = Orientation.Horizontal };
        themeRow.Children.Add(MakeThemeButton("GeoSun", "Light", ThemeMode.Light, _themeLight));
        themeRow.Children.Add(MakeThemeButton("GeoMoon", "Dark", ThemeMode.Dark, _themeDark));
        themeRow.Children.Add(MakeThemeButton("GeoMonitor", "Follow Windows", ThemeMode.System, _themeSystem));
        themeRow.Children.Add(MakeSfxButton());
        themeTrack.Child = themeRow;

        Grid.SetColumn(themeTrack, 1);
        header.Children.Add(themeTrack);

        var track = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        track.SetResourceReference(Border.BackgroundProperty, "TetherChipBrush");
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };

        var stream = MakeTab("Stream", "GeoEye", _streamTab, () => SelectPage(tablet: false));
        stream.Margin = new Thickness(0, 0, 2, 0);
        tabs.Children.Add(stream);

        var tablet = MakeTab("Tablet", "GeoWifi", _tabletTab, () => SelectPage(tablet: true));
        tabs.Children.Add(tablet);

        track.Child = tabs;
        Grid.SetColumn(track, 2);
        header.Children.Add(track);

        UpdateThemeButtons();
        return header;
    }

    private Button MakeThemeButton(string icon, string tip, ThemeMode mode, Button button)
    {
        button.SetResourceReference(StyleProperty, "TetherTabButton");
        button.Width = 32;
        button.Height = 28;
        button.Padding = new Thickness(0);
        button.Cursor = System.Windows.Input.Cursors.Hand;
        button.ToolTip = tip;
        AutomationProperties.SetName(button, tip);

        var path = new Path
        {
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        path.SetResourceReference(Path.DataProperty, icon);
        path.SetResourceReference(StyleProperty, "TetherIcon");
        button.Content = path;

        button.Click += (_, _) => { TetherSoundFx.Play(TetherCue.Click); ThemeManager.SetMode(mode); };
        return button;
    }

    private Button MakeSfxButton()
    {
        _sfxButton.SetResourceReference(StyleProperty, "TetherTabButton");
        _sfxButton.Width = 32;
        _sfxButton.Height = 28;
        _sfxButton.Padding = new Thickness(0);
        _sfxButton.Margin = new Thickness(4, 0, 0, 0);
        _sfxButton.Cursor = System.Windows.Input.Cursors.Hand;
        _sfxButton.ToolTip = "Toggle studio UI sound effects";
        AutomationProperties.SetName(_sfxButton, "Toggle UI sound effects");

        var path = new Path
        {
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        path.SetResourceReference(Path.DataProperty, "GeoSparkles");
        path.SetResourceReference(StyleProperty, "TetherIcon");
        _sfxButton.Content = path;
        _sfxButton.Tag = TetherSoundFx.Enabled ? "active" : null;
        _sfxButton.Click += (_, _) =>
        {
            bool next = !TetherSoundFx.Enabled;
            TetherSoundFx.Enabled = next;
            _options.UiSoundsEnabled = next;
            _store.Save(_options);
            _sfxButton.Tag = next ? "active" : null;
            if (next) TetherSoundFx.Play(TetherCue.ToggleOn);
            Feedback(next ? "UI sound effects ON." : "UI sound effects muted.");
        };
        return _sfxButton;
    }

    /// <summary>Marks the button of the mode that is in force.</summary>
    private void UpdateThemeButtons()
    {
        _themeLight.Tag = ThemeManager.Mode == ThemeMode.Light ? "active" : null;
        _themeDark.Tag = ThemeManager.Mode == ThemeMode.Dark ? "active" : null;
        _themeSystem.Tag = ThemeManager.Mode == ThemeMode.System ? "active" : null;
    }

    private void OnThemeChanged()
    {
        if (Dispatcher.CheckAccess()) UpdateThemeButtons();
        else Dispatcher.BeginInvoke((Action)UpdateThemeButtons);
    }

    private FrameworkElement MakeTab(string label, string icon, Button button, Action onClick)
    {
        button.SetResourceReference(StyleProperty, "TetherTabButton");
        button.Cursor = System.Windows.Input.Cursors.Hand;
        button.MinWidth = 108;
        button.Content = BuildIconLabel(label, icon, 13);
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => onClick();
        return button;
    }

    private void BuildStreamPage()
    {
        _streamPage.Margin = new Thickness(0);
        _streamPage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _streamPage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(336) });

        // Hero: the live desktop melting into the room. The projection bed
        // stays dark in both themes so white overlay text always keeps contrast.
        var hero = new Border { Background = Brushes.Transparent };
        var heroGrid = new Grid();

        var imageLayer = new Grid();
        imageLayer.SizeChanged += (_, e) => imageLayer.OpacityMask = BuildHeroFeather(e.NewSize);

        var heroUnderlay = new Border();
        heroUnderlay.SetResourceReference(Border.BackgroundProperty, "TetherFrameBrush");
        imageLayer.Children.Add(heroUnderlay);
        imageLayer.Children.Add(_previewImage);
        imageLayer.Children.Add(BuildSoundOnlyView());

        _previewStatus.SetResourceReference(TextBlock.ForegroundProperty, "TetherOnImageMutedBrush");
        imageLayer.Children.Add(_previewStatus);

        _imageScrim.SetResourceReference(Border.BackgroundProperty, "TetherImageScrimBrush");
        imageLayer.Children.Add(_imageScrim);
        heroGrid.Children.Add(imageLayer);

        _stateChip.SetResourceReference(Border.BackgroundProperty, "TetherStateChipBrush");
        var chipRow = new StackPanel { Orientation = Orientation.Horizontal };
        chipRow.Children.Add(_stateDot);
        _stateDotText.SetResourceReference(TextBlock.ForegroundProperty, "TetherOnImageTextBrush");
        chipRow.Children.Add(_stateDotText);
        _stateChip.Child = chipRow;
        heroGrid.Children.Add(_stateChip);

        _stateLabel.SetResourceReference(TextBlock.ForegroundProperty, "TetherOnImageTextBrush");
        _stateDetail.SetResourceReference(TextBlock.ForegroundProperty, "TetherOnImageMutedBrush");
        _heroCaption.Children.Add(_stateLabel);
        _heroCaption.Children.Add(_stateDetail);
        heroGrid.Children.Add(_heroCaption);

        var facts = BuildFactsCard();
        facts.HorizontalAlignment = HorizontalAlignment.Stretch;
        facts.VerticalAlignment = VerticalAlignment.Bottom;
        facts.Margin = new Thickness(18);
        heroGrid.Children.Add(facts);

        hero.Child = heroGrid;
        Grid.SetColumn(hero, 0);
        _streamPage.Children.Add(hero);

        var rail = new StackPanel { Margin = new Thickness(20, 0, 0, 0) };
        rail.Children.Add(BuildSourcesCard());
        rail.Children.Add(BuildLinkCard());
        rail.Children.Add(BuildTabletScreenCard());

        var railScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = rail,
            Padding = new Thickness(0, 0, 8, 12),
            Focusable = false,
        };
        railScroll.SetResourceReference(StyleProperty, "TetherScrollViewer");
        Grid.SetColumn(railScroll, 1);
        _streamPage.Children.Add(railScroll);
    }

    private FrameworkElement BuildLinkCard()
    {
        var card = new Border { Margin = new Thickness(0, 0, 0, 12) };
        card.SetResourceReference(StyleProperty, "TetherCard");

        var stack = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock { Text = "Link", FontSize = 14.5, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        head.Children.Add(title);

        _copyButton.Height = 28;
        _copyButton.Padding = new Thickness(9, 0, 9, 0);
        _copyButton.Content = BuildIconLabel("Copy", "GeoCopy", 10);
        Grid.SetColumn(_copyButton, 1);
        head.Children.Add(_copyButton);
        stack.Children.Add(head);

        _urlText.SetResourceReference(TextBlock.ForegroundProperty, "TetherAccentTextBrush");
        _urlText.Margin = new Thickness(0, 9, 0, 0);
        _urlText.TextWrapping = TextWrapping.Wrap;
        _urlText.Text = "Starting...";
        stack.Children.Add(_urlText);

        _openButton.SetResourceReference(StyleProperty, "TetherPrimary");
        _openButton.Height = 38;
        _openButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        _openButton.Margin = new Thickness(0, 14, 0, 0);
        _openButton.Content = BuildIconLabel("Open on tablet", "GeoArrowUp", 12);
        AutomationProperties.SetName(_openButton, "Open on tablet");
        _openButton.Click += async (_, _) =>
        {
            _openButton.IsEnabled = false;
            try { await OpenScreenOnTabletAsync(); }
            catch (Exception ex) { Feedback("Media: " + ex.Message); }
            finally { _openButton.IsEnabled = true; }
        };
        stack.Children.Add(_openButton);

        card.Child = stack;
        return card;
    }

    /// <summary>
    /// The soft edge of the live picture: only a thin band at the boundary fades
    /// smoothly to transparent so the preview blends into the ambient frame.
    /// </summary>
    private static Brush BuildHeroFeather(System.Windows.Size size)
    {
        const double band = 22;
        const int sample = 4;

        double w = Math.Max(size.Width, 1);
        double h = Math.Max(size.Height, 1);
        int mw = Math.Max(2, (int)Math.Ceiling(w / sample));
        int mh = Math.Max(2, (int)Math.Ceiling(h / sample));

        var pixels = new byte[mw * mh * 4];
        for (int y = 0; y < mh; y++)
        {
            double dy = Math.Min((y + 0.5) * sample, h - (y + 0.5) * sample);
            for (int x = 0; x < mw; x++)
            {
                double dx = Math.Min((x + 0.5) * sample, w - (x + 0.5) * sample);
                double t = Math.Clamp(Math.Min(dx, dy) / band, 0, 1);
                double eased = t * t * (3 - 2 * t);

                int i = (y * mw + x) * 4;
                pixels[i] = 255;
                pixels[i + 1] = 255;
                pixels[i + 2] = 255;
                pixels[i + 3] = (byte)Math.Round(255 * eased);
            }
        }

        var bitmap = BitmapSource.Create(mw, mh, 96, 96, PixelFormats.Bgra32, null, pixels, mw * 4);
        bitmap.Freeze();

        return new ImageBrush(bitmap)
        {
            Stretch = Stretch.Fill,
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = new Rect(0, 0, 1, 1),
            ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewport = new Rect(0, 0, 1, 1),
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
        };
    }

    /// <summary>
    /// The hero view for a paused screen: the sound keeps playing, so the
    /// panel shows the sound and not a stale picture.
    /// </summary>
    private FrameworkElement BuildSoundOnlyView()
    {
        _soundOnly.SetResourceReference(Border.BackgroundProperty, "TetherSheetBrush");

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 60),
        };

        var bars = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Height = 44,
            Margin = new Thickness(0, 0, 0, 14),
        };

        double[] heights = { 14, 26, 40, 31, 44, 22, 34 };
        for (var i = 0; i < heights.Length; i++)
        {
            var bar = new Border
            {
                Width = 6,
                Height = heights[i],
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(4, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            bar.SetResourceReference(Border.BackgroundProperty, "TetherAccentBrush");
            bars.Children.Add(bar);
        }

        stack.Children.Add(bars);

        var caption = new TextBlock
        {
            Text = "SOUND ONLY",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TetherAccentTextBrush");
        stack.Children.Add(caption);

        var title = new TextBlock
        {
            Text = "The PC sound is live",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        stack.Children.Add(title);

        var note = new TextBlock
        {
            Text = "The screen is off at the computer. The tablet keeps the sound.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 320,
            Margin = new Thickness(0, 6, 0, 0),
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        stack.Children.Add(note);

        _soundOnly.Child = stack;
        return _soundOnly;
    }

    private void UpdateSoundOnly(bool screenLive)
    {
        bool showSoundOnly = !screenLive && SoundLive && Listening;

        if (showSoundOnly)
        {
            if (_soundOnly.Visibility != Visibility.Visible) _soundOnly.Visibility = Visibility.Visible;
            if (_previewImage.Visibility != Visibility.Collapsed) _previewImage.Visibility = Visibility.Collapsed;
            if (_previewStatus.Visibility != Visibility.Collapsed) _previewStatus.Visibility = Visibility.Collapsed;
            if (_imageScrim.Visibility != Visibility.Collapsed) _imageScrim.Visibility = Visibility.Collapsed;
            if (_heroCaption.Visibility != Visibility.Collapsed) _heroCaption.Visibility = Visibility.Collapsed;
            _stateChip.SetResourceReference(Border.BackgroundProperty, "TetherChipBrush");
            _stateDotText.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        }
        else
        {
            if (_soundOnly.Visibility != Visibility.Collapsed) _soundOnly.Visibility = Visibility.Collapsed;
            if (_imageScrim.Visibility != Visibility.Visible) _imageScrim.Visibility = Visibility.Visible;
            if (_heroCaption.Visibility != Visibility.Visible) _heroCaption.Visibility = Visibility.Visible;
            _stateChip.SetResourceReference(Border.BackgroundProperty, "TetherStateChipBrush");
            _stateDotText.SetResourceReference(TextBlock.ForegroundProperty, "TetherOnImageTextBrush");

            Visibility picVis = screenLive ? Visibility.Visible : Visibility.Collapsed;
            if (_previewImage.Visibility != picVis) _previewImage.Visibility = picVis;
        }
    }

    private FrameworkElement BuildTabletScreenCard()
    {
        var card = new Border { Padding = new Thickness(16, 15, 16, 15), Margin = new Thickness(0, 0, 0, 12) };
        card.SetResourceReference(StyleProperty, "TetherCard");

        var stack = new StackPanel();

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var headTitle = new TextBlock { Text = "Tablet screen", FontSize = 14.5, FontWeight = FontWeights.SemiBold };
        headTitle.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        headText.Children.Add(headTitle);

        _tabletLiveText.Text = "Waiting for the tablet";
        _tabletLiveText.FontSize = 10.5;
        _tabletLiveText.Margin = new Thickness(0, 2, 0, 0);
        SetTone(_tabletLiveText, "TetherMutedBrush");
        headText.Children.Add(_tabletLiveText);
        Grid.SetColumn(headText, 0);
        head.Children.Add(headText);

        _tabletFullButton.SetResourceReference(StyleProperty, "TetherButton");
        _tabletFullButton.Height = 28;
        _tabletFullButton.Padding = new Thickness(10, 0, 10, 0);
        _tabletFullButton.VerticalAlignment = VerticalAlignment.Center;
        _tabletFullButton.Content = BuildIconLabel("Full screen", "GeoMax", 10);
        _tabletFullButton.IsEnabled = false;
        AutomationProperties.SetName(_tabletFullButton, "Show the tablet screen full screen");
        _tabletFullButton.Click += (_, _) => ShowTabletFullScreen();
        Grid.SetColumn(_tabletFullButton, 1);
        head.Children.Add(_tabletFullButton);

        stack.Children.Add(head);

        var frame = new Border
        {
            Height = 156,
            Margin = new Thickness(0, 12, 0, 0),
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            BorderThickness = new Thickness(0),
        };
        frame.SetResourceReference(Border.BackgroundProperty, "TetherFrameBrush");

        var frameGrid = new Grid();
        frameGrid.Children.Add(_tabletImage);
        _tabletImageStatus.Text = "Turn on Screen at the tablet to send its picture here.";
        _tabletImageStatus.SetResourceReference(TextBlock.ForegroundProperty, "TetherOnImageMutedBrush");
        frameGrid.Children.Add(_tabletImageStatus);
        frame.Child = frameGrid;
        stack.Children.Add(frame);

        card.Child = stack;
        return card;
    }

    private void UpdateReverseState(TabletReverseServer reverse)
    {
        bool receiving = reverse.Screen.IsReceiving;
        string text = receiving
            ? "Live \u00b7 " + Math.Round(reverse.Screen.FramesPerSecond).ToString(CultureInfo.InvariantCulture)
                + " fps \u00b7 " + FormatRate(reverse.Screen.BytesPerSecond)
            : reverse.Screen.LastFrame is null
                ? "Waiting for the tablet"
                : "The tablet stopped sending";

        if (!string.Equals(text, _shownTabletText, StringComparison.Ordinal))
        {
            _shownTabletText = text;
            _tabletLiveText.Text = text;
            SetTone(_tabletLiveText, receiving ? "TetherOkBrush" : "TetherMutedBrush");
        }

        _tabletFullButton.IsEnabled = reverse.Screen.LastFrame is not null;
    }

    /// <summary>Decodes the tablet picture off the UI thread, at most about sixteen times a second.</summary>
    private void OnTabletFrame(byte[] frame, int length)
    {
        if (_disposed) return;

        long now = Stopwatch.GetTimestamp();
        if ((double)(now - Interlocked.Read(ref _tabletShownAt)) / Stopwatch.Frequency < 0.060) return;
        if (Interlocked.Exchange(ref _tabletPanelBusy, 1) != 0) return;
        Interlocked.Exchange(ref _tabletShownAt, now);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                BitmapImage bitmap = DecodeJpeg(frame, 1280);
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (_disposed) return;
                    _tabletBitmap = bitmap;
                    _tabletImage.Source = bitmap;
                    _tabletImage.Visibility = Visibility.Visible;
                    _tabletImageStatus.Visibility = Visibility.Collapsed;
                    _tabletFullButton.IsEnabled = true;

                    if (_tabletWindowImage is not null)
                    {
                        _tabletWindowImage.Source = bitmap;
                    }
                });
            }
            catch (Exception)
            {
                // One broken frame must not stop the receiver.
            }
            finally
            {
                Interlocked.Exchange(ref _tabletPanelBusy, 0);
            }
        });
    }

    /// <summary>Shows the tablet picture in its own full-screen window.</summary>
    private void ShowTabletFullScreen()
    {
        if (_tabletWindow is not null)
        {
            _tabletWindow.Activate();
            return;
        }

        var image = new Image { Stretch = Stretch.Uniform, Source = _tabletBitmap };

        var hint = new TextBlock
        {
            Text = "Esc closes the full screen",
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 14),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TetherHintBrush");

        var layer = new Grid();
        layer.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "TetherFullScreenBrush");
        layer.Children.Add(image);
        layer.Children.Add(hint);

        var window = new Window
        {
            Title = "Tether - tablet screen",
            Content = layer,
            Background = Brushes.Black,
            WindowStyle = WindowStyle.None,
            WindowState = WindowState.Maximized,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };

        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) window.Close();
        };
        window.SourceInitialized += (_, _) => CaptureExclusion.Apply(window);

        window.Closed += (_, _) =>
        {
            _tabletWindow = null;
            _tabletWindowImage = null;
        };

        _tabletWindow = window;
        _tabletWindowImage = image;
        window.Show();
    }

    private static BitmapImage DecodeJpeg(byte[] bytes, int maxWidth)
    {
        using var stream = new MemoryStream(bytes);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = maxWidth;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapImage DecodeJpegByHeight(byte[] bytes, int maxHeight)
    {
        using var stream = new MemoryStream(bytes);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelHeight = maxHeight;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private FrameworkElement BuildSourcesCard()
    {
        var card = new Border { Padding = new Thickness(16, 15, 16, 15), Margin = new Thickness(0, 0, 0, 12) };
        card.SetResourceReference(StyleProperty, "TetherCard");

        var stack = new StackPanel();

        var title = new TextBlock { Text = "Sources", FontSize = 14.5, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        stack.Children.Add(title);

        var note = new TextBlock { Text = "What the tablet receives.", FontSize = 10.5, Margin = new Thickness(0, 2, 0, 14) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        stack.Children.Add(note);

        _screenSwitch.SetResourceReference(StyleProperty, "TetherSwitch");
        _screenSwitch.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(_screenSwitch, "Screen");
        _screenSwitch.Checked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOn); SetScreen(true); } };
        _screenSwitch.Unchecked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOff); SetScreen(false); } };

        _soundSwitch.SetResourceReference(StyleProperty, "TetherSwitch");
        _soundSwitch.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(_soundSwitch, "Sound");
        _soundSwitch.Checked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOn); SetSound(true); } };
        _soundSwitch.Unchecked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOff); SetSound(false); } };

        _remoteSwitch.SetResourceReference(StyleProperty, "TetherSwitch");
        _remoteSwitch.VerticalAlignment = VerticalAlignment.Center;
        _remoteSwitch.IsChecked = _options.RemoteControlEnabled;
        AutomationProperties.SetName(_remoteSwitch, "Remote control");
        _remoteSwitch.Checked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOn); SetRemoteControl(true); } };
        _remoteSwitch.Unchecked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOff); SetRemoteControl(false); } };

        _adaptiveSwitch.SetResourceReference(StyleProperty, "TetherSwitch");
        _adaptiveSwitch.VerticalAlignment = VerticalAlignment.Center;
        _adaptiveSwitch.IsChecked = _options.AdaptiveQuality;
        AutomationProperties.SetName(_adaptiveSwitch, "Auto Wi-Fi quality");
        _adaptiveSwitch.Checked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOn); SetAdaptiveQuality(true); } };
        _adaptiveSwitch.Unchecked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOff); SetAdaptiveQuality(false); } };

        stack.Children.Add(SourceRow("GeoEye", "Screen", "Live desktop on the tablet", _screenSwitch, _screenRowNote));
        stack.Children.Add(BuildVibeBar());
        stack.Children.Add(BuildCaptureSourcePicker());
        stack.Children.Add(BuildQualityPicker());
        stack.Children.Add(new Border { Height = 10 });
        stack.Children.Add(SourceRow("GeoActivity", "Sound", "PC sound on the tablet", _soundSwitch));
        stack.Children.Add(new Border { Height = 10 });
        stack.Children.Add(SourceRow("GeoGamepad", "Remote control", "Touch, keyboard & shortcuts from tablet", _remoteSwitch));
        stack.Children.Add(new Border { Height = 10 });
        stack.Children.Add(SourceRow("GeoGauge", "Auto Wi-Fi quality", "Keeps FPS smooth when Wi-Fi slows down", _adaptiveSwitch));

        card.Child = stack;
        return card;
    }

    private sealed record QualityChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly QualityChoice[] QualityChoices =
    {
        new("sharp", "Sharp \u00b7 1080p 30 fps"),
        new("balanced", "Balanced \u00b7 720p 30 fps"),
        new("smooth", "Smooth \u00b7 720p 60 fps"),
        new("low", "Low Wi-Fi \u00b7 540p 20 fps"),
    };

    private FrameworkElement BuildQualityPicker()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 2) };

        var cap = new TextBlock
        {
            Text = "STREAM QUALITY",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
        };
        cap.SetResourceReference(TextBlock.ForegroundProperty, "TetherFaintBrush");
        panel.Children.Add(cap);

        _qualityBox.FontSize = 11.5;
        _qualityBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        _qualityBox.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetName(_qualityBox, "Stream quality preset");
        _syncingQuality = true;
        try
        {
            _qualityBox.Items.Clear();
            foreach (QualityChoice choice in QualityChoices) _qualityBox.Items.Add(choice);
            SelectQualityChoiceInBox(_capture?.QualityPresetId ?? "balanced");
        }
        finally
        {
            _syncingQuality = false;
        }
        _qualityBox.SelectionChanged += (_, _) =>
        {
            if (_syncingQuality || _capture is null) return;
            if (_qualityBox.SelectedItem is QualityChoice choice)
            {
                _capture.SetQualityPreset(choice.Id);
                if (!string.Equals(_options.QualityPreset, choice.Id, StringComparison.Ordinal))
                {
                    _options.QualityPreset = choice.Id;
                    _store.Save(_options);
                }
                UpdateVibePills(choice.Id);
                UpdateStatus(force: true);
            }
        };
        panel.Children.Add(_qualityBox);
        return panel;
    }

    private FrameworkElement BuildVibeBar()
    {
        var wrap = new StackPanel { Margin = new Thickness(0, 10, 0, 2) };
        var cap = new TextBlock
        {
            Text = "QUICK VIBE",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
        };
        cap.SetResourceReference(TextBlock.ForegroundProperty, "TetherFaintBrush");
        wrap.Children.Add(cap);

        var track = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(3),
            Margin = new Thickness(0, 6, 0, 0),
        };
        track.SetResourceReference(Border.BackgroundProperty, "TetherChipBrush");

        var grid = new Grid();
        for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(MakeVibeButton(0, _vibeGaming, "GeoGamepad", "Gaming", "Smooth 60fps + Sound + Auto Wi-Fi", "smooth", enableSound: true, enableAdaptive: true));
        grid.Children.Add(MakeVibeButton(1, _vibeCinema, "GeoSparkles", "Cinema", "Sharp 1080p + Sound", "sharp", enableSound: true, enableAdaptive: true));
        grid.Children.Add(MakeVibeButton(2, _vibeBalanced, "GeoZap", "Balanced", "720p 30fps everyday flow", "balanced", enableSound: false, enableAdaptive: true));
        grid.Children.Add(MakeVibeButton(3, _vibeEco, "GeoWifi", "Eco", "540p low-bandwidth Wi-Fi", "low", enableSound: false, enableAdaptive: true));

        track.Child = grid;
        wrap.Children.Add(track);
        UpdateVibePills(_capture?.QualityPresetId ?? "balanced");
        return wrap;
    }

    private Button MakeVibeButton(int col, Button btn, string icon, string label, string tip, string presetId, bool enableSound, bool enableAdaptive)
    {
        btn.SetResourceReference(StyleProperty, "TetherTabButton");
        btn.Height = 28;
        btn.Padding = new Thickness(4, 0, 4, 0);
        btn.Cursor = System.Windows.Input.Cursors.Hand;
        btn.ToolTip = tip;
        btn.Content = BuildIconLabel(label, icon, 11);
        AutomationProperties.SetName(btn, label + " vibe preset");
        btn.Click += (_, _) =>
        {
            TetherSoundFx.Play(TetherCue.TabSwitch);
            SelectQualityPreset(presetId);
            if (enableSound && !SoundLive) SetSound(true);
            if (enableAdaptive) SetAdaptiveQuality(true);
            Feedback(label + " vibe active.");
        };
        Grid.SetColumn(btn, col);
        return btn;
    }

    private void UpdateVibePills(string presetId)
    {
        string id = (presetId ?? "balanced").ToLowerInvariant();
        _vibeGaming.Tag = id == "smooth" ? "active" : null;
        _vibeCinema.Tag = id == "sharp" ? "active" : null;
        _vibeBalanced.Tag = id == "balanced" ? "active" : null;
        _vibeEco.Tag = id == "low" ? "active" : null;
    }

    private void SelectQualityChoiceInBox(string presetId)
    {
        UpdateVibePills(presetId);
        foreach (QualityChoice choice in QualityChoices)
        {
            if (string.Equals(choice.Id, presetId, StringComparison.OrdinalIgnoreCase))
            {
                _qualityBox.SelectedItem = choice;
                return;
            }
        }
        _qualityBox.SelectedIndex = 1;
    }

    private bool SelectQualityPreset(string presetId)
    {
        if (_capture is null) return false;
        bool ok = _capture.SetQualityPreset(presetId);
        if (ok)
        {
            if (!string.Equals(_options.QualityPreset, _capture.QualityPresetId, StringComparison.Ordinal))
            {
                _options.QualityPreset = _capture.QualityPresetId;
                _store.Save(_options);
            }
            _syncingQuality = true;
            try { SelectQualityChoiceInBox(_capture.QualityPresetId); }
            finally { _syncingQuality = false; }
            UpdateStatus(force: true);
        }
        return ok;
    }

    private void OnCaptureQualityChanged(string presetId)
    {
        if (_disposed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            _syncingQuality = true;
            try { SelectQualityChoiceInBox(presetId); }
            finally { _syncingQuality = false; }
            UpdateStatus(force: true);
        });
    }

    private void SetRemoteControl(bool enabled)
    {
        if (_stream is null) return;
        _stream.RemoteControl.InputEnabled = enabled;
        if (_options.RemoteControlEnabled != enabled)
        {
            _options.RemoteControlEnabled = enabled;
            _store.Save(_options);
        }
        Feedback(enabled
            ? "Remote control enabled: the tablet can touch, type, and send shortcuts."
            : "View-only mode: touch and keyboard from the tablet are blocked.");
    }

    private void SetAdaptiveQuality(bool enabled)
    {
        if (_capture is null) return;
        _capture.AdaptiveQualityEnabled = enabled;
        if (_options.AdaptiveQuality != enabled)
        {
            _options.AdaptiveQuality = enabled;
            _store.Save(_options);
        }
        _syncingSwitches = true;
        try { if (_adaptiveSwitch.IsChecked != enabled) _adaptiveSwitch.IsChecked = enabled; }
        finally { _syncingSwitches = false; }
        Feedback(enabled
            ? "Auto Wi-Fi quality enabled: FPS stays smooth during Wi-Fi congestion."
            : "Auto Wi-Fi quality off: fixed JPEG quality for the chosen preset.");
    }

    private FrameworkElement BuildCaptureSourcePicker()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 2) };

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cap = new TextBlock
        {
            Text = "CAPTURE TARGET",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        cap.SetResourceReference(TextBlock.ForegroundProperty, "TetherFaintBrush");
        head.Children.Add(cap);

        _sourceRefreshButton.SetResourceReference(StyleProperty, "TetherButton");
        _sourceRefreshButton.Height = 24;
        _sourceRefreshButton.Padding = new Thickness(8, 0, 8, 0);
        _sourceRefreshButton.Content = BuildIconLabel("Refresh", "GeoRefresh", 9.5);
        _sourceRefreshButton.ToolTip = "Refresh monitors and open app windows";
        AutomationProperties.SetName(_sourceRefreshButton, "Refresh capture targets");
        _sourceRefreshButton.Click += (_, _) => RefreshCaptureSources();
        Grid.SetColumn(_sourceRefreshButton, 1);
        head.Children.Add(_sourceRefreshButton);
        panel.Children.Add(head);

        _sourceBox.FontSize = 11.5;
        _sourceBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        _sourceBox.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetName(_sourceBox, "Capture screen or app window");
        _sourceBox.DropDownOpened += (_, _) => RefreshCaptureSources();
        _sourceBox.SelectionChanged += (_, _) =>
        {
            if (_syncingSource || _capture is null) return;
            if (_sourceBox.SelectedItem is CaptureSourceItem item)
            {
                if (!_capture.SetSource(item))
                {
                    Feedback("That window is no longer open.");
                    RefreshCaptureSources();
                }
            }
        };
        panel.Children.Add(_sourceBox);

        RefreshCaptureSources();
        return panel;
    }

    private void RefreshCaptureSources()
    {
        var sources = CaptureSourceCatalog.ListSources();
        string activeId = _capture?.SourceId ?? CaptureSourceItem.PrimaryMonitor.Id;

        _syncingSource = true;
        try
        {
            _sourceBox.Items.Clear();
            CaptureSourceItem? selected = null;
            foreach (CaptureSourceItem item in sources)
            {
                _sourceBox.Items.Add(item);
                if (string.Equals(item.Id, activeId, StringComparison.OrdinalIgnoreCase))
                {
                    selected = item;
                }
            }
            _sourceBox.SelectedItem = selected ?? (sources.Count > 0 ? sources[0] : null);
        }
        finally
        {
            _syncingSource = false;
        }

        UpdateSourceNote(_capture?.SourceId ?? CaptureSourceItem.PrimaryMonitor.Id,
            _capture?.SourceLabel ?? CaptureSourceItem.PrimaryMonitor.Label);
    }

    private bool SelectCaptureSourceById(string sourceId)
    {
        if (_capture is null) return false;
        bool ok = _capture.SetSourceById(sourceId);
        RefreshCaptureSources();
        return ok;
    }

    private void OnCaptureSourceChanged(string sourceId, string sourceLabel)
    {
        if (_disposed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            RefreshCaptureSources();
            UpdateSourceNote(sourceId, sourceLabel);
        });
    }

    private void UpdateSourceNote(string sourceId, string sourceLabel)
    {
        bool isWindow = sourceId.StartsWith("window:", StringComparison.OrdinalIgnoreCase);
        _screenRowNote.Text = isWindow
            ? "Window \u00b7 " + sourceLabel
            : (string.IsNullOrWhiteSpace(sourceLabel) ? "Live desktop on the tablet" : sourceLabel);
    }

    private static FrameworkElement SourceRow(string icon, string title, string caption, CheckBox toggle, TextBlock? noteBlock = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        tile.SetResourceReference(Border.BackgroundProperty, "TetherChipBrush");
        var glyph = new Path { Width = 15, Height = 15, Stretch = Stretch.Uniform };
        glyph.SetResourceReference(Path.DataProperty, icon);
        glyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TetherTextBrush");
        glyph.StrokeThickness = 1.8;
        glyph.StrokeLineJoin = PenLineJoin.Round;
        glyph.StrokeStartLineCap = PenLineCap.Round;
        glyph.StrokeEndLineCap = PenLineCap.Round;
        glyph.Fill = Brushes.Transparent;
        tile.Child = glyph;
        Grid.SetColumn(tile, 0);
        grid.Children.Add(tile);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        text.Children.Add(name);

        var note = noteBlock ?? new TextBlock();
        note.Text = caption;
        note.FontSize = 10.5;
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 2, 0, 0);
        note.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        text.Children.Add(note);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        Grid.SetColumn(toggle, 2);
        grid.Children.Add(toggle);

        return grid;
    }

    private void SyncSwitches(bool screenOn, bool soundOn)
    {
        _syncingSwitches = true;
        try
        {
            _screenSwitch.IsEnabled = _stream is not null;
            _soundSwitch.IsEnabled = _browserAudio is not null;
            _remoteSwitch.IsEnabled = _stream is not null;
            _adaptiveSwitch.IsEnabled = _capture is not null;
            if (_screenSwitch.IsChecked != screenOn) _screenSwitch.IsChecked = screenOn;
            if (_soundSwitch.IsChecked != soundOn) _soundSwitch.IsChecked = soundOn;
            bool remoteOn = _stream?.RemoteControl.InputEnabled == true;
            if (_remoteSwitch.IsChecked != remoteOn) _remoteSwitch.IsChecked = remoteOn;
            bool adaptiveOn = _capture?.AdaptiveQualityEnabled == true;
            if (_adaptiveSwitch.IsChecked != adaptiveOn) _adaptiveSwitch.IsChecked = adaptiveOn;
        }
        finally
        {
            _syncingSwitches = false;
        }
    }

    private FrameworkElement BuildFactsCard()
    {
        var card = new Border { Padding = new Thickness(18, 12, 18, 13) };
        card.SetResourceReference(StyleProperty, "TetherSheet");

        var grid = new Grid();
        for (var i = 0; i < 5; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        AddFact(grid, 0, "WATCHING", _clientsValue);
        AddFact(grid, 1, "DATA", _rateValue);
        AddFact(grid, 2, "SCREEN", _screenValue);
        AddFact(grid, 3, "SOUND", _soundValue);
        AddFact(grid, 4, "PC HEALTH", _systemValue);
        card.Child = grid;
        return card;
    }

    private static void AddFact(Grid grid, int column, string caption, TextBlock value)
    {
        value.FontSize = 14;
        value.FontWeight = FontWeights.SemiBold;
        value.Margin = new Thickness(0, 3, 0, 0);
        value.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");

        var captionText = new TextBlock { Text = caption, FontSize = 9.5, FontWeight = FontWeights.SemiBold };
        captionText.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");

        var stack = new StackPanel();
        stack.Children.Add(captionText);
        stack.Children.Add(value);
        if (column > 0) stack.Margin = new Thickness(18, 0, 0, 0);

        Grid.SetColumn(stack, column);
        grid.Children.Add(stack);
    }

    private static string FormatRate(double bytesPerSecond)
    {
        if (bytesPerSecond < 1) return "0 KB/s";
        if (bytesPerSecond < 1024 * 1024) return (bytesPerSecond / 1024).ToString("0", CultureInfo.InvariantCulture) + " KB/s";
        return (bytesPerSecond / (1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
    }

    private Task CopyLinksAsync()
    {
        string url = StreamUrl();
        if (string.IsNullOrEmpty(url))
        {
            Feedback("The link is not ready yet.");
            return Task.CompletedTask;
        }

        try
        {
            Clipboard.SetText(url);
            TetherSoundFx.Play(TetherCue.Success);
            Feedback("Link copied.");
        }
        catch (Exception ex)
        {
            Feedback("Clipboard: " + ex.Message);
        }

        return Task.CompletedTask;
    }
}
