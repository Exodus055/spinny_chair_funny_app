using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace SpinCounter;

public sealed class Settings
{
    public Area Box { get; set; } = Area.Default;
    public int Count { get; set; }
    public double Peak { get; set; }
    public double Rpm { get; set; }
    public string CameraName { get; set; } = "";
}

public partial class MainWindow : Window
{
    readonly string file = Path.Combine(AppContext.BaseDirectory, "Einstellungen.json");
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly WriteableBitmap preview = new(640, 360, 96, 96, PixelFormats.Bgr24, null);
    readonly byte[] frame = new byte[Vision.Bytes], latest = new byte[Vision.Bytes];
    readonly Settings real = new();
    Settings current;
    bool demo, active, connected, searching, closing, fresh, storageError;
    double frameTime, demoStart, lastDemo, flashUntil;

    string[] cameras = [];
    CancellationTokenSource? source;
    readonly SolidColorBrush mint = new(Color.FromRgb(121,242,194));
    readonly SolidColorBrush idle = new(Color.FromRgb(52,62,76));
    readonly SolidColorBrush warning = new(Color.FromRgb(255,195,112));

    public MainWindow(bool snapshot = false)
    {
        InitializeComponent();
        if (!snapshot && File.Exists(file))
        {
            try { real = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) ?? new(); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            { Foot.Text = "Could not load saved settings."; }
        }
        if (!real.Box.Valid) real.Box = Area.Default;
        if (real.CameraName == "iVCam-Fenster (Alternative zum Kameratreiber)") real.CameraName = Camera.WindowSource;
        current = real;
        Preview.Source = preview;
        UpdateUi();
        if (snapshot) return;
        Loaded += FindCameras;
        timer.Tick += Tick;
        timer.Start();
        Closed += (_,_) => { closing = true; timer.Stop(); Disconnect(); };
    }

    void Save()
    {
        if (demo) return;
        try
        {
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(real, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(file + ".tmp", file, true);
            storageError = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            storageError = true;
            Foot.Text = "Could not save settings. Check folder permissions.";
        }
    }

    async void FindCameras(object sender, RoutedEventArgs e)
    {
        if (searching || source != null || demo) return;
        searching = true;
        CameraName.Text = "Searching…";
        UpdateUi();
        string? error = null;
        cameras = [];
        try { cameras = await Camera.Devices(); }
        catch (System.ComponentModel.Win32Exception) { error = "FFmpeg missing. See README.md."; }
        catch (TimeoutException) { cameras = [Camera.WindowSource]; error = "Search timed out. Try the iVCam window."; }
        catch (Exception ex) { error = ex.Message; }
        if (closing) return;
        searching = false;
        real.CameraName = cameras.Contains(real.CameraName) ? real.CameraName : cameras.FirstOrDefault() ?? "";
        CameraName.Text = cameras.Length > 0 ? real.CameraName : "No camera found";
        UpdateUi();
        if (error != null || cameras.Length == 0) Notice(error ?? "Open iVCam on your PC and click Refresh.");
    }

    void Choose(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = Device, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MinWidth = Device.ActualWidth, FontSize = 15 };
        foreach (var name in cameras)
        {
            var item = new MenuItem { Header = name, IsChecked = name == real.CameraName };
            item.Click += (_, _) => { CameraName.Text = real.CameraName = name; UpdateUi(); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    void LaunchPhone(object sender, RoutedEventArgs e)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"e2eSoft\iVCam\iVCam.exe");
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose(); }
        catch { Notice("Open iVCam from the Windows Start menu."); }
    }

    async void ToggleCamera(object sender, RoutedEventArgs e)
    {
        if (source != null) { Disconnect(); return; }
        if (demo || string.IsNullOrEmpty(real.CameraName)) return;
        using var session = new CancellationTokenSource();
        source = session;
        string? error = null;
        UpdateUi();
        try
        {
            var name = real.CameraName;
            await Task.Run(() => Camera.Stream(name, data =>
            {
                lock (latest)
                {
                    if (session.IsCancellationRequested) return;
                    Buffer.BlockCopy(data, 0, latest, 0, data.Length);
                    frameTime = clock.Elapsed.TotalSeconds;
                    fresh = true;
                }
            }, session.Token));
        }
        catch (Exception ex) { error = ex.Message; }
        if (source == session && !closing)
        {
            Disconnect();
            Notice(error ?? "Disconnected.");
        }
    }


    Area Box => demo ? Area.Default : current.Box;
    Counter? tracker;
    List<float[]>? training;
    double trainAt;
    Point? origin;
    Area before;
    void Disconnect()
    {
        source?.Cancel();
        source = null;
        lock (latest) fresh = false;
        active = connected = false;
        training = null;
        tracker = null;
        origin = null;
        View.ReleaseMouseCapture();
        flashUntil = 0;
        UpdateUi();
    }

    void ToggleDemo(object sender, RoutedEventArgs e)
    {
        if (demo)
        {
            demo = false;
            current = real;
            CameraName.Text = real.CameraName.Length == 0 ? "No camera found" : real.CameraName;
            Disconnect();
            return;
        }
        Disconnect();
        demo = connected = active = true;
        current = new Settings();
        tracker = new Counter(Demo.Train());
        CameraName.Text = "Simulation  ·  30 RPM";
        demoStart = clock.Elapsed.TotalSeconds; lastDemo = -1;
        UpdateUi();
        Tick(this, EventArgs.Empty);
    }

    void Tick(object? sender, EventArgs e)
    {
        double now;
        if (demo)
        {
            now = clock.Elapsed.TotalSeconds;
            if (now - lastDemo < .057) return;
            lastDemo = now;
            Demo.Draw(frame, Math.Max(0, now - demoStart - .55) * Math.PI);
        }
        else
        {
            if (source == null) return;
            lock (latest)
            {
                if (!fresh) return;
                Buffer.BlockCopy(latest, 0, frame, 0, latest.Length);
                now = frameTime;
                fresh = false;
            }
            if (!connected) { connected = true; Save(); UpdateUi(); }
        }
        ProcessImage(now);
    }

    void ProcessImage(double now)
    {
        if (training != null)
        {
            double t = now - trainAt;
            if (t >= -0.5 && t <= 9) training.Add(Vision.Describe(frame,Box));
            BannerText.Text = t < 0 ? $"Sit upright  ·  Starting in {Math.Ceiling(-t)}" :
               t < 7 ? $"Make one full turn  ·  {Math.Ceiling(7-t)} s" : "Face the camera and hold still";
            Bar.Width = 282 * Math.Clamp(t/9,0,1);
            if (t >= 9)
            {
                string? error = null;
                try { tracker = new Counter(Profile.Learn(training)); }
                catch (ArgumentException ex) { error = ex.Message; }
                training = null;
                UpdateUi();
                if (error != null) Notice(error);
            }
        }
        else if (active && tracker != null)
        {
            if (tracker.Feed(now,Vision.Describe(frame,Box)))
            {
                flashUntil = now + .45;
                current.Count++;
                current.Rpm = tracker.LastRpm;
                current.Peak = Math.Max(current.Peak, current.Rpm);
                Save();
                ShowStats();
            }
            bool complete = now < flashUntil;
            Guidance.Text = complete ? (tracker.WaitingForCenter ? "+1  ·  Return to the center" : "Spin  +1") : tracker.Guidance;
            Bar.Width = complete ? 282 : 282 * tracker.Progress;
        }
        if (WindowState != WindowState.Minimized)
            preview.WritePixels(new Int32Rect(0, 0, 640, 360), frame, 640 * 3, 0);
    }

    bool CanEdit => connected && !active && training == null && !demo;

    void DrawBox(Area box)
    {
        Canvas.SetLeft(Region,box.X);
        Canvas.SetTop(Region,box.Y);
        Region.Width = box.Width;
        Region.Height = box.Height;
    }

    void BeginBox(object sender, MouseButtonEventArgs e)
    {
        if (!CanEdit) return;
        origin = e.GetPosition(View);
        before = Box;
        View.CaptureMouse();
    }
    void MoveBox(object sender, MouseEventArgs e)
    {
        if (origin is not Point p) return;
        Point q = e.GetPosition(View);
        int x = Math.Clamp((int)q.X,0,640), y = Math.Clamp((int)q.Y,0,360);
        DrawBox(new Area(Math.Min((int)p.X,x),Math.Min((int)p.Y,y),Math.Abs((int)p.X-x),Math.Abs((int)p.Y-y)));
    }
    void EndBox(object sender, MouseButtonEventArgs e)
    {
        if (origin == null) return;
        MoveBox(sender,e);
        origin = null;
        View.ReleaseMouseCapture();
        var box = new Area((int)Canvas.GetLeft(Region),(int)Canvas.GetTop(Region),(int)Region.Width,(int)Region.Height);
        if (!box.Valid) { DrawBox(before); Notice("Draw a larger frame around yourself and the chair."); return; }
        ChangeBox(box);
    }
    void DefaultBox(object sender, RoutedEventArgs e) => ChangeBox(Area.Default);
    void ChangeBox(Area box)
    {
        if (box != real.Box) { tracker = null; real.Box = box; Save(); }
        UpdateUi();
    }

    void Learn(object sender, RoutedEventArgs e)
    {
        if (training == null)
        {
            training = new List<float[]>();
            trainAt = clock.Elapsed.TotalSeconds + 3;
        }
        else training = null;
        UpdateUi();
    }

    void ToggleCounting(object sender, RoutedEventArgs e)
    {
        active = !active;
        flashUntil = 0;
        tracker?.Reacquire();
        UpdateUi();
    }
    void ClearCount(object sender, RoutedEventArgs e)
    {
        if (!demo && MessageBox.Show(this, "Reset spin count and best RPM?",
                "SpinCounter", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        current.Count = 0;
        flashUntil = 0;
        current.Peak = current.Rpm = 0;
        tracker?.Reacquire();
        Save();
        UpdateUi();
    }

    void Notice(string message)
    {
        Guidance.Text = message;
        Guidance.Foreground = warning;
    }

    void ShowStats()
    {
        Total.Text = current.Count.ToString();
        Total.FontSize = current.Count < 10000 ? 92 : current.Count < 1000000 ? 70 : 46;
        Rpm.Text = current.Rpm > 0 ? current.Rpm.ToString("0.0") : "–";
        Peak.Text = current.Peak > 0 ? current.Peak.ToString("0.0") : "–";
        Reset.IsEnabled = current.Count > 0;
    }

    void UpdateUi()
    {

        bool free = source == null && !demo && !searching;
        Device.IsEnabled = free && cameras.Length > 0;
        Refresh.IsEnabled = free;
        Connect.IsEnabled = source != null || (free && cameras.Length > 0);
        Connect.Content = source == null ? "Connect" : connected ? "Disconnect" : "Cancel";
        DemoButton.IsEnabled = !searching && source == null;
        DemoButton.Content = demo ? "Exit demo" : "Try demo";
        Launch.IsEnabled = !demo;
        Empty.Visibility = connected ? Visibility.Hidden : Visibility.Visible;
        Preview.Visibility = connected ? Visibility.Visible : Visibility.Hidden;
        Status.Text = demo ? "Demo" : training != null ? "Calibrating" : active ? "Counting" : connected ? "Connected" : source != null ? "Connecting…" : "Offline";
        Led.Fill = connected ? mint : Brushes.SlateGray;

        bool learning = training != null;
        Region.Visibility = connected ? Visibility.Visible : Visibility.Hidden;
        DrawBox(Box);
        Region.Stroke = active || learning ? mint : Brushes.LightSlateGray;
        View.Cursor = CanEdit ? Cursors.Cross : Cursors.Arrow;
        LearnButton.IsEnabled = CanEdit || learning;
        LearnButton.Content = learning ? "Cancel" : tracker == null ? "Calibrate" : "Recalibrate";
        BoxButton.IsEnabled = CanEdit;
        Start.IsEnabled = connected && tracker != null && !learning;
        Start.Content = active ? "Pause" : "Start counting";
        Banner.Visibility = learning || demo ? Visibility.Visible : Visibility.Hidden;
        BannerText.Text = demo ? "Demo  ·  Camera off" : "Sit upright and face the camera";
        CountTitle.Text = demo ? "DEMO · TOTAL SPINS" : "TOTAL SPINS";
        CalInfo.Text = demo ? "The demo uses the same tracking as your camera." :
            learning ? "After the countdown, turn once. Face forward again within 7 seconds." :
            active ? "Spins count at 90%. Return to the center and face the camera for the next spin." :
            "Draw a frame around your upper body and chair. Leave room on both sides.";
        Guidance.Foreground = Brushes.White;
        Guidance.Text = !connected ? (source != null ? "Waiting for video…" : "Connect a camera or try the demo.") :
            learning ? "Turn once in about five seconds. Then hold still." :
            tracker == null ? "Adjust the frame and click Calibrate." :
            active ? tracker.Guidance : "Ready. Face the camera and click Start counting.";
        Bar.Width = 0;
        if (!storageError) Foot.Text = demo ? "Demo mode. Your saved results will stay unchanged." :
            "Processed locally  ·  No video is saved. Calibration lasts until you disconnect.";
        ShowStats();
    }

    void Help(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "1. Keep the camera steady. Make sure your head, shoulders and chair stay visible as you turn.\n\n" +
        "2. Select your camera and click Connect. Draw a frame around your upper body and chair. Sit in the middle with room on both sides.\n\n" +
        "3. Click Calibrate. Face forward during the countdown, then turn once in about five seconds. Face forward and hold still until calibration ends.\n\n" +
        "4. Click Start counting. Spins count at 90% in either direction. Return to the center and face the camera before your next spin.\n\n" +
        "Recalibrate after reconnecting, moving the camera or chair, or changing the lighting.",
        "How to use SpinCounter", MessageBoxButton.OK, MessageBoxImage.Information);
    public void Screenshot(string dest, bool simulate)
    {
        CameraName.Text = "e2eSoft iVCam";
        cameras = ["e2eSoft iVCam"];
        UpdateUi();
        if (simulate)
        {
            ToggleDemo(this, new RoutedEventArgs());
            for (int i = 0; i <= 230; i++) { Demo.Draw(frame, i * Math.PI / 15); ProcessImage(i / 15d + 2); }
        }
        var root = (FrameworkElement)Content;
        root.Measure(new Size(1040,704));
        root.Arrange(new Rect(0,0,1040,704));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1040,704,96,96,PixelFormats.Pbgra32);
        var surface = new DrawingVisual();
        using (var ctx = surface.RenderOpen()) ctx.DrawRectangle(Background, null, new Rect(0,0,1040,704));
        bitmap.Render(surface);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(dest);
        png.Save(output);
    }
}
