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
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    delegate bool EnumWindowCallback(IntPtr hwnd, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out uint value, uint size);
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    const uint DwmwaCloaked = 14;
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    const uint GwOwner = 4;
    const int GwlStyle = -16;
    Rect lastWorkArea = Rect.Empty;
    DateTime nextWorkAreaCheck = DateTime.MinValue;
    string? lastDesktopEvidence;
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", SetLastError=true, EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", SetLastError=true, EntryPoint="SetWindowLongW")] static extern int SetWindowLong(IntPtr hwnd, int index, int flags);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    const int GwlExStyle = -20, WsExNoActivate = 0x08000000, WsExTransparent = 0x20, WsExLayered = 0x80000, WsExTopmost = 0x8;
    const uint GaRoot = 2, SwpNoSize = 1, SwpNoMove = 2, SwpNoActivate = 0x10, SwpShowWindow = 0x40;
    readonly DispatcherTimer desktopTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    DateTime editUntil = DateTime.MinValue;
    bool? desktopShown, inputEnabled;

    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int max);

    readonly bool qaPreview = Environment.GetCommandLineArgs().Contains("--qa-preview");
    readonly bool qaWindow = Environment.GetCommandLineArgs().Contains("--qa-window");

    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly object audioLock = new();
    readonly float[] samples = new float[4096];
    readonly float[] rightSamples = new float[4096];
    readonly Complex[] fft = new Complex[4096];
    readonly Complex[] rightFft = new Complex[4096];
    readonly double[] magnitudes = new double[80];
    double spectrumPeak = 0.001;
    readonly double[] levels = new double[80];
    readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopLyrics", "settings.json");
    WasapiLoopbackCapture? capture;
    MMDeviceEnumerator? audioEnumerator;
    MMDevice? audioDevice;
    string captureDeviceId = "";
    int sampleRate, captureChannels, captureBits, audioFault;
    bool endpointMuted, captureRunning;
    long audioCallbacks, audioFrames, audioNonzero, lastAudioPacket = -1;
    double audioPeak, packetRms;
    readonly bool runtimeDiagnostics = Environment.GetCommandLineArgs().Contains("--runtime-diagnostics");
    readonly bool noOnlineLyrics = Environment.GetCommandLineArgs().Contains("--no-online-lyrics");
    long fftUpdates, fftFreshUpdates, lastFftCallback = -1, desktopFftUpdates, previewFftUpdates;
    int diagnosticRows;
    DateTime nextDiagnostic = DateTime.MinValue;
    DateTime nextAudioRefresh = DateTime.MinValue, nextStatusRefresh = DateTime.MinValue;
    string mediaStatus = "Waiting for a Windows media session.";
    List<(double Time,string Text)>? importedLyrics;
    string? importedTrack;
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
    MusikkSettingsWindow? controls;
    bool appExiting;
    record Settings(double X, double Y, bool ShowBars, bool ShowLyrics, bool DynamicColor, string FixedColor);
    DateTime nextMediaCheck = DateTime.MinValue;
    DateTime nextLyricsRetry = DateTime.MinValue;
    bool checking;

    public MainWindow()
    {
        InitializeComponent();
        if (!qaWindow) ShowActivated = false;
        if (qaWindow) {
            Left = SystemParameters.VirtualScreenLeft; Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth; Height = SystemParameters.VirtualScreenHeight;
        } else {
            ApplyWorkArea();
            Lyrics.SizeChanged += (_, _) => {
                if (dragging) return;
                x = ClampPosition(x, Width, Lyrics.ActualWidth);
                y = ClampPosition(y, Height, Lyrics.ActualHeight);
                var margin = new Thickness(x, y, 0, 0);
                if (Lyrics.Margin != margin) Lyrics.Margin = margin;
            };
        }
        var font = new FontFamily(new Uri("pack://application:,,,/"), "./Assets/#Bricolage Grotesque");
        Previous.FontFamily = Current.FontFamily = Next.FontFamily = font;
        Previous.Foreground = Next.Foreground = Brushes.White;
        Current.Foreground = Brushes.LightGreen;
        if (qaPreview) {
            x = Math.Max(0, Math.Min(190, (Width - Lyrics.Width) / 2));
            y = Math.Max(0, Math.Min(160, Height / 3));
            Lyrics.Margin = new Thickness(x, y, 0, 0);
            Lyrics.Background = new SolidColorBrush(Color.FromArgb(220, 20, 24, 28));
            Lyrics.Padding = new Thickness(14);
            Previous.Foreground = Next.Foreground = Brushes.White;
            Current.Foreground = Brushes.LightGreen;
            Previous.Text = "VISUAL DIAGNOSTIC — NO AUDIO";
            Current.Text = "Musikk QA overlay";
            Next.Text = "Drag this panel to test positioning";
            Loaded += (_, _) => {
                LogPreview("before");
                if (!qaWindow) StartDesktopOnly();
                LogPreview("after attach");
                CreatePreviewMenu();
                DrawPreviewBars();
                Dispatcher.BeginInvoke(new Action(() => LogPreview("after render")), DispatcherPriority.ApplicationIdle);
            };
            SizeChanged += (_, _) => { if (IsLoaded) DrawPreviewBars(); };
            Closed += (_, _) => { desktopTimer.Stop(); tray?.Dispose(); http.Dispose(); };
            return;
        }
        LoadSettings();
        if (!qaWindow) { x = ClampPosition(x, Width, Lyrics.Width); y = ClampPosition(y, Height, Lyrics.ActualHeight); }
        Lyrics.Margin = new Thickness(x, y, 0, 0);
        Loaded += async (_, _) => { StartDesktopOnly(); CreateMenu(); ApplySettings(); ShowControls(); RefreshAudio(); timer.Start(); await Task.CompletedTask; };
        timer.Tick += async (_, _) => {
            if (DateTime.UtcNow >= nextAudioRefresh) RefreshAudio();
            bool desktop = desktopShown == true;
            bool preview = controls?.SpectrumVisible == true;
            if (desktop || preview) DrawBars(desktop, preview);
            if (desktop) RenderLyrics();
            if (DateTime.UtcNow >= nextStatusRefresh) RefreshStatus();
            if (DateTime.UtcNow >= nextMediaCheck && !checking) await UpdateMedia();
        };
        Closed += (_, _) => {
            appExiting = true;
            controls?.CloseForExit();
            desktopTimer.Stop(); timer.Stop(); ReleaseAudio(); audioEnumerator?.Dispose(); tray?.Dispose(); http.Dispose();
        };
    }
    // WPF work area is the primary monitor's taskbar-excluded rectangle,
    // already expressed in WPF coordinates (DIPs), not raw pixel dimensions.
    static double ClampPosition(double value, double extent, double widget)
        => double.IsFinite(value) ? Math.Clamp(value, 0, Math.Max(0, extent - widget)) : 0;
    static bool IntersectsArea(int l, int t, int r, int b, int left, int top, int right, int bottom)
        => r > l && b > t && r > left && l < right && b > top && t < bottom;
    void ApplyWorkArea()
    {
        Rect work = SystemParameters.WorkArea;
        if (work.IsEmpty || work.Width <= 0 || work.Height <= 0 || work == lastWorkArea) return;
        lastWorkArea = work;
        Left = work.Left; Top = work.Top; Width = work.Width; Height = work.Height;
        Lyrics.Width = Math.Min(520, Width);
        x = ClampPosition(x, Width, Lyrics.Width);
        y = ClampPosition(y, Height, Lyrics.ActualHeight);
        Lyrics.Margin = new Thickness(x, y, 0, 0);
        if (qaPreview && IsLoaded)
            LogPreview($"work area DIP=({work.Left},{work.Top}) {work.Width}x{work.Height}");
    }
    void LogPreview(string phase)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var parent = GetParent(handle);
        var name = new System.Text.StringBuilder(256);
        if (parent != IntPtr.Zero) GetClassName(parent, name, name.Capacity);
        try {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "qa-preview.log"),
                $"{DateTimeOffset.Now:O} {phase} detached={qaWindow} hwnd={handle} parent={parent} parentClass={name} visible={IsWindowVisible(handle)} width={ActualWidth:F0} height={ActualHeight:F0} x={x:F0} y={y:F0}{Environment.NewLine}");
        } catch { }
    }
    void DrawPreviewBars()
    {
        Bars.Width = ActualWidth;
        Bars.Height = 220;
        Bars.Children.Clear();
        for (int i = 0; i < levels.Length; i++) {
            double width = ActualWidth / levels.Length;
            double height = 22 + (i * 17 % 125);
            var bar = new Rectangle { Width = Math.Max(1, width - 3), Height = height, Fill = Current.Foreground };
            Canvas.SetLeft(bar, i * width); Canvas.SetTop(bar, 220 - height);
            Bars.Children.Add(bar);
        }
    }
    void CreatePreviewMenu()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        var exit = new System.Windows.Forms.ToolStripMenuItem("Exit QA preview");
        exit.Click += (_, _) => Close();
        var edit = new System.Windows.Forms.ToolStripMenuItem("Edit position (multiple drags, 30 sec)");
        edit.Click += (_, _) => EnablePositionEdit();
        if (!qaWindow) menu.Items.Add(edit);
        menu.Items.Add(exit);
        tray = new System.Windows.Forms.NotifyIcon { Text = qaWindow ? "Musikk QA detached (no audio)" : "Musikk QA desktop-only (no audio)", Icon = System.Drawing.SystemIcons.Application, ContextMenuStrip = menu, Visible = true };
    }
    static string WindowClass(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(128);
        if (hwnd != IntPtr.Zero) GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }
    // 1 = confirmed desktop, -1 = normal foreground app, 0 = inspect fallback.
    static int ForegroundDisposition(bool desktop, bool displayed, bool taskbar, bool ownOverlay)
        => desktop ? 1 : displayed && !taskbar && !ownOverlay ? -1 : 0;
    static bool IsPassiveLayeredWindow(int style)
    {
        const int required = WsExLayered | WsExTransparent | WsExNoActivate;
        return (style & required) == required;
    }
    static bool CanIgnoreBackgroundSurface(int backgroundStyle, bool overlayNonTopmost)
    {
        // Neither a topmost background surface nor a fully passive layered
        // surface can obscure its own UI by our non-topmost, nonactivating overlay.
        // Foreground windows are evaluated separately and are never bypassed.
        const int passiveTopmost = WsExTopmost | WsExNoActivate;
        return overlayNonTopmost && (IsPassiveLayeredWindow(backgroundStyle) ||
            (backgroundStyle & passiveTopmost) == passiveTopmost);
    }
    bool DesktopCanBeShown(IntPtr overlay, out string evidence)
    {
        int overlayStyle = GetWindowLong(overlay, GwlExStyle);
        if ((overlayStyle == 0 && Marshal.GetLastPInvokeError() != 0) || (overlayStyle & (WsExTopmost | WsExLayered)) != WsExLayered) {
            evidence = "overlay non-topmost layered state unverified"; return false;
        }
        var shell = GetShellWindow();
        if (shell == IntPtr.Zero) { evidence = "no shell"; return false; }
        GetWindowThreadProcessId(shell, out uint shellPid);
        if (shellPid == 0) { evidence = "unknown shell"; return false; }
        bool IsShellClass(IntPtr window, bool taskbar)
        {
            if (!taskbar && window == shell) return true;
            GetWindowThreadProcessId(window, out uint pid);
            if (pid != shellPid) return false;
            string cls = WindowClass(window);
            return taskbar ? cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" : cls is "Progman" or "WorkerW";
        }
        bool IsDisplayed(IntPtr window) => window != IntPtr.Zero && IsWindowVisible(window) && !IsIconic(window)
            && !(DwmGetWindowAttribute(window, DwmwaCloaked, out uint cloak, 4) == 0 && cloak != 0);
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero) fg = GetAncestor(fg, GaRoot);
        string fgClass = WindowClass(fg);
        int policy = ForegroundDisposition(IsShellClass(fg, false), IsDisplayed(fg), IsShellClass(fg, true), fg == overlay);
        if (policy > 0) {
            evidence = "confirmed desktop foreground=" + fgClass;
            return true;
        }
        if (policy < 0) {
            evidence = "app foreground=" + fgClass;
            return false;
        }
        // When foreground is absent, minimized or the taskbar, cautiously check
        // overlapping visible windows. A nonactivating topmost background surface
        // remains above our HWND; ordinary windows continue to block display.
        if (!GetWindowRect(overlay, out var bounds)) { evidence = "no overlay bounds"; return false; }
        string? blockingClass = null;
        bool complete = EnumWindows((window, _) => {
            if (window == overlay || !IsDisplayed(window) || IsShellClass(window, false) || IsShellClass(window, true)) return true;
            if (CanIgnoreBackgroundSurface(GetWindowLong(window, GwlExStyle), true)) return true;
            bool hasRect = GetWindowRect(window, out var r);
            if (hasRect && !IntersectsArea(r.Left, r.Top, r.Right, r.Bottom,
                                           bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)) return true;
            blockingClass = WindowClass(window);
            if (qaPreview) {
                var owner = GetWindow(window, GwOwner);
                GetWindowThreadProcessId(window, out uint pid);
                int style = GetWindowLong(window, GwlStyle);
                int exStyle = GetWindowLong(window, GwlExStyle);
                int cloakResult = DwmGetWindowAttribute(window, DwmwaCloaked, out uint cloak, 4);
                blockingClass += $" rectKnown={hasRect} rect={r.Left},{r.Top},{r.Right},{r.Bottom} ownerClass={WindowClass(owner)} ownerVisible={IsWindowVisible(owner)} shellOwned={pid == shellPid} style=0x{style:X8} ex=0x{exStyle:X8} cloakHr={cloakResult} cloak={cloak}";
            }
            return false;
        }, IntPtr.Zero);
        evidence = complete ? "clear desktop fallback foreground=" + fgClass
                            : "blocked fallback foreground=" + fgClass + " window=" + (blockingClass ?? "unknown");
        return complete;
    }
    bool SetOverlayInput(IntPtr hwnd, bool enabled)
    {
        if (inputEnabled == enabled) return true;
        int original = GetWindowLong(hwnd, GwlExStyle);
        if (original == 0 && Marshal.GetLastPInvokeError() != 0 || (original & WsExLayered) == 0) return false;
        int style = original | WsExNoActivate;
        style = enabled ? style & ~WsExTransparent : style | WsExTransparent;
        int result = SetWindowLong(hwnd, GwlExStyle, style);
        int error = Marshal.GetLastPInvokeError();
        if (result == 0 && error != 0) return false;
        int actual = GetWindowLong(hwnd, GwlExStyle);
        if ((actual & WsExNoActivate) == 0 || (actual & WsExTopmost) != 0 || ((actual & WsExTransparent) == 0) != enabled) return false;
        inputEnabled = enabled;
        if (qaPreview) LogPreview($"input editing={enabled}");
        return true;
    }
    void EnablePositionEdit()
    {
        editUntil = DateTime.UtcNow.AddSeconds(30);
        UpdateDesktopOnly();
    }
    void StartDesktopOnly()
    {
        // This is intentionally a normal, non-topmost window, not a wallpaper
        // child. Show it only while no visible application obstructs the desktop.
        if (qaPreview && Environment.GetCommandLineArgs().Contains("--qa-edit"))
            editUntil = DateTime.UtcNow.AddSeconds(30);
        desktopTimer.Tick += (_, _) => UpdateDesktopOnly();
        UpdateDesktopOnly();
        desktopTimer.Start();
    }
    void UpdateDesktopOnly()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (DateTime.UtcNow >= nextWorkAreaCheck) {
            ApplyWorkArea();
            nextWorkAreaCheck = DateTime.UtcNow.AddSeconds(1);
        }
        bool desktop = DesktopCanBeShown(hwnd, out string evidence);
        if (qaPreview && lastDesktopEvidence != evidence) LogPreview("desktop evidence=" + evidence);
        lastDesktopEvidence = evidence;
        bool editing = desktop && (DateTime.UtcNow < editUntil || dragging);
        if (!desktop && dragging) {
            dragging = false;
            Lyrics.ReleaseMouseCapture();
        }
        bool inputOk = SetOverlayInput(hwnd, editing);
        bool shouldShow = desktop && inputOk;
        if (desktopShown == shouldShow && IsWindowVisible(hwnd) == shouldShow && (!shouldShow || !IsIconic(hwnd))) return;
        if (shouldShow) {
            ShowWindow(hwnd, 4); // SW_SHOWNOACTIVATE
            bool pos = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate | SwpShowWindow);
            if (!pos) { ShowWindow(hwnd, 0); shouldShow = false; }
        } else ShowWindow(hwnd, 0);
        desktopShown = shouldShow;
        if (qaPreview) LogPreview($"desktop-only show={shouldShow} desktopForeground={desktop} inputOk={inputOk}");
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
    void ReleaseAudio()
    {
        var old = capture;
        lock (audioLock) {
            capture = null; captureRunning = false; lastAudioPacket = -1; cursor = 0;
            Array.Clear(samples); Array.Clear(rightSamples);
        }
        if (old is not null) {
            try { old.StopRecording(); } catch { }
            try { old.Dispose(); } catch { }
        }
        audioDevice?.Dispose(); audioDevice = null;
        captureDeviceId = "";
        Array.Clear(levels); spectrumPeak = 0.001;
    }
    void RefreshAudio()
    {
        nextAudioRefresh = DateTime.UtcNow.AddSeconds(2);
        MMDevice? device = null;
        try {
            audioEnumerator ??= new MMDeviceEnumerator();
            device = audioEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            endpointMuted = device.AudioEndpointVolume.Mute; // read-only
            bool running;
            lock (audioLock) running = captureRunning;
            if (running && device.ID == captureDeviceId) return;
            ReleaseAudio();
            audioDevice = device; device = null;
            captureDeviceId = audioDevice.ID;
            var source = new WasapiLoopbackCapture(audioDevice);
            var format = source.WaveFormat;
            int bytes = format.BitsPerSample / 8, channels = format.Channels;
            bool floating = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                format is WaveFormatExtensible extensible && extensible.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
            if (bytes <= 0 || channels <= 0 || format.SampleRate <= 0) { source.Dispose(); throw new InvalidOperationException(); }
            lock (audioLock) {
                capture = source; sampleRate = format.SampleRate; captureChannels = channels; captureBits = format.BitsPerSample;
                audioFault = 0; audioPeak = packetRms = 0; audioCallbacks = audioFrames = audioNonzero = 0; captureRunning = true;
                lastFftCallback = -1;
            }
            source.RecordingStopped += (_, e) => {
                lock (audioLock) if (ReferenceEquals(capture, source)) {
                    captureRunning = false; audioFault = e.Exception?.HResult ?? 0;
                }
            };
            source.DataAvailable += (_, e) => {
                lock (audioLock) {
                    if (!ReferenceEquals(capture, source)) return;
                    audioCallbacks++;
                    int frameCount = e.BytesRecorded / (bytes * channels);
                    audioFrames += frameCount;
                    if (frameCount > 0) lastAudioPacket = Environment.TickCount64;
                    double packetPeak = 0, packetSquares = 0;
                    for (int i = 0; i + bytes * channels <= e.BytesRecorded; i += bytes * channels) {
                        float left = 0, right = 0;
                        for (int c = 0; c < channels; c++) {
                            float raw = DecodeSample(e.Buffer, i + c * bytes, bytes, floating);
                            float value = float.IsFinite(raw) ? Math.Clamp(raw, -1f, 1f) : 0;
                            if (value != 0) audioNonzero++;
                            packetPeak = Math.Max(packetPeak, Math.Abs(value));
                            if (runtimeDiagnostics) packetSquares += (double)value * value;
                            if (c == 0) left = value;
                            else if (c == 1) right = value;
                        }
                        if (channels == 1) right = left;
                        samples[cursor] = left; rightSamples[cursor] = right;
                        cursor = (cursor + 1) % samples.Length;
                    }
                    audioPeak = packetPeak;
                    if (runtimeDiagnostics) packetRms = frameCount == 0 ? 0 : Math.Sqrt(packetSquares / ((double)frameCount * channels));
                }
            };
            source.StartRecording();
        } catch (Exception e) {
            ReleaseAudio();
            lock (audioLock) audioFault = e.HResult;
        } finally { device?.Dispose(); }
    }
    static void TransformSpectrum(Complex[] values)
    {
        for (int i = 1, j = 0; i < values.Length; i++) {
            int bit = values.Length >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (values[i], values[j]) = (values[j], values[i]);
        }
        for (int length = 2; length <= values.Length; length *= 2) {
            Complex step = Complex.FromPolarCoordinates(1, -2 * Math.PI / length);
            for (int start = 0; start < values.Length; start += length) {
                Complex w = Complex.One;
                for (int j = 0; j < length / 2; j++) {
                    var a = values[start + j]; var b = w * values[start + j + length / 2];
                    values[start + j] = a + b; values[start + j + length / 2] = a - b; w *= step;
                }
            }
        }
    }
    // Fractional-bin overlap integrates magnitude energy over each logarithmic
    // band. Bin mapping always derives from the actual endpoint sample rate.
    static double BandMagnitude(Complex[] left, Complex[] right, int rate, int band, int count)
    {
        if (left.Length < 4 || left.Length != right.Length || rate < 100 || count <= 0 || band < 0 || band >= count) return 0;
        double high = Math.Min(16000, rate * 0.475), low = Math.Min(35, high / 2);
        double start = low * Math.Pow(high / low, (double)band / count) * left.Length / rate;
        double end = low * Math.Pow(high / low, (double)(band+1) / count) * left.Length / rate;
        int first = Math.Max(1,(int)Math.Floor(start - .5)), last = Math.Min(left.Length/2-1,(int)Math.Ceiling(end + .5));
        double power = 0, weights = 0;
        for (int k = first; k <= last; k++) {
            double weight = Math.Max(0, Math.Min(end,k+.5) - Math.Max(start,k-.5));
            if (weight <= 0) continue;
            double l = left[k].Magnitude, r = right[k].Magnitude;
            if (!double.IsFinite(l) || !double.IsFinite(r)) continue;
            power += weight * (l*l + r*r) / 2; weights += weight;
        }
        return weights > 0 ? Math.Sqrt(power / weights) * 4 / left.Length : 0;
    }
    static double SmoothLevel(double previous, double target)
        => previous + (target - previous) * (target > previous ? .65 : .16);
    void DrawBars(bool desktop, bool preview)
    {
        if (!showBars) {
            Bars.Children.Clear(); Array.Clear(levels);
            if (preview) controls?.UpdateSpectrum(levels);
            return;
        }
        int rate;
        bool live;
        lock (audioLock) {
            rate = sampleRate;
            live = captureRunning && lastAudioPacket >= 0 && Environment.TickCount64 - lastAudioPacket <= 500;
            if (live && runtimeDiagnostics && lastFftCallback != audioCallbacks) {
                fftFreshUpdates++; lastFftCallback = audioCallbacks;
            }
            if (live) for (int i = 0; i < fft.Length; i++) {
                double window = .5 - .5 * Math.Cos(2*Math.PI*i/(fft.Length-1));
                int index = (cursor + i) % samples.Length;
                fft[i] = samples[index] * window;
                rightFft[i] = rightSamples[index] * window;
            }
        }
        double peak = 0;
        if (live) {
            if (runtimeDiagnostics) {
                fftUpdates++;
                if (desktop) desktopFftUpdates++;
                if (preview) previewFftUpdates++;
            }
            TransformSpectrum(fft); TransformSpectrum(rightFft);
            for (int i = 0; i < levels.Length; i++) {
                magnitudes[i] = BandMagnitude(fft,rightFft,rate,i,levels.Length);
                peak = Math.Max(peak,magnitudes[i]);
            }
        } else Array.Clear(magnitudes);
        spectrumPeak = Math.Max(.001, Math.Max(peak, spectrumPeak * .985));
        for (int i = 0; i < levels.Length; i++) {
            double target = magnitudes[i] < .00001 ? 0 : Math.Sqrt(Math.Clamp(magnitudes[i] / spectrumPeak, 0, 1));
            levels[i] = SmoothLevel(levels[i],target);
            if (levels[i] < .001) levels[i] = 0;
        }
        if (preview) controls?.UpdateSpectrum(levels);
        // The settings preview uses these identical levels, but never raises or
        // draws the separate overlay while desktop visibility policy hides it.
        if (!desktop) return;
        Bars.Width = ActualWidth; Bars.Height = 220;
        if (Bars.Children.Count != levels.Length) {
            Bars.Children.Clear();
            for (int i = 0; i < levels.Length; i++) Bars.Children.Add(new Rectangle());
        }
        for (int i = 0; i < levels.Length; i++) {
            double width = ActualWidth / levels.Length;
            double height = levels[i] * 200;
            var bar = (Rectangle)Bars.Children[i];
            bar.Width = Math.Max(1, width - 2); bar.Height = height; bar.Fill = Current.Foreground;
            Canvas.SetLeft(bar, i * width); Canvas.SetTop(bar, 220 - height);
        }
    }
    // Numeric and categorical telemetry only, never titles, lyrics, raw audio,
    // endpoint IDs or other window class names. Opt-in, at most 120 rows/run.
    static int VisibilityReason(string? evidence, bool shown)
    {
        if (evidence is null) return 0;
        if (evidence.StartsWith("confirmed desktop")) return shown ? 1 : 6;
        if (evidence.StartsWith("clear desktop fallback")) return shown ? 2 : 6;
        if (evidence.StartsWith("app foreground")) return 3;
        if (evidence.StartsWith("blocked fallback")) return 4;
        return 5;
    }
    void LogRuntimeDiagnostics()
    {
        if (!runtimeDiagnostics || diagnosticRows >= 120 || DateTime.UtcNow < nextDiagnostic) return;
        nextDiagnostic = DateTime.UtcNow.AddSeconds(2);
        bool shown = desktopShown == true;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        bool nativeVisible = hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && !IsIconic(hwnd);
        bool barsEffective = shown && nativeVisible && showBars;
        double barMax = barsEffective ? levels.Max() * 200 : 0;
        double barSum = barsEffective ? levels.Sum() * 200 : 0;
        int barCount = barsEffective ? levels.Count(v => v >= .001) : 0;
        bool previewEffective = showBars && controls?.SpectrumVisible == true;
        double previewMax = previewEffective ? levels.Max() : 0;
        string row;
        lock (audioLock) {
            long age = lastAudioPacket < 0 ? -1 : Environment.TickCount64 - lastAudioPacket;
            row = FormattableString.Invariant($"{DateTimeOffset.UtcNow:O} running={(captureRunning?1:0)} error={audioFault} mute={(endpointMuted?1:0)} rate={sampleRate} channels={captureChannels} bits={captureBits} callbacks={audioCallbacks} frames={audioFrames} nonzero={audioNonzero} ageMs={age} peak={audioPeak:F6} rms={packetRms:F6} shown={(shown?1:0)} nativeVisible={(nativeVisible?1:0)} reason={VisibilityReason(lastDesktopEvidence,shown)} barsEnabled={(showBars?1:0)} fftUpdates={fftUpdates} fftFresh={fftFreshUpdates} desktopFft={desktopFftUpdates} previewFft={previewFftUpdates} previewVisible={(previewEffective?1:0)} previewMax={previewMax:F4} barMaxDip={barMax:F3} barSumDip={barSum:F3} activeBars={barCount} width={ActualWidth:F0} height={ActualHeight:F0} media={(activeSession is null?0:1)} lyricsEnabled={(showLyrics?1:0)} lyricsAvailable={(lines.Count>0?1:0)}");
        }
        try {
            string path = Path.Combine(AppContext.BaseDirectory, "runtime-diagnostics.log");
            if (diagnosticRows == 0) File.WriteAllText(path, row + Environment.NewLine);
            else File.AppendAllText(path, row + Environment.NewLine);
        } catch { }
        diagnosticRows++;
    }
    void RefreshStatus()
    {
        nextStatusRefresh = DateTime.UtcNow.AddMilliseconds(500);
        LogRuntimeDiagnostics();
        if (controls is null) return;
        string audio;
        lock (audioLock) {
            long age = lastAudioPacket < 0 ? -1 : Environment.TickCount64 - lastAudioPacket;
            string state = !captureRunning ? $"Capture unavailable (code {audioFault}); retrying" :
                endpointMuted ? "Windows endpoint muted (unchanged)" : age < 0 || age > 500 ? "Waiting for playback data" :
                audioPeak == 0 ? "Receiving silent frames" : "Live playback signal";
            audio = $"{state} | {sampleRate} Hz / {captureChannels} ch / {captureBits} bit\nCallbacks {audioCallbacks:N0} | Frames {audioFrames:N0} | Nonzero {audioNonzero:N0} | Peak {audioPeak:F4} | Packet age {age} ms";
        }
        controls.UpdateRuntimeStatus(showBars ? audio : "Visualizer disabled. " + audio,
            showLyrics ? mediaStatus : "Lyrics disabled. " + mediaStatus,
            desktopShown == true ? "Visible on desktop" : "Hidden while apps are in front. Open desktop (Win+D).");
    }
    string ImportLocalLyrics()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Timed lyrics (*.lrc)|*.lrc", CheckFileExists = true };
        if (dialog.ShowDialog(controls) != true) return "No local lyrics selected.";
        try {
            var file = new FileInfo(dialog.FileName);
            if (file.Length > 2*1024*1024) return "LRC file is too large (2 MB maximum).";
            var parsed = ParseLyrics(File.ReadAllText(file.FullName));
            if (parsed.Count == 0) return "No valid timestamps in this LRC file.";
            importedLyrics = parsed; importedTrack = string.IsNullOrEmpty(track) ? null : track;
            lines = parsed;
            mediaStatus = $"Local LRC loaded ({parsed.Count} timed lines). " +
                (activeSession is null ? "Waiting for a media session." : "Bound to current media session.");
            RenderLyrics();
            return mediaStatus;
        } catch { return "Could not read the selected LRC file."; }
    }
    string ClearLocalLyrics()
    {
        importedLyrics = null; importedTrack = null; lines = [];
        nextLyricsRetry = DateTime.MinValue;
        mediaStatus = "Local LRC cleared. Waiting for synced lyrics.";
        return mediaStatus;
    }
    async Task UpdateMedia()
    {
        checking = true; nextMediaCheck = DateTime.UtcNow.AddMilliseconds(500);
        try {
            if (dynamicColor) UpdateWallpaper();
            media ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = media.GetCurrentSession();
            if (session == null) {
                activeSession = null; track = ""; lines = [];
                mediaStatus = importedLyrics is null ? "No Windows media session. Open a supported player." : "Local LRC ready; waiting for a media session.";
                Previous.Text = Current.Text = Next.Text = ""; return;
            }
            var info = await session.TryGetMediaPropertiesAsync();
            activeSession = session;
            var key = info.Artist + "\n" + info.Title;
            if (key != track) {
                track = key; lines = []; Previous.Text = Current.Text = Next.Text = "";
                if (importedLyrics is not null && importedTrack is not null && importedTrack != key) {
                    importedLyrics = null; importedTrack = null;
                }
                nextLyricsRetry = DateTime.MinValue;
            }
            if (importedLyrics is not null) {
                importedTrack ??= key;
                lines = importedLyrics;
                mediaStatus = $"Local LRC synced ({lines.Count} timed lines).";
                RenderLyrics(); return;
            }
            if (lines.Count == 0 && (info.Title.Length == 0 || info.Artist.Length == 0))
                mediaStatus = "Media session found, but title/artist unavailable. Import a local LRC.";
            else if (lines.Count == 0 && nextLyricsRetry == DateTime.MaxValue)
                mediaStatus = "No synchronized lyrics found. Import a local LRC.";
            else if (lines.Count == 0) mediaStatus = "Media session found; waiting for synced lyrics.";
            if (noOnlineLyrics && lines.Count == 0) mediaStatus = "Online lyrics disabled for this run. Import local LRC.";
            if (!noOnlineLyrics && lines.Count == 0 && DateTime.UtcNow >= nextLyricsRetry && info.Title.Length > 0 && info.Artist.Length > 0) {
                // Retry transient network failures without repeatedly requesting missing songs.
                nextLyricsRetry = DateTime.UtcNow.AddSeconds(15);
                var query = $"https://lrclib.net/api/get?artist_name={Uri.EscapeDataString(info.Artist)}&track_name={Uri.EscapeDataString(info.Title)}";
                using var response = await http.GetAsync(query);
                if (importedLyrics is not null) return;
                if (response.IsSuccessStatusCode) {
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    if (json.RootElement.TryGetProperty("syncedLyrics", out var lyrics) && lyrics.ValueKind == JsonValueKind.String)
                        lines = ParseLyrics(lyrics.GetString() ?? "");
                    nextLyricsRetry = DateTime.MaxValue;
                } else if ((int)response.StatusCode == 404) nextLyricsRetry = DateTime.MaxValue;
            }
            if (lines.Count > 0) mediaStatus = $"Synced lyrics ready ({lines.Count} timed lines).";
            RenderLyrics();
        } catch (Exception e) { mediaStatus = "Media or lyrics lookup unavailable; import local LRC if needed."; System.Diagnostics.Trace.TraceWarning("Media update: " + e.GetType().Name); } finally { checking = false; }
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
    void EndDrag(object sender, MouseButtonEventArgs e) { dragging = false; Lyrics.ReleaseMouseCapture(); if (qaPreview) LogPreview("drag end"); else SaveSettings(); if (!qaWindow) UpdateDesktopOnly(); }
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
    internal void ShowControls()
    {
        if (qaPreview || appExiting) return;
        controls ??= new MusikkSettingsWindow(
            showBars, showLyrics, dynamicColor, fixedColor,
            (bars, lyrics, dynamic, color) => {
                showBars = bars; showLyrics = lyrics; dynamicColor = dynamic; fixedColor = color;
                ApplySettings();
                try { SaveSettings(); return true; }
                catch { return false; }
            },
            () => EnablePositionEdit(),
            () => Close(), ImportLocalLyrics, ClearLocalLyrics);
        if (!controls.IsVisible) controls.Show();
        if (controls.WindowState == WindowState.Minimized) controls.WindowState = WindowState.Normal;
        controls.Activate();
    }
    void CreateMenu()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        var settings = new System.Windows.Forms.ToolStripMenuItem("Musikk settings");
        settings.Click += (_, _) => ShowControls();
        var edit = new System.Windows.Forms.ToolStripMenuItem("Edit position (30 sec)");
        edit.Click += (_, _) => { controls?.Hide(); EnablePositionEdit(); };
        var exit = new System.Windows.Forms.ToolStripMenuItem("Exit Musikk");
        exit.Click += (_, _) => Close();
        menu.Items.AddRange([settings, edit, new System.Windows.Forms.ToolStripSeparator(), exit]);
        tray = new System.Windows.Forms.NotifyIcon { Text = "Musikk - double-click for settings", Icon = System.Drawing.SystemIcons.Application, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => ShowControls();
    }
}
