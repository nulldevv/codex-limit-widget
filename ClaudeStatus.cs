using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class ClaudeStatus
{
    private static readonly string Snapshot = Path.Combine(WidgetSettings.DirectoryPath, "claude-limits.json");
    private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static UsageWindow Window(object limits, string name, string duration)
    {
        var window = Providers.Get(limits, name);
        var used = Providers.Get(window, "used_percentage");
        if (used == null) return null;
        double percentage = Convert.ToDouble(used, CultureInfo.InvariantCulture);
        if (percentage < 0 || percentage > 100) return null;
        var rawReset = Providers.Get(window, "resets_at");
        DateTime? reset = rawReset == null ? (DateTime?)null : Epoch.AddSeconds(Convert.ToInt64(rawReset)).ToLocalTime();
        if (reset.HasValue && reset.Value <= DateTime.Now) return null;
        return new UsageWindow { Duration = duration, Remaining = (int)Math.Round(100 - percentage), ResetsAt = reset };
    }

    public static void Capture()
    {
        var root = Providers.Json(Console.In.ReadToEnd());
        var limits = Providers.Get(root, "rate_limits");
        var clean = new Dictionary<string, object>();
        foreach (var name in new [] { "five_hour", "seven_day" })
        {
            var window = Providers.Get(limits, name);
            if (Providers.Get(window, "used_percentage") != null)
                clean[name] = new { used_percentage = Convert.ToDouble(Providers.Get(window, "used_percentage")),
                    resets_at = Providers.Get(window, "resets_at") == null ? (long?)null : Convert.ToInt64(Providers.Get(window, "resets_at")) };
        }
        using (var writer = new Mutex(false, @"Local\CodexLimitWidgetClaudeSnapshot"))
        {
            try { if (!writer.WaitOne(2000)) return; } catch (AbandonedMutexException) { }
            try
            {
                Directory.CreateDirectory(WidgetSettings.DirectoryPath);
                WidgetSettings.WriteAtomic(Snapshot, new JavaScriptSerializer().Serialize(clean));
            }
            finally { writer.ReleaseMutex(); }
        }
        var primary = Window(clean.Count == 0 ? null : limits, "five_hour", "5 часов");
        Console.WriteLine(primary == null ? "Claude" : "Claude | 5h: " + primary.Remaining + "%");
    }

    public static Reading Read()
    {
        if (!File.Exists(Snapshot)) throw new ProviderException("Подключите Claude Code в настройках");
        var stamp = File.GetLastWriteTime(Snapshot);
        var data = Providers.Json(File.ReadAllText(Snapshot));
        var limits = new Limits { Primary = Window(data, "five_hour", "5 часов"),
            Secondary = Window(data, "seven_day", "7 дней") };
        if (limits.Primary == null && limits.Secondary == null)
            throw new ProviderException("Ожидание новых лимитов от Claude Code");
        return new Reading { Limits = limits, Time = stamp };
    }

    public static void Connect()
    {
        var directory = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrEmpty(directory))
            directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "settings.json");
        var original = File.Exists(path) ? File.ReadAllText(path) : "{}";
        var settings = Providers.Json(original);
        if (settings == null) throw new InvalidDataException("Проверьте файл настроек Claude Code.");
        // EncodedCommand keeps paths containing spaces or shell punctuation valid in both supported shells.
        var script = "$OutputEncoding = New-Object System.Text.UTF8Encoding($false); [Console]::In.ReadToEnd() | & '" +
            Application.ExecutablePath.Replace("'", "''") + "' --claude-statusline";
        var command = "powershell.exe -NoProfile -NonInteractive -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var existing = Providers.Get(settings, "statusLine");
        if (existing != null)
        {
            if (Equals(Providers.Get(existing, "command"), command)) return;
            throw new ProviderException("У Claude уже есть строка состояния. Способ совместного подключения описан в README.");
        }
        var property = new JavaScriptSerializer().Serialize(new { statusLine = new { type = "command", command = command } });
        var at = original.IndexOf('{') + 1;
        var updated = original.Insert(at, Environment.NewLine + "  " + property.Substring(1, property.Length - 2)
            + (settings.Count == 0 ? Environment.NewLine : ","));
        Providers.Json(updated);
        if (File.Exists(path) && File.ReadAllText(path) != original)
            throw new IOException("Настройки Claude изменились. Попробуйте снова.");
        WidgetSettings.WriteAtomic(path, updated);
    }
}
