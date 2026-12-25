namespace Tether.App.Media;

using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tether.App.Media.Control;
using Tether.App.Media.Reverse;
using Tether.App.Media.Screen;
using Tether.App.Setup;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Path = System.Windows.Shapes.Path;

/// <summary>
/// The Tablet page: scan QR card and popup, companion app card, tablet
/// microphone route card (with persisted route and echo-loop warning), and
/// optional wireless debugging card.
/// </summary>
public sealed partial class MediaWorkspace
{
    private bool _syncingMicRoute;

    private void BuildTabletPage()
    {
        _tabletPage.Margin = new Thickness(0, 0, 2, 0);

        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var scanCard = new Border { Padding = new Thickness(22, 20, 22, 20) };
        scanCard.SetResourceReference(StyleProperty, "TetherCard");

        var scanGrid = new Grid();
        scanGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        scanGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var qrBorder = new Border
        {
            Padding = new Thickness(13),
            CornerRadius = new CornerRadius(16),
            Background = Brushes.White,
        };
        qrBorder.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 26,
            ShadowDepth = 10,
            Direction = 270,
            Opacity = 0.42,
            Color = Colors.Black,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };
        _qrImage.Width = 148;
        _qrImage.Height = 148;
        RenderOptions.SetBitmapScalingMode(_qrImage, BitmapScalingMode.NearestNeighbor);
        qrBorder.Child = _qrImage;

        var qrButton = new Button
        {
            Content = qrBorder,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Click, or press Enter, to show it big",
        };
        qrButton.SetResourceReference(StyleProperty, "TetherCodeButton");
        qrButton.Click += (_, _) => ShowQrWindow();
        AutomationProperties.SetName(qrButton, "Show the scan code big");
        AutomationProperties.SetHelpText(qrButton, "Press Enter to show the code big");
        Grid.SetColumn(qrButton, 0);
        scanGrid.Children.Add(qrButton);

        var scanWords = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 0, 0, 0),
        };

        var scanTitle = new TextBlock
        {
            Text = "Scan to open",
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
        };
        scanTitle.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        scanWords.Children.Add(scanTitle);

        var scanBody = new TextBlock
        {
            Text = "Point the tablet camera at the code. Tether also finds this PC on the same network, so a typed address is only a fallback.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
            Margin = new Thickness(0, 6, 0, 0),
        };
        scanBody.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        scanWords.Children.Add(scanBody);

        _qrHint.Text = "Click the code, or press Enter, to make it big";
        _qrHint.SetResourceReference(TextBlock.ForegroundProperty, "TetherFaintBrush");
        _qrHint.FontSize = 10.5;
        _qrHint.Margin = new Thickness(0, 8, 0, 0);
        scanWords.Children.Add(_qrHint);

        Grid.SetColumn(scanWords, 1);
        scanGrid.Children.Add(scanWords);
        scanCard.Child = scanGrid;
        Grid.SetRow(scanCard, 0);
        page.Children.Add(scanCard);

        var cards = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        for (var i = 0; i < 3; i++)
        {
            cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var appCard = BuildAppCard();
        Grid.SetColumn(appCard, 0);
        cards.Children.Add(appCard);

        var micCard = BuildTabletMicCard();
        micCard.Margin = new Thickness(0, 0, 14, 0);
        Grid.SetColumn(micCard, 1);
        cards.Children.Add(micCard);

        var deviceCard = BuildWirelessDeviceCard();
        Grid.SetColumn(deviceCard, 2);
        cards.Children.Add(deviceCard);

        Grid.SetRow(cards, 1);
        page.Children.Add(cards);

        var bottomRow = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var fileDropCard = BuildFileDropCard();
        fileDropCard.Margin = new Thickness(0, 0, 14, 0);
        Grid.SetColumn(fileDropCard, 0);
        bottomRow.Children.Add(fileDropCard);

        var pinCard = BuildPairingPinCard();
        Grid.SetColumn(pinCard, 1);
        bottomRow.Children.Add(pinCard);

        Grid.SetRow(bottomRow, 2);
        page.Children.Add(bottomRow);

        _tabletPage.Children.Add(page);
    }

    private Border BuildPairingPinCard()
    {
        var card = new Border { Padding = new Thickness(22, 18, 22, 18) };
        card.SetResourceReference(StyleProperty, "TetherCard");

        var stack = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock { Text = "Pairing PIN", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        head.Children.Add(title);

        _pinSwitch.SetResourceReference(StyleProperty, "TetherSwitch");
        _pinSwitch.IsChecked = _options.RequirePin;
        AutomationProperties.SetName(_pinSwitch, "Require pairing PIN");
        _pinSwitch.Checked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOn); SetPinProtection(true); } };
        _pinSwitch.Unchecked += (_, _) => { if (!_syncingSwitches) { TetherSoundFx.Play(TetherCue.ToggleOff); SetPinProtection(false); } };
        Grid.SetColumn(_pinSwitch, 1);
        head.Children.Add(_pinSwitch);
        stack.Children.Add(head);

        var desc = new TextBlock
        {
            Text = "Optional lock for public or shared Wi-Fi. Leave off at home for instant connect.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
            Margin = new Thickness(0, 5, 0, 10),
        };
        desc.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        stack.Children.Add(desc);

        var pinRow = new Grid();
        pinRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pinRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _pinCodeText.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        _pinCodeText.FontSize = 18;
        _pinCodeText.FontWeight = FontWeights.Bold;
        _pinCodeText.VerticalAlignment = VerticalAlignment.Center;
        _pinCodeText.SetResourceReference(TextBlock.ForegroundProperty, "TetherAccentTextBrush");
        pinRow.Children.Add(_pinCodeText);

        _pinRegenButton.SetResourceReference(StyleProperty, "TetherButton");
        _pinRegenButton.Height = 30;
        _pinRegenButton.Padding = new Thickness(10, 0, 10, 0);
        _pinRegenButton.Content = BuildIconLabel("New PIN", "GeoRefresh", 10);
        AutomationProperties.SetName(_pinRegenButton, "Generate a new pairing PIN");
        _pinRegenButton.Click += (_, _) => RegeneratePairingPin();
        Grid.SetColumn(_pinRegenButton, 1);
        pinRow.Children.Add(_pinRegenButton);
        stack.Children.Add(pinRow);

        card.Child = stack;
        RefreshPinCard();
        return card;
    }

    private void SetPinProtection(bool enabled)
    {
        if (_stream is null) return;
        string pin = _stream.Security.Configure(enabled, _options.SecurityPin);
        _options.RequirePin = enabled;
        _options.SecurityPin = pin;
        _store.Save(_options);
        RefreshPinCard();
        Feedback(enabled
            ? "Pairing PIN enabled (" + pin + "): new tablets must enter this code."
            : "Pairing PIN disabled: LAN tablets connect directly.");
    }

    private void RegeneratePairingPin()
    {
        if (_stream is null) return;
        string pin = _stream.Security.RegeneratePin();
        _options.SecurityPin = pin;
        _store.Save(_options);
        RefreshPinCard();
        Feedback("New pairing PIN: " + pin);
    }

    private void RefreshPinCard()
    {
        bool on = _stream?.Security.Enabled == true;
        string pin = _stream?.Security.Pin ?? "";
        _pinCodeText.Text = on && pin.Length == 4 ? "PIN " + pin : "Off (open LAN)";
        _pinRegenButton.IsEnabled = on;
    }

    private Border BuildFileDropCard()
    {
        var card = new Border
        {
            Padding = new Thickness(22, 18, 22, 18),
            AllowDrop = true,
        };
        card.SetResourceReference(StyleProperty, "TetherCard");
        card.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                ? System.Windows.DragDropEffects.Copy
                : System.Windows.DragDropEffects.None;
            e.Handled = true;
        };
        card.Drop += (_, e) =>
        {
            if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                StageFilesForTablet(files);
            }
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
        var title = new TextBlock { Text = "LAN file drop", FontSize = 16, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        left.Children.Add(title);

        var desc = new TextBlock
        {
            Text = "Share files both ways over local Wi-Fi (up to 256 MB). Drop files onto this card or pick them below.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
            Margin = new Thickness(0, 4, 0, 6),
        };
        desc.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        left.Children.Add(desc);

        _fileDropStatus.FontSize = 10.5;
        _fileDropStatus.TextWrapping = TextWrapping.Wrap;
        _fileDropStatus.SetResourceReference(TextBlock.ForegroundProperty, "TetherAccentTextBrush");
        left.Children.Add(_fileDropStatus);

        _fileDropLatest.FontSize = 10.5;
        _fileDropLatest.TextWrapping = TextWrapping.Wrap;
        _fileDropLatest.Margin = new Thickness(0, 2, 0, 0);
        _fileDropLatest.SetResourceReference(TextBlock.ForegroundProperty, "TetherFaintBrush");
        left.Children.Add(_fileDropLatest);

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var actions = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var shareBtn = new Button
        {
            Height = 36,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(0, 0, 8, 0),
            Content = BuildIconLabel("Share files", "GeoArrowUp", 11),
        };
        shareBtn.SetResourceReference(StyleProperty, "TetherPrimary");
        AutomationProperties.SetName(shareBtn, "Share files with tablet");
        shareBtn.Click += (_, _) => PickFilesToShare();
        actions.Children.Add(shareBtn);

        var shotBtn = new Button
        {
            Height = 36,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            Content = BuildIconLabel("Screenshot", "GeoMonitor", 11),
        };
        shotBtn.SetResourceReference(StyleProperty, "TetherButton");
        AutomationProperties.SetName(shotBtn, "Capture full-resolution screenshot for tablet");
        shotBtn.Click += (_, _) => CaptureScreenshotToDrop();
        actions.Children.Add(shotBtn);

        var openBtn = new Button
        {
            Height = 36,
            Padding = new Thickness(14, 0, 14, 0),
            Content = BuildIconLabel("Open folder", "GeoFolder", 11),
        };
        openBtn.SetResourceReference(StyleProperty, "TetherButton");
        AutomationProperties.SetName(openBtn, "Open file drop folder");
        openBtn.Click += (_, _) => OpenFileDropFolder();
        actions.Children.Add(openBtn);

        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        card.Child = grid;
        RefreshFileDropSummary();
        return card;
    }

    private void PickFilesToShare()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose files to share with the tablet",
            Multiselect = true,
        };
        if (dialog.ShowDialog() == true && dialog.FileNames.Length > 0)
        {
            StageFilesForTablet(dialog.FileNames);
        }
    }

    private void StageFilesForTablet(string[] paths)
    {
        if (_stream is null) return;
        int added = 0;
        string? lastName = null;
        foreach (string path in paths)
        {
            try
            {
                if (!File.Exists(path)) continue;
                SharedFileEntry entry = _stream.Files.StageLocalFile(path);
                lastName = entry.Name;
                added++;
            }
            catch (Exception ex)
            {
                Feedback("File drop: " + ex.Message);
            }
        }

        if (added > 0)
        {
            RefreshFileDropSummary();
            string msg = added == 1
                ? "Ready on tablet: " + lastName
                : added.ToString(CultureInfo.InvariantCulture) + " files ready on tablet.";
            Feedback(msg);
        }
    }

    private void OpenFileDropFolder()
    {
        if (_stream is null) return;
        try
        {
            Directory.CreateDirectory(_stream.Files.DirectoryPath);
            _ = ShellExecuteW(0, "open", _stream.Files.DirectoryPath, null, null, 5);
        }
        catch (Exception ex)
        {
            Feedback("Folder: " + ex.Message);
        }
    }

    private void CaptureScreenshotToDrop()
    {
        if (_capture is null || _stream is null) return;
        byte[]? png = _capture.CaptureScreenshotPng();
        if (png is null || png.Length == 0)
        {
            Feedback("Could not capture screenshot right now.");
            return;
        }
        string name = "screenshot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".png";
        SharedFileEntry saved = _stream.Files.SaveBytes(name, png);
        TetherSoundFx.Play(TetherCue.Shutter);
        RefreshFileDropSummary();
        Feedback("Screenshot ready for tablet: " + saved.Name);
    }

    private void OnFileReceivedFromTablet(SharedFileEntry entry)
    {
        if (_disposed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            RefreshFileDropSummary();
            TetherSoundFx.Play(TetherCue.Success);
            string msg = "Received from tablet: " + entry.Name;
            Feedback(msg);
            CompletionNotification?.Invoke(msg);
        });
    }

    private void RefreshFileDropSummary()
    {
        if (_stream is null)
        {
            _fileDropStatus.Text = "File drop unavailable";
            _fileDropLatest.Text = string.Empty;
            return;
        }

        IReadOnlyList<SharedFileEntry> list = _stream.Files.ListFiles();
        string folder = _stream.Files.DirectoryPath;
        _fileDropStatus.Text = list.Count == 0
            ? folder + " \u00b7 No shared files yet"
            : folder + " \u00b7 " + list.Count.ToString(CultureInfo.InvariantCulture) + (list.Count == 1 ? " file ready" : " files ready");
        _fileDropLatest.Text = list.Count > 0 ? "Latest: " + list[0].Name : "Files sent from the tablet appear here automatically.";
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ShellExecuteW(nint hwnd, string lpOperation, string lpFile, string? lpParameters, string? lpDirectory, int nShowCmd);

    private Border BuildAppCard()
    {
        var appCard = new Border { Padding = new Thickness(22, 20, 22, 20), Margin = new Thickness(0, 0, 14, 0) };
        appCard.SetResourceReference(StyleProperty, "TetherCard");

        var appGrid = new Grid();
        appGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        appGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        appGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var appHead = new StackPanel();
        var appTitle = new TextBlock { Text = "The tablet app", FontSize = 16, FontWeight = FontWeights.SemiBold };
        appTitle.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        appHead.Children.Add(appTitle);
        var appBody = new TextBlock
        {
            Text = "A full-screen picture, one tap to the sound, and the scan code built in. The browser works without it; the app keeps the tablet awake.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
            Margin = new Thickness(0, 5, 0, 14),
        };
        appBody.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        appHead.Children.Add(appBody);
        Grid.SetRow(appHead, 0);
        appGrid.Children.Add(appHead);

        var appActions = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetRow(appActions, 2);
        appGrid.Children.Add(appActions);

        var install = ActionButton("Install on tablet", "GeoDownload", InstallTabletAppAsync, primary: true);
        install.Height = 40;
        install.HorizontalAlignment = HorizontalAlignment.Stretch;
        install.Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetName(install, "Install the tablet app");
        appActions.Children.Add(install);

        var openScreen = ActionButton("Open screen", "GeoPlay", OpenScreenOnTabletAsync);
        openScreen.HorizontalAlignment = HorizontalAlignment.Stretch;
        openScreen.Margin = new Thickness(0, 0, 0, 8);
        appActions.Children.Add(openScreen);

        var openSound = ActionButton("Open sound", "GeoActivity", OpenSoundOnTabletAsync);
        openSound.HorizontalAlignment = HorizontalAlignment.Stretch;
        openSound.Margin = new Thickness(0);
        appActions.Children.Add(openSound);

        var promise = new TextBlock
        {
            Text = "No account, no cloud: the tablet talks to this PC only.",
            FontSize = 10,
            LineHeight = 15,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(1, 12, 0, 0),
        };
        promise.SetResourceReference(TextBlock.ForegroundProperty, "TetherFaintBrush");
        appActions.Children.Add(promise);

        appCard.Child = appGrid;
        return appCard;
    }

    private Border BuildWirelessDeviceCard()
    {
        var deviceCard = new Border { Padding = new Thickness(22, 20, 22, 20) };
        deviceCard.SetResourceReference(StyleProperty, "TetherCard");
        var deviceStack = new StackPanel();

        var deviceTitle = new TextBlock { Text = "Wireless debugging", FontSize = 16, FontWeight = FontWeights.SemiBold };
        deviceTitle.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        deviceStack.Children.Add(deviceTitle);

        var deviceBody = new TextBlock
        {
            Text = "Filled in when the tablet opens the stream. The link is optional: it installs the app or opens a page.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
            Margin = new Thickness(0, 5, 0, 14),
        };
        deviceBody.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        deviceStack.Children.Add(deviceBody);

        _deviceHostBox.SetResourceReference(StyleProperty, "TetherInput");
        _deviceHostBox.MinWidth = 0;
        _deviceHostBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        _deviceHostBox.Text = _options.DeviceHost;
        _devicePortBox.SetResourceReference(StyleProperty, "TetherInput");
        _devicePortBox.Width = 96;
        _devicePortBox.HorizontalAlignment = HorizontalAlignment.Left;
        _devicePortBox.Text = _options.DevicePort.ToString(CultureInfo.InvariantCulture);

        deviceStack.Children.Add(FieldControl("Tablet address", _deviceHostBox));
        deviceStack.Children.Add(FieldControl("Port", _devicePortBox));

        var deviceActions = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var save = ActionButton("Save and find", "GeoRefresh", RefreshDevicesAsync);
        save.Height = 36;
        save.Margin = new Thickness(0, 0, 0, 8);
        deviceActions.Children.Add(save);

        var retry = ActionButton("Try again", "GeoPlay", RetryLinkAsync);
        retry.Height = 36;
        retry.Margin = new Thickness(8, 0, 0, 8);
        deviceActions.Children.Add(retry);
        deviceStack.Children.Add(deviceActions);

        _deviceStatus.Text = "The address is used for the device link only.";
        _deviceStatus.FontSize = 10.5;
        _deviceStatus.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        deviceStack.Children.Add(_deviceStatus);

        _linkStatus.FontSize = 10.5;
        SetTone(_linkStatus, "TetherMutedBrush");
        deviceStack.Children.Add(_linkStatus);

        deviceCard.Child = deviceStack;
        return deviceCard;
    }

    private Border BuildTabletMicCard()
    {
        var card = new Border { Padding = new Thickness(22, 20, 22, 20), Margin = new Thickness(0) };
        card.SetResourceReference(StyleProperty, "TetherCard");

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new StackPanel();
        var headTitle = new TextBlock { Text = "Tablet microphone", FontSize = 16, FontWeight = FontWeights.SemiBold };
        headTitle.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        top.Children.Add(headTitle);

        var line = new TextBlock
        {
            Text = "The microphone of the tablet, heard here. Turn it on at the tablet.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
            Margin = new Thickness(0, 5, 0, 14),
        };
        line.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        top.Children.Add(line);

        var levelLabel = new TextBlock { Text = "LEVEL", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        levelLabel.SetResourceReference(TextBlock.ForegroundProperty, "TetherFaintBrush");
        top.Children.Add(levelLabel);

        _micLevelTrack.Height = 6;
        _micLevelTrack.CornerRadius = new CornerRadius(3);
        _micLevelTrack.SetResourceReference(Border.BackgroundProperty, "TetherTrackBrush");
        _micLevelFill.SetResourceReference(Border.BackgroundProperty, "TetherAccentBrush");
        _micLevelTrack.Child = _micLevelFill;
        top.Children.Add(_micLevelTrack);

        var routeLabel = new TextBlock
        {
            Text = TabletMicReceiver.HasVirtualCable
                ? "Send into " + TabletMicReceiver.VirtualCableName
                : "No virtual microphone cable found",
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 6),
        };
        routeLabel.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        top.Children.Add(routeLabel);

        _syncingMicRoute = true;
        try
        {
            _micRouteBox.FontSize = 11.5;
            _micRouteBox.HorizontalAlignment = HorizontalAlignment.Stretch;
            _micRouteBox.Margin = new Thickness(0);
            _micRouteBox.Items.Add("Off");
            _micRouteBox.Items.Add("PC microphone");
            _micRouteBox.Items.Add("Speakers");
            _micRouteBox.SelectedIndex = _options.MicRoute switch
            {
                "cable" => 1,
                "speakers" => 2,
                _ => 0,
            };
        }
        finally
        {
            _syncingMicRoute = false;
        }
        _micRouteBox.SelectionChanged += (_, _) =>
        {
            if (!_syncingMicRoute) ApplyMicRoute(persist: true, silent: false);
        };
        AutomationProperties.SetName(_micRouteBox, "Tablet microphone route");
        top.Children.Add(_micRouteBox);
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        var foot = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        _micNote.Text = TabletMicReceiver.HasVirtualCable
            ? "Every program can use it after choosing CABLE Output as its microphone."
            : "For every program to see it as a microphone, install the virtual cable once.";
        _micNote.FontSize = 10.5;
        _micNote.LineHeight = 16;
        _micNote.SetResourceReference(TextBlock.ForegroundProperty, "TetherFaintBrush");
        foot.Children.Add(_micNote);

        if (!TabletMicReceiver.HasVirtualCable)
        {
            _micDriverButton.SetResourceReference(StyleProperty, "TetherButton");
            _micDriverButton.Height = 30;
            _micDriverButton.Padding = new Thickness(11, 0, 11, 0);
            _micDriverButton.Margin = new Thickness(0, 10, 0, 0);
            _micDriverButton.HorizontalAlignment = HorizontalAlignment.Left;
            _micDriverButton.Content = BuildIconLabel("Set up the driver", "GeoDownload", 10);
            AutomationProperties.SetName(_micDriverButton, "Set up the microphone driver");
            _micDriverButton.Click += (_, _) => OpenMicrophoneDriver();
            foot.Children.Add(_micDriverButton);
        }

        Grid.SetRow(foot, 2);
        grid.Children.Add(foot);

        card.Child = grid;
        return card;
    }

    private void RestoreSavedMicRoute()
    {
        if (_micRouteBox.SelectedIndex == 0) return;
        ApplyMicRoute(persist: false, silent: true);
    }

    private void SetMicRouteFromRemote(string route)
    {
        int index = route switch
        {
            "cable" => 1,
            "speakers" => 2,
            _ => 0,
        };
        _syncingMicRoute = true;
        try { _micRouteBox.SelectedIndex = index; }
        finally { _syncingMicRoute = false; }
        ApplyMicRoute(persist: true, silent: true);
    }

    private void OpenMicrophoneDriver()
    {
        (bool ok, string message) = MicrophoneDriver.Open();
        Feedback(message);
        _micNote.Text = message;
    }

    private void ApplyMicRoute(bool persist, bool silent)
    {
        if (_disposed || _stream is null) return;

        (_micRoute, string storedRoute) = _micRouteBox.SelectedIndex switch
        {
            1 => (TabletMicOutput.VirtualCable, "cable"),
            2 => (TabletMicOutput.Speakers, "speakers"),
            _ => (TabletMicOutput.Off, "off"),
        };

        if (persist && !string.Equals(_options.MicRoute, storedRoute, StringComparison.Ordinal))
        {
            _options.MicRoute = storedRoute;
            _store.Save(_options);
        }

        var mic = _stream.Reverse.Mic;
        bool ok = mic.SetRoute(_micRoute);
        bool echoRisk = ok && _micRoute == TabletMicOutput.Speakers && SoundLive;

        if (!silent)
        {
            if (ok && _micRoute == TabletMicOutput.VirtualCable)
            {
                Feedback("The tablet microphone now plays into the virtual cable. Pick CABLE Output as the microphone in any program.");
            }
            else if (echoRisk)
            {
                Feedback("The tablet microphone plays on this PC's speakers. Turn off PC Sound or use headphones to avoid echo.");
            }
            else if (ok && _micRoute == TabletMicOutput.Speakers)
            {
                Feedback("The tablet microphone plays on this PC.");
            }
            else if (!ok)
            {
                Feedback(mic.Problem ?? "The tablet microphone could not be routed.");
            }
        }

        _micNote.Text = !ok
            ? (mic.Problem ?? "The tablet microphone could not be routed.")
            : echoRisk
                ? "Playing into " + mic.DeviceName + ". Turn off PC Sound or use headphones to avoid echo."
                : (mic.DeviceName is null ? "The tablet microphone is not routed." : "Playing into " + mic.DeviceName + ".");
    }

    private void UpdateMicLevel()
    {
        if (_disposed || _stream is null) return;

        var mic = _stream.Reverse.Mic;
        double level = Math.Clamp(mic.Level, 0, 1);
        _micLevelFill.Width = Math.Max(0, _micLevelTrack.ActualWidth * level);

        if (!mic.IsReceiving)
        {
            _micLevelFill.Width = 0;
            if (_micRoute != TabletMicOutput.Off && mic.Problem is not null)
            {
                _micNote.Text = mic.Problem;
            }
        }
    }

    private void UpdateQrCode(string url)
    {
        if (string.IsNullOrEmpty(url))
        {
            _qrUrl = string.Empty;
            _qrImage.Source = null;
            return;
        }

        if (!string.Equals(_qrUrl, url, StringComparison.Ordinal))
        {
            _qrUrl = url;
            try { _qrImage.Source = QrCodeImage.Create(url, 4); }
            catch (Exception) { _qrImage.Source = null; }

            if (_qrWindow is not null)
            {
                _qrWindow.Content = BuildQrPanel(_qrWindow, url, 8, 380);
            }
        }
    }

    private void ShowQrWindow()
    {
        if (string.IsNullOrEmpty(_qrUrl)) return;

        if (_qrWindow is not null)
        {
            _qrWindow.Activate();
            return;
        }

        var window = new Window
        {
            Title = "Tether - scan this code",
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ShowInTaskbar = false,
        };
        window.Content = BuildQrPanel(window, _qrUrl, 8, 380);
        window.SourceInitialized += (_, _) => CaptureExclusion.Apply(window);
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        window.Closed += (_, _) => _qrWindow = null;
        _qrWindow = window;
        window.Show();
    }

    private FrameworkElement BuildQrPanel(Window window, string url, int module, int side)
    {
        var card = new Border
        {
            Margin = new Thickness(18),
            CornerRadius = new CornerRadius(22),
        };
        card.SetResourceReference(Border.BackgroundProperty, "TetherSurfaceBrush");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 44,
            ShadowDepth = 12,
            Direction = 270,
            Opacity = 0.5,
            Color = Colors.Black,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };

        var layers = new Grid();
        var sheen = new Border
        {
            CornerRadius = new CornerRadius(22),
            IsHitTestVisible = false,
        };
        sheen.SetResourceReference(Border.BackgroundProperty, "TetherSheenBrush");
        layers.Children.Add(sheen);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var bar = new Grid { Background = Brushes.Transparent };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.MouseLeftButtonDown += (_, _) =>
        {
            try { window.DragMove(); }
            catch (InvalidOperationException) { /* the button was released mid-drag */ }
        };

        var barTitle = new TextBlock
        {
            Text = "Scan to open",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20, 0, 0, 0),
        };
        barTitle.SetResourceReference(TextBlock.ForegroundProperty, "TetherTextBrush");
        bar.Children.Add(barTitle);

        var close = new Button
        {
            Width = 34,
            Height = 26,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        close.SetResourceReference(StyleProperty, "TetherTitleCloseButton");
        close.ToolTip = "Close";
        AutomationProperties.SetName(close, "Close the scan code");
        var closeIcon = new Path { Width = 11, Height = 11 };
        closeIcon.SetResourceReference(Path.DataProperty, "GeoClose");
        closeIcon.SetResourceReference(StyleProperty, "TetherIcon");
        close.Content = closeIcon;
        close.Click += (_, _) => window.Close();
        Grid.SetColumn(close, 1);
        bar.Children.Add(close);

        Grid.SetRow(bar, 0);
        root.Children.Add(bar);

        var body = new StackPanel { Margin = new Thickness(26, 0, 26, 26) };

        var border = new Border
        {
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(18),
            Background = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        border.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 30,
            ShadowDepth = 12,
            Direction = 270,
            Opacity = 0.45,
            Color = Colors.Black,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };

        var code = new Image { Width = side, Height = side, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(code, BitmapScalingMode.NearestNeighbor);
        try { code.Source = QrCodeImage.Create(url, module); }
        catch (Exception) { /* the address below still opens the page */ }
        border.Child = code;
        body.Children.Add(border);

        var address = new TextBlock
        {
            Text = url,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 13,
            Margin = new Thickness(0, 18, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        address.SetResourceReference(TextBlock.ForegroundProperty, "TetherAccentTextBrush");
        body.Children.Add(address);

        var note = new TextBlock
        {
            Text = "Point the tablet camera at the code. It reads only the square in the middle of its screen.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            LineHeight = 17,
            MaxWidth = side,
            Margin = new Thickness(0, 8, 0, 0),
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TetherMutedBrush");
        body.Children.Add(note);

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        layers.Children.Add(root);
        card.Child = layers;
        return card;
    }

    private static StackPanel FieldControl(string label, System.Windows.Controls.Control value)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var caption = new TextBlock
        {
            Text = label,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(1, 0, 0, 4),
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TetherFaintBrush");
        stack.Children.Add(caption);
        stack.Children.Add(value);
        return stack;
    }
}
