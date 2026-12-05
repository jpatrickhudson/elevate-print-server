using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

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
    private readonly NotifyIcon _tray = new() { Text = "Elevate Print Client", Visible = true, Icon = SystemIcons.Application };
    private readonly PrintGatewayHost _gateway = new();
    private string? _token;

    public MainForm()
    {
        Text = "Elevate Print Server";
        Width = 500;
        Height = 350;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(20), AutoScroll = true };
        layout.Controls.Add(new Label { Text = "Elevate Print Server", Font = new Font(Font, FontStyle.Bold), AutoSize = true });
        layout.Controls.Add(new Label { Text = "Sign in once. Your printer will then appear in the normal print dialog in your apps.", Width = 430, Height = 38 });
        AddField(layout, "Print Server address", _apiUrl);
        AddField(layout, "Name (account creation only)", _name);
        AddField(layout, "Email", _email);
        AddField(layout, "Password", _password);
        AddField(layout, "Setup code (account creation only)", _setupCode);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        var signIn = new Button { Text = "Sign in", AutoSize = true };
        var register = new Button { Text = "Create account", AutoSize = true };
        signIn.Click += async (_, _) => await SignInAsync();
        register.Click += async (_, _) => await RegisterAsync();
        _install.Click += (_, _) => InstallPrinter();
        buttons.Controls.Add(signIn); buttons.Controls.Add(register); buttons.Controls.Add(_install);
        layout.Controls.Add(buttons);
        layout.Controls.Add(_status);
        Controls.Add(layout);
        _tray.DoubleClick += (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); };
        Load += (_, _) => TryResumeSession();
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

    private async Task SignInAsync()
    {
        SetBusy(true);
        try
        {
            var result = await ApiPostAsync<LoginResponse>("/api/auth/login", new { email = _email.Text.Trim(), password = _password.Text });
            _token = result.Token;
            SaveToken(result.Token);
            _install.Enabled = true;
            _status.Text = $"Signed in as {result.User.Name}. Choose Add HP 5700 to install the system printer queue.";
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

    private void InstallPrinter()
    {
        if (_token is null) return;
        try
        {
            var queue = new PrinterInstaller().Install();
            StartGateway();
            _status.Text = queue;
        }
        catch (Exception ex) { _status.Text = ex.Message; }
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
            if (_token is not null) { StartGateway(); _install.Enabled = true; _status.Text = "Signed in. Printer queue is ready."; }
        }
        catch { _status.Text = "Sign in to enable printing."; }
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
}
