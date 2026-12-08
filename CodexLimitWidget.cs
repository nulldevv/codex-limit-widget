using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
        MainForm.Activate();
        base.OnStartupNextInstance(args);
    }
}

internal sealed class LimitWidget : Form
{
    private static readonly Color Surface = Color.FromArgb(24, 25, 33);
    private static readonly Color Ink = Color.FromArgb(247, 246, 252);
    private static readonly Color Quiet = Color.FromArgb(178, 178, 198);
    private static readonly Color Edge = Color.FromArgb(59, 60, 74);
    private static readonly Color Accent = Color.FromArgb(176, 160, 255);
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly string StateFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CodexLimitWidget", "window.txt");

    private readonly Button pin;
    private readonly LimitColumn shortWindow;
    private readonly LimitColumn longWindow;
    private readonly Label status;
    private readonly Timer refreshTimer = new Timer { Interval = 120000 };
    private DateTime? lastUpdate;
    private bool refreshing;
    private string codexPath;

    public LimitWidget()
    {
        Text = "Лимиты Codex";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(354, 144);
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Surface;
        ForeColor = Ink;
        Font = new Font("Segoe UI", 9f);
        DoubleBuffered = true;

        var brand = MakeLabel(">_", 13, 9, 29, 29, 11f, Accent, FontStyle.Bold);
        var title = MakeLabel("Лимиты Codex", 43, 9, 136, 29, 11f, Ink, FontStyle.Bold);
        brand.MouseDown += DragWindow;
        title.MouseDown += DragWindow;
        MouseDown += DragWindow;
        Controls.AddRange(new Control[] { brand, title });

        pin = MakeButton("Закрепить", 208, 9, 97);
        pin.Click += delegate { TopMost = !TopMost; UpdatePin(); SavePosition(); };
        var close = MakeButton("×", 313, 9, 28);
        close.AccessibleName = "Закрыть баннер";
        close.Click += delegate { Close(); };
        Controls.AddRange(new Control[] { pin, close });

        shortWindow = new LimitColumn(this, 14, "5 часов");
        longWindow = new LimitColumn(this, 187, "7 дней");
        status = MakeLabel("Получаю данные Codex…", 14, 112, 326, 25, 8.5f, Quiet);
        Controls.Add(status);

        refreshTimer.Tick += async delegate { await RefreshLimits(); };
        Shown += async delegate { refreshTimer.Start(); await RefreshLimits(); };
        FormClosing += delegate { refreshTimer.Dispose(); SavePosition(); };
        RestorePosition();
        UpdatePin();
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
        using (var pen = new Pen(Edge))
        {
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            e.Graphics.DrawLine(pen, status.Left, status.Top, status.Right, status.Top);
        }
    }

    private void UpdatePin()
    {
        pin.Text = TopMost ? "Открепить" : "Закрепить";
        pin.AccessibleName = TopMost ? "Открепить от верхнего слоя" : "Закрепить поверх окон";
        pin.ForeColor = TopMost ? Accent : Ink;
        pin.FlatAppearance.BorderColor = TopMost ? Accent : Edge;
    }

    private static Button MakeButton(string text, int x, int y, int width)
    {
        var button = new Button {
            Text = text, Location = new Point(x, y), Size = new Size(width, 28),
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(33, 34, 45), ForeColor = Ink,
            UseVisualStyleBackColor = false, Cursor = Cursors.Hand,
            Font = new Font("Segoe UI", text == "×" ? 11f : 8.5f)
        };
        button.FlatAppearance.BorderColor = Edge;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(46, 45, 62);
        return button;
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
                Location = position.Location;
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

    private async Task RefreshLimits()
    {
        if (refreshing)
            return;
        refreshing = true;
        try
        {
            var limits = await Task.Run(async delegate {
                if (codexPath == null || !File.Exists(codexPath))
                    codexPath = await CodexUsage.FindCodex();
                return await CodexUsage.Read(codexPath);
            });
            if (IsDisposed)
                return;
            shortWindow.Show(limits.Primary);
            longWindow.Show(limits.Secondary);
            if (limits.Primary == null && limits.Secondary == null)
            {
                lastUpdate = null;
                status.Text = "Лимиты Codex сейчас недоступны";
                return;
            }
            lastUpdate = DateTime.Now;
            status.Text = "Остаток лимита · обновлено в " + lastUpdate.Value.ToString("HH:mm", Russian);
        }
        catch (Exception)
        {
            if (!IsDisposed)
                status.Text = lastUpdate.HasValue
                    ? "Нет связи · данные на " + lastUpdate.Value.ToString("d MMM, HH:mm", Russian)
                    : "Не удалось получить лимиты Codex";
        }
        finally
        {
            refreshing = false;
        }
    }

    private sealed class LimitColumn
    {
        private readonly Label title;
        private readonly Label percentage;
        private readonly Label reset;
        private readonly Panel track;
        private readonly Panel fill;
        private readonly string defaultTitle;

        public LimitColumn(Control parent, int left, string defaultTitle)
        {
            this.defaultTitle = defaultTitle;
            title = MakeLabel(defaultTitle, left, 45, 97, 23, 9f, Ink);
            percentage = MakeLabel("—", left + 97, 45, 56, 23, 11f, Ink, FontStyle.Bold);
            percentage.TextAlign = ContentAlignment.MiddleRight;
            track = new Panel { Location = new Point(left + 2, 72), Size = new Size(150, 5), BackColor = Edge };
            fill = new Panel { Dock = DockStyle.Left, Width = 0, BackColor = Accent };
            track.Controls.Add(fill);
            reset = MakeLabel("—", left, 83, 155, 22, 8.5f, Quiet);
            parent.Controls.AddRange(new Control[] { title, percentage, track, reset });
        }

        public void Show(UsageWindow window)
        {
            title.Text = window == null ? defaultTitle : window.Duration;
            percentage.Text = window == null ? "—" : window.Remaining.ToString(Russian) + "%";
            percentage.AccessibleName = title.Text + ": остаток " + percentage.Text;
            fill.Width = window == null ? 0 : (int)Math.Round(track.Width * window.Remaining / 100.0);
            reset.Text = window == null || !window.ResetsAt.HasValue ? "—" :
                "Сброс " + window.ResetsAt.Value.ToString("d MMM, HH:mm", Russian);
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
    private const string Initialize = "{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"codex_desktop_limit\",\"title\":\"Codex Desktop Limit\",\"version\":\"1.0.0\"}}}";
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
