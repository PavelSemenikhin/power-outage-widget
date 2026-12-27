// Desktop widget: power outage schedule for Cherkasy, queue 3.1.
// Built by install.ps1 with the C# compiler that ships with Windows (.NET Framework 4.8, C# 5).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PowerOutageWidget
{
    // Parsed data/3.1.txt
    class Schedule
    {
        public DateTime? Published;
        public readonly Dictionary<DateTime, List<int[]>> Days = new Dictionary<DateTime, List<int[]>>();

        // published=2026-12-20T20:16:00
        // 2026-12-21=00:00-02:00,06:00-08:00
        // 2026-12-22=none
        public static Schedule Parse(string text)
        {
            var schedule = new Schedule();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                var eq = line.IndexOf('=');
                if (eq < 0) continue;
                var key = line.Substring(0, eq);
                var value = line.Substring(eq + 1);
                DateTime when;
                if (key == "published")
                {
                    if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out when))
                        schedule.Published = when;
                }
                else if (DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out when))
                {
                    var intervals = new List<int[]>();
                    if (value != "none")
                    {
                        foreach (var part in value.Split(','))
                        {
                            var ends = part.Split('-');
                            if (ends.Length == 2) intervals.Add(new[] { Minutes(ends[0]), Minutes(ends[1]) });
                        }
                    }
                    schedule.Days[when.Date] = intervals;
                }
            }
            return schedule;
        }

        static int Minutes(string hhmm)
        {
            var parts = hhmm.Split(':');
            return int.Parse(parts[0]) * 60 + int.Parse(parts[1]);
        }

        public List<int[]> For(DateTime day)
        {
            List<int[]> intervals;
            return Days.TryGetValue(day.Date, out intervals) ? intervals : null;
        }
    }

    enum Power { Unknown, On, Off }

    // What the widget shows at a given moment
    class Status
    {
        public Power Power;
        public string Title;
        public string Next;
        public bool Chill; // nothing to wait for today: no outages or no schedule

        public static Status At(Schedule schedule, DateTime now, bool online)
        {
            var today = schedule == null ? null : schedule.For(now);
            if (today == null)
            {
                if (schedule == null)
                    return new Status { Title = online ? "Завантаження…" : "Немає даних", Next = online ? "" : "немає зв'язку з GitHub" };
                return new Status { Chill = true, Title = "Чилимо", Next = "графіка на сьогодні немає  ·  вайбуємо" };
            }
            if (today.Count == 0)
                return new Status { Chill = true, Power = Power.On, Title = "Чилимо", Next = "0 годин без світла  ·  вайбуємо" };

            var tomorrow = schedule.For(now.AddDays(1));
            // Both days on one axis in minutes from today's midnight, neighbours merged:
            // 20:00-24:00 today and 00:00-02:00 tomorrow become one outage.
            var timeline = new List<int[]>();
            foreach (var i in today) timeline.Add(new[] { i[0], i[1] });
            if (tomorrow != null) foreach (var i in tomorrow) timeline.Add(new[] { i[0] + 1440, i[1] + 1440 });
            timeline.Sort((a, b) => a[0].CompareTo(b[0]));
            var merged = new List<int[]>();
            foreach (var i in timeline)
            {
                if (merged.Count > 0 && i[0] <= merged[merged.Count - 1][1])
                    merged[merged.Count - 1][1] = Math.Max(merged[merged.Count - 1][1], i[1]);
                else
                    merged.Add(i);
            }

            var minute = now.TimeOfDay.TotalMinutes;
            foreach (var i in merged)
            {
                if (i[0] <= minute && minute < i[1])
                {
                    var next = i[1] == 1440 && tomorrow == null
                        ? "до кінця доби · графіка на завтра ще немає"
                        : "увімкнуть " + Clock(i[1]) + "  ·  через " + Duration(i[1] - minute);
                    return new Status { Power = Power.Off, Title = "Світла немає", Next = next };
                }
            }

            var upcoming = merged.FirstOrDefault(i => i[0] > minute);
            string text;
            if (upcoming != null) text = "вимкнуть " + Clock(upcoming[0]) + "  ·  через " + Duration(upcoming[0] - minute);
            else if (tomorrow != null) text = "до кінця завтра відключень немає";
            else text = "сьогодні більше не вимикають";
            return new Status { Power = Power.On, Title = "Світло є", Next = text };
        }

        static string Clock(int minute)
        {
            var day = minute >= 1440 ? "завтра " : "";
            var m = minute % 1440;
            if (minute == 1440) return "о 24:00";
            return day + "о " + (m / 60).ToString("00") + ":" + (m % 60).ToString("00");
        }

        static string Duration(double minutes)
        {
            var total = (int)Math.Ceiling(minutes);
            int h = total / 60, m = total % 60;
            if (h == 0) return m + " хв";
            return m == 0 ? h + " год" : h + " год " + m + " хв";
        }

        public static string Intervals(List<int[]> intervals)
        {
            if (intervals == null) return "ще не опубліковано";
            if (intervals.Count == 0) return "без відключень";
            return string.Join("  ·  ", intervals.Select(i => Hour(i[0]) + "–" + Hour(i[1])));
        }

        static string Hour(int minute)
        {
            return minute % 60 == 0 ? (minute / 60).ToString("00") : (minute / 60).ToString("00") + ":" + (minute % 60).ToString("00");
        }
    }

    class WidgetWindow : Window
    {
        const string DataUrl = "https://raw.githubusercontent.com/PavelSemenikhin/power-outage-widget/main/data/3.1.txt";
        const double BaseWidth = 420;
        static readonly TimeSpan FetchEvery = TimeSpan.FromMinutes(5);
        static readonly Color Green = Color.FromRgb(46, 204, 113);
        static readonly Color Red = Color.FromRgb(235, 77, 75);
        static readonly Color Gray = Color.FromRgb(140, 140, 160);
        static readonly Color Text = Color.FromRgb(238, 236, 245);
        static readonly Color Dim = Color.FromRgb(160, 156, 182);

        readonly string settingsPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PowerOutageWidget", "window.txt");

        readonly SolidColorBrush accent = new SolidColorBrush(Gray);
        readonly TextBlock title = new TextBlock(), next = new TextBlock(), today = new TextBlock(),
            tomorrow = new TextBlock(), footer = new TextBlock();
        readonly Canvas bar = new Canvas { Height = 8, ClipToBounds = false };
        readonly Grid barHost = new Grid();
        readonly StackPanel headline = new StackPanel { Orientation = Orientation.Horizontal };
        readonly FrameworkElement smiley = BuildSmiley();
        readonly Border nowMarker = new Border { Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), Background = Brushes.White };
        readonly FrameworkElement[] animated;
        readonly double ratio; // height / width of the card

        Schedule schedule;
        DateTime lastSuccess = DateTime.MinValue;
        bool online = true, refreshing;
        DateTime? updatedAt;
        Power shownPower = Power.Unknown;

        public WidgetWindow()
        {
            Title = "Світло · черга 3.1";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            ShowInTaskbar = false;
            ShowActivated = false;
            MinWidth = 240;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            animated = new FrameworkElement[] { headline, next, barHost, today, tomorrow };
            var card = BuildCard();
            Render(false);
            card.Measure(new Size(BaseWidth, double.PositiveInfinity));
            ratio = card.DesiredSize.Height / BaseWidth;
            Content = new Viewbox { Stretch = Stretch.Uniform, Child = card };
            RestorePlacement();

            MouseLeftButtonDown += OnMouseDown;
            MouseWheel += OnMouseWheel;
            ContextMenu = BuildMenu();
            SourceInitialized += (s, e) => AttachToDesktop();
            Activated += (s, e) => SendToBack();
            Closing += (s, e) => SavePlacement();

            var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            tick.Tick += (s, e) => { Render(false); if (DateTime.Now - lastSuccess > FetchEvery && !refreshing) Fetch(false); };
            tick.Start();
            Loaded += (s, e) => { Render(false); Fetch(true); };
        }

        UIElement BuildCard()
        {
            var stack = new StackPanel { Margin = new Thickness(26, 16, 22, 14) };

            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            header.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M7 0 L1 9 H5 L4 16 L11 6 H7 Z"),
                Fill = new SolidColorBrush(Dim),
                Width = 9, Height = 13, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0),
            });
            header.Children.Add(Label(new TextBlock { Text = "Черкаси · черга 3.1" }, 12.5, Dim, FontWeights.Normal));
            stack.Children.Add(header);

            headline.Children.Add(Label(title, 30, Gray, FontWeights.SemiBold));
            title.Foreground = accent;
            title.Margin = new Thickness(-1, -2, 0, 0);
            headline.Children.Add(smiley);
            stack.Children.Add(headline);
            stack.Children.Add(Label(next, 15, Text, FontWeights.Normal));

            barHost.Margin = new Thickness(0, 14, 0, 4);
            barHost.Children.Add(new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.FromArgb(70, Green.R, Green.G, Green.B)) });
            barHost.Children.Add(bar);
            var markerCanvas = new Canvas();
            markerCanvas.Children.Add(nowMarker);
            Canvas.SetTop(nowMarker, -3);
            barHost.Children.Add(markerCanvas);
            barHost.SizeChanged += (s, e) => DrawBar(false);
            stack.Children.Add(barHost);

            var hours = new Grid { Margin = new Thickness(0, 0, 0, 8), Opacity = 0.75 };
            for (var column = 0; column < 4; column++)
            {
                hours.ColumnDefinitions.Add(new ColumnDefinition());
                var label = Label(new TextBlock { Text = (column * 6).ToString("00") }, 10, Dim, FontWeights.Normal);
                if (column > 0) label.Margin = new Thickness(-6, 0, 0, 0);
                Grid.SetColumn(label, column);
                hours.Children.Add(label);
            }
            var end = Label(new TextBlock { Text = "24" }, 10, Dim, FontWeights.Normal);
            end.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(end, 3);
            hours.Children.Add(end);
            stack.Children.Add(hours);

            stack.Children.Add(Label(today, 13.5, Text, FontWeights.Normal));
            stack.Children.Add(Label(tomorrow, 13.5, Dim, FontWeights.Normal));
            tomorrow.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(Label(footer, 11, Dim, FontWeights.Normal));
            footer.Margin = new Thickness(0, 10, 0, 0);
            footer.Opacity = 0.85;

            foreach (var element in animated) element.RenderTransform = new TranslateTransform();

            var accentBar = new Border
            {
                Width = 5, CornerRadius = new CornerRadius(2.5), Background = accent,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(9, 14, 0, 14),
            };
            var root = new Grid { Width = BaseWidth };
            root.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(222, 22, 18, 34)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(10),
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 },
            });
            var content = new Grid { Margin = new Thickness(10) };
            content.Children.Add(accentBar);
            content.Children.Add(stack);
            root.Children.Add(content);
            return root;
        }

        // Drawn by hand because WPF renders emoji in one colour
        static FrameworkElement BuildSmiley()
        {
            var dark = new SolidColorBrush(Color.FromRgb(40, 30, 45));
            var face = new Canvas { Width = 32, Height = 32 };
            face.Children.Add(new Ellipse { Width = 32, Height = 32, Fill = new SolidColorBrush(Color.FromRgb(255, 205, 66)) });
            face.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M1.5 10 H30.5 V12 L28 12.5 C28 17 26.5 19 23 19 C19.5 19 18 16.5 17.5 13 H14.5 C14 16.5 12.5 19 9 19 C5.5 19 4 17 4 12.5 L1.5 12 Z"),
                Fill = dark,
            });
            face.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M9 22.5 C12 27.5 20 27.5 24 21.5"),
                Stroke = dark, StrokeThickness = 2.2,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
            return new Viewbox
            {
                Width = 28, Height = 28, Child = face, Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 2, 0, 0),
            };
        }

        static TextBlock Label(TextBlock block, double size, Color color, FontWeight weight)
        {
            block.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            block.FontSize = size;
            block.FontWeight = weight;
            block.Foreground = new SolidColorBrush(color);
            block.TextTrimming = TextTrimming.CharacterEllipsis;
            return block;
        }

        ContextMenu BuildMenu()
        {
            var menu = new ContextMenu();
            var refresh = new MenuItem { Header = "Оновити" };
            refresh.Click += (s, e) => Fetch(true);
            var reset = new MenuItem { Header = "Звичайний розмір" };
            reset.Click += (s, e) => { Width = BaseWidth; Height = BaseWidth * ratio; SavePlacement(); };
            var exit = new MenuItem { Header = "Закрити віджет" };
            exit.Click += (s, e) => Close();
            menu.Items.Add(refresh);
            menu.Items.Add(reset);
            menu.Items.Add(new Separator());
            menu.Items.Add(exit);
            return menu;
        }

        // ---- data ----

        async void Fetch(bool manual)
        {
            if (refreshing) return;
            refreshing = true;
            updatedAt = null;
            var hidden = manual ? AnimateOut() : null;
            Render(false);

            var fresh = await Download();
            online = fresh != null;
            // A new schedule from a background check is shown with the same animation
            var changed = online && schedule != null && fresh.Published != schedule.Published;
            if (changed && hidden == null) hidden = AnimateOut();
            if (hidden != null) await hidden;

            if (online)
            {
                schedule = fresh;
                lastSuccess = DateTime.Now;
            }
            else lastSuccess = DateTime.Now - FetchEvery + TimeSpan.FromMinutes(1); // retry in a minute
            refreshing = false;
            var animate = hidden != null;
            if (animate) updatedAt = DateTime.Now;
            Render(animate);
            if (animate) AnimateIn();
        }

        static async Task<Schedule> Download()
        {
            try
            {
                using (var client = new WebClient())
                {
                    client.Encoding = System.Text.Encoding.UTF8;
                    client.Headers[HttpRequestHeader.CacheControl] = "no-cache";
                    // raw.githubusercontent.com caches for ~5 minutes; a unique query skips that cache
                    return Schedule.Parse(await client.DownloadStringTaskAsync(DataUrl + "?t=" + DateTime.UtcNow.Ticks));
                }
            }
            catch (WebException) { return null; }
            catch (FormatException) { return null; }
        }

        // ---- drawing ----

        void Render(bool redrawBar)
        {
            var now = DateTime.Now;
            var status = Status.At(schedule, now, online);
            title.Text = status.Title;
            next.Text = status.Next;
            smiley.Visibility = status.Chill ? Visibility.Visible : Visibility.Collapsed;
            var todays = schedule == null ? null : schedule.For(now);
            today.Text = "Сьогодні:  " + (todays == null ? "—" : Status.Intervals(todays));
            tomorrow.Text = "Завтра:  " + Status.Intervals(schedule == null ? null : schedule.For(now.AddDays(1)));
            footer.Text = FooterText(now);

            if (status.Power != shownPower)
            {
                shownPower = status.Power;
                var color = status.Power == Power.On ? Green : status.Power == Power.Off ? Red : Gray;
                accent.BeginAnimation(SolidColorBrush.ColorProperty, Tween(color, 700));
            }
            DrawBar(redrawBar);
        }

        string FooterText(DateTime now)
        {
            if (refreshing) return "оновлюю…";
            if (updatedAt.HasValue && now - updatedAt.Value < TimeSpan.FromSeconds(5))
                return online ? "✓ оновлено о " + updatedAt.Value.ToString("HH:mm:ss") : "⚠ не вдалося оновити: немає зв'язку";
            if (!online && schedule != null) return "⚠ немає зв'язку, показую графік від " + PublishedText();
            if (schedule != null && schedule.Published.HasValue) return "графік обленерго від " + PublishedText() + "  ·  подвійний клік: оновити";
            return "подвійний клік: оновити";
        }

        string PublishedText()
        {
            return schedule.Published.HasValue ? schedule.Published.Value.ToString("dd.MM HH:mm") : "?";
        }

        int barSignature = -1;

        void DrawBar(bool animate)
        {
            var width = barHost.ActualWidth;
            if (width <= 0) return;
            var now = DateTime.Now;
            var intervals = schedule == null ? null : schedule.For(now);

            var signature = intervals == null ? 0 : intervals.Aggregate(17, (acc, i) => acc * 31 + i[0] * 7 + i[1]);
            if (signature != barSignature || animate)
            {
                barSignature = signature;
                bar.Children.Clear();
                if (intervals != null)
                {
                    var index = 0;
                    foreach (var i in intervals)
                    {
                        var segment = new Border
                        {
                            Width = Math.Max(2, (i[1] - i[0]) / 1440.0 * width),
                            Height = 8,
                            CornerRadius = new CornerRadius(4),
                            Background = new SolidColorBrush(Red),
                            RenderTransformOrigin = new Point(0, 0.5),
                        };
                        Canvas.SetLeft(segment, i[0] / 1440.0 * width);
                        bar.Children.Add(segment);
                        if (animate)
                        {
                            var scale = new ScaleTransform(0, 1);
                            segment.RenderTransform = scale;
                            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Tween(0, 1, 560, EaseOut(), 220 + index * 70));
                        }
                        index++;
                    }
                }
            }

            nowMarker.Visibility = intervals == null ? Visibility.Hidden : Visibility.Visible;
            Canvas.SetLeft(nowMarker, now.TimeOfDay.TotalMinutes / 1440.0 * width - 1.5);
        }

        // ---- refresh animation ----

        Task AnimateOut()
        {
            foreach (var element in animated)
            {
                element.BeginAnimation(OpacityProperty, Tween(null, 0, 200, EaseIn()));
                Shift(element).BeginAnimation(TranslateTransform.YProperty, Tween(null, -7, 200, EaseIn()));
                Blur(element, 0, 4, 200, 0, EaseIn());
            }
            footer.BeginAnimation(OpacityProperty, Tween(null, 0.5, 200, EaseIn()));
            // Short enough to feel instant, long enough to be seen even on a fast network
            return Task.Delay(260);
        }

        void AnimateIn()
        {
            for (var index = 0; index < animated.Length; index++)
            {
                var element = animated[index];
                var delay = index * 65;
                element.BeginAnimation(OpacityProperty, Tween(0, 1, 620, EaseOut(), delay));
                Shift(element).BeginAnimation(TranslateTransform.YProperty, Tween(16, 0, 620, EaseOut(), delay));
                Blur(element, 6, 0, 620, delay, EaseOut());
            }
            footer.BeginAnimation(OpacityProperty, Tween(0, 0.85, 500, EaseOut(), 300));
        }

        static TranslateTransform Shift(FrameworkElement element) { return (TranslateTransform)element.RenderTransform; }

        static void Blur(FrameworkElement element, double from, double to, int ms, int delayMs, IEasingFunction ease)
        {
            var blur = new BlurEffect { Radius = from, KernelType = KernelType.Gaussian };
            element.Effect = blur;
            var animation = Tween(from, to, ms, ease, delayMs);
            // Even a zero-radius blur softens text, so drop the effect when it ends
            if (to == 0) animation.Completed += (s, e) => { if (element.Effect == blur) element.Effect = null; };
            blur.BeginAnimation(BlurEffect.RadiusProperty, animation);
        }

        // WPF animates at 60 fps unless told otherwise; ask for more and let the monitor's refresh rate cap it
        const int FrameRate = 240;

        static DoubleAnimation Tween(double? from, double to, int ms, IEasingFunction ease, int delayMs = 0)
        {
            var animation = new DoubleAnimation { From = from, To = to, Duration = Ms(ms), EasingFunction = ease, BeginTime = TimeSpan.FromMilliseconds(delayMs) };
            Timeline.SetDesiredFrameRate(animation, FrameRate);
            return animation;
        }

        static ColorAnimation Tween(Color to, int ms)
        {
            var animation = new ColorAnimation { To = to, Duration = Ms(ms), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
            Timeline.SetDesiredFrameRate(animation, FrameRate);
            return animation;
        }

        static IEasingFunction EaseIn() { return new CubicEase { EasingMode = EasingMode.EaseIn }; }
        static IEasingFunction EaseOut() { return new QuinticEase { EasingMode = EasingMode.EaseOut }; }

        static Duration Ms(int ms) { return new Duration(TimeSpan.FromMilliseconds(ms)); }

        // ---- window behaviour ----

        void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { Fetch(true); return; }
            // A very short click can end before DragMove starts, and DragMove then throws
            if (e.LeftButton != MouseButtonState.Pressed) return;
            try { DragMove(); }
            catch (InvalidOperationException) { return; }
            SavePlacement();
            SendToBack();
        }

        // Ctrl + wheel scales the widget as well
        void OnMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            var factor = e.Delta > 0 ? 1.08 : 1 / 1.08;
            var width = Math.Max(MinWidth, Math.Min(BaseWidth * 3, Width * factor));
            Width = width;
            Height = width * ratio;
            SavePlacement();
        }

        void RestorePlacement()
        {
            var area = SystemParameters.WorkArea;
            Width = BaseWidth;
            Height = BaseWidth * ratio;
            Left = area.Right - Width - 30;
            Top = area.Top + 30;
            try
            {
                var values = File.ReadAllText(settingsPath).Split(' ').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                Left = values[0];
                Top = values[1];
                Width = Math.Max(MinWidth, values[2]);
                Height = Width * ratio;
            }
            catch (Exception) { } // first start or a damaged file: keep the defaults

            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (!screen.IntersectsWith(new Rect(Left, Top, Width, Height)))
            {
                Left = area.Right - Width - 30;
                Top = area.Top + 30;
            }
        }

        void SavePlacement()
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(settingsPath));
                File.WriteAllText(settingsPath, string.Join(" ", new[] { Left, Top, Width }.Select(v => v.ToString("0", CultureInfo.InvariantCulture))));
            }
            catch (IOException) { }
        }

        // ---- Win32: live on the desktop, keep the aspect ratio while resizing ----

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
        const int WM_SIZING = 0x0214, WM_EXITSIZEMOVE = 0x0232;
        const int WMSZ_LEFT = 1, WMSZ_RIGHT = 2, WMSZ_TOP = 3, WMSZ_BOTTOM = 6;
        static readonly IntPtr HWND_BOTTOM = new IntPtr(1);

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr FindWindow(string className, string windowName);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        double DevicePixels()
        {
            var source = PresentationSource.FromVisual(this);
            return source == null ? 1 : source.CompositionTarget.TransformToDevice.M11;
        }

        IntPtr Handle { get { return new WindowInteropHelper(this).Handle; } }

        void AttachToDesktop()
        {
            var hwnd = Handle;
            // Tool window: not in Alt+Tab
            SetWindowLong(hwnd, GWL_EXSTYLE, (GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);
            // Owned by the desktop: stays under other windows and survives Win+D
            new WindowInteropHelper(this).Owner = FindWindow("Progman", null);
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            SendToBack();
        }

        void SendToBack()
        {
            const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
            SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_SIZING)
            {
                var rect = (RECT)Marshal.PtrToStructure(lParam, typeof(RECT));
                var edge = wParam.ToInt32();
                int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
                bool vertical = edge == WMSZ_TOP || edge == WMSZ_BOTTOM;
                var minimum = (int)(MinWidth * DevicePixels());
                if (vertical) width = Math.Max(minimum, (int)Math.Round(height / ratio));
                else width = Math.Max(minimum, width);
                height = (int)Math.Round(width * ratio);
                if (edge == WMSZ_LEFT || edge == WMSZ_LEFT + WMSZ_TOP || edge == WMSZ_LEFT + WMSZ_BOTTOM) rect.Left = rect.Right - width;
                else rect.Right = rect.Left + width;
                if (edge == WMSZ_TOP || edge == WMSZ_TOP + WMSZ_LEFT || edge == WMSZ_TOP + WMSZ_RIGHT) rect.Top = rect.Bottom - height;
                else rect.Bottom = rect.Top + height;
                Marshal.StructureToPtr(rect, lParam, false);
                handled = true;
                return new IntPtr(1);
            }
            if (msg == WM_EXITSIZEMOVE)
            {
                SavePlacement();
                SendToBack();
                DrawBar(false);
            }
            return IntPtr.Zero;
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (new Mutex(true, "PowerOutageWidget.Queue31", out first))
            {
                if (!first) return;
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                new Application { ShutdownMode = ShutdownMode.OnMainWindowClose }.Run(new WidgetWindow());
            }
        }
    }
}
