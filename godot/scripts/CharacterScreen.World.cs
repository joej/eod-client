// SPDX-License-Identifier: GPL-3.0-or-later
//
// CharacterScreen: Entering, moving between and leaving the world: the WorldView for each zone, /goto, quitting.

using DaocProtocol.Net;
using DaocProtocol.Packets;
using DaocProtocol.Session;
using Godot;

namespace EodClient;

public partial class CharacterScreen
{
    /// <summary>Enters the world with the character in <paramref name="slot"/> and switches to the 3D view.</summary>
    private async Task<bool> EnterWorld(int slot)
    {
        if (_session is null || _connection is null)
            return false;
        if (FormChanged())
        {
            _status.Text = "Server, port or account changed: press Log in to connect there.";
            return false;
        }

        _connect.Disabled = true;
        _enter.Disabled = true;
        try
        {
            _status.Text = "Entering the world…";
            CharacterSummary? entered = _listed.FirstOrDefault(c => c.Slot == slot);
            // The game's window mode and size, then the loading screen (the character list's region until the server
            // says), both before the server is asked: its answers take seconds on a busy machine, and a window changed
            // while the world builds shows nothing until the next (slow) frame (owner 2026-12-24/25: the window went
            // blank after Play, and the loading screen came, went, came back).
            // Where the time goes between Play and the game, one line per entry (owner 2026-12-25: 2 s before the
            // loading screen showed).
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var marks = new List<string>();
            void Mark(string what) => marks.Add($"{what} {clock.Elapsed.TotalSeconds:F2}");
            ClientSettings.ApplyWindowMode();
            Mark("window");
            ShowLoading(entered?.Region ?? 1, 0.05);
            Mark("screen built");
            await DrawnFrames(2);
            Mark("screen drawn");
            WorldPosition world = await _session.EnterWorldAsync(_listedRealm, slot);
            Mark("server");
            _playerModel = entered is null ? (ushort)0 : PlayerModel.Id(entered.Model);
            (_playerLevel, _playerRealm, _playerName) = (entered?.Level ?? 1, _listedRealm, entered?.Name ?? "");
            _playerLook = entered?.Look ?? default;
            _playerWorn = entered?.Worn ?? [];
            _playerHoodUp = entered?.HoodUp ?? false;
            _playerActiveWeapons = entered?.ActiveWeapons ?? 0xFF;
            if (entered is not null && Current() is LoginProfile p && p.Account == _account.Text.Trim())
            {
                LoginProfiles.Save(p with { Realm = _listedRealm, Character = entered.Name });
                _profiles = LoginProfiles.All();
            }
            if (Option(OS.GetCmdlineUserArgs(), "--goto") is int gotoZone)
                world = await GoTo(world, gotoZone);

            // The region's loading screen, drawn before the world is built (building holds the frame: on a busy
            // machine for many seconds, with nothing on screen), then kept up while the zones around us come in.
            if (world.Position.RegionId != (entered?.Region ?? 1))
                _loading?.SetRegion(world.Position.RegionId);
            ShowLoading(world.Position.RegionId, 0.2);
            await DrawnFrames(2);
            ShowWorld(world);
            Mark("world built");
            Visible = false;
            await CoverUntilReady(_world!, 0.3);
            Mark("ready");
            Log.Info($"[entry] seconds after Play: {string.Join(", ", marks)}");
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or ArgumentException)
        {
            _status.Text = $"Failed to enter the world: {e.Message}";
            HideLoading();
            ClientSettings.ApplyLoginWindow();
            _connect.Disabled = false;
            return false;
        }
    }

    /// <summary>
    /// Moves the character to the middle of <paramref name="zoneId"/> before the world is shown (no
    /// view is draining yet, so the session sees the server's answer). A refused or failed move
    /// leaves the character where it entered, with a line saying why.
    /// </summary>
    private async Task<WorldPosition> GoTo(WorldPosition from, int zoneId)
    {
        DaocProtocol.World.Zone? zone = DaocProtocol.World.Zones.All.FirstOrDefault(z => z.Id == zoneId);
        if (zone is null || _session is null)
        {
            GD.PrintErr($"--goto: no zone {zoneId} in zones.tsv");
            return from;
        }
        // The converter writes a landing spot where the middle is a bad place (a city: its first gate).
        (float x, float y, float z, string where) = TravelDialog.Target(zone, ZonesDir(), from.Position.Z);
        Log.Print($"--goto {zoneId}: jumping to {where} in {zone.Name} (region {zone.RegionId})");
        try
        {
            // Z is the server's to keep until the view snaps the body onto the ground and reports it.
            return await _session.JumpAsync(zone.RegionId, x, y, z);
        }
        catch (Exception e) when (e is TimeoutException or IOException or InvalidDataException)
        {
            GD.PrintErr($"--goto {zoneId}: {e.Message}");
            return _session.World ?? from;
        }
    }

    /// <summary>
    /// Shows the world at <paramref name="world"/>, replacing the current view. Called on entry and
    /// again whenever the server moves the character to another zone or region: each view holds one
    /// zone's terrain and objects.
    /// </summary>
    private void ShowWorld(WorldPosition world)
    {
        WorldView? old = _world;
        _world = NewWorldView(world, offline: false);
        if (old is not null && IsInstanceValid(old))
        {
            _world.KeptCamera = old.CameraNow;
            (_playerWorn, bool helmHidden, _playerHoodUp, _playerActiveWeapons) = old.GearNow;
            (_world.PlayerWorn, _world.PlayerHoodUp, _world.PlayerActiveWeapons) = (_playerWorn, _playerHoodUp, _playerActiveWeapons);
            _world.KeptHelmHidden = helmHidden;
        }
        _world.QuitPressed += () => Fire(() => LeaveWorld());
        _world.BackToLoginPressed += () => Fire(() => BackToLogin("Disconnected."));
        _world.Relocated += moved => CallDeferred(MethodName.ShowWorldDeferred, moved.Zone.Id);
        _world.RegionChanging += region => Fire(() => FollowRegionChange(region));
        _world.QuitArrived += reply => Fire(() => FinishQuit(reply));
        WorldView view = _world;
        view.MovedIntoUnbuilt += () => Fire(() => CoverWhileBuilding(view));
        old?.QueueFree();
        GetTree().Root.AddChild(_world);
    }

    // Relocated fires while the old view dispatches a packet; swap views outside that call.
    private void ShowWorldDeferred(int zoneId)
    {
        if (_session?.World is WorldPosition world && world.Zone.Id == zoneId)
            ShowWorld(world);
    }

    private async Task FollowRegionChange(ushort region)
    {
        if (_session is null)
            return;
        ShowLoading(region, 0.05);
        try
        {
            WorldPosition world = await _session.ChangeRegionAsync();
            Log.Info($"[world] region change: now in {world.Zone.Name} (zone {world.Zone.Id}, region {world.Position.RegionId})");
            // Draw the screen before the new zone is built (that takes a moment and holds the frame).
            if (world.Position.RegionId != region)
                _loading?.SetRegion(world.Position.RegionId);
            _loading?.SetProgress(0.3);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            // Headless nothing is drawn and frame_post_draw never comes: waiting for it left the old view running (in
            // the old region, sending its old position under the new region's number) for the rest of the session.
            if (DisplayServer.GetName() != "headless")
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (OS.GetCmdlineUserArgs().Contains("--loading-shot") && LibraryDir() is string lib)
            {
                // Dev: the loading screen as drawn, next to the other progress shots.
                string dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(lib.TrimEnd('/'))!, "progress");
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, $"shot_{Time.GetDatetimeStringFromSystem().Replace(":", "-").Replace("T", "_")}_loading.png");
                Log.Print($"[loading] screenshot -> {path} ({GetViewport().GetTexture().GetImage().SavePng(path)})");
            }
            ShowWorld(world);
            await CoverUntilReady(_world!, 0.3, hide: false);
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or InvalidOperationException)
        {
            HideLoading();
            await BackToLogin($"Region change failed: {e.Message}");
            return;
        }
        HideLoading();
    }

    // Keep the loading screen up while the zones around the arrival point build (faster behind it), as retail shows the
    // bar until the place is ready; at most 30 s. Then take it down (unless the caller does).
    private async Task CoverUntilReady(WorldView view, double from, bool hide = true)
    {
        view.BehindLoadingScreen = true;
        ulong until = Time.GetTicksMsec() + 30_000;
        // A few frames first: the new view decides which zones it wants in its own frame loop.
        for (int frames = 0; IsInstanceValid(view) && (frames < 3 || !view.ZonesReady) && Time.GetTicksMsec() < until; frames++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (IsInstanceValid(view))
                _loading?.SetProgress(from + (1 - from) * view.ZoneLoadProgress);
        }
        if (IsInstanceValid(view))
            view.BehindLoadingScreen = false;
        _loading?.SetProgress(1);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        // The world's first frames behind the screen: the first draw of every new material prepares its shader and can
        // take seconds, with nothing new on screen (owner 2026-12-24: the loading screen, then nothing, then the game).
        // Up until a few frames have really been drawn (ours).
        if (DisplayServer.GetName() != "headless")
            for (int i = 0; i < 3 && IsInstanceValid(view); i++)
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        if (hide)
            HideLoading();
    }

    // A move within the region to where the zones aren't built (a release, a bind recall, a teleport): the region's
    // loading screen until the zones around the arrival point are in, built in bigger slices behind it, as on entering
    // a region (owner 2026-12-20: after a release the world assembled in view for many seconds). Whether retail shows
    // one here isn't known (ours). At most 30 s.
    private async Task CoverWhileBuilding(WorldView view)
    {
        if (_loading is not null || !IsInstanceValid(view))
            return;   // a region change's screen is up already
        ShowLoading(view.RegionId, 0.3);
        view.BehindLoadingScreen = true;
        ulong started = Time.GetTicksMsec(), until = started + 30_000;
        Log.Print("[loading] moved by the server into zones not built: loading screen up");
        while (IsInstanceValid(view) && !view.ZonesReady && Time.GetTicksMsec() < until)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (IsInstanceValid(view))
                _loading?.SetProgress(0.3 + 0.7 * view.ZoneLoadProgress);
        }
        if (IsInstanceValid(view))
            view.BehindLoadingScreen = false;
        _loading?.SetProgress(1);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        HideLoading();
        Log.Print($"[loading] zones in after {(Time.GetTicksMsec() - started) / 1000.0:0.0} s: loading screen down");
    }

    // The loading screen shown while the server moves the character to another region (LoadingScreen).
    private LoadingScreen? _loading;

    /// <summary>Waits until <paramref name="count"/> frames have been drawn (processed only, when headless).</summary>
    private async Task DrawnFrames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (DisplayServer.GetName() != "headless")
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }
    }

    private void ShowLoading(ushort region, double progress)
    {
        if (_loading is null)
        {
            _loading = LoadingScreen.Create(LibraryDir(), region);
            GetTree().Root.AddChild(_loading);
        }
        _loading.SetProgress(progress);
    }

    private void HideLoading()
    {
        _loading?.QueueFree();
        _loading = null;
    }

    /// <summary>
    /// A world view for <paramref name="world"/>, with the zone's converted files: from --zones (the
    /// zone the server put us in), else the explicit --zone/--terrain files.
    /// </summary>
    private WorldView NewWorldView(WorldPosition world, bool offline)
    {
        string[] a = OS.GetCmdlineUserArgs();
        string? zoneCsv = ResolvedPath(a, "--zone"), terrain = ResolvedPath(a, "--terrain"), note = "";
        if ((zoneCsv is null ? ZonesDir() : null) is string zonesDir)
        {
            string dir = System.IO.Path.Combine(zonesDir, $"zone{world.Zone.Id:D3}");
            zoneCsv = System.IO.Path.Combine(dir, "zone.csv");
            terrain = System.IO.Path.Combine(dir, "terrain.glb");
            if (!System.IO.File.Exists(zoneCsv))
            {
                note = $"zone {world.Zone.Id} ({world.Zone.Name}) is not converted: flat ground (make zone{world.Zone.Id})";
                zoneCsv = terrain = null;
            }
        }
        var view = new WorldView
        {
            AssetsNote = note, PlayerModel = _playerModel, PlayerLook = _playerLook, PlayerLevel = _playerLevel, PlayerRealm = _playerRealm, PlayerName = _playerName,
            PlayerWorn = _playerWorn, PlayerHoodUp = _playerHoodUp, PlayerActiveWeapons = _playerActiveWeapons, ZonesDir = ZonesDir(),
            PacketLogging = (() => _packetLog.Enabled, on => _logPackets.ButtonPressed = on),
        };
        view.Init(offline ? null : _connection, offline ? null : _session, world, ResolvedPath(a, "--model"),
            zoneCsv, LibraryDir(), terrain);
        if (note.Length > 0)
            Log.Print($"[world] {note}");
        return view;
    }

    /// <summary>
    /// Quits cleanly (/quit, about 20 s) and returns to the character screen. Closing the
    /// connection instead leaves the character link-dead and the account locked for 60 s.
    /// </summary>
    /// <param name="standStill">A quit the client starts itself (--stay, closing the window): first stop any
    /// auto-run or walk and let the stopped 0xA9 go out (within 0.2 s), or the server refuses it as moving.</param>
    private async Task<bool> LeaveWorld(bool standStill = false)
    {
        if (_world is null || _session is null)
            return false;

        WorldView world = _world;
        ClientSession session = _session;
        if (standStill)
        {
            world.StopAutoMovement();
            await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
            if (_world != world || !IsInstanceValid(world))
                return false;
        }
        // The character sits for the server's quit timer. Moving (a new X/Y in 0xA9) stands it up and
        // calls the quit off on the server, so the client only stops waiting.
        using var interrupt = new CancellationTokenSource();
        void OnInterrupted() => interrupt.Cancel();
        world.QuitInterrupted += OnInterrupted;
        world.BeginQuit();
        try
        {
            CharacterOverview? back = await session.QuitAsync(interrupt.Token);
            _status.Text = back is null
                ? "The server ended the game."
                : $"Back at the character screen: {back.Characters.Count} character(s) in {_listedRealm}.";
            ShowCharacterScreen(world);
            return true;
        }
        catch (OperationCanceledException) when (interrupt.IsCancellationRequested)
        {
            // No 0xC7 stand-up: the server has already stood the character up (it would answer
            // "You are not sitting!").
            world.EndQuit("Quit cancelled: you moved.");
            return false;
        }
        catch (QuitRefusedException refused)
        {
            // The server said no (its reason is the chat line it sent, shown once the world drains again):
            // still in the world, so play on rather than close the socket into link death.
            _status.Text = refused.Message;
            Log.Print($"[world] {refused.Message}");
            world.EndQuit("Quit refused by the server (its reason is in chat).");
            return false;
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidOperationException)
        {
            _status.Text = $"Quit failed: {e.Message}";
            ShowCharacterScreen(world);
            return false;
        }
        finally
        {
            world.QuitInterrupted -= OnInterrupted;
        }
    }

    // The server ended a quit we weren't waiting on (sent some other way): list the realm, which also
    // moves the server's connection state to the character screen, and show it.
    private async Task FinishQuit(ServerPacket reply)
    {
        if (_world is not WorldView world || _session is not ClientSession session)
            return;
        _quitNotice = world.LastNotice;
        _quitAt = Time.GetTicksMsec();
        try
        {
            CharacterOverview? back = await session.FinishQuitAsync(reply);
            if (back is not null)
                ShowCharacters(back, _listedRealm);
            _status.Text = back is null
                ? "The server ended the game."
                : $"Back at the character screen: {back.Characters.Count} character(s) in {_listedRealm}.";
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException)
        {
            _status.Text = $"Quit failed: {e.Message}";
        }
        ShowCharacterScreen(world);
    }

    // Leaves the world view for the character screen once the quit has ended.
    private void ShowCharacterScreen(WorldView world)
    {
        _world = null;
        world.QueueFree();
        Visible = true;
        GameAudio.Instance?.PlayMusic("mp3_Title", loop: true);
        ApplyPregameWindow();
        _enter.Disabled = _session?.State != SessionState.CharacterScreen;
    }
}
