using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;

namespace Yug;

internal enum Mood { Idle, Listening, Thinking, Speaking }

// The full-screen assistant shown for "Hey Yug": it covers everything, softly blurs what was on
// screen and carries the conversation. It only shows things; MainWindow decides and acts.
internal sealed class Hud : Window
{
    static readonly Color Ice = Color.FromRgb(0x7F, 0xE3, 0xF5), Amber = Color.FromRgb(0xFF, 0xB4, 0x5C), Paper = Color.FromRgb(0xEE, 0xF6, 0xF9);
    static readonly Brush Soft = Frozen(Color.FromRgb(0xA9, 0xBF, 0xCA)), Text1 = Frozen(Paper);
    static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public Orb Orb { get; } = new() { Width = 330, Height = 330, Cursor = Cursors.Hand };
    readonly Image sharp = new() { Stretch = Stretch.Fill }, blurred = new() { Stretch = Stretch.Fill };
    readonly Grid front = new();
    readonly TextBlock clock = Line(38, Text1, FontWeights.Light), date = Line(15, Soft), side = Line(15, Soft);
    readonly TextBlock state = Line(17, Soft), you = Line(21, Soft), title = Line(27, Text1, FontWeights.SemiBold), note = Line(15, Soft);
    readonly TextBlock said = Line(25, Text1, FontWeights.Light);
    readonly ScrollViewer scroll;
    readonly StackPanel choices = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) };
    readonly Button approve, cancel;
    readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(1) };
    long until;      // closes itself after this moment
    bool asking;

    public event Action? Speak, Approve, Cancel, OpenWindow, Dismissed;
    public Func<string>? SideText { get; set; }

    static TextBlock Line(double size, Brush color, FontWeight? weight = null) => new()
    { FontSize = size, Foreground = color, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };

    public Hud()
    {
        Title = "Yug assistant"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual; Background = Frozen(Color.FromRgb(6, 14, 20)); FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI, Nirmala UI");
        UseLayoutRounding = true;
        blurred.Effect = new BlurEffect { Radius = 13, RenderingBias = RenderingBias.Performance };
        blurred.Margin = new Thickness(-20);   // keeps the blur's soft edge off screen
        var tint = new System.Windows.Shapes.Rectangle
        {
            Fill = new RadialGradientBrush(Color.FromArgb(0xDA, 5, 17, 25), Color.FromArgb(0xB4, 4, 12, 18)) { RadiusX = .8, RadiusY = .8 }
        };
        var words = new StackPanel();
        words.Children.Add(title); words.Children.Add(said);
        scroll = new ScrollViewer { Content = words, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 400, Margin = new Thickness(0, 14, 0, 0), Focusable = false };
        var bar = new Style(typeof(System.Windows.Controls.Primitives.ScrollBar));
        bar.Setters.Add(new Setter(OpacityProperty, .3));
        scroll.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), bar);
        approve = Choice("Approve", true); cancel = Choice("Cancel", false);
        approve.Click += (_, _) => Approve?.Invoke();
        cancel.Click += (_, _) => Cancel?.Invoke();
        choices.Children.Add(approve); choices.Children.Add(cancel);

        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Width = 860 };
        state.Margin = new Thickness(0, 6, 0, 0); you.Margin = new Thickness(0, 16, 0, 0); note.Margin = new Thickness(0, 16, 0, 0);
        AutomationProperties.SetLiveSetting(state, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(Orb, "Speak to Yug");
        Orb.MouseLeftButtonUp += (_, _) => { Touch(); Speak?.Invoke(); };
        foreach (UIElement e in new UIElement[] { Orb, state, you, scroll, note, choices }) middle.Children.Add(e);

        var left = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(44, 34, 0, 0) };
        clock.TextAlignment = date.TextAlignment = TextAlignment.Left;
        left.Children.Add(clock); left.Children.Add(date);
        side.TextAlignment = TextAlignment.Right; side.HorizontalAlignment = HorizontalAlignment.Right; side.VerticalAlignment = VerticalAlignment.Top;
        side.Margin = new Thickness(0, 46, 44, 0); side.MaxWidth = 380; side.LineHeight = 25;
        var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 30) };
        var open = Choice("Open full window", false); open.Click += (_, _) => OpenWindow?.Invoke();
        var close = Choice("Close (Esc)", false); close.Click += (_, _) => Dismiss();
        foot.Children.Add(open); foot.Children.Add(close);
        foreach (UIElement e in new UIElement[] { middle, left, side, foot }) front.Children.Add(e);

        var root = new Grid { ClipToBounds = true };
        foreach (UIElement e in new UIElement[] { sharp, blurred, tint, front }) root.Children.Add(e);
        fade = [blurred, tint, front];
        Content = root;
        PreviewKeyDown += (_, e) => { Touch(); if (e.Key == Key.Escape) { e.Handled = true; if (asking) Cancel?.Invoke(); else Dismiss(); } };
        PreviewMouseDown += (_, _) => Touch();
        PreviewMouseWheel += (_, _) => Touch();
        tick.Tick += (_, _) => Tick();
        Closing += (_, e) => { e.Cancel = true; Dismiss(); };   // reused; the app ends it by shutting down
    }
    readonly UIElement[] fade;

    static Button Choice(string text, bool main)
    {
        var border = new FrameworkElementFactory(typeof(Border), "B");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1.2));
        border.SetValue(Border.BorderBrushProperty, main ? Frozen(Ice) : Frozen(Color.FromArgb(0x66, 0xA9, 0xBF, 0xCA)));
        border.SetValue(Border.BackgroundProperty, main ? Frozen(Ice) : Frozen(Color.FromArgb(0x30, 10, 26, 36)));
        border.SetValue(Border.PaddingProperty, new Thickness(22, 10, 22, 11));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        foreach (var on in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
        {
            var t = new Trigger { Property = on, Value = true };
            t.Setters.Add(new Setter(Border.BorderBrushProperty, Text1, "B"));
            template.Triggers.Add(t);
        }
        return new Button { Content = text, Template = template, Foreground = main ? Frozen(Color.FromRgb(4, 28, 36)) : Text1, FontSize = 15, FontWeight = main ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(6, 0, 6, 0), Cursor = Cursors.Hand };
    }

    // ---- Opening and closing ----
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    public void Open()
    {
        if (IsVisible) { Activate(); Touch(); return; }
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).Bounds;
        // The picture behind the glass stays in memory only and is dropped on closing.
        try { sharp.Source = blurred.Source = Snapshot(screen); } catch (Exception) { sharp.Source = blurred.Source = null; }
        Clear();
        var handle = new WindowInteropHelper(this).EnsureHandle();
        SetWindowPos(handle, new IntPtr(-1), screen.X, screen.Y, screen.Width, screen.Height, 0x0010);
        Orb.Mood = Mood.Idle;
        Show();
        SetWindowPos(handle, new IntPtr(-1), screen.X, screen.Y, screen.Width, screen.Height, 0);
        Activate();
        if (SystemParameters.ClientAreaAnimation)
            foreach (var e in fade) e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase() });
        Touch(); Tick(); tick.Start();
    }

    static BitmapSource Snapshot(System.Drawing.Rectangle r)
    {
        using var shot = new System.Drawing.Bitmap(r.Width, r.Height);
        using (var g = System.Drawing.Graphics.FromImage(shot)) g.CopyFromScreen(r.Location, System.Drawing.Point.Empty, r.Size);
        var h = shot.GetHbitmap();
        try { var s = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); s.Freeze(); return s; }
        finally { DeleteObject(h); }
    }

    public void Dismiss()
    {
        if (!IsVisible) return;
        tick.Stop();
        Hide();
        Clear();
        sharp.Source = blurred.Source = null;
        Dismissed?.Invoke();
    }

    // Stays while something is going on; otherwise it closes by itself.
    public void Touch(int seconds = 25) => until = Environment.TickCount64 + seconds * 1000;
    public void CloseSoon(int seconds) { asking = false; until = Environment.TickCount64 + seconds * 1000; }
    void Tick()
    {
        var now = DateTime.Now;
        clock.Text = now.ToString("h:mm tt"); date.Text = now.ToString("dddd, d MMMM");
        side.Text = SideText?.Invoke() ?? "";
        if (Orb.Mood != Mood.Idle) until = Math.Max(until, Environment.TickCount64 + 6000);
        else if (Environment.TickCount64 > until) Dismiss();
    }

    // ---- What it shows ----
    void Clear() { asking = false; foreach (var t in new[] { state, you, title, said, note }) Set(t, ""); choices.Visibility = Visibility.Collapsed; Room(); }
    static void Set(TextBlock t, string text) { t.Text = text; t.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
    void Room() => Orb.Width = Orb.Height = said.Text.Length + title.Text.Length > 160 ? 210 : 330;   // long answers get more space

    public void State(string text, Mood mood) { Orb.Mood = mood; Set(state, text); Touch(); }
    public void Heard(string text) { Clear(); Set(you, "“" + text + "”"); Touch(); }
    public void Note(string text) { Set(note, text); Touch(); }
    public void Reply(string text)
    {
        if (asking) return;   // a review stays on screen while its question is spoken
        Set(title, ""); Say(text); Touch(Math.Clamp(15 + text.Length / 12, 20, 90));
    }
    void Rest() { Orb.Mood = Mood.Idle; Set(state, ""); }
    public void Result(string heading, string text)
    {
        asking = false; choices.Visibility = Visibility.Collapsed; Rest();
        Set(note, ""); Set(title, heading); Say(text); Touch(Math.Clamp(15 + text.Length / 12, 20, 90));
    }
    public void Ask(string heading, string details, bool hello)
    {
        asking = true; Rest();
        Set(title, heading); Say(details); Set(note, hello ? "This one needs Windows Hello." : "Say “do it” or “cancel”.");
        approve.Content = "Approve with Windows Hello";
        choices.Visibility = Visibility.Visible; Touch(60);
    }
    void Say(string text)
    {
        Set(said, text);
        said.FontSize = text.Length > 260 ? 17 : text.Length > 90 ? 20 : 25; said.FontWeight = text.Length > 90 ? FontWeights.Normal : FontWeights.Light;
        bool list = text.Contains('\n') && text.Length > 90;
        said.TextAlignment = list ? TextAlignment.Left : TextAlignment.Center;
        scroll.ScrollToTop(); Room();
    }
}

// The voice ring: 96 bars that follow the microphone while listening, with slow arcs around them.
internal sealed class Orb : FrameworkElement
{
    const int Bars = 96;
    readonly double[] shown = new double[Bars];
    readonly Stopwatch time = Stopwatch.StartNew();
    double level, loud;
    TimeSpan last;
    Mood mood;
    public Mood Mood { get => mood; set { mood = value; InvalidateVisual(); } }
    // Loudness of the latest microphone samples, set from the audio thread.
    public void Hear(short[] pcm)
    {
        double sum = 0; foreach (var s in pcm) sum += (double)s * s;
        Volatile.Write(ref loud, Math.Clamp(Math.Sqrt(sum / Math.Max(1, pcm.Length)) / 3200, 0, 1));
    }

    public Orb()
    {
        IsVisibleChanged += (_, _) => { CompositionTarget.Rendering -= Frame; if (IsVisible) CompositionTarget.Rendering += Frame; };
    }
    void Frame(object? s, EventArgs e)
    {
        if (time.Elapsed - last < TimeSpan.FromMilliseconds(30)) return;   // about 30 frames a second is plenty
        last = time.Elapsed; InvalidateVisual();
    }

    protected override void OnRender(DrawingContext d)
    {
        double size = Math.Min(ActualWidth, ActualHeight), t = SystemParameters.ClientAreaAnimation ? time.Elapsed.TotalSeconds : 0;
        if (size < 20) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        d.DrawEllipse(System.Windows.Media.Brushes.Transparent, null, c, size / 2, size / 2);   // the whole circle is clickable
        var color = mood == Mood.Speaking ? Color.FromRgb(0xFF, 0xB4, 0x5C) : Color.FromRgb(0x7F, 0xE3, 0xF5);
        double target = mood switch
        {
            Mood.Listening => .12 + Volatile.Read(ref loud) * .88,
            Mood.Speaking => .35 + .3 * Math.Abs(Math.Sin(t * 5.1) * Math.Sin(t * 2.3 + 1)),
            Mood.Thinking => .2, _ => .07
        };
        level += (target - level) * .35;
        double inner = size * .27, reach = size * .13;

        for (int i = 0; i < Bars; i++)
        {
            double a = i * Math.PI * 2 / Bars, shape = mood == Mood.Thinking
                ? Math.Pow(Math.Max(0, Math.Cos(a - t * 3.2)), 6) * 3.5
                : .45 + .55 * Math.Abs(Math.Sin(a * 3 + t * 1.7) * Math.Cos(a * 5 - t * 2.4));
            shown[i] += (Math.Min(1, level * shape) - shown[i]) * .45;
            var dir = new Vector(Math.Cos(a), Math.Sin(a));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(95 + 160 * shown[i]), color.R, color.G, color.B)), size * .0075) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            d.DrawLine(pen, c + dir * inner, c + dir * (inner + size * .012 + reach * shown[i]));
        }
        Arc(d, c, size * .455, t * 14, 74, color, .75, size * .006);
        Arc(d, c, size * .455, t * 14 + 180, 38, color, .75, size * .006);
        Arc(d, c, size * .485, -t * 9 + 40, 120, color, .32, size * .003);
        Arc(d, c, size * .485, -t * 9 + 220, 60, color, .32, size * .003);
        for (int i = 0; i < 60; i++)
        {
            var dir = new Vector(Math.Cos(i * Math.PI / 30), Math.Sin(i * Math.PI / 30));
            d.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb((byte)(i % 5 == 0 ? 130 : 55), color.R, color.G, color.B)), 1), c + dir * size * .425, c + dir * size * (i % 5 == 0 ? .438 : .432));
        }
        double core = size * (.15 + .035 * level);
        d.DrawEllipse(new RadialGradientBrush(new GradientStopCollection { new(Color.FromArgb(255, 245, 253, 255), 0), new(Color.FromArgb(225, color.R, color.G, color.B), .45), new(Color.FromArgb(0, color.R, color.G, color.B), 1) }), null, c, core * 1.35, core * 1.35);
        d.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(150, color.R, color.G, color.B)), size * .004), c, size * .215, size * .215);
    }

    static void Arc(DrawingContext d, Point c, double r, double from, double sweep, Color color, double opacity, double width)
    {
        Point At(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var g = new StreamGeometry();
        using (var o = g.Open()) { o.BeginFigure(At(from), false, false); o.ArcTo(At(from + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false); }
        d.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), color.R, color.G, color.B)), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g);
    }
}
