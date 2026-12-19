// SPDX-License-Identifier: GPL-3.0-or-later
//
// CharacterScreen: the install's own pregame screens (PregameScreen: login dialog, realm page, character page) in front
// of the logic here. The code-built form (CharacterScreen.Ui) stays underneath, hidden: the dialog fills it and presses
// its Log in, so saved logins, the Keychain and the headless options (--autologin, --create-check) work as before.
// Without the layouts in the library (make pregame), or headless, the form is the screen as before.

using DaocProtocol.Packets;
using DaocProtocol.Session;
using Godot;

namespace EodClient;

public partial class CharacterScreen
{
    private PregameScreen? _pregame;

    // Called from _Ready once the form and the saved logins are there.
    private void OpenPregame()
    {
        // --pregame-check: build the pages even headless, report what they hold, then quit (exit 1 on a gap).
        bool check = System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--pregame-check") >= 0;
        if ((DisplayServer.GetName() == "headless" && !check) || LibraryDir() is not string library || !PregameScreen.Available(library))
        {
            if (check)
            {
                GD.PrintErr("[pregame] layouts not in the library (make pregame)");
                QuitCleanly(1);
            }
            return;
        }
        _pregame = new PregameScreen(library);
        AddChild(_pregame);
        if (check)
        {
            List<string> gaps = _pregame.Check();
            foreach (string gap in gaps)
                GD.PrintErr($"[pregame] GAP {gap}");
            Log.Print($"[pregame] {gaps.Count} gap(s)");
            QuitCleanly(gaps.Count == 0 ? 0 : 1);
            return;
        }
        _loginUi.Visible = false;
        _pregame.LoginPressed += () =>
        {
            FormFromPregame();
            Fire(OnConnectPressed);
        };
        _pregame.QuitPressed += () => Fire(CloseWindow);
        _pregame.LogoutPressed += () => Fire(() => BackToLogin("Logged out."));
        _pregame.OptionsPressed += () => SettingsDialog.Open(this);
        _pregame.SavedLoginPicked += index =>
        {
            if (index >= _profiles.Count)
                return;
            _profile.Select(index);
            ShowProfile(_profiles[index]);
            PregameFromForm();
        };
        _pregame.RemoveSavedLogin += () =>
        {
            DeleteProfile();
            PregameFromForm();
        };
        _pregame.RealmPicked += realm => Fire(async () =>
        {
            if (realm == _listedRealm && _overview is not null)
                _pregame.ShowCharacters(_overview, realm);
            else
                await ListRealm(realm);
        });
        _pregame.PlayPressed += slot => Fire(() => EnterWorld(slot));
        _pregame.CreatePressed += OpenCreation;
        _pregame.DeletePressed += slot => Fire(() => DeleteCharacter(slot));
        // Settings → Display opened from Options applies here too (the world applies its own).
        ClientSettings.Changed += display =>
        {
            if (display && _world is null && IsInsideTree())
                ClientSettings.ApplyWindowMode();
        };
        PregameFromForm();
        _pregame.ShowLogin(Current()?.Realm ?? Realm.None);
    }

    // The dialog shows the form: the saved login's server, account and password.
    private void PregameFromForm()
    {
        if (_pregame is null)
            return;
        _pregame.SetSavedLogins(_profiles.Select(p => $"{p.Account}@{p.Host}:{p.Port}"));
        string host = _host.Text.Trim();
        _pregame.Server.Text = host.Length == 0 ? "" : $"{host}:{(int)_port.Value}";
        _pregame.Account.Text = _account.Text;
        _pregame.Password.Text = _password.Text;
        _pregame.Save.ButtonPressed = _remember.ButtonPressed;
    }

    // ... and the form takes what was typed in the dialog ("host:port", or a host alone for the default port).
    private void FormFromPregame()
    {
        if (_pregame is null)
            return;
        string server = _pregame.Server.Text.Trim();
        int colon = server.LastIndexOf(':');
        if (colon > 0 && int.TryParse(server[(colon + 1)..], out int port))
        {
            _host.Text = server[..colon];
            _port.Value = port;
        }
        else
        {
            _host.Text = server;
            _port.Value = 10300;
        }
        _port.GetLineEdit().Text = ((int)_port.Value).ToString();
        _account.Text = _pregame.Account.Text.Trim();
        _password.Text = _pregame.Password.Text;
        _remember.ButtonPressed = _pregame.Save.ButtonPressed;
    }

    private async Task DeleteCharacter(int slot)
    {
        if (_session?.State != SessionState.CharacterScreen)
            return;
        string name = _listed.FirstOrDefault(c => c.Slot == slot)?.Name ?? $"slot {slot + 1}";
        try
        {
            CharacterOverview after = await _session.DeleteCharacterAsync(_listedRealm, slot);
            ShowCharacters(after, _listedRealm);
            _status.Text = after.Characters.Any(c => c.Slot == slot) ? $"{name} wasn't deleted." : $"Deleted {name}.";
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
        {
            _status.Text = $"Delete failed: {e.Message}";
        }
    }

    // The login screen's window: the player's own window mode behind the pregame screens (they scale to it), else the
    // form's small window.
    private void ApplyPregameWindow()
    {
        if (_pregame is not null)
            ClientSettings.ApplyWindowMode();
        else
            ClientSettings.ApplyLoginWindow();
    }
}
