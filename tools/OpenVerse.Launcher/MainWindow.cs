using System.Diagnostics;
using OpenVerse.Common;
using static OpenVerse.Launcher.Text;
using Folders = OpenVerse.Common.Layout;

namespace OpenVerse.Launcher;

sealed class MainWindow : Form
{
    public const string Title = "OpenVerse Launcher";

    static string Decker => Path.Combine(Folders.Program, "openverse-decker.exe");

    readonly LauncherSettings _settings = LauncherSettings.Load();
    readonly TableLayoutPanel _start = Page(), _running = Page(), _notice = Table(100, 0), _addresses = Table(0, 100, 0);
    readonly Label _error = Line(""), _status = Line(""), _version = Line(BuildInfo.Version);
    readonly TextBox _host = new(), _name = new();
    readonly Button _stop = Big(L("終了する", "Stop"));
    CancellationTokenSource? _session;
    GameSession? _play;
    long _moved;
    bool _closing;

    public MainWindow(string[] args)
    {
        Text = Title;
        // The taskbar draws at this size and would shrink the default 32 px icon
        Icon = new(typeof(MainWindow).Assembly.GetManifestResourceStream("openverse.ico")!, LogicalToDeviceUnits(new Size(24, 24)));
        Font = new(SystemFonts.MessageBoxFont!.FontFamily, 10.5f);
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new(20);
        SuspendLayout();

        _host.Text = _settings.Host;
        _name.Text = _settings.Name;
        _name.PlaceholderText = NameResolver.FromSteam() ?? "";
        _error.ForeColor = Application.IsDarkModeEnabled ? Color.LightCoral : Color.Firebrick;
        _error.TextChanged += (_, _) => _error.Visible = _error.Text.Length > 0;

        var play = Big(L("ホストになる", "Host a game"));
        play.Click += async (_, _) => await Begin(s => s.Play(_session!.Token), hosting: true);
        var join = Big(L("ホストに参加する", "Join a host"));
        join.Click += async (_, _) => await Begin(s => s.Join(_host.Text, _session!.Token), hosting: false);
        _host.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; join.PerformClick(); } };

        var choices = Table(50, 50);
        Half(choices, 0, L("ゲーム内の名前", "In-game name"), _name, play);
        Half(choices, 1, L("ホストのアドレス", "Host's address"), _host, join);
        _notice.Margin = _error.Margin = new(0, 12, 0, 0);
        Stack(_start, choices, Decks(), _notice, _error, Footer(_version));

        _status.Font = _stop.Font;
        _stop.Click += (_, _) => { if (!JustMoved) Stop(); };
        Stack(_running, _status, _addresses, Stack(Table(100), _stop, Decks(), Footer(Line(BuildInfo.Version))));

        _notice.Visible = _error.Visible = _running.Visible = false;
        Controls.Add(_start);
        Controls.Add(_running);
        ResumeLayout(false);
        PerformLayout();

        Shown += async (_, _) =>
        {
            Show(running: false);
            if (args is ["--play", ..]) play.PerformClick();
            else if (args is ["--join", var address, ..]) { _host.Text = address; join.PerformClick(); }
            else await Notices();
        };
        FormClosing += OnClosing;
    }

    async Task Begin(Func<GameSession, Task> run, bool hosting)
    {
        if (_session is not null || JustMoved) return;
        (_settings.Host, _settings.Name) = (_host.Text.Trim(), _name.Text.Trim());
        _settings.Save();
        _error.Text = "";
        _addresses.Controls.Clear();
        Show(running: true);
        _session = new();
        GameSession? session = null;
        try
        {
            session = _play = new(_settings, s => BeginInvoke(() => _status.Text = s));
            session.Playing += () => BeginInvoke(() =>
            {
                _status.Text = L("ゲームを閉じると終了します", "Close the game to end the session");
                if (hosting) ShowAddresses(session.Port);
            });
            session.Ending += () => BeginInvoke(() => _stop.Enabled = false);
            await run(session);
        }
        catch (OperationCanceledException) when (_session.IsCancellationRequested) { }
        catch (PlayerError e) { _error.Text = e.Message; }
        catch (GameNotFound) { AskForGame(); }
        catch (Exception e) { _error.Text = L("エラーが発生しました: ", "Something went wrong: ") + e.Message; }
        finally
        {
            try { if (session is not null) await Task.Run(session.Dispose); }
            finally
            {
                (_session, _play) = (null, null);
                if (_closing) Close();
                else if (!IsDisposed) Show(running: false);
            }
        }
    }

    void Stop()
    {
        _stop.Enabled = false;
        _status.Text = L("終了しています", "Closing");
        _session?.Cancel();
    }

    // A quick second click can hit a button that has just moved there, and start or end a session
    bool JustMoved => Environment.TickCount64 - _moved < SystemInformation.DoubleClickTime;

    void Show(bool running)
    {
        if (_running.Visible != running) _moved = Environment.TickCount64;
        SuspendLayout();
        if (running) _running.MinimumSize = _start.Size;
        _start.Visible = !running;
        _running.Visible = _stop.Enabled = running;
        ResumeLayout();
        // A focused button gets a brighter frame, and these should look alike
        if (!running) ActiveControl = _version;
    }

    void ShowAddresses(int port)
    {
        var list = GameSession.Addresses();
        if (list.Count == 0) return;
        _moved = Environment.TickCount64;
        var heading = Line(L("アドレス一覧", "Addresses"));
        heading.Margin = new(0, 12, 0, 4);
        _addresses.Controls.Add(heading);
        _addresses.SetColumnSpan(heading, 3);
        foreach (var (name, address) in list.Take(3))
        {
            var text = port == HostAddress.DefaultPort ? address : $"{address}:{port}";
            var copy = Small(L("コピー", "Copy"));
            copy.Click += (_, _) => Clipboard.SetText(text);
            _addresses.Controls.Add(Line(text));
            _addresses.Controls.Add(Line(name));
            _addresses.Controls.Add(copy);
        }
    }

    void AskForGame()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = L("Shadowverse.exeのあるフォルダを選んでください", "Choose the folder with Shadowverse.exe"),
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!GameInstall.IsGame(dialog.SelectedPath))
        {
            _error.Text = L("選んだフォルダにShadowverseがありません．", "There is no Shadowverse in that folder.");
            return;
        }
        _settings.Game = dialog.SelectedPath;
        _settings.Save();
    }

    async Task Notices()
    {
        if (OldSetup.Left())
            Notice(L("以前のバージョンで変更されたWindowsの設定 (hostsと証明書) が残っています．", "An older version left changes in Windows (hosts and a certificate)."),
                L("元に戻す", "Undo them"), async _ => { if (await OldSetup.RemoveAsAdmin()) HideNotice(); });

        if (await Updates.Find() is { } update)
            Notice(L($"新しいバージョン ({update.Version}) があります．", $"Version {update.Version} is out."), L("更新する", "Update"), async button =>
            {
                _start.Enabled = false;
                _error.Text = "";
                try
                {
                    // The last report can arrive after the download has already failed
                    await Updates.Download(update, new Progress<int>(p => { if (!_start.Enabled) button.Text = $"{p}%"; }));
                    Close();
                }
                catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
                {
                    (_start.Enabled, button.Text) = (true, L("更新する", "Update"));
                    _error.Text = L("更新できませんでした: ", "The update failed: ")
                        + (e is OperationCanceledException ? L("ダウンロードが中断されました．", "The download stalled.") : e.Message);
                }
            });
    }

    void Notice(string text, string action, Func<Button, Task> run)
    {
        _notice.Controls.Clear();
        var button = Small(action);
        button.Click += async (_, _) => await run(button);
        _notice.Controls.Add(Line(text));
        _notice.Controls.Add(button);
        _notice.Visible = true;
    }

    void HideNotice() => _notice.Visible = false;

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_session is null || e.CloseReason == CloseReason.WindowsShutDown) return;
        // The session still has decks to bring back and a game to close, and needs this window's thread for it
        e.Cancel = true;
        if (_closing || _play is { GameOpen: true } && _stop.Enabled
            && MessageBox.Show(this, L("ゲームも終了します．よろしいですか？", "This closes the game too. Go ahead?"), Title, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        _closing = true;
        if (_session is null) e.Cancel = false;
        else Stop();
    }

    static Button Decks()
    {
        var button = Big("OpenVerse Deck Builder");
        button.Margin = new(0, 16, 0, 0);
        button.Visible = File.Exists(Decker);
        button.Click += (_, _) => Process.Start(new ProcessStartInfo(Decker) { UseShellExecute = true });
        return button;
    }

    static Control Footer(Label version)
    {
        var row = Table(100, 0);
        var log = new LinkLabel { Text = L("ログ", "Logs"), AutoSize = true, Margin = new(0), LinkColor = Application.IsDarkModeEnabled ? Color.LightSkyBlue : Color.RoyalBlue };
        log.LinkClicked += (_, _) =>
        {
            Directory.CreateDirectory(Folders.Log);
            Process.Start(new ProcessStartInfo(Folders.Log) { UseShellExecute = true });
        };
        version.ForeColor = SystemColors.GrayText;
        version.Margin = new(0);
        row.Controls.Add(log);
        row.Controls.Add(version);
        return row;
    }

    static Label Line(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(0, 0, 12, 0) };
    static Button Big(string text) => new() { Text = text, Height = 56, Dock = DockStyle.Fill, Margin = new(0), Font = new(SystemFonts.MessageBoxFont!.FontFamily, 12f) };
    static Button Small(string text) => new() { Text = text, AutoSize = true, Margin = new(0, 1, 0, 1) };

    static TableLayoutPanel Table(params int[] percents)
    {
        var table = new TableLayoutPanel { ColumnCount = percents.Length, AutoSize = true, Dock = DockStyle.Fill, Margin = new(0) };
        foreach (var p in percents) table.ColumnStyles.Add(p == 0 ? new() : new(SizeType.Percent, p));
        return table;
    }

    static void Half(TableLayoutPanel table, int column, string label, TextBox box, Button button)
    {
        // The usual frame is almost white in dark mode
        if (Application.IsDarkModeEnabled) box.BorderStyle = BorderStyle.FixedSingle;
        Place(Line(label), 0, below: 3);
        Place(box, 1, below: 12);
        Place(button, 2, below: 0);

        void Place(Control c, int row, int below)
        {
            c.Dock = DockStyle.Fill;
            c.Margin = column == 0 ? new(0, 0, 8, below) : new(8, 0, 0, below);
            table.Controls.Add(c, column, row);
        }
    }

    static TableLayoutPanel Page()
    {
        var page = Table(100);
        (page.Dock, page.Location) = (DockStyle.None, new(20, 20));
        page.MinimumSize = page.MaximumSize = new(500, 0);
        return page;
    }

    static TableLayoutPanel Stack(TableLayoutPanel page, params Control[] controls)
    {
        foreach (var (row, c) in controls.Index())
        {
            page.RowStyles.Add(c == controls[^1] ? new(SizeType.Percent, 100) : new());
            page.Controls.Add(c, 0, row);
        }
        (controls[^1].Dock, controls[^1].Margin) = (DockStyle.Bottom, new(0, 16, 0, 0));
        return page;
    }
}
