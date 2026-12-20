// SPDX-License-Identifier: GPL-3.0-or-later
//
// Log in, list the account's characters, and enter the world with one (shown by WorldView).
// All protocol work is in DaocProtocol's ClientSession; this node only builds the UI.
// This file holds the state, connecting and listing, and the connection's lifetime; the rest is in
// CharacterScreen.Ui (the form, built in code), .Profiles (saved logins), .World (entering, zone
// changes, quitting) and .CommandLine (--offline, --autologin, asset folders).
//
// Logins are saved as profiles (LoginProfiles: server, account, realm, last character, and what to
// do on start); passwords optionally in the macOS Keychain. Started with no options, the client
// opens the last profile and, if it says so, logs in to the character list or straight into the
// world. Converted assets default to the repo's private/zones and private/library.
//
// Headless check (prints the result and quits; exit code 0 on success):
//   DAOC_PASSWORD=... Godot --headless --path godot -- --autologin <host> <account> [port]
//       [--enter <slot> [--goto <zone>] [--stay <seconds>]] [--zones <dir>] [--model <abs.glb>]
// --model loads a converted .glb as the character body (asset-pipeline stand-in); without it the
// world shows the MVC capsule, so the client still runs with no assets.
// --zones is the folder of converted zones (private/zones): each view loads zoneNNN/ for the zone
// the server puts the character in, and a new one whenever the server moves it to another zone.
// --zone/--terrain name one zone's files instead (whatever the server says). --goto moves the
// character to the middle of a zone after entering (GM command /jump: the account must be a GM).

using DaocProtocol.Net;
using DaocProtocol.Packets;
using DaocProtocol.Session;
using Godot;

namespace EodClient;

public partial class CharacterScreen : Control
{
    private OptionButton _profile = null!;
    private CheckBox _remember = null!;
    private OptionButton _autoStart = null!;
    private List<LoginProfile> _profiles = [];
    private LineEdit _host = null!;
    private SpinBox _port = null!;
    private LineEdit _account = null!;
    private LineEdit _password = null!;
    private OptionButton _realm = null!;
    private CheckBox _hexLog = null!;
    private CheckBox _logPackets = null!;
    // One log for every connection; off unless --packets or the checkbox (Ctrl+F12 in the world).
    private readonly PacketLog _packetLog = new(line => Log.Info(line)) { Enabled = false };
    private Button _connect = null!;
    private Button _logout = null!;
    private string? _signedIn;   // "host:port:account" of the open login, null when none
    private string? _quitNotice;   // the server's last line before a quit it ended itself (FinishQuit)
    private ulong _quitAt;
    private Button _enter = null!;
    private Label _status = null!;
    private ItemList _characters = null!;

    private DaocConnection? _connection;
    private ClientSession? _session;
    private Realm _listedRealm;
    private readonly List<CharacterSummary> _listed = [];
    private WorldView? _world;
    private ushort _playerModel;   // the entered character's model id, for its figure
    private byte _playerLevel = 1;  // its level and realm: names con by them
    private Realm _playerRealm;
    private string _playerName = "";
    private CharacterLook _playerLook;   // ... and its face and hair
    private IReadOnlyList<WornItem> _playerWorn = [];   // ... and its armour (the server sends ours only here)
    private bool _playerHoodUp;
    private byte _playerActiveWeapons = 0xFF;
    private CancellationTokenSource? _keepAlive;

    public override void _Ready()
    {
        // Closing the window while in the world quits cleanly first (see _Notification).
        GetTree().AutoAcceptQuit = false;
        // --window WxH: a window of that size from now on (saved); --window max: maximized again.
        string[] userArgs = OS.GetCmdlineUserArgs();
        int w = Array.IndexOf(userArgs, "--window");
        if (w >= 0 && w + 1 < userArgs.Length)
        {
            ClientSettings.WindowSize = ClientSettings.ParseSize(userArgs[w + 1]);
            ClientSettings.Fullscreen = false;
        }
        // A login-sized window; the world gets the player's window mode (ClientSettings) when entered.
        ClientSettings.ApplyLoginWindow();
        ClientSettings.ApplyFrameCap();
        ClientSettings.ApplySmoothing(GetViewport());
        // The player's own moves and resizes of the window are remembered for the next start (ClientSettings.WindowPlace):
        // on a resize, once a second for a move (Godot has no move signal), and on quit.
        GetWindow().SizeChanged += ClientSettings.RememberWindow;
        var watch = new Godot.Timer { WaitTime = 1, Autostart = true };
        watch.Timeout += ClientSettings.RememberWindow;
        AddChild(watch);
        // The game's sound for the whole run (M12): the title music here, then each region's.
        if (GameAudio.Create(LibraryDir()) is GameAudio audio)
        {
            AddChild(audio);
            audio.PlayMusic("mp3_Title", loop: true);
        }
        BuildUi();
        LoginProfiles.MigrateOldLogin();
        RefreshProfiles(LoginProfiles.Last()?.Name);

        string[] args = OS.GetCmdlineUserArgs();
        // --packets: log every packet's code and size (off by default: the client prints its own
        // status and asset messages, which a packet stream would bury).
        // --packets-hex: the same with each payload in hex (as the hex-log toggle; 0xA7, the login, is never hex-logged).
        bool packetsHex = Array.IndexOf(args, "--packets-hex") >= 0;
        _logPackets.ButtonPressed = packetsHex || Array.IndexOf(args, "--packets") >= 0;
        _hexLog.ButtonPressed = packetsHex;
        // --settings [TAB]: open the settings window at start on that tab (0 Display, 1 Keyboard), for checking it in
        // a screenshot.
        int st = Array.IndexOf(args, "--settings");
        if (st >= 0)
            CallDeferred(MethodName.OpenSettings, st + 1 < args.Length && int.TryParse(args[st + 1], out int tab) ? tab : 0);
        // --settings-shot PATH: with --settings, save the settings window's frame there after 3 s and quit.
        int ss = Array.IndexOf(args, "--settings-shot");
        if (ss >= 0 && ss + 1 < args.Length)
        {
            string shotPath = args[ss + 1];
            GetTree().CreateTimer(3).Timeout += () =>
            {
                // The dialog renders into its own viewport (embedded or not): that frame.
                Viewport shown = GetViewport();
                foreach (Node n in GetTree().Root.GetChildren())
                    if (n is SettingsDialog d)
                        shown = d;
                Error err = shown.GetTexture().GetImage().SavePng(shotPath);
                Log.Print(err == Error.Ok ? $"[settings] shot -> {shotPath}" : $"[settings] shot failed: {err}");
                GetTree().CallDeferred(SceneTree.MethodName.Quit, 0);
            };
        }
        // --keys-check: every key layout on every keyboard size, checked (KeyBindings.Check), then quit; exit 1 on a problem.
        if (Array.IndexOf(args, "--keys-check") >= 0)
        {
            foreach (string preset in KeyBindings.Presets)
                foreach (string size in KeyBindings.Keyboards)
                    foreach (string change in KeyBindings.Changes(preset, size))
                        Log.Print($"[keys] {preset}/{size}: {change}");
            List<string> problems = KeyBindings.Check();
            foreach (string problem in problems)
                GD.PrintErr($"[keys] PROBLEM {problem}");
            Log.Print($"[keys] {problems.Count} problem(s)");
            GetTree().Quit(problems.Count == 0 ? 0 : 1);
            return;
        }
        // --offline X Y Z [REGION]: the world view at that position with no server (no login, no
        // entities, nothing sent). For checking converted assets (with --shots) any time.
        int o = Array.IndexOf(args, "--offline");
        if (o >= 0 && o + 3 < args.Length)
        {
            EnterOffline(args, o);
            return;
        }
        // --creation REALM: the creation screen with no server, for checking it (see CreationScreen).
        int cr = Array.IndexOf(args, "--creation");
        if (cr >= 0 && cr + 1 < args.Length && Enum.TryParse(args[cr + 1], true, out Realm creationRealm))
        {
            OpenCreation(creationRealm, args);
            return;
        }
        // The install's own login, realm and character pages, when the library has their layouts (make pregame).
        OpenPregame();
        if (_pregame is not null)
            ApplyPregameWindow();
        int i = Array.IndexOf(args, "--autologin");
        if (i >= 0 && args.Length >= i + 3)
        {
            int port = args.Length > i + 3 && int.TryParse(args[i + 3], out int p) ? p : 10300;
            int? enter = Option(args, "--enter");
            // --stay N: CI/headless — spend N seconds in the world, then /quit and close. Without it,
            // stay in the world indefinitely for interactive play (close the window or press Quit).
            Fire(() => AutoLogin(args[i + 1], args[i + 2], port, enter, Option(args, "--stay")));
            return;
        }
        if (Current() is { AutoStart: not AutoStart.Off } start && _password.Text.Length > 0)
            Fire(() => StartProfile(start));
    }

    // F11 toggles fullscreen from anywhere: the login and character screen, and the world, which
    // leaves this node in the tree.
    // Not in a shot run or a recording, which take no input (WorldView.Shots): a stray key would change the saved setting.
    public override void _Input(InputEvent @event)
    {
        if (System.Array.IndexOf(OS.GetCmdlineArgs(), "--write-movie") >= 0 || System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--shots") >= 0)
            return;
        if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F11 })
        {
            // The old login form stays a small window; F11 switches the mode of the world and the pregame screens.
            ClientSettings.Fullscreen = !ClientSettings.Fullscreen;
            if (_world is not null || _pregame is not null)
                ClientSettings.ApplyWindowMode();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _ExitTree()
    {
        Fire(Disconnect);
        ShutdownCleanup.Run();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest)
        {
            ClientSettings.RememberWindow();
            Fire(CloseWindow);
        }
    }

    private async Task CloseWindow()
    {
        try
        {
            if (_world is not null && _world.ClosedReason is null)
                await LeaveWorld(standStill: true);
            await Disconnect();
        }
        finally
        {
            QuitCleanly(0);   // whatever happened, the window was asked to close
        }
    }

    internal void QuitCleanly(int code)
    {
        WorldView.StopChatLog();
        CleanQuit.Quit(GetTree(), code);
    }

    // Runs a UI action's task without awaiting it. Each action catches the failures it expects (a lost
    // connection, a timeout); anything else would vanish with the unobserved task and could leave
    // Connect or Enter disabled, so it is logged and the login form comes back.
    private async void Fire(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e)
        {
            GD.PrintErr($"[client] unexpected error: {e}");
            if (!IsInsideTree())
                return;
            try
            {
                await BackToLogin($"Error: {e.Message}");
            }
            catch (Exception again)
            {
                GD.PrintErr($"[client] could not reset the login form: {again}");
            }
        }
    }

    private async Task OnConnectPressed()
    {
        LoginProfile p = SaveFormProfile();
        if (!await ListCharacters(p.Host, p.Port, p.Account, _password.Text) || !Keychain.Available)
            return;
        // Remembered only once it has worked.
        if (_remember.ButtonPressed)
        {
            if (!Keychain.Set(p.KeychainAccount, _password.Text))
                _status.Text += " (Couldn't store the password in the Keychain.)";
        }
        else
        {
            Keychain.Delete(p.KeychainAccount);
        }
    }

    // Lists another realm's characters on the open character screen.
    private async Task ListRealm(Realm realm)
    {
        if (_session?.State != SessionState.CharacterScreen || realm == _listedRealm)
            return;
        try
        {
            // Not remembered here: the profile keeps the realm last played (EnterWorld), not the last one looked at.
            ShowCharacters(await _session.GetCharactersAsync(realm), realm);
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
        {
            _status.Text = $"Failed to list {realm}: {e.Message}";
        }
    }

    private void ShowCharacters(CharacterOverview overview, Realm realm)
    {
        _characters.Clear();
        _listed.Clear();
        foreach (CharacterSummary c in overview.Characters)
        {
            _listed.Add(c);
            _characters.AddItem($"{c.Name}    level {c.Level} {c.RaceName} {c.ClassName}, {c.Location}");
        }
        _listedRealm = realm;
        _overview = overview;
        _create.Disabled = _session?.State != SessionState.CharacterScreen;
        _realm.Select(_realm.GetItemIndex((int)realm));
        _pregame?.ShowCharacters(overview, realm);
        _enter.Disabled = true;
        _status.Text = $"{_account.Text.Trim()}: {overview.Characters.Count} character(s) in {realm}." +
                       (overview.Characters.Count > 0 ? " Select one and press Enter world." : "");
    }

    private async Task OnEnterPressed()
    {
        int[] selected = _characters.GetSelectedItems();
        if (selected.Length == 1)
            await EnterWorld(_listed[selected[0]].Slot);
    }

    /// <summary>Connects, logs in and fills the list. Returns false on any failure (shown in the status line).</summary>
    private async Task<bool> ListCharacters(string host, int port, string account, string password)
    {
        if (host.Length == 0 || account.Length == 0 || password.Length == 0)
        {
            _status.Text = "Server, account and password are required.";
            return false;
        }

        _connect.Disabled = true;
        _enter.Disabled = true;
        _characters.Clear();
        _listed.Clear();
        await Disconnect();
        try
        {
            // The log sink runs on the receive thread; GD.Print is safe to call from there.
            _connection = new DaocConnection(_packetLog);
            var session = new ClientSession(_connection);

            _status.Text = $"Connecting to {host}:{port}…";
            await _connection.ConnectAsync(host, port);

            LoginResult login = await session.LoginAsync(account, password);
            if (!login.Success)
            {
                // The server hangs up after a refusal; drop the connection first, or _Process sees
                // it close and replaces this message with "Disconnected".
                await Disconnect();
                _status.Text = $"Login refused: {login.Error}";
                return false;
            }

            // The profile's realm if it has one, else the account's, else the one picked below.
            Realm realm = await session.OpenCharacterScreenAsync();
            if (Current() is { Realm: not Realm.None } p && p.Account == account && p.Host == host)
                realm = p.Realm;
            if (realm == Realm.None)
                realm = (Realm)_realm.GetSelectedId();

            CharacterOverview overview = await session.GetCharactersAsync(realm);
            _session = session;   // before ShowCharacters, which enables Create... from the session's state
            ShowCharacters(overview, realm);
            _signedIn = LoginKey(host, port, account);
            // Pings from here on (OpenDAoC drops a client after 150 s without one, even at the
            // character screen); position updates are added while in the world.
            _keepAlive = new CancellationTokenSource();
            Fire(() => KeepAlive(session, _keepAlive.Token));
            _status.Text = $"{account} on {login.Granted!.ServerNameShort}: {overview.Characters.Count} character(s) in {realm}." +
                           (overview.Characters.Count > 0 ? " Select one and press Enter world." : "");
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or System.Net.Sockets.SocketException
                                      or InvalidDataException or NotSupportedException)
        {
            await Disconnect();
            _status.Text = $"Failed: {e.Message}";
            return false;
        }
        finally
        {
            _connect.Disabled = false;
        }
    }

    /// <summary>Drops the connection and shows the login form with a message.</summary>
    private async Task BackToLogin(string message)
    {
        await Disconnect();
        _quitNotice = null;
        _characters.Clear();
        _listed.Clear();
        Visible = true;
        ApplyPregameWindow();
        PregameFromForm();
        _pregame?.ShowLogin(Current()?.Realm ?? Realm.None);
        _enter.Disabled = true;
        _create.Disabled = true;
        CloseCreation();
        _connect.Disabled = false;
        _status.Text = message;
        Log.Info($"[login] back to login: {message.Replace('\n', ' ')}");
    }

    private async Task KeepAlive(ClientSession session, CancellationToken token)
    {
        try
        {
            await session.KeepAliveAsync(token);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            // The connection is gone; _Process notices and says so.
        }
    }

    public override void _Process(double delta)
    {
        if (_logout is not null)   // not built offline
            _logout.Disabled = _connection is null;
        if (_pregame is not null)   // the form's status line, shown on the pregame screens
            _pregame.Status = _status.Text;
        // At the character screen nothing else is reading, so notice a closed connection here.
        if (_world is null && _connection is not null && _connection.Completion.IsCompleted)
        {
            string reason = _connection.Completion.Exception?.InnerException?.Message ?? "connection closed";
            // Closed just after a quit the server ended (a kick): its last line says why.
            string? why = _quitNotice is not null && Time.GetTicksMsec() - _quitAt < 10_000 ? _quitNotice + "\n" : null;
            Fire(() => BackToLogin($"{why}Disconnected: {reason}"));
        }
    }

    private static string LoginKey(string host, int port, string account) => $"{host}:{port}:{account}";

    // The form as typed now (the port box's text too, before it's applied).
    private string FormKey() =>
        LoginKey(_host.Text.Trim(), int.TryParse(_port.GetLineEdit().Text.Trim(), out int p) ? p : (int)_port.Value, _account.Text.Trim());

    // True when the form names another server, port or account than the open login: its character list is not this form's.
    private bool FormChanged() => _signedIn is not null && FormKey() != _signedIn;

    // An edit to the server, port or account while logged in: the list and Enter world belong to the old login.
    private void OnLoginFieldEdited()
    {
        if (!FormChanged())
            return;
        _characters.Clear();
        _listed.Clear();
        _enter.Disabled = true;
        _status.Text = "Server, port or account changed: press Log in to connect there.";
    }

    private async Task Disconnect()
    {
        _signedIn = null;
        _keepAlive?.Cancel();
        _keepAlive = null;
        _session = null;
        if (_world is not null)
        {
            _world.QueueFree();
            _world = null;
        }

        if (_connection is null)
            return;
        DaocConnection connection = _connection;
        _connection = null;
        await connection.DisposeAsync();
    }

}
