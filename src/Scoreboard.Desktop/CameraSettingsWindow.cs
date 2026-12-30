using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 5 capture settings for one camera: resolution, frame rate, exposure, audio on the
/// recording, buffer length, reconnect and the capture-clock offset. Values are validated before
/// the live feed is reconfigured, and a bad value stays in its box with a plain reason.
/// </summary>
internal sealed class CameraSettingsWindow : Window
{
    sealed record ResolutionChoice(string Label, int Width, int Height)
    {
        public override string ToString() => Label;
    }

    static readonly ResolutionChoice[] Resolutions =
    [
        new("Device default", 0, 0),
        new("1280 × 720 · 720p", 1280, 720),
        new("1920 × 1080 · 1080p", 1920, 1080),
        new("2560 × 1440 · QHD", 2560, 1440),
        new("3840 × 2160 · 4K UHD", 3840, 2160),
        new("Custom", -1, -1)
    ];

    readonly int _cameraIndex;
    readonly ComboBox _resolution = new();
    readonly TextBox _width = new();
    readonly TextBox _height = new();
    readonly TextBox _frameRate = new();
    readonly CheckBox _exposureLock = new() { Content = "Lock exposure" };
    readonly TextBox _exposure = new();
    readonly CheckBox _audioOnRecord = new() { Content = "Record audio with the ring buffer" };
    readonly TextBox _buffer = new();
    readonly CheckBox _reconnect = new() { Content = "Reconnect automatically if the camera drops" };
    readonly TextBox _clockOffset = new();
    readonly CheckBox _mirrorRecording = new() { Content = "Record a second copy to a backup folder (video only)" };
    readonly TextBox _mirrorFolder = new();
    readonly Button _mirrorBrowse = new() { Content = "Browse…", MinHeight = 26, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0) };
    readonly TextBlock _error = new()
    {
        FontSize = 11,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0),
        Visibility = Visibility.Collapsed
    };
    bool _loading;

    CameraSettingsWindow(int cameraIndex, string theme)
    {
        _cameraIndex = Math.Max(0, cameraIndex);
        Title = $"Camera settings — {CameraFeed.CameraName(_cameraIndex)}";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");

        var root = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };
        root.Children.Add(new TextBlock
        {
            Text = CameraFeed.CameraName(_cameraIndex),
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Set how this camera captures. Changes are saved for this camera and take effect on the live feed without restarting the show. Zero or blank means the device default where shown.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Thickness(0, 0, 0, 10)
        });
        root.Children.Add(new TextBlock
        {
            Text = "CAPTURE",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Opacity = 0.7,
            Margin = new Thickness(0, 0, 0, 4)
        });

        _resolution.ItemsSource = Resolutions;
        _resolution.Margin = new Thickness(0, 0, 0, 6);
        _resolution.SelectionChanged += Resolution_Changed;
        root.Children.Add(FormRow("Resolution preset", _resolution));

        var sizeRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var sizeLabel = new TextBlock { Text = "Width × height", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
        sizeRow.Children.Add(sizeLabel);
        var sizeBoxes = new StackPanel { Orientation = Orientation.Horizontal };
        _width.Width = 84;
        _height.Width = 84;
        _width.ToolTip = "Capture width in pixels; leave blank with height for the device default";
        _height.ToolTip = "Capture height in pixels; leave blank with width for the device default";
        _width.TextChanged += Size_Changed;
        _height.TextChanged += Size_Changed;
        sizeBoxes.Children.Add(_width);
        sizeBoxes.Children.Add(new TextBlock { Text = "×", Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
        sizeBoxes.Children.Add(_height);
        Grid.SetColumn(sizeBoxes, 1);
        sizeRow.Children.Add(sizeBoxes);
        root.Children.Add(sizeRow);

        _frameRate.ToolTip = "Frames per second, 1–240; leave blank for the device default";
        root.Children.Add(FormRow("Frame rate (fps)", _frameRate));

        _exposureLock.Margin = new Thickness(0, 2, 0, 4);
        _exposureLock.Checked += (_, _) => _exposure.IsEnabled = true;
        _exposureLock.Unchecked += (_, _) => _exposure.IsEnabled = false;
        root.Children.Add(_exposureLock);
        _exposure.ToolTip = "Manual exposure value, −13 to 13; device dependent";
        root.Children.Add(FormRow("Exposure", _exposure));

        _audioOnRecord.Margin = new Thickness(0, 2, 0, 6);
        root.Children.Add(_audioOnRecord);

        root.Children.Add(new TextBlock
        {
            Text = "BUFFER AND CLOCK",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Opacity = 0.7,
            Margin = new Thickness(0, 4, 0, 4)
        });
        _buffer.ToolTip = "Seconds of ring buffer kept for this camera, 5–3600; blank uses the show-wide replay window";
        root.Children.Add(FormRow("Buffer length (s)", _buffer));
        _reconnect.Margin = new Thickness(0, 2, 0, 4);
        root.Children.Add(_reconnect);
        _clockOffset.ToolTip = "Capture clock offset in seconds, −3600 to 3600, added to every recorded clip";
        root.Children.Add(FormRow("Clock offset (s)", _clockOffset));

        root.Children.Add(new TextBlock
        {
            Text = "REDUNDANT RECORDING",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Opacity = 0.7,
            Margin = new Thickness(0, 8, 0, 4)
        });
        _mirrorRecording.Margin = new Thickness(0, 2, 0, 4);
        _mirrorRecording.ToolTip = "Write a second, video-only copy of each clip to the backup folder";
        root.Children.Add(_mirrorRecording);
        var mirrorRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        mirrorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        mirrorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mirrorRow.Children.Add(new TextBlock
        {
            Text = "Backup folder",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.8
        });
        var mirrorBoxes = new Grid();
        mirrorBoxes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mirrorBoxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _mirrorFolder.ToolTip = "Folder for the backup clips. Leave blank to use the default CameraClipsBackup folder.";
        mirrorBoxes.Children.Add(_mirrorFolder);
        Grid.SetColumn(_mirrorBrowse, 1);
        mirrorBoxes.Children.Add(_mirrorBrowse);
        Grid.SetColumn(mirrorBoxes, 1);
        mirrorRow.Children.Add(mirrorBoxes);
        root.Children.Add(mirrorRow);
        _mirrorBrowse.Click += (_, _) =>
        {
            try
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Choose a backup recording folder",
                    Multiselect = false
                };
                var current = _mirrorFolder.Text.Trim();
                if (System.IO.Directory.Exists(current)) dialog.InitialDirectory = current;
                if (dialog.ShowDialog() == true) _mirrorFolder.Text = dialog.FolderName;
            }
            catch (Exception ex)
            {
                Fail("Could not open the folder picker: " + ex.Message, _mirrorFolder);
            }
        };
        root.Children.Add(new TextBlock
        {
            Text = "The backup copy is video only. A backup error never stops the main recording. Leave the folder blank for the default backup folder.",
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            Margin = new Thickness(0, 0, 0, 6)
        });

        _error.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        root.Children.Add(_error);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinHeight = 36, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(4, 0, 0, 0) };
        var save = new Button { Content = "Apply", IsDefault = true, MinHeight = 36, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(4, 0, 0, 0) };
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        save.Click += (_, _) => Accept();
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        root.Children.Add(buttons);

        Content = root;
        LoadSettings();
        ThemeManager.Apply(this, theme);
        Loaded += (_, _) => { _resolution.Focus(); };
    }

    static FrameworkElement FormRow(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.8
        });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    void LoadSettings()
    {
        _loading = true;
        try
        {
            var settings = CameraCaptureSettingsStore.For(_cameraIndex).Normalized();
            _width.Text = settings.Width > 0 ? settings.Width.ToString(CultureInfo.InvariantCulture) : "";
            _height.Text = settings.Height > 0 ? settings.Height.ToString(CultureInfo.InvariantCulture) : "";
            _frameRate.Text = settings.FrameRate > 0 ? settings.FrameRate.ToString("0.###", CultureInfo.CurrentCulture) : "";
            _exposureLock.IsChecked = settings.ExposureLock;
            _exposure.Text = Math.Abs(settings.Exposure) > 0.0001
                ? settings.Exposure.ToString("0.###", CultureInfo.CurrentCulture) : "";
            _exposure.IsEnabled = settings.ExposureLock;
            _audioOnRecord.IsChecked = settings.AudioOnRecord;
            _buffer.Text = settings.BufferSeconds > 0 ? settings.BufferSeconds.ToString("0.#", CultureInfo.CurrentCulture) : "";
            _reconnect.IsChecked = settings.Reconnect;
            _clockOffset.Text = Math.Abs(settings.ClockOffsetSeconds) > 0.0001
                ? settings.ClockOffsetSeconds.ToString("0.###", CultureInfo.CurrentCulture) : "";
            _mirrorRecording.IsChecked = settings.MirrorRecording;
            _mirrorFolder.Text = settings.MirrorFolder ?? "";
            var presetIndex = Array.FindIndex(Resolutions, choice => choice.Width == settings.Width && choice.Height == settings.Height);
            _resolution.SelectedIndex = presetIndex >= 0 ? presetIndex : Resolutions.Length - 1;
            if (presetIndex < 0 && settings.Width == 0 && settings.Height == 0) _resolution.SelectedIndex = 0;
        }
        finally { _loading = false; }
    }

    void Resolution_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _resolution.SelectedItem is not ResolutionChoice choice || choice.Width < 0) return;
        _loading = true;
        try
        {
            _width.Text = choice.Width > 0 ? choice.Width.ToString(CultureInfo.InvariantCulture) : "";
            _height.Text = choice.Height > 0 ? choice.Height.ToString(CultureInfo.InvariantCulture) : "";
        }
        finally { _loading = false; }
    }

    void Size_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var presetIndex = Array.FindIndex(Resolutions, choice =>
                choice.Width >= 0
                && _width.Text.Trim() == (choice.Width > 0 ? choice.Width.ToString(CultureInfo.InvariantCulture) : "")
                && _height.Text.Trim() == (choice.Height > 0 ? choice.Height.ToString(CultureInfo.InvariantCulture) : ""));
            _resolution.SelectedIndex = presetIndex >= 0 ? presetIndex : Resolutions.Length - 1;
        }
        finally { _loading = false; }
    }

    void Fail(string message, Control field)
    {
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
        field.Focus();
        if (field is TextBox box) box.SelectAll();
    }

    void Accept()
    {
        _error.Visibility = Visibility.Collapsed;
        if (!TryInt(_width, 0, 7680, "Width", out var width, out var invalid)) { Fail(invalid, _width); return; }
        if (!TryInt(_height, 0, 4320, "Height", out var height, out invalid)) { Fail(invalid, _height); return; }
        if ((width == 0) != (height == 0))
        {
            Fail("Enter both width and height, or leave both blank for the device default.", width == 0 ? _width : _height);
            return;
        }
        if (width > 0 && width < 160)
        {
            Fail("Width must be at least 160 pixels, or blank for the device default.", _width);
            return;
        }
        if (height > 0 && height < 120)
        {
            Fail("Height must be at least 120 pixels, or blank for the device default.", _height);
            return;
        }
        if (!TryDouble(_frameRate, 0, 240, "Frame rate", out var fps, out invalid)) { Fail(invalid, _frameRate); return; }
        if (fps > 0 && fps < 1)
        {
            Fail("Frame rate must be between 1 and 240 fps, or blank for the device default.", _frameRate);
            return;
        }
        var exposureLock = _exposureLock.IsChecked == true;
        var exposure = 0.0;
        if (exposureLock)
        {
            if (!TryDouble(_exposure, -13, 13, "Exposure", out exposure, out invalid)) { Fail(invalid, _exposure); return; }
        }
        if (!TryDouble(_buffer, 0, 3600, "Buffer length", out var buffer, out invalid)) { Fail(invalid, _buffer); return; }
        if (buffer > 0 && buffer < 5)
        {
            Fail("Buffer length must be at least 5 seconds, or blank for the show-wide window.", _buffer);
            return;
        }
        if (!TryDouble(_clockOffset, -3600, 3600, "Clock offset", out var offset, out invalid)) { Fail(invalid, _clockOffset); return; }
        var mirrorRecording = _mirrorRecording.IsChecked == true;
        var mirrorFolder = _mirrorFolder.Text.Trim();
        if (mirrorRecording)
        {
            try
            {
                var primary = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(AppPaths.Combine("CameraClips")));
                var folder = mirrorFolder.Length == 0 ? AppPaths.Combine("CameraClipsBackup") : mirrorFolder;
                var backup = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));
                if (string.Equals(primary, backup, StringComparison.OrdinalIgnoreCase))
                {
                    Fail("Choose a backup folder that is different from the camera clip folder.", _mirrorFolder);
                    return;
                }
                mirrorFolder = folder;
            }
            catch (Exception ex)
            {
                Fail("Enter a valid backup folder path: " + ex.Message, _mirrorFolder);
                return;
            }
        }

        var settings = new CameraCaptureSettings
        {
            Width = width,
            Height = height,
            FrameRate = fps,
            ExposureLock = exposureLock,
            Exposure = exposure,
            AudioOnRecord = _audioOnRecord.IsChecked == true,
            BufferSeconds = buffer,
            Reconnect = _reconnect.IsChecked == true,
            ClockOffsetSeconds = offset,
            MirrorRecording = mirrorRecording,
            MirrorFolder = mirrorFolder
        }.Normalized();
        CameraFeed.Get(_cameraIndex).Configure(settings);
        DialogResult = true;
        Close();
    }

    static bool TryInt(TextBox box, int min, int max, string label, out int value, out string error)
    {
        value = 0;
        error = "";
        var text = box.Text.Trim();
        if (text.Length == 0) return true;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
        {
            error = $"{label} must be a whole number between {min} and {max}.";
            return false;
        }
        if (value < min || value > max)
        {
            error = $"{label} must be between {min} and {max}.";
            return false;
        }
        return true;
    }

    static bool TryDouble(TextBox box, double min, double max, string label, out double value, out string error)
    {
        value = 0;
        error = "";
        var text = box.Text.Trim();
        if (text.Length == 0) return true;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
            || !double.IsFinite(value))
        {
            error = $"{label} must be a number between {min:0.##} and {max:0.##}.";
            return false;
        }
        if (value < min || value > max)
        {
            error = $"{label} must be between {min:0.##} and {max:0.##}.";
            return false;
        }
        return true;
    }

    public static bool Ask(Window? owner, int cameraIndex, string theme)
    {
        var dialog = new CameraSettingsWindow(cameraIndex, theme);
        if (owner is not null) dialog.Owner = owner;
        return dialog.ShowDialog() == true;
    }
}
