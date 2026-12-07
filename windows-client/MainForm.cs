using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Diagnostics;

namespace Elevate.PrintClient;

public sealed class MainForm : Form
{
    private readonly TextBox _apiUrl = new() { Text = "https://elevate-print-server-test.elevatesocial.workers.dev" };
    private readonly TextBox _name = new() { PlaceholderText = "Name (for account setup)" };
    private readonly TextBox _email = new() { PlaceholderText = "Email" };
    private readonly TextBox _password = new() { PlaceholderText = "Password", UseSystemPasswordChar = true };
    private readonly TextBox _setupCode = new() { PlaceholderText = "Account setup code", UseSystemPasswordChar = true };
    private readonly Label _status = new() { AutoSize = true, Text = "Sign in once to add the printer." };
    private readonly Button _install = new() { Text = "Add HP 5700 to this PC", Enabled = false, AutoSize = true };
    private readonly DataGridView _jobs = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false };
    private readonly ComboBox _paper = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    private readonly ComboBox _color = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    private readonly ComboBox _duplex = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    private readonly NumericUpDown _copies = new() { Minimum = 1, Maximum = 50, Value = 1, Width = 100 };
    private readonly NotifyIcon _tray = new() { Text = "Elevate Print Client", Visible = true, Icon = SystemIcons.Application };
    private readonly PrintGatewayHost _gateway = new();
    private string? _token;

    public MainForm()
    {
        Text = "Elevate Print Server";
        Width = 1050;
        Height = 720;
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        _paper.Items.AddRange(["Letter", "Legal", "A4"]); _paper.SelectedIndex = 0;
        _color.Items.AddRange(["Color", "Black & white"]); _color.SelectedIndex = 0;
        _duplex.Items.AddRange(["Single-sided", "Two-sided · long edge", "Two-sided · short edge"]); _duplex.SelectedIndex = 0;
        _jobs.Columns.Add("filename", "Document"); _jobs.Columns.Add("status", "Status"); _jobs.Columns.Add("created", "Submitted"); _jobs.Columns.Add("options", "Print settings");
        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(16, 6) };
        var overview = NewPage();
        overview.Controls.Add(new Label { Text = "Elevate Print", Font = new Font(Font.FontFamily, 22, FontStyle.Bold), AutoSize = true });
        overview.Controls.Add(new Label { Text = "Print from any app using its normal system print dialog. Jobs route to the office HP Color LaserJet Enterprise 5700.", Width = 800, Height = 48 });
        overview.Controls.Add(_status);
        overview.Controls.Add(_install);
        var account = NewPage();
        AddField(account, "Print Server address", _apiUrl); AddField(account, "Name (account setup)", _name); AddField(account, "Email", _email); AddField(account, "Password", _password); AddField(account, "Setup code (account setup)", _setupCode);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        var signIn = new Button { Text = "Sign in", AutoSize = true };
        var register = new Button { Text = "Create account", AutoSize = true };
        signIn.Click += async (_, _) => await SignInAsync();
        register.Click += async (_, _) => await RegisterAsync();
        _install.Click += async (_, _) => await InstallPrinterAsync();
        signIn.Click += async (_, _) => await SignInAsync(); register.Click += async (_, _) => await RegisterAsync();
        buttons.Controls.Add(signIn); buttons.Controls.Add(register); account.Controls.Add(buttons);
        var jobsPage = NewPage();
        var jobActions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var refresh = new Button { Text = "Refresh", AutoSize = true }; refresh.Click += async (_, _) => await RefreshJobsAsync();
        var reprint = new Button { Text = "Reprint selected", AutoSize = true }; reprint.Click += async (_, _) => await ReprintSelectedAsync();
        jobActions.Controls.Add(refresh); jobActions.Controls.Add(reprint); jobsPage.Controls.Add(_jobs); jobsPage.Controls.Add(jobActions);
        var settings = NewPage();
        settings.Controls.Add(new Label { Text = "Printer defaults", Font = new Font(Font, FontStyle.Bold), AutoSize = true });
        settings.Controls.Add(new Label { Text = "Paper, color, and duplex set Windows printer defaults. Copies are saved here for reprints. You can still change settings for each print in its normal system dialog. Saving defaults asks Windows for administrator approval.", Width = 800, Height = 56 });
        AddField(settings, "Paper", _paper); AddField(settings, "Color", _color); AddField(settings, "Sides", _duplex); AddField(settings, "Copies", _copies);
        var saveDefaults = new Button { Text = "Save printer defaults", AutoSize = true }; saveDefaults.Click += (_, _) => SavePrinterDefaults(); settings.Controls.Add(saveDefaults);
        tabs.TabPages.Add(new TabPage("Overview") { Controls = { overview } });
        tabs.TabPages.Add(new TabPage("Print Jobs") { Controls = { jobsPage } });
        tabs.TabPages.Add(new TabPage("Printer Settings") { Controls = { settings } });
        tabs.TabPages.Add(new TabPage("Account") { Controls = { account } });
        Controls.Add(tabs);
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Open Print Client", null, (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); });
        trayMenu.Items.Add("Quit", null, (_, _) => Application.Exit());
        _tray.ContextMenuStrip = trayMenu;
        _tray.DoubleClick += (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); };
        Load += (_, _) => { LoadPrinterDefaults(); TryResumeSession(); };
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); _tray.BalloonTipTitle = "Elevate Print Client"; _tray.BalloonTipText = "Print queue stays available in the system print dialog."; _tray.ShowBalloonTip(2000); } };
    }

    private static void AddField(Control parent, string label, TextBox field)
    {
        field.Width = 430;
        var group = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        group.Controls.Add(new Label { Text = label, AutoSize = true });
        group.Controls.Add(field);
        parent.Controls.Add(group);
    }

    private static void AddField(Control parent, string label, Control field)
    {
        var group = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 20, 8) };
        group.Controls.Add(new Label { Text = label, AutoSize = true }); group.Controls.Add(field); parent.Controls.Add(group);
    }

    private static FlowLayoutPanel NewPage() => new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(22), AutoScroll = true };

    private async Task SignInAsync()
    {
        SetBusy(true);
        try
        {
            var result = await ApiPostAsync<LoginResponse>("/api/auth/login", new { email = _email.Text.Trim(), password = _password.Text });
            _token = result.Token;
            SaveToken(result.Token);
            _install.Enabled = true;
            try
            {
                StartGateway();
                _status.Text = $"Signed in as {result.User.Name}. Choose Add HP 5700 to install the system printer queue.";
            }
            catch (Exception gatewayError)
            {
                _status.Text = $"Signed in, but the local print service could not start: {gatewayError.Message}";
            }
            await RefreshJobsAsync();
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task RegisterAsync()
    {
        SetBusy(true);
        try
        {
            await ApiPostAsync<RegisterResponse>("/api/auth/register", new { email = _email.Text.Trim(), name = _name.Text.Trim(), password = _password.Text, setupCode = _setupCode.Text });
            _setupCode.Clear();
            _status.Text = "Account created. Sign in to install the printer.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task<T> ApiPostAsync<T>(string path, object body)
    {
        using var client = new HttpClient { BaseAddress = new Uri(_apiUrl.Text.TrimEnd('/') + "/") };
        using var response = await client.PostAsJsonAsync(path.TrimStart('/'), body);
        var json = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            try { throw new InvalidOperationException(JsonDocument.Parse(json).RootElement.GetProperty("error").GetString() ?? "Request failed."); }
            catch (KeyNotFoundException) { throw new InvalidOperationException($"Request failed ({(int)response.StatusCode})."); }
        }
        return JsonSerializer.Deserialize<T>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("The server returned an invalid response.");
    }

    private async Task RefreshJobsAsync()
    {
        if (_token is null) return;
        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
            var result = await client.GetFromJsonAsync<JobList>(_apiUrl.Text.TrimEnd('/') + "/api/print/jobs", new JsonSerializerOptions(JsonSerializerDefaults.Web));
            _jobs.Rows.Clear();
            foreach (var job in result?.Jobs ?? [])
            {
                var options = JsonSerializer.Deserialize<PrintOptions>(job.OptionsJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var summary = options is null ? "" : $"{options.PaperSize.ToUpperInvariant()} · {options.Color} · {options.Duplex} · {options.Copies} copies";
                var row = _jobs.Rows[_jobs.Rows.Add(job.Filename, job.Status, DateTimeOffset.FromUnixTimeMilliseconds(job.CreatedAt).LocalDateTime.ToString("g"), summary)];
                row.Tag = job;
                if (!job.CanReprint) row.DefaultCellStyle.ForeColor = SystemColors.GrayText;
            }
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async Task ReprintSelectedAsync()
    {
        if (_token is null || _jobs.CurrentRow?.Tag is not PrintJobRecord job) { _status.Text = "Select a print job first."; return; }
        if (!job.CanReprint) { _status.Text = "This job's reprint file has expired."; return; }
        var options = new PrintOptions((int)_copies.Value, _color.SelectedIndex == 1 ? "grayscale" : "color", _duplex.SelectedIndex == 1 ? "long-edge" : (_duplex.SelectedIndex == 2 ? "short-edge" : "simplex"), _paper.SelectedItem?.ToString()?.ToLowerInvariant() ?? "letter", "auto", "portrait", "", true);
        try
        {
            await ApiPostAsync<QueuedJob>($"/api/print/jobs/{job.Id}/reprint", new { options });
            _status.Text = "Reprint queued with the current printer settings.";
            await RefreshJobsAsync();
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private void LoadPrinterDefaults()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ElevatePrintClient", "preferences.json");
            if (!File.Exists(path)) return;
            var preferences = JsonSerializer.Deserialize<PrinterPreferences>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (preferences is null) return;
            _paper.SelectedItem = preferences.PaperSize; _color.SelectedIndex = preferences.Color == "grayscale" ? 1 : 0;
            _duplex.SelectedIndex = preferences.Duplex == "long-edge" ? 1 : (preferences.Duplex == "short-edge" ? 2 : 0);
            _copies.Value = Math.Clamp(preferences.Copies, 1, 50);
        }
        catch { }
    }

    private void SavePrinterDefaults()
    {
        var paper = _paper.SelectedItem?.ToString() ?? "Letter";
        var color = _color.SelectedIndex == 1 ? "grayscale" : "color";
        var duplex = _duplex.SelectedIndex == 1 ? "long-edge" : (_duplex.SelectedIndex == 2 ? "short-edge" : "simplex");
        var preferences = new PrinterPreferences(paper, color, duplex, (int)_copies.Value);
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ElevatePrintClient");
        Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory, "preferences.json"), JsonSerializer.Serialize(preferences, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var duplexSetting = duplex == "long-edge" ? "TwoSidedLongEdge" : (duplex == "short-edge" ? "TwoSidedShortEdge" : "OneSided");
        var colorSetting = color == "color" ? "$true" : "$false";
        var command = $"Set-PrintConfiguration -PrinterName 'HP Color LaserJet Enterprise 5700' -PaperSize '{paper}' -Color {colorSetting} -DuplexingMode '{duplexSetting}'";
        try
        {
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-ExecutionPolicy"); start.ArgumentList.Add("Bypass"); start.ArgumentList.Add("-Command"); start.ArgumentList.Add(command);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not open Windows printer settings.");
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException("Windows could not update printer defaults. The saved settings are still used when you reprint from this app.");
            _status.Text = "Windows paper, color, and duplex defaults saved. Reprints will use your selected copy count.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async Task InstallPrinterAsync()
    {
        if (_token is null) return;
        _install.Enabled = false;
        _status.Text = "Starting the local print service, then adding the Windows printer queue…";
        try
        {
            StartGateway();
            var queue = await Task.Run(() => new PrinterInstaller().Install());
            _status.Text = queue;
        }
        catch (Exception ex) { _status.Text = $"Could not add the printer: {ex.Message}"; }
        finally { _install.Enabled = _token is not null; }
    }

    private void StartGateway()
    {
        if (_token is null) return;
        _gateway.Start(_apiUrl.Text.TrimEnd('/'), _token, message => BeginInvoke(() => _status.Text = message));
    }

    private void TryResumeSession()
    {
        try
        {
            _token = LoadToken();
            if (_token is not null)
            {
                _install.Enabled = true;
                StartGateway();
                _status.Text = "Signed in. Local print service is running; the printer queue can be added.";
                _ = RefreshJobsAsync();
            }
        }
        catch (Exception ex) { _status.Text = $"Sign in is saved, but the local print service could not start: {ex.Message}"; }
    }

    private static string TokenPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ElevatePrintClient", "session.bin");
    private static void SaveToken(string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TokenPath)!);
        File.WriteAllBytes(TokenPath, ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }
    private static string? LoadToken() => File.Exists(TokenPath) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenPath), null, DataProtectionScope.CurrentUser)) : null;
    private void SetBusy(bool busy) { UseWaitCursor = busy; }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _gateway.Dispose(); _tray.Dispose(); }
        base.Dispose(disposing);
    }

    private sealed record LoginResponse(string Token, PrintUser User);
    private sealed record RegisterResponse(bool Ok);
    private sealed record PrintUser(string Id, string Email, string Name);
    private sealed record JobList(List<PrintJobRecord> Jobs);
    private sealed record PrintJobRecord(string Id, string Filename, string Status, string? ErrorMessage, string OptionsJson, bool CanReprint, long CreatedAt);
    private sealed record PrintOptions(int Copies, string Color, string Duplex, string PaperSize, string InputTray, string Orientation, string PageRange, bool Collate);
    private sealed record PrinterPreferences(string PaperSize, string Color, string Duplex, int Copies);
    private sealed record QueuedJob(string Id, string Filename, string Status, long CreatedAt);
}
