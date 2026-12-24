using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Panel = System.Windows.Controls.Panel;

namespace DesktopLyrics;

internal sealed class MusikkSettingsWindow : Window
{
    readonly CheckBox bars, lyrics, dynamicColor;
    readonly Button colorButton;
    readonly TextBlock status, runtimeAudio, runtimeMedia, runtimeOverlay;
    readonly LiveSpectrumView spectrum;
    readonly Func<bool,bool,bool,string,bool> apply;
    string fixedColor;
    bool syncing, exiting;
    static readonly Brush BackgroundInk = new SolidColorBrush(Color.FromRgb(22,26,28));
    static readonly Brush Card = new SolidColorBrush(Color.FromRgb(36,42,44));
    static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(236,241,239));
    static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(176,189,186));
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(161,217,166));

    internal MusikkSettingsWindow(bool showBars, bool showLyrics, bool useDynamic, string initialColor,
        Func<bool,bool,bool,string,bool> apply, Action editPosition, Action exitApp, Func<string> importLrc, Func<string> clearLrc)
    {
        this.apply = apply;
        fixedColor = initialColor;
        Title = "Musikk";
        Width = 460; MinWidth = 360; Height = 700; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = BackgroundInk; Foreground = Ink;
        FontFamily = new FontFamily("Segoe UI"); FontSize = 14;
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text("Musikk", 32, Accent, FontWeights.SemiBold));
        root.Children.Add(Text("Your desktop, in rhythm.", 15, Muted));
        root.Children.Add(Text("Desktop overlay", 18, Ink, FontWeights.SemiBold, 22));
        var options = new StackPanel { Background = Card, Margin = new Thickness(0,8,0,0) };
        bars = AddToggle(options, "Audio visualizer", showBars);
        lyrics = AddToggle(options, "Synced lyrics", showLyrics);
        dynamicColor = AddToggle(options, "Match wallpaper color", useDynamic);
        colorButton = MakeButton("Choose fixed color", false);
        colorButton.Margin = new Thickness(12,4,12,12);
        options.Children.Add(colorButton);
        root.Children.Add(options);
        root.Children.Add(Text("Uses the current Windows playback device. Play audio in your usual player; lyric availability depends on the media session.", 13, Muted, FontWeights.Normal, 12));
        root.Children.Add(Text("Live visualizer preview", 17, Accent, FontWeights.SemiBold, 16));
        spectrum = new LiveSpectrumView { Height = 98, Margin = new Thickness(0,8,0,0) };
        root.Children.Add(spectrum);
        root.Children.Add(Text("Real playback only. Preview stays visible in this window even when the desktop overlay is hidden.", 12, Muted, FontWeights.Normal, 6));
        root.Children.Add(Text("Live status", 17, Accent, FontWeights.SemiBold, 12));
        runtimeAudio = Text("Starting Windows loopback…", 13, Ink, FontWeights.Normal, 6);
        runtimeMedia = Text("Waiting for media session…", 13, Muted, FontWeights.Normal, 6);
        runtimeOverlay = Text("Open desktop (Win+D) to view.", 13, Muted, FontWeights.Normal, 6);
        root.Children.Add(runtimeAudio); root.Children.Add(runtimeMedia); root.Children.Add(runtimeOverlay);
        var import = MakeButton("Import local timed lyrics (.lrc)", false);
        import.Margin = new Thickness(0,10,0,0);
        import.Click += (_, _) => runtimeMedia.Text = importLrc();
        root.Children.Add(import);
        var clear = MakeButton("Clear imported lyrics", false);
        clear.Margin = new Thickness(0,6,0,0);
        clear.Click += (_, _) => runtimeMedia.Text = clearLrc();
        root.Children.Add(clear);
        var edit = MakeButton("Edit overlay position (30 sec)", false);
        edit.Margin = new Thickness(0,18,0,0);
        edit.Click += (_, _) => { Hide(); editPosition(); };
        root.Children.Add(edit);
        root.Children.Add(Text("Open your desktop (Win+D) to see the overlay. It stays behind your work and does not take focus. Dragging is enabled only during editing.", 13, Muted, FontWeights.Normal, 8));
        status = Text("Changes are saved automatically.", 13, Accent, FontWeights.Normal, 12);
        root.Children.Add(status);
        var actions = new Grid { Margin = new Thickness(0,16,0,0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var close = MakeButton("Close to tray", true);
        close.Click += (_, _) => Hide();
        var exit = MakeButton("Exit", false); exit.Margin = new Thickness(10,0,0,0);
        exit.Click += (_, _) => exitApp();
        Grid.SetColumn(exit,1); actions.Children.Add(close); actions.Children.Add(exit);
        root.Children.Add(actions);
        root.Children.Add(Text("Reopen settings from the Musikk system-tray icon.", 12, Muted, FontWeights.Normal, 8));
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        foreach (var box in new[] { bars, lyrics, dynamicColor }) {
            box.Checked += (_, _) => Changed();
            box.Unchecked += (_, _) => Changed();
        }
        colorButton.Click += (_, _) => PickColor();
        UpdateColorLabel();
        Closing += (_, e) => { if (!exiting) { e.Cancel = true; Hide(); } };
    }
    static TextBlock Text(string text, double size, Brush color, FontWeight weight = default, double top = 0)
        => new() { Text = text, FontSize = size, Foreground = color, FontWeight = weight == default ? FontWeights.Normal : weight,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,top,0,0) };
    static CheckBox AddToggle(Panel panel, string label, bool enabled)
    {
        var box = new CheckBox { Content = label, IsChecked = enabled, Foreground = Ink,
            Margin = new Thickness(14,10,14,10), FontSize = 15, VerticalContentAlignment = System.Windows.VerticalAlignment.Center };
        panel.Children.Add(box);
        return box;
    }
    static Button MakeButton(string label, bool primary)
        => new() { Content = label, Padding = new Thickness(12,10,12,10),
            FontWeight = FontWeights.SemiBold, Foreground = primary ? BackgroundInk : Ink,
            Background = primary ? Accent : Card, BorderBrush = primary ? Accent : new SolidColorBrush(Color.FromRgb(73,85,82)),
            BorderThickness = new Thickness(1), HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center };
    void Changed()
    {
        if (syncing) return;
        bool saved = apply(bars.IsChecked == true, lyrics.IsChecked == true, dynamicColor.IsChecked == true, fixedColor);
        status.Text = saved ? "Changes saved." : "Settings changed for this session; save failed.";
        UpdateColorLabel();
    }
    void UpdateColorLabel()
    {
        colorButton.Content = "Choose fixed color  " + fixedColor + (dynamicColor.IsChecked == true ? "  (not active)" : "");
    }
    void PickColor()
    {
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
        try { dialog.Color = System.Drawing.ColorTranslator.FromHtml(fixedColor); } catch { }
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        fixedColor = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        syncing = true;
        dynamicColor.IsChecked = false;
        syncing = false;
        Changed();
    }
    internal bool SpectrumVisible => IsVisible && WindowState != WindowState.Minimized;
    internal void UpdateSpectrum(double[] values) => spectrum.Update(values);

    // Lightweight WPF drawing: one visual, no extra child rectangles or
    // simulated signal. Idle input remains entirely flat.
    sealed class LiveSpectrumView : FrameworkElement
    {
        readonly double[] values = new double[80];
        internal static double HeightFor(double value, double height)
            => double.IsFinite(value) && double.IsFinite(height) && height > 0 ? Math.Clamp(value,0,1)*height : 0;
        internal void Update(double[] source)
        {
            for (int i = 0; i < values.Length; i++)
                values[i] = i < source.Length ? HeightFor(source[i],1) : 0;
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double width = ActualWidth, height = ActualHeight;
            if (width <= 0 || height <= 0) return;
            dc.DrawRoundedRectangle(Card, null, new Rect(0,0,width,height), 8,8);
            double usableWidth = Math.Max(0,width-16), usableHeight = Math.Max(0,height-16);
            double slot = usableWidth / values.Length, barWidth = Math.Max(0,slot-1);
            for (int i = 0; i < values.Length; i++) {
                double h = HeightFor(values[i],usableHeight);
                if (h <= 0 || barWidth <= 0) continue;
                dc.DrawRectangle(Accent, null, new Rect(8+i*slot,height-8-h,barWidth,h));
            }
            dc.DrawLine(new System.Windows.Media.Pen(Muted,.5), new System.Windows.Point(8,height-8), new System.Windows.Point(width-8,height-8));
        }
    }
    internal void UpdateRuntimeStatus(string audio, string media, string overlay)
    {
        runtimeAudio.Text = audio; runtimeMedia.Text = media; runtimeOverlay.Text = overlay;
    }
    internal void CloseForExit() { exiting = true; Close(); }
}