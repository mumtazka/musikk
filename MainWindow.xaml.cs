using System.IO;
using System.Net.Http;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;
using FontFamily = System.Windows.Media.FontFamily;
using Rectangle = System.Windows.Shapes.Rectangle;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Windows.Media.Control;

namespace DesktopLyrics;

public partial class MainWindow : Window
{
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint parameter, System.Text.StringBuilder result, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly object audioLock = new();
    readonly float[] samples = new float[2048];
    readonly Complex[] fft = new Complex[2048];
    readonly double[] levels = new double[80];
    readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopLyrics", "settings.json");
    WasapiLoopbackCapture? capture;
    GlobalSystemMediaTransportControlsSessionManager? media;
    GlobalSystemMediaTransportControlsSession? activeSession;
    List<(double Time, string Text)> lines = [];
    string track = "";
    string wallpaper = "";
    int cursor;
    bool dragging;
    Point dragStart;
    Point origin;
    double x = 190, y = 280;
    bool showBars = true, showLyrics = true, dynamicColor = true;
    string fixedColor = "#a2d9a6";
    System.Windows.Forms.NotifyIcon? tray;
    record Settings(double X, double Y, bool ShowBars, bool ShowLyrics, bool DynamicColor, string FixedColor);
    DateTime nextMediaCheck = DateTime.MinValue;
    DateTime nextLyricsRetry = DateTime.MinValue;
    bool checking;

    public MainWindow()
    {
        InitializeComponent();
        Left = SystemParameters.VirtualScreenLeft; Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth; Height = SystemParameters.VirtualScreenHeight;
        var font = new FontFamily(new Uri("pack://application:,,,/"), "./Assets/#Bricolage Grotesque");
        Previous.FontFamily = Current.FontFamily = Next.FontFamily = font;
        LoadSettings();
        Lyrics.Margin = new Thickness(x, y, 0, 0);
        Loaded += async (_, _) => { AttachDesktop(); CreateMenu(); ApplySettings(); StartAudio(); try { media = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); } catch { } timer.Start(); };
        timer.Tick += async (_, _) => { DrawBars(); RenderLyrics(); if (DateTime.UtcNow >= nextMediaCheck && !checking) await UpdateMedia(); };
        Closed += (_, _) => { timer.Stop(); capture?.Dispose(); tray?.Dispose(); http.Dispose(); };
    }
    void AttachDesktop()
    {
        var progman = FindWindow("Progman", null);
        SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out _);
        SetParent(new System.Windows.Interop.WindowInteropHelper(this).Handle, progman);
    }
    static float DecodeSample(byte[] buffer, int i, int bytes, bool isFloat)
    {
        if (isFloat) return bytes == 4 ? BitConverter.ToSingle(buffer, i) :
            bytes == 8 ? (float)BitConverter.ToDouble(buffer, i) : 0f;
        return bytes switch {
            1 => (buffer[i] - 128) / 128f,
            2 => BitConverter.ToInt16(buffer, i) / 32768f,
            3 => ((buffer[i] | buffer[i + 1] << 8 | buffer[i + 2] << 16) << 8 >> 8) / 8388608f,
            4 => BitConverter.ToInt32(buffer, i) / 2147483648f,
            _ => 0f
        };
    }
    void StartAudio()
    {
        try {
            var source = new WasapiLoopbackCapture();
            capture = source;
            var format = source.WaveFormat;
            int bytes = format.BitsPerSample / 8;
            int channels = format.Channels;
            bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                format is WaveFormatExtensible extensible && extensible.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
            source.DataAvailable += (_, e) => {
                if (bytes <= 0 || channels <= 0) return;
                lock (audioLock) {
                    for (int i = 0; i + bytes * channels <= e.BytesRecorded; i += bytes * channels) {
                        float value = 0;
                        for (int channel = 0; channel < channels; channel++) {
                            float sample = DecodeSample(e.Buffer, i + channel * bytes, bytes, isFloat);
                            if (float.IsFinite(sample)) value += Math.Clamp(sample, -1f, 1f);
                        }
                        samples[cursor] = value / channels;
                        cursor = (cursor + 1) % samples.Length;
                    }
                }
            };
            source.StartRecording();
        } catch (Exception e) {
            System.Diagnostics.Trace.TraceWarning("Audio capture: " + e.GetType().Name);
            capture?.Dispose(); capture = null;
        }
    }
    void DrawBars()
    {
        if (!showBars) { Bars.Children.Clear(); return; }
        lock (audioLock) for (int i = 0; i < fft.Length; i++) fft[i] = samples[(cursor + i) % samples.Length] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (fft.Length - 1)));
        for (int i = 1, j = 0; i < fft.Length; i++) {
            int bit = fft.Length >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit;
            if (i < j) (fft[i], fft[j]) = (fft[j], fft[i]);
        }
        for (int length = 2; length <= fft.Length; length *= 2) {
            Complex step = Complex.FromPolarCoordinates(1, -2 * Math.PI / length);
            for (int start = 0; start < fft.Length; start += length) {
                Complex w = Complex.One;
                for (int j = 0; j < length / 2; j++) {
                    var a = fft[start + j]; var b = w * fft[start + j + length / 2];
                    fft[start + j] = a + b; fft[start + j + length / 2] = a - b; w *= step;
                }
            }
        }
        Bars.Width = ActualWidth; Bars.Height = 220;
        if (Bars.Children.Count != levels.Length) {
            Bars.Children.Clear();
            for (int i = 0; i < levels.Length; i++) Bars.Children.Add(new Rectangle());
        }
        for (int i = 0; i < levels.Length; i++) {
            int bin = Math.Clamp((int)Math.Pow(2, 1 + i * 8.5 / levels.Length), 1, 1023);
            double target = Math.Min(1, fft[bin].Magnitude / 22);
            levels[i] = levels[i] * .7 + target * .3;
            double width = ActualWidth / levels.Length;
            double height = levels[i] * 200;
            var bar = (Rectangle)Bars.Children[i];
            bar.Width = Math.Max(1, width - 3); bar.Height = height; bar.Fill = Current.Foreground;
            Canvas.SetLeft(bar, i * width); Canvas.SetTop(bar, 220 - height);
        }
    }
    async Task UpdateMedia()
    {
        checking = true; nextMediaCheck = DateTime.UtcNow.AddMilliseconds(500);
        try {
            if (dynamicColor) UpdateWallpaper();
            media ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = media.GetCurrentSession();
            if (session == null) {
                activeSession = null; track = ""; lines.Clear();
                Previous.Text = Current.Text = Next.Text = ""; return;
            }
            var info = await session.TryGetMediaPropertiesAsync();
            activeSession = session;
            var key = info.Artist + "\n" + info.Title;
            if (key != track) {
                track = key; lines.Clear(); Previous.Text = Current.Text = Next.Text = "";
                nextLyricsRetry = DateTime.MinValue;
            }
            if (lines.Count == 0 && DateTime.UtcNow >= nextLyricsRetry && info.Title.Length > 0 && info.Artist.Length > 0) {
                // Retry transient network failures without repeatedly requesting missing songs.
                nextLyricsRetry = DateTime.UtcNow.AddSeconds(15);
                var query = $"https://lrclib.net/api/get?artist_name={Uri.EscapeDataString(info.Artist)}&track_name={Uri.EscapeDataString(info.Title)}";
                using var response = await http.GetAsync(query);
                if (response.IsSuccessStatusCode) {
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    if (json.RootElement.TryGetProperty("syncedLyrics", out var lyrics) && lyrics.ValueKind == JsonValueKind.String)
                        lines = ParseLyrics(lyrics.GetString() ?? "");
                    nextLyricsRetry = DateTime.MaxValue;
                } else if ((int)response.StatusCode == 404) nextLyricsRetry = DateTime.MaxValue;
            }
            RenderLyrics();
        } catch (Exception e) { System.Diagnostics.Trace.TraceWarning("Media update: " + e.GetType().Name); } finally { checking = false; }
    }
    static double PositionAt(double position, DateTimeOffset updated, DateTimeOffset now, bool playing, double rate, double duration)
    {
        if (playing && updated != default)
            position += Math.Max(0, (now - updated).TotalSeconds) * (double.IsFinite(rate) ? rate : 1);
        position = Math.Max(0, position);
        return duration > 0 ? Math.Min(position, duration) : position;
    }
    void RenderLyrics()
    {
        if (activeSession == null) return;
        try {
            var timeline = activeSession.GetTimelineProperties();
            var playback = activeSession.GetPlaybackInfo();
            double position = PositionAt(timeline.Position.TotalSeconds, timeline.LastUpdatedTime, DateTimeOffset.UtcNow,
                playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                playback.PlaybackRate ?? 1, timeline.EndTime.TotalSeconds);
            int active = lines.FindLastIndex(line => line.Time <= position);
            Previous.Text = active > 0 ? lines[active - 1].Text : "";
            Current.Text = active >= 0 ? lines[active].Text : "";
            Next.Text = active + 1 < lines.Count ? lines[active + 1].Text : "";
        } catch (Exception e) { System.Diagnostics.Trace.TraceWarning("Lyrics render: " + e.GetType().Name); }
    }
    static List<(double Time, string Text)> ParseLyrics(string value)
    {
        var result = new List<(double, string)>();
        foreach (string line in value.Split('\n')) {
            var matches = Regex.Matches(line, @"\[(\d+):(\d+(?:\.\d+)?)\]");
            string text = Regex.Replace(line, @"\[\d+:\d+(?:\.\d+)?\]", "").Trim();
            foreach (Match match in matches)
                if (int.TryParse(match.Groups[1].Value, out int minutes) && double.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double seconds) && double.IsFinite(seconds) && seconds < 60)
                    result.Add((minutes * 60d + seconds, text));
        }
        return result.OrderBy(line => line.Item1).ToList();
    }
    void UpdateWallpaper()
    {
        var path = new System.Text.StringBuilder(1024);
        if (!SystemParametersInfo(0x73, (uint)path.Capacity, path, 0) || path.ToString() == wallpaper) return;
        wallpaper = path.ToString();
        try {
            var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.UriSource = new Uri(wallpaper); bitmap.DecodePixelWidth = 32; bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.EndInit();
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4]; converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
            double brightness = 0;
            for (int i = 0; i < pixels.Length; i += 4) brightness += (pixels[i] * .0722 + pixels[i + 1] * .7152 + pixels[i + 2] * .2126) / 255;
            bool light = brightness / (pixels.Length / 4) > .55;
            Current.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#245c31" : "#a2d9a6"));
            Previous.Foreground = Next.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#1e2b24" : "#f0f4f1"));
        } catch { }
    }
    void StartDrag(object sender, MouseButtonEventArgs e) { dragging = true; dragStart = e.GetPosition(this); origin = new Point(x, y); Lyrics.CaptureMouse(); }
    void DragMoveWidget(object sender, MouseEventArgs e) { if (!dragging) return; var p = e.GetPosition(this); x = Math.Clamp(origin.X + p.X - dragStart.X, 0, Math.Max(0, ActualWidth - Lyrics.ActualWidth)); y = Math.Clamp(origin.Y + p.Y - dragStart.Y, 0, Math.Max(0, ActualHeight - Lyrics.ActualHeight)); Lyrics.Margin = new Thickness(x, y, 0, 0); }
    void EndDrag(object sender, MouseButtonEventArgs e) { dragging = false; Lyrics.ReleaseMouseCapture(); SaveSettings(); }
    void SaveSettings() {
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(new Settings(x, y, showBars, showLyrics, dynamicColor, fixedColor)));
    }
    void LoadSettings() {
        try {
            var data = JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath));
            if (data != null) { x = data.X; y = data.Y; showBars = data.ShowBars; showLyrics = data.ShowLyrics; dynamicColor = data.DynamicColor; fixedColor = data.FixedColor; }
        } catch { }
    }
    void ApplySettings() {
        Lyrics.Visibility = showLyrics ? Visibility.Visible : Visibility.Hidden;
        if (dynamicColor) { wallpaper = ""; UpdateWallpaper(); }
        else {
            try { Current.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fixedColor)); } catch { Current.Foreground = Brushes.LightGreen; }
            Previous.Foreground = Next.Foreground = Brushes.White;
        }
    }
    void CreateMenu() {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        var bars = new System.Windows.Forms.ToolStripMenuItem("Enable visualizer") { Checked = showBars, CheckOnClick = true };
        var lyrics = new System.Windows.Forms.ToolStripMenuItem("Enable lyrics") { Checked = showLyrics, CheckOnClick = true };
        var dynamicItem = new System.Windows.Forms.ToolStripMenuItem("Dynamic wallpaper color") { Checked = dynamicColor, CheckOnClick = true };
        var color = new System.Windows.Forms.ToolStripMenuItem("Choose fixed color");
        var exit = new System.Windows.Forms.ToolStripMenuItem("Exit");
        bars.CheckedChanged += (_, _) => { showBars = bars.Checked; SaveSettings(); };
        lyrics.CheckedChanged += (_, _) => { showLyrics = lyrics.Checked; ApplySettings(); SaveSettings(); };
        dynamicItem.CheckedChanged += (_, _) => { dynamicColor = dynamicItem.Checked; ApplySettings(); SaveSettings(); };
        color.Click += (_, _) => {
            using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) {
                fixedColor = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
                dynamicItem.Checked = false; ApplySettings(); SaveSettings();
            }
        };
        exit.Click += (_, _) => Close();
        menu.Items.AddRange([bars, lyrics, dynamicItem, color, new System.Windows.Forms.ToolStripSeparator(), exit]);
        tray = new System.Windows.Forms.NotifyIcon { Text = "Desktop Lyrics Visualizer", Icon = System.Drawing.SystemIcons.Application, ContextMenuStrip = menu, Visible = true };
    }
}
