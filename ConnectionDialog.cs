using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class ConnectionDialog : Form
{
    private readonly ComboBox service = new ComboBox();
    private readonly TextBox key = new TextBox();
    private readonly TextBox agy = new TextBox();
    private readonly Label field = new Label();
    private readonly Label detail = new Label();
    private readonly CheckBox clear = new CheckBox();
    private readonly CheckBox connect = new CheckBox();
    private readonly CheckBox startup = new CheckBox();
    private readonly Button browse = new Button();
    private readonly WidgetSettings current;
    public WidgetSettings Result;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "CodexLimitWidget";

    public ConnectionDialog(WidgetSettings settings)
    {
        current = settings;
        Text = "Настройки виджета";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(412, 318);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.FromArgb(25, 30, 36);
        ForeColor = Color.WhiteSmoke;
        var label = new Label { Text = "Сервис на баннере", Bounds = new Rectangle(20, 16, 360, 22) };
        service.SetBounds(20, 42, 372, 30);
        service.DropDownStyle = ComboBoxStyle.DropDownList;
        service.Items.AddRange(new object[] { "ChatGPT Codex", "DeepSeek API", "Google Antigravity", "Claude Code" });
        field.SetBounds(20, 83, 372, 22);
        key.SetBounds(20, 109, 372, 30);
        key.UseSystemPasswordChar = true;
        clear.SetBounds(20, 141, 372, 24);
        clear.Text = "Удалить сохранённый ключ";
        clear.CheckedChanged += delegate { key.Enabled = !clear.Checked; };
        agy.SetBounds(20, 109, 283, 30);
        agy.Text = settings.AgyPath ?? "";
        browse.Text = "Обзор…";
        browse.SetBounds(312, 107, 80, 29);
        browse.Click += delegate {
            using (var picker = new OpenFileDialog { Filter = "Antigravity CLI (agy.exe)|agy.exe", CheckFileExists = true })
                if (picker.ShowDialog(this) == DialogResult.OK) agy.Text = picker.FileName;
        };
        connect.Text = "Подключить строку состояния Claude Code";
        connect.SetBounds(20, 106, 372, 30);
        detail.SetBounds(20, 168, 372, 52);
        detail.ForeColor = Color.FromArgb(191, 200, 208);
        startup.SetBounds(20, 226, 372, 25);
        startup.Text = "Запускать в трее при входе в Windows";
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
            startup.Checked = run != null && run.GetValue(RunName) != null;
        var save = new Button { Text = "Сохранить", Bounds = new Rectangle(270, 270, 122, 32) };
        var cancel = new Button { Text = "Отмена", Bounds = new Rectangle(172, 270, 90, 32), DialogResult = DialogResult.Cancel };
        foreach (var b in new[] { browse, cancel, save })
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(79, 89, 98);
        }
        save.BackColor = Color.FromArgb(177, 241, 215);
        save.ForeColor = Color.FromArgb(20, 36, 30);
        save.Click += delegate { Save(); };
        AcceptButton = save;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { label, service, field, key, clear, agy, browse, connect, detail, startup, cancel, save });
        service.SelectedIndexChanged += delegate { Render(); };
        service.SelectedIndex = (int)settings.Active;
    }

    private void Render()
    {
        var selected = (Service)service.SelectedIndex;
        key.Visible = selected == Service.DeepSeek;
        clear.Visible = selected == Service.DeepSeek && !string.IsNullOrEmpty(current.ProtectedKey);
        agy.Visible = browse.Visible = selected == Service.Antigravity;
        connect.Visible = selected == Service.Claude;
        switch (selected)
        {
            case Service.DeepSeek:
                field.Text = string.IsNullOrEmpty(current.ProtectedKey) ? "Ключ API DeepSeek" : "Новый ключ API (оставьте пустым, чтобы сохранить прежний)";
                detail.Text = "Баланс в валюте счёта. Ключ шифруется для вашей учётной записи Windows.";
                break;
            case Service.Antigravity:
                field.Text = "Путь к agy.exe";
                detail.Text = "Можно оставить путь пустым для автопоиска. Нужен Antigravity CLI 1.5.22+ с выполненным входом.";
                break;
            case Service.Claude:
                field.Text = "Лимиты подписки Claude";
                detail.Text = "При подключении виджет добавит statusLine в настройки Claude Code. Лимиты поступят после ответа модели.";
                break;
            default:
                field.Text = "Аккаунт ChatGPT в Codex";
                detail.Text = "Виджет получает остаток лимитов через установленное приложение Codex.";
                break;
        }
    }

    private void Save()
    {
        try
        {
            var updated = new WidgetSettings { Active = (Service)service.SelectedIndex,
                ProtectedKey = current.ProtectedKey, AgyPath = agy.Text.Trim().Trim('"') };
            if (clear.Checked) updated.SetKey(null);
            else if (key.Text.Trim().Length != 0) updated.SetKey(key.Text);
            if (updated.Active == Service.Antigravity && !string.IsNullOrEmpty(updated.AgyPath) &&
                (!Path.IsPathRooted(updated.AgyPath) || !File.Exists(updated.AgyPath) ||
                 !string.Equals(Path.GetFileName(updated.AgyPath), "agy.exe", StringComparison.OrdinalIgnoreCase)))
                throw new ProviderException("Выберите файл agy.exe.");
            if (connect.Checked) ClaudeStatus.Connect();
            updated.Save();
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (startup.Checked) run.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --tray");
                else run.DeleteValue(RunName, false);
            }
            Result = updated;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex is ProviderException ? ex.Message : "Не удалось сохранить настройки подключения.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
