// SPDX-License-Identifier: GPL-3.0-or-later
//
// CharacterScreen: opening the creation screen (CreationScreen) over the character list, and the create itself
// (DaocProtocol CharacterCreation: name check, create, the realm's list read back). The class the server stored tells
// its start rule (C1), kept per login profile so the next creation can say "Begins as a Fighter" before the create.

using DaocProtocol.Characters;
using DaocProtocol.Packets;
using DaocProtocol.Session;
using Godot;

namespace EodClient;

public partial class CharacterScreen
{
    private Control _loginUi = null!;
    private Button _create = null!;
    private CreationScreen? _creation;
    private CharacterOverview? _overview;   // the listed realm's characters, for a free slot

    private void OpenCreation()
    {
        if (_session?.State == SessionState.CharacterScreen)
            OpenCreation(_listedRealm, []);
    }

    private void OpenCreation(Realm realm, string[] devArgs)
    {
        if (_creation is not null || LibraryDir() is not string library)
            return;
        _creation = new CreationScreen(library, realm, Current()?.StartRule ?? StartRule.Unknown);
        if (_session is not null)
            _creation.Submit = SubmitCreation;
        _creation.Cancelled += CloseCreation;
        _creation.RealmChosen += other => Fire(async () =>
        {
            CloseCreation();
            await ListRealm(other);
            if (_listedRealm == other)
                OpenCreation();
        });
        AddChild(_creation);
        _loginUi.Visible = false;
        if (_pregame is not null)
            _pregame.Visible = false;
        if (devArgs.Length > 0)
        {
            _creation.ApplyDevArgs(devArgs);
            int shot = Array.IndexOf(devArgs, "--shot");
            if (shot >= 0 && shot + 1 < devArgs.Length)
                _ = ShotAndQuit(System.IO.Path.GetFullPath(devArgs[shot + 1]));
        }
    }

    private void CloseCreation()
    {
        _creation?.QueueFree();
        _creation = null;
        if (_pregame is not null)
            _pregame.Visible = true;
        else
            _loginUi.Visible = true;
    }

    // Null when created (the screen closes and the list shows the new character); else what to tell the player.
    private async Task<string?> SubmitCreation(CharacterDraft draft)
    {
        if (_session?.State != SessionState.CharacterScreen)
            return "Not at the character screen any more.";
        if (_overview is null || CharacterDraft.FreeSlot(_overview) is not int slot)
            return $"{draft.Realm} has no free slot (10 characters).";
        CreateOutcome outcome;
        try
        {
            outcome = await CharacterCreation.SubmitAsync(_session, draft.ToNewCharacter(slot));
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
        {
            return $"Create failed: {e.Message}";
        }
        if (outcome.Name != NameCheckResult.Free)
            return outcome.Name == NameCheckResult.Taken ? $"{draft.Name} is taken." : $"{draft.Name} isn't allowed on this server.";
        if (outcome.Overview is { } after)
            ShowCharacters(after, draft.Realm);
        if (outcome.Created is not { } created)
            return "The server didn't create the character (it doesn't say why).";
        if (Current() is LoginProfile p && outcome.Rule != StartRule.Unknown && p.StartRule != outcome.Rule)
        {
            LoginProfiles.Save(p with { StartRule = outcome.Rule });
            _profiles = LoginProfiles.All();
        }
        CloseCreation();
        if (_overview is not null)
            _pregame?.ShowCharacters(_overview, _listedRealm, created.Slot);
        int row = _listed.FindIndex(c => c.Slot == created.Slot);
        if (row >= 0)
        {
            _characters.Select(row);
            _enter.Disabled = false;
        }
        _status.Text = $"Created {created.Name}." + (outcome.Notice is string notice ? $" {notice}" : "");
        return null;
    }

    // --shot FILE with --creation: a picture of the screen once the stage and figure are drawn, then quit.
    private async Task ShotAndQuit(string path)
    {
        await ToSignal(GetTree().CreateTimer(2.0), SceneTreeTimer.SignalName.Timeout);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        GetViewport().GetTexture().GetImage().SavePng(path);
        Log.Print($"[creation] saved {path}");
        GetTree().Quit();
    }
}
