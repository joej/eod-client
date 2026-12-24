// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: Development arguments and screenshots: --shots pose sets, --attack, --drop, P to save.

using DaocProtocol.Net;
using DaocProtocol.Packets;
using DaocProtocol.Session;
using DaocProtocol.World;
using Godot;

namespace EodClient;

public partial class WorldView
{
    // Saves the current frame to <progress>/shot_<timestamp>.png. The progress dir is the repo's
    // git-ignored private/progress (where the roadmap/eveofdarkness workflow expects shots), resolved
    // from the library path if given, else from the project directory; only if neither is under the
    // repo does it fall back to Godot's writable user:// dir. The viewport image is only valid after a
    // frame is drawn, so await the post-draw signal first.
    // Developer options for repeatable views of the real client (rendered comparisons):
    //   --campose X Y Z YAW PITCH  start in free-fly with the camera at region coordinates X Y Z,
    //                              looking along YAW (degrees, 0 = north, 90 = east) and PITCH (degrees)
    //   --shot SECONDS[,SECONDS..] save a screenshot (as P does) after that many seconds in the world (each time listed)
    //   --view LABEL               view distance for this run (classic, x1.5, x2, x4), not saved
    private double _shotAt = -1;
    private readonly System.Collections.Generic.Queue<double> _shotTimes = new();

    // Every pose shot: retail's field of view. A pose whose camera stands on the character (a first-person shot matched with retail's, which hides your own body)
    // doesn't show the character: offline, its stand-in capsule (a bright blue back stripe) filled the frame.
    private void HideBodyAtCamera()
    {
        Vector3 d = _camera.GlobalPosition - _body.GlobalPosition;
        d.Y = 0;
        _body.Visible = d.Length() > 3f;
        // Pose shots use retail's fixed field of view, whatever the player's setting, so they compare with retail's.
        _camera.Fov = ClientSettings.RetailFieldOfView;
    }
    private int _viewSetting;

    // --view LABEL: a view distance for this run only (the saved setting is untouched).
    private static int? ViewOverride()
    {
        string[] args = OS.GetCmdlineUserArgs();
        int v = System.Array.IndexOf(args, "--view");
        if (v < 0 || v + 1 >= args.Length)
            return null;
        int idx = System.Array.FindIndex(ClientSettings.ViewDistances, x => x.Label == args[v + 1]);
        return idx >= 0 ? idx : null;
    }
    private void ApplyDevArgs()
    {
        string[] args = OS.GetCmdlineUserArgs();
        ScheduleUiDump();
        LoadProbes();   // --probe FILE (WorldView.Probe)
        LoadFilm();     // --campath FILE, --display FILE (WorldView.Film)
        // --jumps: show the jump points' doorways (the dev overlay's "Jump points" switch).
        if (System.Array.IndexOf(args, "--jumps") >= 0 && !_jumpsVisible)
            _flipJumpsToggle?.Invoke();   // ticks the box, which shows them
        int i = System.Array.IndexOf(args, "--campose");
        if (i >= 0 && i + 5 < args.Length && Floats(string.Join(' ', args[(i + 1)..(i + 6)])) is { Length: 5 } c)
        {
            SetChase(false);
            if (c.Length > 5)
            {
                _camera.Projection = Camera3D.ProjectionType.Orthogonal;
                _camera.KeepAspect = Camera3D.KeepAspectEnum.Width;
                _camera.Size = c[5] * RegionMetresPerUnit;
                _camera.Far = 4000;
                _environment.FogEnabled = false;
            }
            else if (_camera.Projection != Camera3D.ProjectionType.Perspective)
            {
                _camera.Projection = Camera3D.ProjectionType.Perspective;
                _environment.FogEnabled = _fogShare > 0;
            }
            _camera.GlobalPosition = ToGodot(c[0], c[1], c[2]);
            // Godot yaw 0 looks along -Z (north, since DAoC y runs south); DAoC-style yaw turns clockwise.
            _camYaw = -Mathf.DegToRad(c[3]);
            _camPitch = Mathf.DegToRad(c[4]);
            HideBodyAtCamera();
        }
        // --keeps FILE: replay a keep packet file (`mpk keeps`) as if the server had sent it.
        int keepsArg = System.Array.IndexOf(args, "--keeps");
        if (keepsArg >= 0 && keepsArg + 1 < args.Length)
            ReplayKeeps(ResolveArgPath(args[keepsArg + 1]));
        int set = System.Array.IndexOf(args, "--shots");
        int dir = System.Array.IndexOf(args, "--shots-out");
        bool shotSet = set >= 0 && set + 1 < args.Length && dir >= 0 && dir + 1 < args.Length;
        // The window opens focused, so whatever the person types or clicks elsewhere would land here (a stray F10 opened
        // Settings over a shot, Shift+F12 switched the render mode, a click turned a recorded clip purple): a shot run or a
        // recording (Godot's movie maker, --write-movie) or a timed --shot takes no keyboard or mouse.
        if (shotSet || System.Array.IndexOf(args, "--shot") >= 0 || System.Array.IndexOf(args, "--crowd") >= 0 || System.Array.IndexOf(OS.GetCmdlineArgs(), "--write-movie") >= 0)
        {
            GetWindow().SetFlag(Window.Flags.NoFocus, true);
            GetViewport().GuiDisableInput = true;
            SetProcessInput(false);
            SetProcessUnhandledInput(false);
            SetProcessUnhandledKeyInput(false);
        }
        if (shotSet)
        {
            StartPerf(args, ResolveArgPath(args[dir + 1]));   // --perf SECONDS: measure each pose too (WorldView.Perf)
            _ = RunShotSet(ResolveArgPath(args[set + 1]), ResolveArgPath(args[dir + 1]));
        }
        // --travel ZONE opens the travel window, types the zone number and goes (after 2 s and 5 s), to check
        // the window and the jump without a mouse.
        int travelArg = System.Array.IndexOf(args, "--travel");
        if (travelArg >= 0 && travelArg + 1 < args.Length)
        {
            string zoneText = args[travelArg + 1];
            GetTree().CreateTimer(2.0).Timeout += () =>
            {
                TravelDialog dialog = OpenTravel();
                dialog.Filter(zoneText);
                GetTree().CreateTimer(3.0).Timeout += () => { if (IsInstanceValid(dialog)) dialog.GoFirst(); };
            };
        }
        // --attack SECONDS presses the attack key (H) after 2 s and again SECONDS later, to check attack mode (the
        // server's 0x74 answers, drawn weapons, the combat idle) without a keyboard; --shot can catch it drawn.
        // --attack-at SECONDS starts it then instead (e.g. after --target has picked a mob).
        int attackArg = System.Array.IndexOf(args, "--attack");
        int attackAtArg = System.Array.IndexOf(args, "--attack-at");
        double attackAt = attackAtArg >= 0 && attackAtArg + 1 < args.Length && double.TryParse(args[attackAtArg + 1],
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double aAt) ? aAt : 2.0;
        if (attackArg >= 0 && attackArg + 1 < args.Length && double.TryParse(args[attackArg + 1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double attackFor))
            GetTree().CreateTimer(attackAt).Timeout += () =>
            {
                _ = SendAttack(true);
                GetTree().CreateTimer(attackFor).Timeout += () => _ = SendAttack(false);
            };
        // --interact NAME: 3 s after entering, right-click the nearest creature of that name (targets it and talks),
        // as a check of targeting and an NPC's window without a mouse.
        // --keyword WORD: then click that [keyword] in the NPC's window ("A|B": A, then B in the answer).
        int kw = System.Array.IndexOf(args, "--keyword");
        if (kw >= 0 && kw + 1 < args.Length)
            _devKeyword = args[kw + 1];
        // --target NAME|nearest|self: select that creature (the nearest of that name, or the nearest of any) 4 s in, as a
        // click would: to check the target windows. --target-at SECONDS picks another time (after a --command /jump).
        int ta = System.Array.IndexOf(args, "--target");
        if (ta >= 0 && ta + 1 < args.Length)
        {
            string name = args[ta + 1];
            int tat = System.Array.IndexOf(args, "--target-at");
            double targetAt = tat >= 0 && tat + 1 < args.Length && double.TryParse(args[tat + 1], System.Globalization.CultureInfo.InvariantCulture, out double tAt) ? tAt : 4.0;
            GetTree().CreateTimer(targetAt).Timeout += () =>
            {
                if (name == "self")   // --target self: ourselves (GM commands that act on the target)
                {
                    Log.Print($"[target] --target: self (#{SelfId})");
                    SetTarget(SelfId);
                    return;
                }
                ushort found = _entities.Where(kv => kv.Value.Name.Length > 0 && (name == "nearest"
                        || kv.Value.Name.Equals(name, System.StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(kv => kv.Value.Node.Position.DistanceTo(_body.Position)).Select(kv => kv.Key).FirstOrDefault();
                Log.Print(found == 0 ? $"[target] --target: no \"{name}\" in view; nearest: " + string.Join(", ", _entities
                        .OrderBy(kv => kv.Value.Node.Position.DistanceTo(_body.Position)).Take(6)
                        .Select(kv => $"#{kv.Key} \"{kv.Value.Name}\"{(kv.Value.IsPlayer ? " (player)" : "")}"))
                    : $"[target] --target: {_entities[found].Name} (#{found})");
                if (found != 0)
                    SetTarget(found);
            };
        }
        // --train LINE: with --interact TRAINER, raise LINE (a specialisation's name) by one level once the window arrives.
        int trainArg = System.Array.IndexOf(args, "--train");
        if (trainArg >= 0 && trainArg + 1 < args.Length)
            _devTrain = args[trainArg + 1];
        // --buy-sell: with --interact MERCHANT, once its window opens buy the cheapest usable item, appraise it and sell it back.
        _devBuySell = System.Array.IndexOf(args, "--buy-sell") >= 0;
        int ia = System.Array.IndexOf(args, "--interact");
        if (ia >= 0 && ia + 1 < args.Length)
        {
            string name = args[ia + 1];
            // --interact-at SECONDS: later than the default 3 s (after a --command /jump).
            int iat = System.Array.IndexOf(args, "--interact-at");
            double interactAt = iat >= 0 && iat + 1 < args.Length && double.TryParse(args[iat + 1], System.Globalization.CultureInfo.InvariantCulture, out double iAt) ? iAt : 3.0;
            GetTree().CreateTimer(interactAt).Timeout += () =>
            {
                ushort found = _entities.Where(kv => kv.Value.Name.Equals(name, System.StringComparison.OrdinalIgnoreCase))
                    .OrderBy(kv => kv.Value.Node.Position.DistanceTo(_body.Position)).Select(kv => kv.Key).FirstOrDefault();
                Log.Print(found == 0 ? $"[target] --interact: no \"{name}\" in view"
                    : $"[target] --interact: {name} (#{found}), {_entities[found].Node.Position.DistanceTo(_body.Position) / RegionMetresPerUnit:0} units away");
                if (found != 0)
                    (_walkTo, _walkUntil) = (found, _seconds + 30);
            };
        }
        // --object MODEL[,MODEL...] places server objects (0xD9) with those models 300 units apart east of the character
        // (--object-dx N: N units apart instead, negative for west),
        // through the path a server's object takes (OnWorldObject): to check one's look offline.
        int objArg = System.Array.IndexOf(args, "--object");
        if (objArg >= 0 && objArg + 1 < args.Length)
        {
            string[] ids = args[objArg + 1].Split(',');
            int dxArg = System.Array.IndexOf(args, "--object-dx");
            int dx = dxArg >= 0 && dxArg + 1 < args.Length && int.TryParse(args[dxArg + 1], out int d) ? d : 300;
            GetTree().CreateTimer(1).Timeout += () =>
            {
                var p = _world.Position;
                for (int k = 0; k < ids.Length; k++)
                    if (ushort.TryParse(ids[k], out ushort model))
                        OnWorldObject(new ObjectCreate((ushort)(60000 + k), 0, (ushort)p.Z, (uint)(p.X + dx * (k + 1)), (uint)p.Y, model, $"test {model}"));
            };
        }
        // --ui-drag PIXELS: 5 s in, retail's interface-size drag from the top-left corner, PIXELS to the right (synthetic mouse
        // events through the normal input path), to check the live rebuild.
        int uiDrag = System.Array.IndexOf(args, "--ui-drag");
        if (uiDrag >= 0 && uiDrag + 1 < args.Length && float.TryParse(args[uiDrag + 1], out float dragBy))
            GetTree().CreateTimer(5).Timeout += () =>
            {
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = new Vector2(10, 10) });
                Input.ParseInputEvent(new InputEventMouseMotion { Position = new Vector2(10 + dragBy, 10) });
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = new Vector2(10 + dragBy, 10) });
            };
        // --panel-click X Y: 5 s in, a left click (press and release) at window pixel X, Y: e.g. on a dev panel, to check
        // it stays where it is.
        int panelClick = System.Array.IndexOf(args, "--panel-click");
        if (panelClick >= 0 && panelClick + 2 < args.Length && float.TryParse(args[panelClick + 1], out float clickX)
            && float.TryParse(args[panelClick + 2], out float clickY))
            GetTree().CreateTimer(5).Timeout += () =>
            {
                var at = new Vector2(clickX, clickY);
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = at, GlobalPosition = at });
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = at, GlobalPosition = at });
            };
        // --time H[:MM] starts the game clock there (the server's time ignored), to see the sky at that hour; offline too.
        int timeAt = System.Array.IndexOf(args, "--time");
        if (timeAt >= 0 && timeAt + 1 < args.Length)
        {
            string[] hm = args[timeAt + 1].Split(':');
            if (float.TryParse(hm[0], out float hour))
            {
                float minutes = hm.Length > 1 && float.TryParse(hm[1], out float m) ? m : 0;
                (_gameTime, _gameTimeAt, _timeForced, _skyTimeAt, _skyTime) =
                    (new DaocProtocol.Packets.GameTime((uint)((hour * 60 + minutes) * 60_000), 24), _seconds, true, -1, null);
            }
        }
        WeatherArgs(args);   // --weather, --temperature (WorldView.Weather)
        // --light AMBIENT SUN [noshadow]: the two light strengths ApplySkyTime uses (to fit retail shots), and sun shadows off.
        int lightAt = System.Array.IndexOf(args, "--light");
        if (lightAt >= 0 && lightAt + 2 < args.Length && float.TryParse(args[lightAt + 1], System.Globalization.CultureInfo.InvariantCulture, out float la)
            && float.TryParse(args[lightAt + 2], System.Globalization.CultureInfo.InvariantCulture, out float ls))
        {
            (_ambientEnergy, _sunEnergy) = (la, ls);
            if (lightAt + 3 < args.Length && args[lightAt + 3] == "noshadow")
                _sun.ShadowEnabled = false;
            ApplySkyTime();
        }
        // --spell ID: our character casts spell ID on itself (offline too): a 2.5 s cast from 2 s in, then it lands as a hit,
        // to see the spell's effects (WorldView.SpellFx) in a shot or a clip.
        int spellAt = System.Array.IndexOf(args, "--spell");
        if (spellAt >= 0 && spellAt + 1 < args.Length && ushort.TryParse(args[spellAt + 1], out ushort spellId))
        {
            GetTree().CreateTimer(2).Timeout += () => OnSpellCast(new DaocProtocol.Packets.SpellCast(SelfId, spellId, 25));
            GetTree().CreateTimer(4.5).Timeout += () =>
                OnSpellLanded(new DaocProtocol.Packets.SpellEffect(SelfId, spellId, SelfId, 0, false, 1));
        }
        // --style ID MODEL: our character holds weapon MODEL (an objects.csv row) drawn in the right hand at 1 s, then from 2 s
        // makes three styled hits with style ID, 2 s apart (offline too; no defender): the style's swing and its weapon trail
        // (WorldView.Trails) in a shot or a clip.
        int styleAt = System.Array.IndexOf(args, "--style");
        if (styleAt >= 0 && styleAt + 2 < args.Length && ushort.TryParse(args[styleAt + 1], out ushort styleId)
            && ushort.TryParse(args[styleAt + 2], out ushort weapon))
        {
            GetTree().CreateTimer(1).Timeout += () =>
            {
                PlayerWorn = [new WornItem(WornSlot.RightHand, weapon)];
                PlayerActiveWeapons = 0xF0;   // the right hand in use, nothing in the left
                OnAttackModeChanged(true);
            };
            for (int hit = 0; hit < 3; hit++)
                GetTree().CreateTimer(2 + 2 * hit).Timeout += () =>
                {
                    var c = new CombatAnimation(SelfId, 0xFFFF, weapon, 0, styleId, 0, CombatAnimation.StyledHit, 100);
                    OnCombatAnimated(c);
                    if (SelfId == 0 && StyleOf(c).Animation is int swing and > 0)
                        PlayCombatClip(SelfId, swing);   // offline our id is 0, which 0xBC reads as no attacker (no swing)
                };
        }
        // --no-panels hides the dev panels (status, layers, inspect), as F12 does: shots for the site.
        if (System.Array.IndexOf(args, "--no-panels") >= 0)
            _dev.PanelsVisible = false;
        // --hide-interface hides the game interface (as Toggle interface does) from 3 s in: clean shots for a page.
        if (System.Array.IndexOf(args, "--hide-interface") >= 0)
            GetTree().CreateTimer(3).Timeout += () =>
            {
                if (_overlay is { Visible: true })
                    ToggleInterface();
            };
        // --modern-particles draws particles as Settings → Modern particles does (soft), without saving the setting.
        if (System.Array.IndexOf(args, "--modern-particles") >= 0)
            NifParticles.ForceModern = true;
        // --modern-doors moves doors without keyframes as Settings → Modern doors does, without saving the setting.
        if (System.Array.IndexOf(args, "--modern-doors") >= 0)
            _forceModernDoors = true;
        // --door ID[,ID...] toggles those doors locally once their zone is loaded (to see one open in a --shot).
        int doorArg = System.Array.IndexOf(args, "--door");
        if (doorArg >= 0 && doorArg + 1 < args.Length)
            DevToggleDoors(args[doorArg + 1].Split(',').Select(x => uint.TryParse(x, out uint v) ? v : 0).Where(v => v != 0).ToArray());
        // --torch lights the character's torch on entering (to check its look).
        if (System.Array.IndexOf(args, "--torch") >= 0)
            GetTree().CreateTimer(1).Timeout += () => SetTorch(true, announce: true);
        // --elements opens Interface Elements and the command window (to see them in a --shot).
        if (System.Array.IndexOf(args, "--elements") >= 0)
            GetTree().CreateTimer(1).Timeout += () =>
            {
                _showCommand = true;
                ShowElements(true);
            };
        // --pet-try SECONDS: then Passive, Stay, ATTACK and Aggro / Follow a second apart, through the window's own handlers.
        int pt = System.Array.IndexOf(args, "--pet-try");
        if (pt >= 0 && pt + 1 < args.Length && double.TryParse(args[pt + 1], System.Globalization.CultureInfo.InvariantCulture, out double petAt))
        {
            System.Action[] steps =
            [
                () => CommandPet(DaocProtocol.Packets.PetAggression.Passive, DaocProtocol.Packets.PetWalk.None, 0),
                () => CommandPet(DaocProtocol.Packets.PetAggression.None, DaocProtocol.Packets.PetWalk.Stay, 0),
                () => CommandPet(DaocProtocol.Packets.PetAggression.None, DaocProtocol.Packets.PetWalk.None, DaocProtocol.Packets.PetCommand.Attack),
                () => CommandPet(DaocProtocol.Packets.PetAggression.Aggressive, DaocProtocol.Packets.PetWalk.None, 0),
                () => CommandPet(DaocProtocol.Packets.PetAggression.None, DaocProtocol.Packets.PetWalk.Follow, 0),
            ];
            for (int step = 0; step < steps.Length; step++)
                GetTree().CreateTimer(petAt + step).Timeout += steps[step];
        }
        // --macro-run NAME SECONDS: run that macro then, as a quickbar slot holding it would.
        int mr = System.Array.IndexOf(args, "--macro-run");
        if (mr >= 0 && mr + 2 < args.Length && double.TryParse(args[mr + 2], System.Globalization.CultureInfo.InvariantCulture, out double macroAt))
        {
            string macro = args[mr + 1];
            GetTree().CreateTimer(macroAt).Timeout += () => RunMacro(macro);
        }
        // --die-demo (offline): we die at 3 s (the death camera) and are revived at 12 s (back to the home camera).
        if (System.Array.IndexOf(args, "--die-demo") >= 0)
        {
            GetTree().CreateTimer(3).Timeout += Die;
            GetTree().CreateTimer(12).Timeout += Revive;
        }
        // --siege-try SECONDS (live): from then on, use the backpack item named "catapult" (it summons one in a frontier zone),
        // take control of the nearest catapult, target an "admin spawn" NPC (else set a ground target 1500 units ahead), then AIM, FIRE and RELEASE, spaced
        // for a catapult's 10 s arming and 5 s aiming.
        int st = System.Array.IndexOf(args, "--siege-try");
        if (st >= 0 && st + 1 < args.Length && double.TryParse(args[st + 1], System.Globalization.CultureInfo.InvariantCulture, out double siegeAt))
        {
            (double After, System.Action Step)[] steps =
            [
                (0, () =>
                {
                    byte slot = Enumerable.Range(InventorySlot.FirstBackpack, 40).Select(i => (byte)i)
                        .FirstOrDefault(i => _bridge.Inventory[i]?.Name.Contains("catapult", System.StringComparison.OrdinalIgnoreCase) == true);
                    Log.Print($"[siege] --siege-try: use slot {slot} ({_bridge.Inventory[slot]?.Name})");
                    if (slot != 0 && _session is { } session)
                        _ = Send(() => session.UseSlotAsync(slot), "use");
                }),
                (6, () =>
                {
                    ushort found = _entities.Where(kv => kv.Value.Name.Contains("catapult", System.StringComparison.OrdinalIgnoreCase))
                        .OrderBy(kv => kv.Value.Node.Position.DistanceTo(_body.Position)).Select(kv => kv.Key).FirstOrDefault();
                    Log.Print($"[siege] --siege-try: interact #{found}");
                    if (found != 0)
                        Interact(found);
                }),
                (20, () =>
                {
                    // An "admin spawn" in view (the admin host's NPC) is the target; else a ground target 1500 units ahead.
                    ushort npc = _entities.FirstOrDefault(kv => kv.Value.Name == "admin spawn").Key;
                    Log.Print($"[siege] --siege-try: target {(npc != 0 ? $"#{npc}" : "the ground")}");
                    if (npc != 0)
                        SetTarget(npc);
                    else
                        GroundSetCommand(["/groundset", "1500"]);
                }),
                (22, () => CommandSiege(DaocProtocol.Packets.SiegeCommand.Aim)),
                (30, () => CommandSiege(DaocProtocol.Packets.SiegeCommand.Fire)),
                (40, () => CommandSiege(DaocProtocol.Packets.SiegeCommand.Release)),
            ];
            foreach ((double wait, System.Action step) in steps)
                GetTree().CreateTimer(siegeAt + wait).Timeout += step;
        }
        // --social TAB [SECONDS, default 6] (live): open the Community window on that tab (news, guild, alliance, friends, lfguild).
        int so = System.Array.IndexOf(args, "--social");
        if (so >= 0 && so + 1 < args.Length)
        {
            SocialTab tab = args[so + 1].ToLowerInvariant() switch
            {
                "news" => SocialTab.News, "alliance" => SocialTab.Alliance, "friends" => SocialTab.Friends,
                "lfguild" => SocialTab.LookingForGuild, _ => SocialTab.Guild,
            };
            double socialAt = so + 2 < args.Length && double.TryParse(args[so + 2], System.Globalization.CultureInfo.InvariantCulture, out double sAt) ? sAt : 6;
            GetTree().CreateTimer(socialAt).Timeout += () => OpenSocial(tab);
        }
        // --hookpoint-demo (offline, with --keeps): a keep piece's hookpoint markers and a made-up store.
        if (System.Array.IndexOf(args, "--hookpoint-demo") >= 0)
            GetTree().CreateTimer(8).Timeout += HookpointDemo;
        // --social-demo (offline): the Community window with made-up lines (layout check only).
        if (System.Array.IndexOf(args, "--social-demo") >= 0)
            GetTree().CreateTimer(3).Timeout += SocialDemo;
        // --siege-demo (offline): a made-up siege window (layout check only).
        if (System.Array.IndexOf(args, "--siege-demo") >= 0)
            GetTree().CreateTimer(3).Timeout += SiegeDemo;
        // --pet-demo (offline): a made-up pet window (layout check only).
        if (System.Array.IndexOf(args, "--pet-demo") >= 0)
            GetTree().CreateTimer(3).Timeout += PetDemo;
        // --trade-demo (offline): a made-up trade window (layout check only).
        if (System.Array.IndexOf(args, "--trade-demo") >= 0)
            GetTree().CreateTimer(3).Timeout += TradeDemo;
        // --quest-demo (offline) opens a made-up finish window with a reward chosen and fills the journal (to see the
        // layouts in a --shot).
        if (System.Array.IndexOf(args, "--quest-demo") >= 0)
            GetTree().CreateTimer(1).Timeout += QuestDemo;
        // --remove-quest LINE: 25 s after entering, select that journal line and press REMOVE (with --accept-dialogs the
        // client's own question is answered too).
        int rq = System.Array.IndexOf(args, "--remove-quest");
        if (rq >= 0 && rq + 1 < args.Length && byte.TryParse(args[rq + 1], out byte removeLine))
            GetTree().CreateTimer(25).Timeout += () =>
            {
                Log.Print($"[quest] --remove-quest {removeLine}: journal lines {string.Join(", ", _journal.Keys)}");
                if (_journalTree?.GetRoot()?.GetChildren().FirstOrDefault(i => i.GetMetadata(0).AsInt32() == removeLine) is TreeItem item)
                {
                    item.Select(0);
                    RemoveSelectedQuest();
                }
            };
        // --main-menu opens the menu bar's MENU (to see it in a --shot).
        if (System.Array.IndexOf(args, "--main-menu") >= 0)
            GetTree().CreateTimer(1).Timeout += ToggleMainMenu;
        // --stats PAGE opens the stats panel at a page (attributes, inventory, skills, styles, spells, group), as its
        // menu-bar button would; late enough for the server's lists to have arrived.
        int si = System.Array.IndexOf(args, "--stats");
        if (si >= 0 && si + 1 < args.Length && System.Array.FindIndex(StatsTabNames, n => n.Equals(args[si + 1], System.StringComparison.OrdinalIgnoreCase)) is int page and >= 0)
            GetTree().CreateTimer(3).Timeout += () => ToggleStatsPage(page);
        // --move FROM TO (repeatable) moves an item between inventory slots as a drag would, 3 s apart from 5 s after
        // entering: e.g. --move 10 40 --move 40 10 takes the right-hand weapon off and puts it back.
        double moveAt = 5;
        for (int mi = System.Array.IndexOf(args, "--move"); mi >= 0 && mi + 2 < args.Length;
             mi = System.Array.IndexOf(args, "--move", mi + 1))
            if (byte.TryParse(args[mi + 1], out byte from) && ushort.TryParse(args[mi + 2], out ushort to))
            {
                GetTree().CreateTimer(moveAt).Timeout += () => MoveItem(from, to);
                moveAt += 3;
            }
        // --select SLOT [info|repair|craft|salvage|use1|use2] right-clicks an inventory item (the mini_info window) at 4 s,
        // then presses one of its buttons at 6 s: e.g. --select 10 info opens the server's description of the right-hand weapon.
        int sel = System.Array.IndexOf(args, "--select");
        if (sel >= 0 && sel + 1 < args.Length && byte.TryParse(args[sel + 1], out byte selSlot))
        {
            GetTree().CreateTimer(4).Timeout += () => SelectItem(selSlot);
            string action = sel + 2 < args.Length ? args[sel + 2].ToLowerInvariant() : "";
            System.Action? press = action switch
            {
                "info" => () => ItemAction(DetailRequest.InventoryItem), "repair" => () => ItemAction(DetailRequest.Repair),
                "craft" => () => ItemAction(DetailRequest.SelfCraft), "salvage" => () => ItemAction(DetailRequest.Salvage),
                "use1" => () => UseSelected(1), "use2" => () => UseSelected(2), _ => null,
            };
            if (press is not null)
                GetTree().CreateTimer(6).Timeout += press;
        }
        // --select-skill NAME [info] right-clicks that spell or style on its sheet at 5 s (the item window), then presses INFO at 8 s.
        int ss = System.Array.IndexOf(args, "--select-skill");
        if (ss >= 0 && ss + 1 < args.Length)
        {
            string skillName = args[ss + 1];
            GetTree().CreateTimer(5).Timeout += () => SelectSkill(skillName);
            if (ss + 2 < args.Length && args[ss + 2].Equals("info", System.StringComparison.OrdinalIgnoreCase))
                GetTree().CreateTimer(8).Timeout += () => ItemAction(DetailRequest.InventoryItem);
        }
        // --group invite|disband SECONDS (repeatable) presses that Group-page button at that time (after a --target); --accept-dialogs
        // answers every server dialog yes as it arrives (a group invite): together, two clients form a group unattended.
        for (int gr = System.Array.IndexOf(args, "--group"); gr >= 0 && gr + 2 < args.Length; gr = System.Array.IndexOf(args, "--group", gr + 1))
        {
            if (!double.TryParse(args[gr + 2], System.Globalization.CultureInfo.InvariantCulture, out double groupAt))
                continue;
            string what = args[gr + 1].ToLowerInvariant();
            GetTree().CreateTimer(groupAt).Timeout += () =>
            {
                if (what == "invite")
                    GroupSend(() => _session!.InviteToGroupAsync(), "invite");
                else if (what == "disband")
                    GroupSend(() => _session!.DisbandFromGroupAsync(), "disband");
            };
        }
        _acceptDialogs = System.Array.IndexOf(args, "--accept-dialogs") >= 0;
        // --zoom NOTCHES (repeatable) turns the mouse wheel that many notches (negative: in), 1 s apart from 2 s after
        // entering: to check the zoom and first person without a mouse.
        int zoomDelay = 2;
        for (int zi = System.Array.IndexOf(args, "--zoom"); zi >= 0 && zi + 1 < args.Length;
             zi = System.Array.IndexOf(args, "--zoom", zi + 2), zoomDelay++)
            if (float.TryParse(args[zi + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float notches))
                GetTree().CreateTimer(zoomDelay).Timeout += () =>
                {
                    Zoom(notches);
                    Log.Print($"[camera] zoomed {notches:+0;-0} notches: {(_firstPerson ? "first person" : $"{_camDistance / RegionMetresPerUnit:0} units")}");
                };
        // --type TEXT (repeatable) types a line into the chat box and presses Enter, 2 s apart from 3 s after entering: the
        // chat rules (mode switches, %t) as a player meets them.
        int typeDelay = 3;
        for (int ti = System.Array.IndexOf(args, "--type"); ti >= 0 && ti + 1 < args.Length;
             ti = System.Array.IndexOf(args, "--type", ti + 2), typeDelay += 2)
        {
            string typed = args[ti + 1];
            GetTree().CreateTimer(typeDelay).Timeout += () =>
            {
                Log.Print($"[world] dev typed: \"{typed}\"");
                OnChatSubmitted(typed);
            };
        }
        // --emote ID@SECONDS (repeatable) plays emote ID on our own figure at that many seconds after entering, as if the
        // server had sent 0xF9: to check emote playback offline (one emote after another, mid-clip, just after its end).
        for (int ei = System.Array.IndexOf(args, "--emote"); ei >= 0 && ei + 1 < args.Length; ei = System.Array.IndexOf(args, "--emote", ei + 2))
        {
            string[] parts = args[ei + 1].Split('@');
            if (parts.Length == 2 && byte.TryParse(parts[0], out byte emoteId)
                && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double emoteSeconds))
                GetTree().CreateTimer(emoteSeconds).Timeout += () => OnEmote(new DaocProtocol.Packets.EmoteAnimation(SelfId, emoteId));
        }
        // --own-model MODEL@SECONDS / --model-type TYPE@SECONDS (repeatable): as if the server had sent 0xDB / 0x8D for us.
        for (int oi = System.Array.IndexOf(args, "--own-model"); oi >= 0 && oi + 1 < args.Length; oi = System.Array.IndexOf(args, "--own-model", oi + 2))
            if (args[oi + 1].Split('@') is [string om, string ot] && ushort.TryParse(om, out ushort ownModel)
                && double.TryParse(ot, System.Globalization.CultureInfo.InvariantCulture, out double omAt))
                GetTree().CreateTimer(omAt).Timeout += () => OnModelChanged(new DaocProtocol.Packets.ModelChange(SelfId, ownModel, 0, false));
        for (int ti = System.Array.IndexOf(args, "--model-type"); ti >= 0 && ti + 1 < args.Length; ti = System.Array.IndexOf(args, "--model-type", ti + 2))
            if (args[ti + 1].Split('@') is [string tt, string tat] && byte.TryParse(tt, out byte type)
                && double.TryParse(tat, System.Globalization.CultureInfo.InvariantCulture, out double ttAt))
                GetTree().CreateTimer(ttAt).Timeout += () => OnModelTypeChanged(new DaocProtocol.Packets.ModelTypeChange(SelfId, type));
        // --horse ID@SECONDS (repeatable) puts our own figure on horse ID (0: off it) at that many seconds after entering, as
        // if the server had sent 0x4E: to check riding offline.
        for (int hi = System.Array.IndexOf(args, "--horse"); hi >= 0 && hi + 1 < args.Length; hi = System.Array.IndexOf(args, "--horse", hi + 2))
        {
            string[] parts = args[hi + 1].Split('@');
            if (parts.Length == 2 && byte.TryParse(parts[0], out byte horseId)
                && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double horseSeconds))
                GetTree().CreateTimer(horseSeconds).Timeout += () =>
                    OnHorseChanged(new DaocProtocol.Packets.ControlledHorse(SelfId, horseId, 0, 0, 0, 0));
        }
        // --press KEY (repeatable; Godot key names with modifiers, e.g. Tab, Ctrl+Tab, Shift+F1) presses each key in turn
        // through the normal input path, 1 s apart from 6 s after entering (--press-at SECONDS moves the start): to check
        // key handling, such as the targeting keys, headless.
        int pa = System.Array.IndexOf(args, "--press-at");
        double pressAt = pa >= 0 && pa + 1 < args.Length && double.TryParse(args[pa + 1], System.Globalization.CultureInfo.InvariantCulture, out double pAt) ? pAt : 6.0;
        for (int pi = System.Array.IndexOf(args, "--press"); pi >= 0 && pi + 1 < args.Length;
             pi = System.Array.IndexOf(args, "--press", pi + 2), pressAt += 1)
        {
            // FindKeycodeFromString drops a modifier ("Alt+Z" gives Z), so the modifiers are read here.
            string[] parts = args[pi + 1].Split('+');
            Key key = OS.FindKeycodeFromString(parts[^1]);
            foreach (string mod in parts[..^1])
                key |= mod.ToLowerInvariant() switch
                {
                    "alt" => (Key)KeyModifierMask.MaskAlt, "ctrl" => (Key)KeyModifierMask.MaskCtrl,
                    "shift" => (Key)KeyModifierMask.MaskShift, _ => 0,
                };
            GetTree().CreateTimer(pressAt).Timeout += () =>
            {
                Log.Print($"[world] dev pressed: {OS.GetKeycodeString(key)}");
                var down = new InputEventKey
                {
                    Keycode = key & (Key)KeyModifierMask.CodeMask, Pressed = true,
                    ShiftPressed = (key & (Key)KeyModifierMask.MaskShift) != 0, AltPressed = (key & (Key)KeyModifierMask.MaskAlt) != 0,
                    CtrlPressed = (key & (Key)KeyModifierMask.MaskCtrl) != 0,
                };
                Input.ParseInputEvent(down);
                var up = (InputEventKey)down.Duplicate();
                up.Pressed = false;
                Input.ParseInputEvent(up);
            };
        }
        // --command TEXT (repeatable) sends each slash command in turn, 2 s apart from 2 s after entering: e.g.
        // a GM "/jump to X Y Z REGION" to set up a --campose/--shot check somewhere exact.
        int delay = 2;
        for (int ci = System.Array.IndexOf(args, "--command"); ci >= 0 && ci + 1 < args.Length;
             ci = System.Array.IndexOf(args, "--command", ci + 2), delay += 2)
        {
            string command = args[ci + 1];
            GetTree().CreateTimer(delay).Timeout += () =>
            {
                Log.Print($"[world] dev command: {command}");
                if (LocalCommand(command))
                    return;   // the client's own (/loc, /map, /quickbar)
                if (command.StartsWith("/useskill ", System.StringComparison.OrdinalIgnoreCase))
                    UseSkillByName(command["/useskill ".Length..].Trim());   // the client's own command
                else
                    _ = SendTravel(command);
            };
        }
        // --craft ID[,ID...]: from --craft-at SECONDS (default 10) after entering, send each recipe id (C→S 0xED) 15 s
        // apart, so one craft can finish before the next.
        int craftArg = System.Array.IndexOf(args, "--craft");
        if (craftArg >= 0 && craftArg + 1 < args.Length)
        {
            int cat = System.Array.IndexOf(args, "--craft-at");
            double craftAt = cat >= 0 && cat + 1 < args.Length && double.TryParse(args[cat + 1], System.Globalization.CultureInfo.InvariantCulture, out double cAt) ? cAt : 10.0;
            string[] ids = args[craftArg + 1].Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries);
            for (int k = 0; k < ids.Length; k++)
            {
                if (!ushort.TryParse(ids[k], out ushort recipe))
                {
                    GD.PrintErr($"[world] --craft: not a recipe id: {ids[k]}");
                    continue;
                }
                GetTree().CreateTimer(craftAt + 15.0 * k).Timeout += () =>
                {
                    Log.Print($"[world] --craft: {recipe}");
                    if (_session is not null)
                        _ = _session.CraftAsync(recipe);
                };
            }
        }
        // --npc MODEL[:STATE][=NAME][,MODEL...] spawns Albion NPCs with those models 5 m apart in front of the character, through the
        // same path a server's 0xDA takes (OnNpcSpawned): to check a creature as the game draws it, offline.
        int npcArg = System.Array.IndexOf(args, "--npc");
        if (npcArg >= 0 && npcArg + 1 < args.Length)
        {
            string[] models = args[npcArg + 1].Split(',');
            // MODEL:STATE gives it a quest glyph (available, finish, lesson, lore, pending), sent as the server's
            // 0xDA flag bits; =NAME gives it that name (default "npc MODEL").
            for (int k = 0; k < models.Length; k++)
            {
                string[] named = models[k].Split('=', 2);
                string[] part = named[0].Split(':');
                if (!ushort.TryParse(part[0], out ushort model))
                    continue;
                var quest = part.Length > 1 && System.Enum.TryParse(part[1], true, out DaocProtocol.Packets.QuestIndicator q)
                    ? q : DaocProtocol.Packets.QuestIndicator.None;
                byte flags2 = quest switch { DaocProtocol.Packets.QuestIndicator.Available => 0x08, DaocProtocol.Packets.QuestIndicator.Finish => 0x10, _ => 0 };
                byte flags3 = quest switch { DaocProtocol.Packets.QuestIndicator.Lesson => 0x01, DaocProtocol.Packets.QuestIndicator.Lore => 0x02, DaocProtocol.Packets.QuestIndicator.Pending => 0x20, _ => 0 };
                float x = _world.Position.X + 200 * (k - (models.Length - 1) / 2f), y = _world.Position.Y - 300;
                OnNpcSpawned(new DaocProtocol.Packets.NpcCreate((ushort)(60000 + k), 0, 0, (ushort)_world.Position.Z,
                    (uint)x, (uint)y, model, 50, 1, 0x40, named.Length > 1 ? named[1] : $"npc {model}", "") { Flags2 = flags2, Flags3 = flags3 });
            }
        }
        StartCrowdBench(args);   // --crowd N: the crowd benchmark (WorldView.Bench)
        // --corpse SECONDS: that long after entering, the --npc creatures are removed as the server removes a dead NPC
        // (0xA2 type 0), so they lie as corpses; the corpse count is logged then, and 1, 10, 19 and 21 s later.
        int corpseArg = System.Array.IndexOf(args, "--corpse");
        if (npcArg >= 0 && corpseArg >= 0 && corpseArg + 1 < args.Length && double.TryParse(args[corpseArg + 1],
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double corpseAt))
            GetTree().CreateTimer(corpseAt).Timeout += () =>
            {
                for (ushort id = 60000; _entities.ContainsKey(id); id++)
                    OnObjectRemoved(id, DaocProtocol.Packets.RemoveObject.WithDeathEffect);
                // A position update for the first of them 1 s later, as the server sometimes sends after a kill: it must not
                // bring back a capsule (the late-update rule, WorldView.Entities); a second one 6 s later does (a new object).
                foreach (double late in new[] { 1.0, 6.0 })
                    GetTree().CreateTimer(late).Timeout += () =>
                    {
                        OnObjectMoved(new DaocProtocol.Packets.ObjectUpdate(0, 0, 0, 0, (ushort)_world.Position.Z, 60000, 0, 0, 0, 0));
                        Log.Print($"[corpse] update {late:0} s after removal: entity 60000 {(_entities.ContainsKey(60000) ? "back (capsule)" : "absent")}");
                    };
                foreach (double after in new[] { 0.0, 1, 10, 19, 21 })
                    GetTree().CreateTimer(after).Timeout += () =>
                        Log.Print($"[corpse] +{after:0} s: {_corpses.Count} corpses, entities 60000+: {_entities.Keys.Count(k => k >= 60000)}");
            };
        // --drop METRES lifts the character that far once the world is up, to check falling and landing.
        int drop = System.Array.IndexOf(args, "--drop");
        if (drop >= 0 && drop + 1 < args.Length && float.TryParse(args[drop + 1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float metres))
            _dropPending = metres;
        // --drops N: lift it N times, each a second after landing (two big falls kill: OpenDAoC caps one at 99%).
        int drops = System.Array.IndexOf(args, "--drops");
        if (drops >= 0 && drops + 1 < args.Length && int.TryParse(args[drops + 1], out int n))
            (_dropAgain, _dropsLeft) = (_dropPending, n - 1);
        // --motion-log: how far each NPC's own movement between updates lands from where the next update puts it.
        _motionLog = args.Contains("--motion-log");
        // --walkto X Y: run to that region point (auto-run, as the player would); --shot-on-arrival saves a shot there.
        int walk = System.Array.IndexOf(args, "--walkto");
        if (walk >= 0 && walk + 2 < args.Length && float.TryParse(args[walk + 1], System.Globalization.CultureInfo.InvariantCulture, out float wx)
            && float.TryParse(args[walk + 2], System.Globalization.CultureInfo.InvariantCulture, out float wy))
        {
            // --walkto-at SECONDS: start walking then rather than at once (e.g. to move during a cast).
            int wat = System.Array.IndexOf(args, "--walkto-at");
            double walkAt = wat >= 0 && wat + 1 < args.Length && double.TryParse(args[wat + 1], System.Globalization.CultureInfo.InvariantCulture, out double wAt) ? wAt : 0;
            bool shot = args.Contains("--shot-on-arrival");
            if (walkAt <= 0)
                (_walkPoint, _walkUntil, _shotOnArrival) = (ToGodot(wx, wy, 0), _seconds + 300, shot);
            else
                GetTree().CreateTimer(walkAt).Timeout += () =>
                    (_walkPoint, _walkUntil, _shotOnArrival) = (ToGodot(wx, wy, 0), _seconds + 300, shot);
        }
        // --walk-at SECONDS X Y (repeatable): at that time, run to that region point (replacing any walk under way), e.g. down a
        // ramp, then through a doorway, then on inside the dungeon after the region change.
        for (int wa = System.Array.IndexOf(args, "--walk-at"); wa >= 0 && wa + 3 < args.Length; wa = System.Array.IndexOf(args, "--walk-at", wa + 4))
            if (double.TryParse(args[wa + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double walkAtT)
                && float.TryParse(args[wa + 2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float walkAtX)
                && float.TryParse(args[wa + 3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float walkAtY))
                GetTree().CreateTimer(walkAtT).Timeout += () =>
                {
                    if (!IsInstanceValid(this))
                        return;
                    Log.Print($"[world] --walk-at {walkAtT}: running to ({walkAtX}, {walkAtY})");
                    (_walkPoint, _walkUntil, _shotOnArrival) = (ToGodot(walkAtX, walkAtY, 0), _seconds + 300, false);
                };
        // --inspect-at X Y [--inspect-time S, default 8] (repeatable): the inspect readout for that screen point (in pixels of
        // the window), logged, as a left click on it shows it: which model, mesh and material a shot shows there.
        // --list-lights SECONDS: at that time, every light shown in the world (type, range, distance from the camera),
        // logged: what can light a surface besides the sun and the vertex light.
        int ll = System.Array.IndexOf(args, "--list-lights");
        if (ll >= 0 && ll + 1 < args.Length && double.TryParse(args[ll + 1], System.Globalization.CultureInfo.InvariantCulture, out double listAt))
            GetTree().CreateTimer(listAt).Timeout += () =>
            {
                foreach (Light3D l in GetTree().Root.FindChildren("*", nameof(Light3D), true, false).OfType<Light3D>())
                    Log.Print(Inv($"[lights] {l.GetPath()} {l.GetClass()} visible {l.IsVisibleInTree()} energy {l.LightEnergy:0.###} range {(l is OmniLight3D o ? o.OmniRange : l is SpotLight3D sp ? sp.SpotRange : 0):0.#} m, {l.GlobalPosition.DistanceTo(_camera.GlobalPosition):0.#} m from the camera"));
            };
        int it = System.Array.IndexOf(args, "--inspect-time");
        double inspectAt = it >= 0 && it + 1 < args.Length && double.TryParse(args[it + 1], System.Globalization.CultureInfo.InvariantCulture, out double iT) ? iT : 8;
        for (int ii = System.Array.IndexOf(args, "--inspect-at"); ii >= 0 && ii + 2 < args.Length;
             ii = System.Array.IndexOf(args, "--inspect-at", ii + 1))
            if (float.TryParse(args[ii + 1], System.Globalization.CultureInfo.InvariantCulture, out float ix)
                && float.TryParse(args[ii + 2], System.Globalization.CultureInfo.InvariantCulture, out float iy))
                GetTree().CreateTimer(inspectAt).Timeout += () =>
                {
                    Inspect(new Vector2(ix, iy));
                    Log.Print($"[inspect] at {ix:0},{iy:0}: {_dev.InspectText.Replace("\n", " | ")}");
                };
        // --trade-give NAME ITEM [SECONDS, default 20]: hand an inventory item (a slot number, or a word of its name) to the
        // player called NAME, as dragging it onto them does (opens a trade with them). --trade-money COPPER: offer that
        // much once a trade opens. With --accept-dialogs both sides accept once something is offered.
        int tm = System.Array.IndexOf(args, "--trade-money");
        if (tm >= 0 && tm + 1 < args.Length && long.TryParse(args[tm + 1], System.Globalization.CultureInfo.InvariantCulture, out long tradeMoney))
            _devTradeMoney = tradeMoney;
        int tg = System.Array.IndexOf(args, "--trade-give");
        if (tg >= 0 && tg + 2 < args.Length)
        {
            string giveTo = args[tg + 1], what = args[tg + 2];
            double giveAt = tg + 3 < args.Length && double.TryParse(args[tg + 3], System.Globalization.CultureInfo.InvariantCulture, out double gAt) ? gAt : 20;
            GetTree().CreateTimer(giveAt).Timeout += () =>
            {
                ushort id = _entities.FirstOrDefault(p => p.Value.IsPlayer && p.Value.Name.Equals(giveTo, System.StringComparison.OrdinalIgnoreCase)).Key;
                byte slot = byte.TryParse(what, out byte n) ? n : Enumerable.Range(InventorySlot.FirstBackpack, 40).Select(i => (byte)i)
                    .FirstOrDefault(i => _bridge.Inventory[i]?.Name.Contains(what, System.StringComparison.OrdinalIgnoreCase) == true);
                Log.Print($"[trade] --trade-give {giveTo} (id {id}) {what}: slot {slot} ({_bridge.Inventory[slot]?.Name})");
                if (id != 0 && slot != 0)
                    GiveItem(slot, id);
            };
        }
        // --use-item WHAT SECONDS (repeatable): at that time, use the first backpack item whose name contains WHAT (or slot
        // WHAT), as a double-click on it does (C→S 0x71), and log what the backpack holds.
        for (int ui = System.Array.IndexOf(args, "--use-item"); ui >= 0 && ui + 2 < args.Length; ui = System.Array.IndexOf(args, "--use-item", ui + 3))
        {
            string useWhat = args[ui + 1];
            if (!double.TryParse(args[ui + 2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double useAt))
                continue;
            GetTree().CreateTimer(useAt).Timeout += () =>
            {
                if (!IsInstanceValid(this))
                    return;
                byte slot = byte.TryParse(useWhat, out byte n) ? n : Enumerable.Range(InventorySlot.FirstBackpack, 40).Select(i => (byte)i)
                    .FirstOrDefault(i => _bridge.Inventory[i]?.Name.Contains(useWhat, System.StringComparison.OrdinalIgnoreCase) == true);
                Log.Print($"[world] --use-item {useWhat}: slot {slot} ({_bridge.Inventory[slot]?.Name ?? "nothing"}); backpack: " +
                    string.Join(", ", Enumerable.Range(InventorySlot.FirstBackpack, 40).Where(i => _bridge.Inventory[(byte)i] is not null)
                        .Select(i => $"{i} {_bridge.Inventory[(byte)i]!.Name}")));
                if (slot != 0)
                    UseInventorySlot(slot);
            };
        }
        // --quit-at SECONDS: press Quit then, as the player's button does (no stopping first): e.g. while running, to see
        // the server refuse it ("You must be standing still to quit.") and play go on.
        int qa = System.Array.IndexOf(args, "--quit-at");
        if (qa >= 0 && qa + 1 < args.Length && double.TryParse(args[qa + 1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double quitAt))
            GetTree().CreateTimer(quitAt).Timeout += () =>
            {
                if (IsInstanceValid(this) && !_quitting)
                {
                    Log.Print($"[world] --quit-at {quitAt}: pressing Quit");
                    _button.Disabled = true;
                    QuitPressed?.Invoke();
                }
            };
        // --move-item FROM TO SECONDS (repeatable): at that time, move the item in slot FROM to slot TO, as dragging it there
        // does (C→S 0xDD; the server swaps, equips or stacks). E.g. 40 10 = the first backpack item into the right hand.
        for (int mi = System.Array.IndexOf(args, "--move-item"); mi >= 0 && mi + 3 < args.Length;
             mi = System.Array.IndexOf(args, "--move-item", mi + 4))
            if (byte.TryParse(args[mi + 1], out byte moveFrom) && ushort.TryParse(args[mi + 2], out ushort moveTo)
                && double.TryParse(args[mi + 3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double moveItemAt))
                GetTree().CreateTimer(moveItemAt).Timeout += () => MoveItem(moveFrom, moveTo);
        // --drop-item SLOT [--drop-at SECONDS, default 4]: drop that inventory item on the ground, as dragging it out over
        // the world does (with its question; --accept-dialogs answers it).
        int di = System.Array.IndexOf(args, "--drop-item");
        if (di >= 0 && di + 1 < args.Length && byte.TryParse(args[di + 1], out byte dropSlot))
        {
            int dat = System.Array.IndexOf(args, "--drop-at");
            double dropAt = dat >= 0 && dat + 1 < args.Length && double.TryParse(args[dat + 1], System.Globalization.CultureInfo.InvariantCulture, out double dAt) ? dAt : 4;
            GetTree().CreateTimer(dropAt).Timeout += () => DropItem(dropSlot);
        }
        // --cancel-effect NAME [--cancel-at SECONDS, default 20]: cancel the character's effect of that name (C→S 0xF8), as
        // a click on its icon would.
        int ce = System.Array.IndexOf(args, "--cancel-effect");
        if (ce >= 0 && ce + 1 < args.Length)
        {
            string effect = args[ce + 1];
            int cat = System.Array.IndexOf(args, "--cancel-at");
            double cancelAt = cat >= 0 && cat + 1 < args.Length && double.TryParse(args[cat + 1], System.Globalization.CultureInfo.InvariantCulture, out double cAt) ? cAt : 20;
            GetTree().CreateTimer(cancelAt).Timeout += () =>
            {
                var icon = _bridge.Effects.Values.FirstOrDefault(i => i.Name.Equals(effect, System.StringComparison.OrdinalIgnoreCase));
                Log.Print(icon is null ? $"[effects] --cancel-effect: no \"{effect}\"" : $"[effects] cancelling {icon.Name} (tooltip {icon.TooltipId})");
                if (icon is not null && _session is not null)
                    _ = _session.CancelEffectAsync(icon.TooltipId);
            };
        }
        // --map: open the map window; --map-region: on the region map.
        if (args.Contains("--map") || args.Contains("--map-region"))
        {
            _mapRegion = args.Contains("--map-region");
            ToggleMap();
        }
        // --borders: tick the "Zone borders" switch.
        if (args.Contains("--borders") && !_bordersVisible)
            _flipBordersToggle?.Invoke();
        // --release SECONDS: after dying, release that long after (as the Release button).
        int release = System.Array.IndexOf(args, "--release");
        if (release >= 0 && release + 1 < args.Length && double.TryParse(args[release + 1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double after))
            _devReleaseAfter = after;
        // --shot SECONDS[,SECONDS...]: one screenshot at each of those times (e.g. a swing, the reaction, the kill).
        int s = System.Array.IndexOf(args, "--shot");
        if (s >= 0 && s + 1 < args.Length)
        {
            foreach (string t in args[s + 1].Split(','))
                if (double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double at))
                    _shotTimes.Enqueue(at);
            if (_shotTimes.Count > 0)
                _shotAt = _shotTimes.Dequeue();
        }
    }

    // A fixed shot set (--shots FILE --shots-out DIR): each line of FILE is "name X Y Z YAW PITCH"
    // (region units, degrees; '#' starts a comment), or "!open-doors" (every loaded door opens, and the set waits until they are open). The camera visits each pose in turn, the frame
    // is saved as DIR/name.png, and the client quits when the set is done. Run the same set before and
    // after an asset change and compare: the world checked the same way every time, not by walking.
    private async System.Threading.Tasks.Task RunShotSet(string file, string dir)
    {
        DirAccess.MakeDirRecursiveAbsolute(dir);
        var poses = new System.Collections.Generic.List<(string Name, float[] P)>();
        foreach (string raw in System.IO.File.ReadAllLines(file))
        {
            string line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            string[] f = line.Split((char[])[' ', '\t'], System.StringSplitOptions.RemoveEmptyEntries);
            if (f.Length == 6 && Floats(string.Join(' ', f[1..])) is { Length: 5 } c)
                poses.Add((f[0], c));
            // "name X Y Z YAW PITCH ortho=W": an orthographic shot W region units wide (a map tile: fixed scale, no
            // perspective, no fog), so tiles of one height stitch exactly and a pixel maps straight to a location.
            else if (f.Length == 7 && f[6].StartsWith("ortho=", System.StringComparison.Ordinal)
                     && Floats(string.Join(' ', f[1..6]) + " " + f[6]["ortho=".Length..]) is { Length: 6 } co && co[5] > 0)
                poses.Add((f[0], co));
            else if (f is ["!open-doors"])
                poses.Add((f[0], []));   // an action, not a pose: every loaded door opens (as a 0x99 would)
            else
                GD.PrintErr($"[shots] skipped line: {raw}");
        }
        // Let the zone finish loading and settle for a moment first.
        for (int k = 0; k < 10; k++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        foreach ((string name, float[] c) in poses)
        {
            if (name == "!open-doors")
            {
                double longest = 0;
                foreach ((uint id, (Node3D model, string door)) in _zones.Values.SelectMany(z => z.Doors)
                             .Concat(_keepDoors.Select(k => new System.Collections.Generic.KeyValuePair<uint, (Node3D, string)>(k.Key, (k.Value.Model, k.Value.Door)))).ToList())
                {
                    OnDoorChanged(new DoorState(id, DoorState.Open, 0, 0xFF));
                    if (DoorPlayer(model, door) is AnimationPlayer p && p.HasAnimation(door))
                        longest = System.Math.Max(longest, p.GetAnimation(door).Length);
                }
                await ToSignal(GetTree().CreateTimer(longest + 0.5), SceneTreeTimer.SignalName.Timeout);   // until every door is open
                continue;
            }
            SetChase(false);
            if (c.Length > 5)
            {
                _camera.Projection = Camera3D.ProjectionType.Orthogonal;
                _camera.KeepAspect = Camera3D.KeepAspectEnum.Width;
                _camera.Size = c[5] * RegionMetresPerUnit;
                _camera.Far = 4000;
                _environment.FogEnabled = false;
            }
            else if (_camera.Projection != Camera3D.ProjectionType.Perspective)
            {
                _camera.Projection = Camera3D.ProjectionType.Perspective;
                _environment.FogEnabled = _fogShare > 0;
            }
            _camera.GlobalPosition = ToGodot(c[0], c[1], c[2]);
            _camYaw = -Mathf.DegToRad(c[3]);
            _camPitch = Mathf.DegToRad(c[4]);
            HideBodyAtCamera();
            _nextStatus = 0;   // the shot's status text is the pose's, not up to 0.25 s old
            // --hide-interface: hidden for every pose, the first ones included (its timer above fires only at 3 s).
            if (_overlay is { Visible: true } && System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--hide-interface") >= 0)
                ToggleInterface();
            await WaitForZones();   // the zones around the pose, streamed in
            for (int k = 0; k < 4; k++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--list-drawn") >= 0)
                ListDrawnEmpty(name);   // works headless (no frame needed)
            if (name == poses[0].Name)
                await WaitForStillPicture(name);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            Image img = GetViewport().GetTexture().GetImage();
            string path = dir.PathJoin(name + ".png");
            Error err = img.SavePng(path);
            Log.Print(err == Error.Ok ? $"[shots] {name} -> {path}" : $"[shots] {name} failed: {err}");
            await MeasurePose(name, dir);
        }
        Log.Print($"[shots] {poses.Count} shot(s) done");
        // Quit on the next frame, not from inside this async task: quitting mid-continuation aborted Godot on
        // macOS while it shut down (SIGABRT in a mutex during NSApplication terminate, 2026-11-09).
        if (_session is null)
            GetTree().CallDeferred(SceneTree.MethodName.Quit, 0);
        else
            QuitPressed?.Invoke();
    }

    // The first pose of a shot set: until the picture stops changing (under 0.5% of pixels by more than 4 levels
    // between samples 10 frames apart), at most 8 s. The world's light is still settling there (the sky's reflection
    // map, its crossfade): two runs of the same code differed at the first pose only (A8, 2026-12-20). Particles and
    // water keep moving, hence a share, not an exact match. Headless (no picture): no wait.
    private async System.Threading.Tasks.Task WaitForStillPicture(string pose)
    {
        if (DisplayServer.GetName() == "headless")
            return;
        double start = Time.GetTicksMsec() / 1000.0;
        byte[]? before = null;
        float changed = 1;
        while (Time.GetTicksMsec() / 1000.0 - start < 8)
        {
            for (int k = 0; k < 10; k++)
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            Image img = GetViewport().GetTexture().GetImage();
            img.Convert(Image.Format.Rgb8);
            byte[] now = img.GetData();
            if (before is not null && before.Length == now.Length)
            {
                int moved = 0;
                for (int i = 0; i + 2 < now.Length; i += 3)
                    if (System.Math.Abs(now[i] - before[i]) > 4 || System.Math.Abs(now[i + 1] - before[i + 1]) > 4 || System.Math.Abs(now[i + 2] - before[i + 2]) > 4)
                        moved++;
                changed = moved / (now.Length / 3f);
                if (changed < 0.005f)
                    break;
            }
            before = now;
        }
        Log.Print(Inv($"[shots] {pose}: picture settled after {Time.GetTicksMsec() / 1000.0 - start:0.0} s ({changed * 100:0.##}% still changing)"));
    }

    // Like CharacterScreen's paths: relative to the shell's working directory, not godot/.
    private static string ResolveArgPath(string path)
    {
        if (System.IO.Path.IsPathRooted(path)) return path;
        string cwd = OS.GetEnvironment("PWD");
        return System.IO.Path.GetFullPath(System.IO.Path.Combine(string.IsNullOrEmpty(cwd) ? System.IO.Directory.GetCurrentDirectory() : cwd, path));
    }

    private async System.Threading.Tasks.Task SaveScreenshot()
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        Image img = GetViewport().GetTexture().GetImage();

        string dir = ScreenshotDir();
        DirAccess.MakeDirRecursiveAbsolute(dir);
        string stamp = Time.GetDatetimeStringFromSystem().Replace(":", "-").Replace("T", "_");
        string path = dir.PathJoin($"shot_{stamp}.png");
        // Several in one second (--shot 2.3,2.6,…: an effect frame by frame): numbered, not written over each other.
        for (int n = 2; Godot.FileAccess.FileExists(path); n++)
            path = dir.PathJoin($"shot_{stamp}_{n}.png");

        Error err = img.SavePng(path);
        // Show only the file NAME in the overlay, never the full local path: these shots are
        // captured for the eveofdarkness.org panel, and an on-screen "/Users/…" path would have to
        // be cropped out before any could be published. The full path still goes to the console log.
        _note = err == Error.Ok ? $"   saved {path.GetFile()}" : $"   screenshot failed: {err}";
        if (err == Error.Ok && _session is not null)
            AddChatLine("Taking Screenshot!", ChatType.System, null);   // retail's line (keyboard note, slot 85)
        Log.Print(err == Error.Ok ? $"[world] screenshot -> {path}" : $"[world] screenshot failed: {err}");
    }

    private string ScreenshotDir()
    {
        // 1. Sibling of the library path: <...>/private/library -> <...>/private/progress.
        if (!string.IsNullOrEmpty(_libraryPath))
        {
            string? parent = System.IO.Path.GetDirectoryName(_libraryPath.TrimEnd('/'));
            if (!string.IsNullOrEmpty(parent))
                return parent.PathJoin("progress");
        }

        // 2. Repo's private/progress, found by walking up from the Godot project dir (res://). This is
        //    the usual case for a no-assets launch (no --model): shots still land where the roadmap
        //    and eveofdarkness workflow look for them, not in Godot's hidden user:// dir.
        string projectDir = ProjectSettings.GlobalizePath("res://");
        for (var d = new System.IO.DirectoryInfo(projectDir); d is not null; d = d.Parent)
        {
            string progress = System.IO.Path.Combine(d.FullName, "private", "progress");
            if (System.IO.Directory.Exists(progress))
                return progress;
        }

        // 3. Last resort: Godot's writable user data dir.
        return ProjectSettings.GlobalizePath("user://progress");
    }
}
