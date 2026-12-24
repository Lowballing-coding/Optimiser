using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Optimiser;

// Everything that moves in the window goes through here, so it all follows one rule. Something you did (opened a page,
// flicked a switch) plays once. Things that move by themselves (fans, air, light on the board) only run while the window
// is in front and you're there, with no game on and the charger in, so they never cost FPS or add heat for nobody. All of
// it holds still while a benchmark or a GPU test is measuring.
public static class Motion
{
    public const string Setting = "Animations";
    public static readonly IEasingFunction Out = Eased(EasingMode.EaseOut), InOut = Eased(EasingMode.EaseInOut);
    public static double Speed = 1; // CI films the window slowed down, as it can't draw every frame in time

    static Window? window;
    static bool? forced;
    static bool allowed = true;

    public static bool On => forced ?? allowed;
    public static bool Live { get; private set; }
    public static event Action? LiveChanged;

    // Where the board behind the pages takes its pulses of light. Null until the window is made.
    public static Backdrop? Board;

    public static bool Runs(bool on, bool inFront, bool playing, bool onBattery, double idleSeconds) => on && inFront && !playing && !onBattery && idleSeconds < 60;

    public static void Watch(Window w)
    {
        window = w;
        w.Activated += (_, _) => Check();
        w.Deactivated += (_, _) => Check();
        w.StateChanged += (_, _) => Check();
        w.IsVisibleChanged += (_, _) => Check();
        EventManager.RegisterClassHandler(typeof(RadioButton), ToggleButton.UncheckedEvent, new RoutedEventHandler((s, _) => left = (RadioButton)s));
        EventManager.RegisterClassHandler(typeof(RadioButton), ToggleButton.CheckedEvent, new RoutedEventHandler(OnPicked));
        EventManager.RegisterClassHandler(typeof(CheckBox), ToggleButton.CheckedEvent, new RoutedEventHandler(OnFlicked));
        EventManager.RegisterClassHandler(typeof(CheckBox), ToggleButton.UncheckedEvent, new RoutedEventHandler(OnFlicked));
        EventManager.RegisterClassHandler(typeof(Button), UIElement.MouseEnterEvent, new MouseEventHandler((s, _) => Sweep((Button)s, 1)));
        EventManager.RegisterClassHandler(typeof(Button), UIElement.MouseLeaveEvent, new MouseEventHandler((s, _) => { Sweep((Button)s, 0); Press((Button)s, 1); }));
        EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((s, _) => Press((Button)s, 0.97)));
        EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((s, _) => Press((Button)s, 1)));
        Check();
    }

    // Also called every second, for the things Windows doesn't announce.
    public static void Check()
    {
        allowed = SystemParameters.ClientAreaAnimation && Settings.Get(Setting, true) && !Benchmark.Running && !Overclock.Running;
        var live = forced ?? Runs(allowed, window is { IsActive: true, IsVisible: true } && window.WindowState != WindowState.Minimized,
            App.Watcher?.Playing.Count > 0, SystemParameters.PowerLineStatus == PowerLineStatus.Offline, Idle());
        if (live == Live) return;
        Live = live;
        LiveChanged?.Invoke();
    }

    // For CI: false holds everything still at its end, true runs it at this share of full speed.
    public static void Force(bool? on, double speed = 1)
    {
        (forced, Speed) = (on, speed);
        Check();
    }

    // Eases a value to where it's going, or puts it straight there when animations are off. Some things go back to `rest` after.
    public static void To(DependencyObject what, DependencyProperty property, double to, int ms = 240, double? from = null, int delay = 0,
        IEasingFunction? ease = null, int fps = 120, double? rest = null, Action? done = null)
    {
        var target = (IAnimatable)what;
        var start = from ?? (double)what.GetValue(property);
        if (!On)
        {
            target.BeginAnimation(property, null);
            what.SetValue(property, rest ?? to);
            done?.Invoke();
            return;
        }
        var a = new DoubleAnimationUsingKeyFrames { SpeedRatio = Speed, FillBehavior = FillBehavior.Stop }; // it stops on the value set below
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + ms)), ease ?? Out));
        Timeline.SetDesiredFrameRate(a, fps); // the laptop's screen is 360 Hz, which this has no use for
        if (done != null) a.Completed += (_, _) => done();
        what.SetValue(property, rest ?? to);
        target.BeginAnimation(property, a);
    }

    static readonly DependencyProperty NumberProperty = DependencyProperty.RegisterAttached("Number", typeof(double), typeof(Motion),
        new PropertyMetadata(0.0, (d, e) => ((TextBlock)d).Text = Say((string)d.GetValue(FormatProperty), (double)e.NewValue)));
    static readonly DependencyProperty FormatProperty = DependencyProperty.RegisterAttached("Format", typeof(string), typeof(Motion), new PropertyMetadata("{0:0}"));

    // Rolls a number up or down to a new one, the way a meter would.
    public static void Count(TextBlock text, double to, string format, int ms = 600)
    {
        text.SetValue(FormatProperty, format);
        To(text, NumberProperty, to, ms, fps: 60);
        if (!On || (double)text.GetValue(NumberProperty) == to) text.Text = Say(format, to); // it may have said something else since
    }

    static string Say(string format, double value) => string.Format(CultureInfo.CurrentCulture, format, value);

    // The page appears behind the wave of light the board sends out from the same place.
    public static void Reveal(UIElement page, Point from)
    {
        if (!On) return;
        var mask = new RadialGradientBrush([new(Colors.Black, 0), new(Colors.Black, 0.8), new(Colors.Transparent, 1)])
            { MappingMode = BrushMappingMode.Absolute, Center = from, GradientOrigin = from };
        page.OpacityMask = mask;
        To(mask, RadialGradientBrush.RadiusXProperty, Backdrop.Reach, Backdrop.WaveMs, 1, fps: 60, done: () => { if (page.OpacityMask == mask) page.OpacityMask = null; });
        To(mask, RadialGradientBrush.RadiusYProperty, Backdrop.Reach, Backdrop.WaveMs, 1, fps: 60);
    }

    static RadioButton? left; // the one just let go of, as WPF unpicks it right before picking the next

    // What marks the picked tab, page or option slides over from the one before. It's the part of the template named Thumb.
    static void OnPicked(object sender, RoutedEventArgs e)
    {
        var (now, before) = ((RadioButton)sender, left);
        left = null;
        if (!On || before == null || !now.IsVisible || !before.IsVisible || before.GroupName != now.GroupName || now.GroupName == "" && now.Parent != before.Parent) return;
        if (now.Template?.FindName("Thumb", now) is not FrameworkElement thumb || now.ActualWidth == 0 || now.ActualHeight == 0) return;
        var from = before.TranslatePoint(new(), now);
        var (move, size) = (new TranslateTransform(), new ScaleTransform());
        thumb.RenderTransform = new TransformGroup { Children = { size, move } };
        To(move, TranslateTransform.XProperty, 0, 320, from.X);
        To(move, TranslateTransform.YProperty, 0, 320, from.Y);
        To(size, ScaleTransform.ScaleXProperty, 1, 320, before.ActualWidth / now.ActualWidth);
        To(size, ScaleTransform.ScaleYProperty, 1, 320, before.ActualHeight / now.ActualHeight);
    }

    // A switch's knob slides across, and one you turn on yourself sends a pulse out over the board.
    static void OnFlicked(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        if (!On || !box.IsVisible || box.Template?.FindName("Knob", box) is not FrameworkElement knob || box.Template.FindName("Fill", box) is not FrameworkElement fill) return;
        var on = box.IsChecked == true;
        var move = new TranslateTransform();
        knob.RenderTransform = move;
        To(move, TranslateTransform.XProperty, 0, 260, on ? -18 : 18);
        To(fill, UIElement.OpacityProperty, on ? 1 : 0, 260, on ? 0 : 1, done: () => fill.ClearValue(UIElement.OpacityProperty)); // back to its style's own
        if (on && (box.IsMouseOver || box.IsKeyboardFocused)) Board?.Pulse(box);
    }

    // The part of a button named Sweep grows along it while the mouse is over it.
    static void Sweep(Button button, double to)
    {
        if (button.Template?.FindName("Sweep", button) is not FrameworkElement line) return;
        if (line.RenderTransform is not ScaleTransform { IsFrozen: false } size) line.RenderTransform = size = new ScaleTransform(0, 1);
        To(size, ScaleTransform.ScaleXProperty, to, 260);
    }

    static void Press(Button button, double to)
    {
        if (button.Template?.FindName("Box", button) is not FrameworkElement box) return;
        if (box.RenderTransform is not ScaleTransform { IsFrozen: false } size)
        {
            if (to == 1) return;
            (box.RenderTransform, box.RenderTransformOrigin) = (size = new ScaleTransform(), new(0.5, 0.5));
        }
        To(size, ScaleTransform.ScaleXProperty, to, 130);
        To(size, ScaleTransform.ScaleYProperty, to, 130);
    }

    static double Idle()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? (uint)(Environment.TickCount - (int)info.Time) / 1000.0 : 0;
    }

    static CubicEase Eased(EasingMode mode)
    {
        var ease = new CubicEase { EasingMode = mode };
        ease.Freeze();
        return ease;
    }

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
}

// One thing that keeps moving while Motion.Live and it's on screen: `by` every Seconds, carrying on from where it stopped.
// They all step together on one clock, so however many are going the window is drawn 30 times a second, not 30 for each.
public sealed class Loop
{
    static readonly HashSet<Loop> going = [];
    public static int Beats; // for the CI film, which checks that things move

    static readonly UIElement heart = new();
    static readonly DependencyProperty BeatProperty = DependencyProperty.RegisterAttached("Beat", typeof(double), typeof(Loop),
        new PropertyMetadata(0.0, (_, _) => { Beats++; foreach (var loop in going) loop.Step(); }));

    readonly FrameworkElement on;
    readonly DependencyObject what;
    readonly DependencyProperty property;
    readonly double by;
    double seconds, running;
    long last;

    public Loop(FrameworkElement on, DependencyObject what, DependencyProperty property, double by, double seconds = 0)
    {
        (this.on, this.what, this.property, this.by, this.seconds) = (on, what, property, by, seconds);
        on.IsVisibleChanged += (_, _) => Run();
        Motion.LiveChanged += Run;
        Run();
    }

    // How long one turn takes. 0 stops it.
    public double Seconds { set { seconds = value; Run(); } }

    void Run()
    {
        running = Motion.Live && on.IsVisible ? seconds : 0;
        var before = going.Count;
        if (running == 0) going.Remove(this);
        else if (going.Add(this)) last = Stopwatch.GetTimestamp();
        if (before == 0 == (going.Count == 0)) return; // still going, or still not
        var beat = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(beat, 30);
        heart.BeginAnimation(BeatProperty, going.Count > 0 ? beat : null);
    }

    void Step()
    {
        var gone = Stopwatch.GetElapsedTime(last).TotalSeconds * Motion.Speed;
        last = Stopwatch.GetTimestamp();
        what.SetValue(property, ((double)what.GetValue(property) + by * gone / running) % by);
    }
}
