using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal enum Service { Codex, DeepSeek, Antigravity, Claude }

internal sealed class WidgetSettings
{
    public Service Active { get; set; }
    public string ProtectedKey { get; set; }
    public string AgyPath { get; set; }
    public static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexLimitWidget");
    private static readonly string SettingsFile = Path.Combine(DirectoryPath, "connections.json");

    public static WidgetSettings Load()
    {
        if (!File.Exists(SettingsFile)) return new WidgetSettings();
        var settings = new JavaScriptSerializer().Deserialize<WidgetSettings>(File.ReadAllText(SettingsFile));
        if (settings == null) throw new InvalidDataException("Файл настроек пуст.");
        if (!Enum.IsDefined(typeof(Service), settings.Active)) settings.Active = Service.Codex;
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        WriteAtomic(SettingsFile, new JavaScriptSerializer().Serialize(this));
    }

    internal static void WriteAtomic(string path, string content)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public void SetKey(string key)
    {
        ProtectedKey = string.IsNullOrWhiteSpace(key) ? null : Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser));
    }

    public string GetKey()
    {
        if (!string.IsNullOrEmpty(ProtectedKey))
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey),
                null, DataProtectionScope.CurrentUser));
        return Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY", EnvironmentVariableTarget.User)
            ?? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
    }
}

internal sealed class Reading
{
    public Limits Limits;
    public List<string> Rows = new List<string>();
    public DateTime Time = DateTime.Now;
    public string Status;
}

internal sealed class ProviderException : Exception
{
    public TimeSpan RetryAfter;
    public ProviderException(string message) : base(message) { }
}

internal static class Providers
{
    private static readonly HttpClient Http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static Providers()
    {
        // The framework compiler can select legacy TLS defaults even on current Windows.
        if ((int)ServicePointManager.SecurityProtocol != 0 &&
            (ServicePointManager.SecurityProtocol & SecurityProtocolType.Tls12) == 0)
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
    }

    internal static Dictionary<string, object> Json(string text)
    {
        return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
    }

    internal static object Get(object source, string key)
    {
        var dict = source as Dictionary<string, object>;
        object value;
        return dict != null && dict.TryGetValue(key, out value) ? value : null;
    }

    public static async Task<Reading> DeepSeek(WidgetSettings settings)
    {
        var key = settings.GetKey();
        if (string.IsNullOrWhiteSpace(key)) throw new ProviderException("Укажите ключ DeepSeek в настройках");
        using (var request = new HttpRequestMessage(HttpMethod.Get, "https://api.deepseek.com/user/balance"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
            using (var response = await Http.SendAsync(request))
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                    throw new ProviderException("DeepSeek отклонил ключ API");
                if ((int)response.StatusCode == 429)
                {
                    var retry = response.Headers.RetryAfter;
                    throw new ProviderException("DeepSeek просит повторить запрос позже") {
                        RetryAfter = retry == null ? TimeSpan.FromMinutes(2) :
                            retry.Delta ?? (retry.Date.GetValueOrDefault() - DateTimeOffset.UtcNow)
                    };
                }
                response.EnsureSuccessStatusCode();
                return ParseBalance(await response.Content.ReadAsStringAsync());
            }
        }
    }

    internal static Reading ParseBalance(string text)
    {
        var root = Json(text);
        var reading = new Reading();
        foreach (var item in Get(root, "balance_infos") as IList ?? new object[0])
        {
            var currency = Get(item, "currency") as string;
            decimal amount;
            if (!string.IsNullOrEmpty(currency) && decimal.TryParse(Convert.ToString(Get(item, "total_balance"), Inv),
                NumberStyles.Number, Inv, out amount))
                reading.Rows.Add(amount.ToString("0.00######", CultureInfo.GetCultureInfo("ru-RU")) + " " + currency);
        }
        if (reading.Rows.Count == 0) throw new ProviderException("DeepSeek не передал баланс");
        if (Equals(Get(root, "is_available"), false)) reading.Status = "Средств для вызовов API недостаточно";
        return reading;
    }

    public static string FindAgy(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
        var dirs = new List<string> {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "bin") };
        dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (var dir in dirs)
        {
            var clean = dir.Trim().Trim('"');
            if (clean.Length == 0 || !Path.IsPathRooted(clean)) continue;
            var exe = Path.Combine(clean, "agy.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    public static async Task<Reading> Antigravity(string path)
    {
        var exe = FindAgy(path);
        if (exe == null) throw new ProviderException("Выберите agy.exe в настройках");
        var start = new ProcessStartInfo(exe, "usage --json") {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetTempPath()
        };
        using (var proc = Process.Start(start))
        {
            proc.StandardInput.Close();
            var output = proc.StandardOutput.ReadToEndAsync();
            var drain = Task.WhenAll(output, proc.StandardError.ReadToEndAsync());
            if (await Task.WhenAny(drain, Task.Delay(15000)) != drain)
            {
                try { proc.Kill(); } catch (InvalidOperationException) { }
                throw new ProviderException("Antigravity не ответил вовремя");
            }
            await drain;
            if (!proc.WaitForExit(1000) || proc.ExitCode != 0)
                throw new ProviderException("Проверьте вход в agy и версию CLI");
            return ParseAntigravity(await output);
        }
    }

    internal static Reading ParseAntigravity(string text)
    {
        var groups = Get(Get(Get(Json(text), "command"), "data"), "groups") as IList;
        var reading = new Reading();
        foreach (var group in groups ?? new object[0])
        {
            foreach (var bucket in Get(group, "buckets") as IList ?? new object[0])
            {
                double fraction;
                if (!double.TryParse(Convert.ToString(Get(bucket, "remaining_fraction"), Inv),
                    NumberStyles.Float, Inv, out fraction) || fraction < 0 || fraction > 1) continue;
                var window = Convert.ToString(Get(bucket, "window"));
                var duration = window == "5h" ? "5 часов" : window == "weekly" ? "7 дней" : Convert.ToString(Get(bucket, "name"));
                var line = Get(group, "name") + " · " + duration + "   " + (100 * fraction).ToString("0.#", CultureInfo.CurrentCulture) + "%";
                DateTimeOffset reset;
                if (DateTimeOffset.TryParse(Get(bucket, "reset_time") as string, Inv, DateTimeStyles.AssumeUniversal, out reset)
                    && reset.Year > 1970) line += "   ·   " + reset.LocalDateTime.ToString("dd.MM HH:mm");
                reading.Rows.Add(line);
            }
        }
        if (reading.Rows.Count == 0) throw new ProviderException("Antigravity не передал квоты");
        return reading;
    }
}
