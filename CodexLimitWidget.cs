using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.VisualBasic.ApplicationServices;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (Array.IndexOf(args, "--claude-statusline") >= 0)
        {
            try { ClaudeStatus.Capture(); } catch { Environment.ExitCode = 1; }
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        new WidgetApplication().Run(args);
    }
}

internal sealed class WidgetApplication : WindowsFormsApplicationBase
{
    public WidgetApplication()
    {
        IsSingleInstance = true;
    }

    protected override void OnCreateMainForm()
    {
        MainForm = new LimitWidget();
    }

    protected override void OnStartupNextInstance(StartupNextInstanceEventArgs args)
    {
        MainForm.Show();
        MainForm.Activate();
        base.OnStartupNextInstance(args);
    }
}

internal sealed class LimitWidget : Form
{
    private static readonly Color Surface = Color.FromArgb(22, 26, 31);
    private static readonly Color Ink = Color.FromArgb(246, 247, 247);
    private static readonly Color Quiet = Color.FromArgb(178, 187, 195);
    private static readonly Color Edge = Color.FromArgb(55, 62, 69);
    private static readonly Color Mint = Color.FromArgb(177, 241, 215);
    private static readonly Color Lilac = Color.FromArgb(196, 186, 250);
    private static readonly Color Warning = Color.FromArgb(239, 185, 119);
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly string StateFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CodexLimitWidget", "window.txt");

    private readonly HeaderButton pin;
    private readonly ToolTip hints = new ToolTip { ShowAlways = true };
    private readonly LimitColumn shortWindow;
    private readonly LimitColumn longWindow;
    private readonly Label status;
    private Color statusColor = Quiet;
    private readonly Timer refreshTimer = new Timer { Interval = 2500 };
    private readonly NotifyIcon tray;
    private readonly Label title, caption;
    private readonly Panel extra = new Panel();
    private WidgetSettings settings;
    private readonly Dictionary<Service, PollState> states = new Dictionary<Service, PollState>();
    private sealed class PollState
    {
        public DateTime Next;
        public bool Busy;
        public Reading Data;
        public string Error;
        public int Failures;
    }
    private string codexPath;

    public LimitWidget()
    {
        Text = "Лимиты Codex";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(354, 184);
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Surface;
        ForeColor = Ink;
        Font = new Font("Segoe UI", 9f);
        DoubleBuffered = true;

        var brand = new PictureBox {
            Bounds = new Rectangle(16, 11, 26, 26), SizeMode = PictureBoxSizeMode.Zoom,
            Image = Icon.ToBitmap(), AccessibleRole = AccessibleRole.Graphic, AccessibleName = "Codex"
        };
        title = MakeLabel("Codex", 49, 10, 127, 27, 12f, Ink, FontStyle.Bold);
        caption = MakeLabel("", 127, 11, 110, 26, 9.25f, Quiet);
        foreach (var control in new Control[] { brand, title, caption })
            control.MouseDown += DragWindow;
        MouseDown += DragWindow;
        Controls.AddRange(new Control[] { brand, title, caption });

        pin = new HeaderButton(true, 273);
        pin.Click += delegate { TopMost = !TopMost; UpdatePin(); SavePosition(); };
        var close = new HeaderButton(false, 308);
        close.AccessibleName = "Свернуть в трей";
        hints.SetToolTip(close, close.AccessibleName);
        close.Click += delegate { Hide(); };
        var gear = new Button { Text = "⚙", AccessibleName = "Настройки подключений",
            Bounds = new Rectangle(238,8,31,31), FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI Symbol", 12f), ForeColor = Quiet, Cursor = Cursors.Hand };
        gear.FlatAppearance.BorderSize = 0;
        gear.FlatAppearance.MouseOverBackColor = Edge;
        gear.Click += delegate { EditSettings(); };
        hints.SetToolTip(gear, "Настройки");
        Controls.AddRange(new Control[] { pin, close, gear });

        shortWindow = new LimitColumn(this, 16, "5 часов", Mint);
        longWindow = new LimitColumn(this, 193, "7 дней", Lilac);
        status = MakeLabel("Получаю данные Codex…", 29, 156, 310, 24, 8.5f, Quiet);
        Controls.Add(status);
        extra.Bounds = new Rectangle(14, 50, 326, 99);
        extra.AutoScroll = true;
        extra.BackColor = Surface;
        Controls.Add(extra);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Открыть виджет", null, delegate { Show(); Activate(); });
        menu.Items.Add("Настройки…", null, delegate { Show(); Activate(); EditSettings(); });
        menu.Items.Add("Выход", null, delegate { Close(); });
        tray = new NotifyIcon { Icon = Icon, Text = "Лимиты AI", Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += delegate { Show(); Activate(); };
        try { settings = WidgetSettings.Load(); }
        catch (Exception) { settings = new WidgetSettings(); }
        refreshTimer.Tick += delegate { Poll(); };
        Shown += delegate {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--tray") >= 0) Hide();
            refreshTimer.Start();
            Poll();
        };
        FormClosing += delegate { refreshTimer.Dispose(); tray.Dispose(); menu.Dispose(); hints.Dispose(); SavePosition(); };
        RestorePosition();
        UpdatePin();
        ResetProviders();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return parameters;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        // Work in design units so the dividers align with scaled controls.
        g.ScaleTransform(ClientSize.Width / 354f, ClientSize.Height / 184f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Edge))
        using (var outline = RoundedBox(new RectangleF(.5f, .5f, 353, 183), 13))
        using (var dot = new SolidBrush(statusColor))
        {
            g.DrawPath(pen, outline);
            g.DrawLine(pen, 16, 47, 338, 47);
            if (settings == null || settings.Active == Service.Codex || settings.Active == Service.Claude)
                g.DrawLine(pen, 177, 60, 177, 140);
            g.DrawLine(pen, 16, 152, 338, 152);
            g.FillEllipse(dot, 17, 165, 6, 6);
        }
    }

    protected override void OnSizeChanged(EventArgs args)
    {
        base.OnSizeChanged(args);
        if (ClientSize.Width < 32 || ClientSize.Height < 32)
            return;
        using (var path = RoundedBox(ClientRectangle, 13 * ClientSize.Width / 354f))
            Region = new Region(path);
    }

    private static GraphicsPath RoundedBox(RectangleF bounds, float radius)
    {
        float d = 2 * radius;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void UpdatePin()
    {
        pin.Selected = TopMost;
        pin.AccessibleName = TopMost ? "Открепить виджет" : "Закрепить поверх окон";
        hints.SetToolTip(pin, pin.AccessibleName);
        pin.Invalidate();
    }

    private sealed class HeaderButton : Button
    {
        private readonly bool isPin;
        public bool Selected;

        public HeaderButton(bool isPin, int x)
        {
            this.isPin = isPin;
            Bounds = new Rectangle(x, 8, 31, 31);
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Surface);
            g.ScaleTransform(Width / 31f, Height / 31f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool hovered = ClientRectangle.Contains(PointToClient(MousePosition));
            var background = Selected ? Color.FromArgb(42, 66, 58) : hovered ? Edge : Surface;
            using (var path = RoundedBox(new RectangleF(1, 1, 29, 29), 8))
            using (var brush = new SolidBrush(background))
            using (var pen = new Pen(Selected ? Mint : Quiet, 1.6f))
            {
                g.FillPath(brush, path);
                if (Focused && ShowFocusCues)
                    g.DrawPath(pen, path);
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (isPin)
                {
                    g.TranslateTransform(15.5f, 15.5f);
                    g.RotateTransform(35);
                    g.DrawPolygon(pen, new Point[] { new Point(-4,-6), new Point(4,-6),
                        new Point(3,0), new Point(5,3), new Point(-5,3), new Point(-3,0) });
                    g.DrawLine(pen, 0, 3, 0, 8);
                }
                else
                {
                    g.DrawLine(pen, 11, 11, 20, 20);
                    g.DrawLine(pen, 20, 11, 11, 20);
                }
            }
        }
    }

    private static Label MakeLabel(string text, int x, int y, int width, int height,
        float fontSize, Color color, FontStyle style = FontStyle.Regular)
    {
        return new Label {
            Text = text, Location = new Point(x, y), Size = new Size(width, height),
            TextAlign = ContentAlignment.MiddleLeft, ForeColor = color,
            Font = new Font("Segoe UI", fontSize, style), UseMnemonic = false
        };
    }

    private void RestorePosition()
    {
        var workArea = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(workArea.Right - Width - 18, workArea.Top + 18);
        try
        {
            var values = File.ReadAllText(StateFile).Split(',');
            int x, y;
            if (values.Length != 3 || !int.TryParse(values[0], out x) || !int.TryParse(values[1], out y))
                return;
            TopMost = values[2] == "1";
            var position = new Rectangle(x, y, Width, Height);
            foreach (var screen in Screen.AllScreens)
            {
                var visible = Rectangle.Intersect(position, screen.WorkingArea);
                if (visible.Width < 120 || visible.Height < 60)
                    continue;
                var area = screen.WorkingArea;
                Location = new Point(Math.Max(area.Left, Math.Min(x, area.Right - Width)),
                    Math.Max(area.Top, Math.Min(y, area.Bottom - Height)));
                break;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void SavePosition()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile));
            File.WriteAllText(StateFile, string.Format(CultureInfo.InvariantCulture,
                "{0},{1},{2}", Left, Top, TopMost ? 1 : 0));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void DragWindow(object sender, MouseEventArgs args)
    {
        if (args.Button != MouseButtons.Left)
            return;
        ReleaseCapture();
        SendMessage(Handle, 0x00A1, new IntPtr(2), IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
        SavePosition();
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private void EditSettings()
    {
        using (var dialog = new ConnectionDialog(settings))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            settings = dialog.Result;
        }
        ResetProviders();
        Poll();
    }

    private void ResetProviders()
    {
        foreach (Service provider in Enum.GetValues(typeof(Service))) states[provider] = new PollState();
        title.Text = settings.Active.ToString();
        int factor = ClientSize.Width;
        int titleWidth = (settings.Active == Service.Antigravity ? 105 : settings.Active == Service.DeepSeek ? 94 : 74) * factor / 354;
        title.Width = titleWidth;
        caption.Left = title.Right;
        caption.Width = Math.Max(1, 236 * factor / 354 - caption.Left);
        caption.Text = settings.Active == Service.DeepSeek ? "Баланс API" :
            settings.Active == Service.Antigravity ? "Квоты" : "Остаток лимитов";
        RenderReading();
    }

    private void Poll()
    {
        foreach (Service service in Enum.GetValues(typeof(Service)))
        {
            var state = states[service];
            if (!state.Busy && DateTime.UtcNow >= state.Next) RefreshProvider(service, state);
        }
    }

    private async void RefreshProvider(Service service, PollState state)
    {
        state.Busy = true;
        var config = settings;
        var delay = TimeSpan.FromSeconds(service == Service.Claude ? 5 : 30);
        try
        {
            var reading = await Task.Run(async delegate {
                switch (service)
                {
                    case Service.DeepSeek: return await Providers.DeepSeek(config);
                    case Service.Antigravity: return await Providers.Antigravity(config.AgyPath);
                    case Service.Claude: return ClaudeStatus.Read();
                    default:
                        if (codexPath == null || !File.Exists(codexPath)) codexPath = await CodexUsage.FindCodex();
                        var limits = await CodexUsage.Read(codexPath);
                        if (limits.Primary == null && limits.Secondary == null)
                            throw new ProviderException("Codex не передал лимиты");
                        return new Reading { Limits = limits };
                }
            });
            state.Data = reading;
            state.Error = null;
            state.Failures = 0;
        }
        catch (Exception ex)
        {
            var known = ex as ProviderException;
            state.Error = known == null ? "Не удалось обновить " + service : known.Message;
            if (service != Service.Claude)
            {
                state.Failures = Math.Min(state.Failures + 1, 4);
                delay = TimeSpan.FromSeconds(30 * (1 << (state.Failures - 1)));
                if (known != null && known.RetryAfter > delay) delay = known.RetryAfter;
            }
            else state.Data = null;
        }
        finally
        {
            state.Busy = false;
            state.Next = DateTime.UtcNow + delay;
            if (!IsDisposed && state == states[service] && service == settings.Active) RenderReading();
        }
    }

    private void RenderReading()
    {
        var active = settings.Active;
        var state = states[active];
        var reading = state.Data;
        bool windows = active == Service.Codex || active == Service.Claude;
        shortWindow.SetVisible(windows);
        longWindow.SetVisible(windows);
        extra.Visible = !windows;
        if (windows)
        {
            var limits = reading == null ? null : reading.Limits;
            shortWindow.Show(limits == null ? null : limits.Primary);
            longWindow.Show(limits == null ? null : limits.Secondary);
        }
        else
        {
            extra.SuspendLayout();
            int scroll = -extra.AutoScrollPosition.Y;
            extra.AutoScrollPosition = Point.Empty;
            while (extra.Controls.Count > 0) extra.Controls[0].Dispose();
            var rows = reading == null ? new List<string> { state.Error ?? "Получаю данные…" } : reading.Rows;
            int y = 4;
            foreach (var row in rows)
            {
                var label = MakeLabel(row, 1, y, extra.ClientSize.Width - 20, 30,
                    active == Service.DeepSeek && reading != null ? 17f : 9.5f, Ink);
                label.AutoSize = true;
                label.MaximumSize = new Size(extra.Width - SystemInformation.VerticalScrollBarWidth - 4, 0);
                extra.Controls.Add(label);
                y += label.GetPreferredSize(label.MaximumSize).Height + 8;
            }
            extra.ResumeLayout(true);
            extra.AutoScrollPosition = new Point(0, scroll);
        }
        var stamp = reading == null ? null : reading.Time.ToString(reading.Time.Date == DateTime.Today ? "HH:mm:ss" : "dd.MM HH:mm", Russian);
        if (state.Error != null)
            SetStatus(stamp == null ? (windows ? state.Error : "Ожидание подключения") : state.Error + " · данные на " + stamp, Warning);
        else if (reading == null) SetStatus("Проверяю подключение…", Quiet);
        else SetStatus(reading.Status ?? "Данные на " + stamp, reading.Status == null ? Mint : Warning);
    }

    private void SetStatus(string text, Color indicator)
    {
        status.Text = text;
        statusColor = indicator;
        Invalidate();
    }

    private sealed class LimitColumn
    {
        private readonly Label title;
        private readonly Label percentage;
        private readonly Label reset;
        private readonly LimitMeter meter;
        private readonly string defaultTitle;

        public LimitColumn(Control parent, int left, string defaultTitle, Color accent)
        {
            this.defaultTitle = defaultTitle;
            title = MakeLabel(defaultTitle, left, 54, 145, 21, 9.5f, Quiet);
            percentage = MakeLabel("—", left - 1, 72, 148, 41, 22f, Ink, FontStyle.Bold);
            meter = new LimitMeter(accent) { Bounds = new Rectangle(left + 2, 116, 143, 6) };
            reset = MakeLabel("—", left, 125, 146, 22, 8.5f, Quiet);
            parent.Controls.AddRange(new Control[] { title, percentage, meter, reset });
        }

        public void Show(UsageWindow window)
        {
            title.Text = window == null ? defaultTitle : window.Duration;
            percentage.Text = window == null ? "—" : window.Remaining.ToString(Russian) + "%";
            percentage.AccessibleName = title.Text + ": остаток " + percentage.Text;
            meter.Remaining = window == null ? 0 : window.Remaining;
            meter.Invalidate();
            reset.Text = window == null || !window.ResetsAt.HasValue ? "—" :
                "Сброс " + window.ResetsAt.Value.ToString("d MMM, HH:mm", Russian);
        }

        public void SetVisible(bool visible)
        {
            title.Visible = percentage.Visible = meter.Visible = reset.Visible = visible;
        }
    }

    private sealed class LimitMeter : Control
    {
        private readonly Color accent;
        public int Remaining;

        public LimitMeter(Color accent)
        {
            this.accent = accent;
            DoubleBuffered = true;
            AccessibleRole = AccessibleRole.Graphic;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const int count = 20;
            float gap = Width / 71.5f;
            float segment = (Width + gap) / count;
            using (var active = new SolidBrush(accent))
            using (var idle = new SolidBrush(Edge))
            {
                for (int i = 0; i < count; i++)
                {
                    var bounds = new RectangleF(i * segment, 0, segment - gap, Height);
                    using (var path = RoundedBox(bounds, Math.Min(Height, bounds.Width) / 3f))
                    {
                        g.FillPath(idle, path);
                        float fraction = Math.Min(1f, Remaining * count / 100f - i);
                        if (fraction <= 0) continue;
                        var state = g.Save();
                        g.SetClip(new RectangleF(bounds.X, 0, bounds.Width * fraction, Height));
                        g.FillPath(active, path);
                        g.Restore(state);
                    }
                }
            }
        }
    }
}

internal sealed class UsageWindow
{
    public string Duration;
    public int Remaining;
    public DateTime? ResetsAt;
}

internal sealed class Limits
{
    public UsageWindow Primary;
    public UsageWindow Secondary;
}

internal static class CodexUsage
{
    private const string Initialize = "{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"codex_desktop_limit\",\"title\":\"Codex Desktop Limit\",\"version\":\"1.1.0\"}}}";
    private const string Initialized = "{\"method\":\"initialized\"}";
    private const string ReadLimits = "{\"id\":2,\"method\":\"account/rateLimits/read\"}";
    private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static async Task<string> FindCodex()
    {
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        const string find = "(Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1).InstallLocation";
        using (var process = Process.Start(StartInfo(powershell, "-NoProfile -NonInteractive -Command \"" + find + "\"")))
        {
            try
            {
                var directory = (await WithTimeout(process.StandardOutput.ReadToEndAsync(), 10000)).Trim();
                var executable = Path.Combine(directory, @"app\resources\codex.exe");
                if (directory.Length > 0 && File.Exists(executable))
                    return executable;
            }
            finally { Stop(process); }
        }
        return "codex.exe";
    }

    public static async Task<Limits> Read(string codexPath)
    {
        using (var process = Process.Start(StartInfo(codexPath, "app-server")))
        {
            try
            {
                var serializer = new JavaScriptSerializer();
                var deadline = DateTime.UtcNow.AddSeconds(15);
                process.StandardInput.AutoFlush = true;
                await process.StandardInput.WriteLineAsync(Initialize);
                await ReadResponse(process, serializer, 1, deadline);
                await process.StandardInput.WriteLineAsync(Initialized);
                await process.StandardInput.WriteLineAsync(ReadLimits);
                var response = await ReadResponse(process, serializer, 2, deadline);
                var buckets = Get(response, "rateLimitsByLimitId") as Dictionary<string, object>;
                var limits = (Get(buckets, "codex") ?? Get(response, "rateLimits")) as Dictionary<string, object>;
                return new Limits {
                    Primary = ParseWindow(Get(limits, "primary") as Dictionary<string, object>),
                    Secondary = ParseWindow(Get(limits, "secondary") as Dictionary<string, object>)
                };
            }
            finally { Stop(process); }
        }
    }

    private static async Task<Dictionary<string, object>> ReadResponse(Process process,
        JavaScriptSerializer serializer, int requestId, DateTime deadline)
    {
        while (true)
        {
            var remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
            if (remaining <= 0)
                throw new TimeoutException();
            var line = await WithTimeout(process.StandardOutput.ReadLineAsync(), remaining);
            if (line == null)
                throw new EndOfStreamException();
            var response = serializer.Deserialize<Dictionary<string, object>>(line);
            if (!Equals(Get(response, "id"), requestId))
                continue;
            var result = Get(response, "result") as Dictionary<string, object>;
            if (result == null)
                throw new InvalidOperationException("Codex did not return a result.");
            return result;
        }
    }

    private static UsageWindow ParseWindow(Dictionary<string, object> data)
    {
        var used = Get(data, "usedPercent");
        if (used == null)
            return null;
        var minutes = Convert.ToInt32(Get(data, "windowDurationMins"), CultureInfo.InvariantCulture);
        var reset = Get(data, "resetsAt");
        return new UsageWindow {
            Duration = minutes == 300 ? "5 часов" : minutes == 10080 ? "7 дней" : minutes > 0 ? minutes + " мин." : "Лимит",
            Remaining = Math.Max(0, Math.Min(100, 100 - Convert.ToInt32(used, CultureInfo.InvariantCulture))),
            ResetsAt = reset == null ? (DateTime?)null : Epoch.AddSeconds(Convert.ToInt64(reset)).ToLocalTime()
        };
    }

    private static object Get(Dictionary<string, object> data, string name)
    {
        object value;
        return data != null && data.TryGetValue(name, out value) ? value : null;
    }

    private static ProcessStartInfo StartInfo(string file, string arguments)
    {
        return new ProcessStartInfo(file, arguments) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardInput = true,
            WorkingDirectory = Path.GetTempPath()
        };
    }

    private static async Task<T> WithTimeout<T>(Task<T> task, int milliseconds)
    {
        using (var cancellation = new System.Threading.CancellationTokenSource())
        {
            if (await Task.WhenAny(task, Task.Delay(milliseconds, cancellation.Token)) != task)
                throw new TimeoutException();
            cancellation.Cancel();
            return await task;
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException) { }
    }
}
