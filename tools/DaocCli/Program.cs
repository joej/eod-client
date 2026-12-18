// SPDX-License-Identifier: GPL-3.0-or-later
//
// Headless client against a DAoC server (client protocol 1.127): login, character list, and
// optionally create, delete, or enter the world and stay connected.
//
//   DAOC_PASSWORD=... dotnet run --project tools/DaocCli -- <host> <account>
//       [--port 10300] [--realm albion|midgard|hibernia]
//       [--check-name <Name> | --create <Name> [--class <id>] | --delete <slot> | --enter <slot> [--goto <zone>] [--stay <seconds>]]
//       [--idle <seconds> [--no-keepalive]] [--log | --hex] [--quit-checks]
//       [--cmd "<text>"]... [--probe-hookpoints <keepId> <componentId>]
//
// --realm is used when the account has no realm yet (or may use all realms); default albion.
// --create makes a level 1 Briton Armsman (Albion), Norseman Warrior (Midgard) or Celt Hero (Hibernia) in the first free slot; --delete removes
// the character in a slot (0-9) of the account's realm. Both list the characters again afterwards.
// --check-name asks the server whether a new character may take a name (0xCB → 0xCC: free, not allowed, taken);
// --create asks the same first, as the retail client does, and stops (exit 2) unless the name is free.
// --enter puts the character in a slot into the world and keeps the session alive for --stay
// seconds (default 10), reports what arrived, then logs out with /quit (about 20 s). --goto then
// moves the character to the middle of a zone (src/DaocProtocol/World/zones.tsv) with the GM
// command /jump, so the account must be a GM. --log prints every packet's code and length,
// --hex the whole packet (never the login request). --idle waits at the character screen first;
// with --no-keepalive it sends no pings there (OpenDAoC disconnects after 150 s without one).
// --quit-checks (with --enter, on a player account: GMs have no quit timer) runs the Godot client's
// quit path four ways: quit and wait; quit and move (the quit is called off); quit again;
// quit while running. It prints the server's chat lines and sitting state as they arrive.
// --cmd (repeatable, with --enter) sends a slash command after entering (and after --goto) and prints the chat
// and system lines, door states (0x99) and objects (0xD9) that arrive in the next 2 s. Three are ours, not slash
// commands: "!jumppoint ID" uses a jump point (0x90) and prints the landing and heading, "!interact NAME" talks to an NPC seen by that name (0x7A), "!use SLOT" uses an inventory slot (0x71), "!spam NAME SECONDS" interacts every 50 ms, "!door ID [close]" sends a door click (0x99) for that id, "!target OID" selects an object (0xB0), "!dismount" gets off a steed (0xC8), "!heading H" sends one 0xBA turning to H (0-4095), "!buy ITEM [COUNT]" buys from the open merchant window (0x78), "!give NAME SLOT" hands an item to an NPC (0xDD). "/jump to X Y Z REGION" goes through the session's jump, so the
// client follows the move (the server would otherwise be sent the old position). --probe-hookpoints (with --enter)
// asks a keep component for its free hookpoints (C→S 0x6F response 1 → S→C 0x65), then selects each of those and
// of ids 0-37, 65, 97 and 129 (response 2 → 0x65, then the store 0x63) and prints one line per hookpoint: its items
// and prices, or "no reply" after 3 s. Requests are 1.1 s apart (the retail client allows one interact a second).
// The password is read from DAOC_PASSWORD so it stays out of command lines and shell history.
// Exit codes: 0 login granted, 2 login denied, 1 any other failure.

using System.Net.Sockets;
using DaocProtocol.Characters;
using DaocProtocol.Net;
using DaocProtocol.Packets;
using DaocProtocol.Session;

if (args.Length < 2)
{
    Console.Error.WriteLine(Usage);
    return 1;
}

string host = args[0];
string account = args[1];
// A bad or missing option value prints the usage line and exits 1, as a missing argument does.
string? Value(string name)
{
    int i = Array.IndexOf(args, name);
    if (i < 0)
        return null;
    if (i + 1 < args.Length)
        return args[i + 1];
    Console.Error.WriteLine($"{name} needs a value.\n{Usage}");
    Environment.Exit(1);
    return null;
}
string Value2(int i)
{
    if (i + 1 < args.Length)
        return args[i + 1];
    Console.Error.WriteLine($"{args[i]} needs a value.\n{Usage}");
    Environment.Exit(1);
    return "";
}
int? Int(string name)
{
    if (Value(name) is not string v)
        return null;
    if (int.TryParse(v, out int n))
        return n;
    Console.Error.WriteLine($"{name} needs a number, not '{v}'.\n{Usage}");
    Environment.Exit(1);
    return null;
}

int port = Int("--port") ?? 10300;
bool hex = args.Contains("--hex");
bool quitChecks = args.Contains("--quit-checks");
bool log = hex || args.Contains("--log");
var clock = System.Diagnostics.Stopwatch.StartNew();
Realm realmChoice = Realm.Albion;
if (Value("--realm") is string realmName && !Enum.TryParse(realmName, ignoreCase: true, out realmChoice))
{
    Console.Error.WriteLine($"--realm must be albion, midgard or hibernia, not '{realmName}'.\n{Usage}");
    return 1;
}
string? createName = Value("--create");
string? checkName = Value("--check-name");
int? deleteSlot = Int("--delete");
int? enterSlot = Int("--enter");
int? gotoZone = Int("--goto");
int staySeconds = Int("--stay") ?? 10;
var commands = new List<string>();
for (int ci = Array.IndexOf(args, "--cmd"); ci >= 0; ci = Array.IndexOf(args, "--cmd", ci + 1))
    commands.Add(Value2(ci));
(ushort Keep, ushort Component)? probe = null;
if (Array.IndexOf(args, "--probe-hookpoints") is int pi and >= 0)
{
    if (pi + 2 >= args.Length || !ushort.TryParse(args[pi + 1], out ushort pk) || !ushort.TryParse(args[pi + 2], out ushort pc))
    {
        Console.Error.WriteLine($"--probe-hookpoints needs a keep id and a component id.\n{Usage}");
        return 1;
    }
    probe = (pk, pc);
}
int idleSeconds = Int("--idle") ?? 0;
bool keepAliveOn = !args.Contains("--no-keepalive");
string? password = Environment.GetEnvironmentVariable("DAOC_PASSWORD");
if (string.IsNullOrEmpty(password))
{
    Console.Error.WriteLine("DAOC_PASSWORD is not set");
    return 1;
}

// Each session step times out on its own (ClientSession.ReplyTimeout); only connecting needs a deadline here.
using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
await using var connection = new DaocConnection(
    quitChecks ? new PacketLog(QuitWatch, hex: true) : log ? new PacketLog(Console.WriteLine, hex) : null);
var session = new ClientSession(connection);
var npcs = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);   // NPC names seen (0xDA), for !interact
byte merchantWindow = MerchantWindowType.Normal;   // the last merchant window's type, for !buy
using var stopKeepAlive = new CancellationTokenSource();
Task keepAlive = Task.CompletedTask;

try
{
    await connection.ConnectAsync(host, port, connectTimeout.Token);
    Console.WriteLine($"connected to {host}:{port}");

    LoginResult login = await session.LoginAsync(account, password);
    if (!login.Success)
    {
        Console.WriteLine($"login denied: {login.Error}");
        return 2;
    }
    Console.WriteLine($"login granted: account {login.Granted!.AccountName} on {login.Granted.ServerNameShort} (server type {login.Granted.ServerType})");

    Realm realm = await session.OpenCharacterScreenAsync();
    Console.WriteLine($"session id {connection.SessionId}, account realm: {realm}");
    if (keepAliveOn)
        keepAlive = session.KeepAliveAsync(stopKeepAlive.Token);
    if (idleSeconds > 0)
        await Idle(TimeSpan.FromSeconds(idleSeconds));
    if (realm == Realm.None)
        realm = realmChoice;

    CharacterOverview overview = await session.GetCharactersAsync(realm);
    Print(realm, overview);

    if (checkName is not null)
    {
        Console.WriteLine($"name {checkName}: {await session.CheckNameAsync(checkName)}");
    }
    else if (createName is not null)
    {
        if (realm is Realm.None)
            throw new ArgumentException("--create needs a realm: --realm albion|midgard|hibernia.");
        int slot = CharacterDraft.FreeSlot(overview) ?? throw new ArgumentException($"No free slot in {realm}.");
        // +10 STR, DEX and CON on the race's starting stats spend exactly the 30 points. Albion: Briton (race 1)
        // Armsman (2); Midgard: Norseman (5) Warrior (22); Hibernia: Celt (9) Hero (44). With start_as_base_class (OpenDAoC's
        // default) they are stored as Fighter, Viking and Guardian.
        // --class N: another class id (eCharacterClass; e.g. 9 Infiltrator, 23 Shadowblade, 49 Nightshade) on the same race.
        (byte race, byte defaultClass) = realm switch { Realm.Albion => ((byte)1, (byte)2), Realm.Midgard => ((byte)5, (byte)22), _ => ((byte)9, (byte)44) };
        CharacterStats start = CharacterRules.Race(race)!.Base;
        var draft = new CharacterDraft { Realm = realm, Race = race, ClassId = (byte)(Int("--class") ?? defaultClass), Name = createName } with
        {
            Stats = start with { Strength = (byte)(start.Strength + 10), Dexterity = (byte)(start.Dexterity + 10), Constitution = (byte)(start.Constitution + 10) },
        };
        if (draft.Problems() is { Count: > 0 } problems)
            throw new ArgumentException(string.Join(" ", problems));
        // Asks whether the name is free first, as the retail client does, and stops (exit 2) unless it is.
        CreateOutcome outcome = await CharacterCreation.SubmitAsync(session, draft.ToNewCharacter(slot));
        if (outcome.Name != NameCheckResult.Free)
        {
            Console.WriteLine($"name {createName}: {outcome.Name}; nothing created");
            return 2;
        }
        Print(realm, outcome.Overview!);
        Console.WriteLine(outcome.Created is null
            ? "create refused by the server (not in the list afterwards)"
            : $"created: start rule {outcome.Rule}{(outcome.Notice is null ? "" : ": " + outcome.Notice)}");
    }
    else if (deleteSlot is int slot)
    {
        Print(realm, await session.DeleteCharacterAsync(realm, slot));
    }
    else if (enterSlot is int enter)
    {
        WorldPosition world = await session.EnterWorldAsync(realm, enter);
        PositionAndObjectId p = world.Position;
        Console.WriteLine($"in world: object id {p.ObjectId}, region {p.RegionId}, zone {world.Zone.Id} ({world.Zone.Name}), " +
                          $"x {p.X} y {p.Y} z {p.Z}, heading {p.Heading}");
        if (gotoZone is int zoneId)
        {
            DaocProtocol.World.Zone target = DaocProtocol.World.Zones.All.FirstOrDefault(z => z.Id == zoneId)
                ?? throw new ArgumentException($"No zone {zoneId} in zones.tsv.");
            (float cx, float cy) = target.Centre;
            WorldPosition moved = await session.JumpAsync(target.RegionId, cx, cy, p.Z);
            PositionAndObjectId m = moved.Position;
            Console.WriteLine($"jumped: region {m.RegionId}, zone {moved.Zone.Id} ({moved.Zone.Name}), x {m.X} y {m.Y} z {m.Z}");
        }
        foreach (string command in commands)
            await Command(command);
        if (probe is { } hp)
            await ProbeHookpoints(hp.Keep, hp.Component);
        if (quitChecks)
            await QuitChecks(realm, enter);
        else
            await StayInWorld(TimeSpan.FromSeconds(staySeconds));
    }

    return 0;
}
catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException or SocketException
                              or InvalidDataException or ArgumentException or NotSupportedException or QuitRefusedException)
{
    Console.Error.WriteLine($"failed: {e.Message}");
    return 1;
}
finally
{
    stopKeepAlive.Cancel();
    // A keep-alive that failed (connection gone) has nothing more to report.
    await keepAlive.ContinueWith(_ => { }, TaskScheduler.Default);
}

// Waits at the character screen without reading; fails if the server closes the connection.
async Task Idle(TimeSpan idle)
{
    Console.WriteLine($"idling {idle.TotalSeconds:0} s at the character screen, {(keepAliveOn ? "with" : "without")} pings…");
    var started = DateTime.UtcNow;
    Task finished = await Task.WhenAny(connection.Completion, Task.Delay(idle));
    if (finished == connection.Completion)
        throw new IOException($"disconnected after {(DateTime.UtcNow - started).TotalSeconds:0} s at the character screen");
    Console.WriteLine("  still connected");
}

// Drains what the server sends while the keep-alive runs, then quits cleanly; fails if the
// connection drops.
async Task StayInWorld(TimeSpan stay)
{
    using var stop = new CancellationTokenSource(stay);
    var counts = new Dictionary<byte, int>();
    var started = DateTime.UtcNow;
    var nextReport = started.AddSeconds(30);
    try
    {
        while (true)
        {
            ServerPacket packet = await connection.ReceiveAsync(stop.Token);
            counts[packet.Code] = counts.GetValueOrDefault(packet.Code) + 1;
            if (log && packet.Code == PlayerHeading.Code)   // another player turning on the spot (T100's watcher)
            {
                PlayerHeading turn = PlayerHeading.Parse(packet.Payload);
                Console.WriteLine($"  {(DateTime.UtcNow - started).TotalSeconds:0.0} s: 0xBA session {turn.SessionId} heading {turn.HeadingOnly}");
            }
            if (DateTime.UtcNow >= nextReport)
            {
                Console.WriteLine($"  {(DateTime.UtcNow - started).TotalSeconds:0} s: still connected, " +
                                  $"{counts.Values.Sum()} packets, {counts.GetValueOrDefault(PingRequest.ReplyCode)} ping replies");
                nextReport = nextReport.AddSeconds(30);
            }
        }
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
    }

    Console.WriteLine($"stayed {stay.TotalSeconds:0} s: {counts.Values.Sum()} packets received, " +
                      $"{counts.GetValueOrDefault(PingRequest.ReplyCode)} ping replies; by code: " +
                      string.Join(" ", counts.OrderBy(c => c.Key).Select(c => $"{c.Key:X2}×{c.Value}")));

    // The heartbeat keeps running through the server's quit timer.
    var quitStarted = DateTime.UtcNow;
    Console.WriteLine("quitting (/quit)…");
    CharacterOverview? back = await session.QuitAsync();
    Console.WriteLine($"quit after {(DateTime.UtcNow - quitStarted).TotalSeconds:0} s; " +
                      (back is null ? "the server ended the game" : $"back at the character screen ({back.Characters.Count} character(s))"));
}

// --quit-checks: the four quit cases from docs/code-review-2026-11.md, driven the way the Godot
// client's LeaveWorld does it (QuitAsync with a cancel token; on movement, stop waiting: the server
// stands the character up and calls the quit off when its X/Y changes).
async Task QuitChecks(Realm realm, int slot)
{
    Step("1. /quit and stand still");
    await TimedQuit();

    WorldPosition w = await Reenter();
    Step("2. /quit, then move after 5 s");
    using (var interrupt = new CancellationTokenSource())
    {
        Task<CharacterOverview?> quit = session.QuitAsync(interrupt.Token);
        await Task.Delay(TimeSpan.FromSeconds(5));
        await Walk(w, seconds: 1);
        interrupt.Cancel();
        await Swallow(quit);
    }
    await StillInWorld(TimeSpan.FromSeconds(30));

    Step("3. /quit again after the cancelled one");
    await TimedQuit();

    w = await Reenter();
    Step("4. /quit while running");
    using (var interrupt = new CancellationTokenSource())
    {
        Task running = Walk(w, seconds: 3);
        await Task.Delay(TimeSpan.FromSeconds(1));
        Task<CharacterOverview?> quit = session.QuitAsync(interrupt.Token);
        await running;
        interrupt.Cancel();
        await Swallow(quit);
    }
    await StillInWorld(TimeSpan.FromSeconds(30));

    Step("leaving: /quit standing still");
    await TimedQuit();

    async Task TimedQuit()
    {
        long started = clock.ElapsedMilliseconds;
        CharacterOverview? back = await session.QuitAsync();
        Note($"0xA4 after {(clock.ElapsedMilliseconds - started) / 1000.0:0.0} s; " +
             (back is null ? "the server ended the game" : "back at the character screen"));
    }

    async Task<WorldPosition> Reenter()
    {
        WorldPosition entered = await session.EnterWorldAsync(realm, slot);
        Note($"back in the world at x {entered.Position.X} y {entered.Position.Y}");
        await Task.Delay(TimeSpan.FromSeconds(3));   // let the entry burst settle
        return entered;
    }

    // Runs east at run speed (191 units/s), an update every 0.2 s as retail does, then stops.
    async Task Walk(WorldPosition from, double seconds)
    {
        PositionAndObjectId p = from.Position;
        Note($"running {seconds:0} s");
        for (double t = 0.2; t <= seconds + 0.01; t += 0.2)
        {
            await session.MoveToAsync(p.X + (float)(191 * t), p.Y, p.Z, 1024, speed: 191);
            await Task.Delay(200);
        }
        await session.MoveToAsync(p.X + (float)(191 * seconds), p.Y, p.Z, 1024, speed: 0);
        Note("stopped");
    }

    // Reads what arrives for a while (the log prints chat); a 0xA4 here means the quit went ahead.
    async Task StillInWorld(TimeSpan wait)
    {
        using var stop = new CancellationTokenSource(wait);
        try
        {
            while (true)
                if ((await connection.ReceiveAsync(stop.Token)).Code == QuitReply.Code)
                    throw new IOException("0xA4 arrived: the quit was not called off");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        Note($"no 0xA4 in {wait.TotalSeconds:0} s: still in the world");
    }

    static async Task Swallow(Task t)
    {
        try { await t; }
        catch (OperationCanceledException) { }
        catch (QuitRefusedException refused) { Console.WriteLine($"  {refused.Message}"); }   // e.g. quit while running
    }
}

// --cmd: a slash command, then 2 s of the server's chat and system lines. "/jump to X Y Z REGION" uses JumpAsync.
async Task Command(string command)
{
    foreach (ServerPacket skipped in session.TakeSkipped())   // the world entry's NPCs, for !interact
        Remember(skipped);
    string[] words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (words.Length == 6 && words[0] == "/jump" && words[1] == "to"
        && float.TryParse(words[2], System.Globalization.CultureInfo.InvariantCulture, out float jx)
        && float.TryParse(words[3], System.Globalization.CultureInfo.InvariantCulture, out float jy)
        && float.TryParse(words[4], System.Globalization.CultureInfo.InvariantCulture, out float jz)
        && ushort.TryParse(words[5], out ushort jregion))
    {
        Note($"> {command}");
        WorldPosition moved = await session.JumpAsync(jregion, jx, jy, jz);
        PositionAndObjectId m = moved.Position;
        Note($"jumped: region {m.RegionId}, zone {moved.Zone.Id} ({moved.Zone.Name}), x {m.X} y {m.Y} z {m.Z}");
    }
    else if (words is ["!jumppoint", var zp] && ushort.TryParse(zp, out ushort zonePointId))
    {
        // "!jumppoint ID": use a jump point (C→S 0x90) as walking through its doorway does, and print the landing.
        Note($"> jump point {zonePointId}");
        WorldPosition moved = await session.UseJumpPointAndFollowAsync(zonePointId);
        PositionAndObjectId m = moved.Position;
        Note($"landed: region {m.RegionId}, zone {moved.Zone.Id} ({moved.Zone.Name}), x {m.X} y {m.Y} z {m.Z}, heading {m.Heading}");
    }
    else if (words is ["!door", var did, ..] && uint.TryParse(did, out uint doorId))
    {
        // "!door ID [close]": a door click (C→S 0x99) for that id, as the client sends it.
        bool open = words.Length < 3 || words[2] != "close";
        Note($"> door request {doorId} {(open ? "open" : "close")}");
        await session.RequestDoorAsync(doorId, open);
    }
    else if (words.Length >= 2 && words[0] == "!interact")
    {
        // "!interact NAME": talk to the NPC of that name (C→S 0x7A), as a click on it does; it must be in range.
        string name = string.Join(' ', words[1..]);
        if (npcs.TryGetValue(name, out ushort npcId))
        {
            Note($"> interact {name} (#{npcId})");
            await session.InteractAsync(npcId);
        }
        else
            Note($"> interact {name}: not seen (NPCs seen: {string.Join(", ", npcs.Keys.Take(20))})");
    }
    else if (words.Length >= 3 && words[0] == "!spam" && double.TryParse(words[^1], System.Globalization.CultureInfo.InvariantCulture, out double spamSeconds))
    {
        // "!spam NAME SECONDS": interact with that NPC every 50 ms for SECONDS (a load check), then count the replies.
        string name = string.Join(' ', words[1..^1]);
        if (!npcs.TryGetValue(name, out ushort spamId))
        {
            Note($"> spam {name}: not seen");
            return;
        }
        Note($"> spam {name} (#{spamId}) every 50 ms for {spamSeconds} s");
        int sent = 0, lines = 0;
        var until = DateTime.UtcNow.AddSeconds(spamSeconds);
        var replies = new Dictionary<string, int>();
        while (DateTime.UtcNow < until)
        {
            await session.InteractAsync(spamId);
            sent++;
            await Collect(TimeSpan.FromMilliseconds(50), p =>
            {
                if (p.Code == ChatMessage.Code && ChatMessage.Parse(p.Payload).Text is string t && t.Contains(name))
                {
                    lines++;
                    replies[t] = replies.GetValueOrDefault(t) + 1;
                }
                return false;
            }, quiet: true);
        }
        Note($"  sent {sent} interacts, {lines} lines naming {name}: {string.Join("; ", replies.Select(r => $"{r.Value}x {r.Key}"))}");
    }
    else if (words is ["!use", var us] && byte.TryParse(us, out byte useSlot))
    {
        // "!use SLOT": use that inventory slot (C→S 0x71), as a double-click on the item does (backpack 40-79).
        Note($"> use slot {useSlot}");
        await session.UseSlotAsync(useSlot);
    }
    else if (words is ["!heading", var hs] && ushort.TryParse(hs, out ushort turnTo))
    {
        // "!heading H": one 0xBA turning to H (0-4095) and nothing else: the session's own heading stays, so its next
        // 0xA9 turns back. It asks /gloc right after, which shows whether the server took the 0xBA.
        Note($"> heading {turnTo} (0xBA only)");
        await connection.SendAsync(HeadingUpdate.Code, HeadingUpdate.Payload(connection.SessionId, 0, turnTo, 0, 0, 100));
        await session.SendCommandAsync("/gloc");   // at once, before the keep-alive's next 0xA9
    }
    else if (words is ["!dismount"])
    {
        // "!dismount": get off a steed (C→S 0xC8), as retail's /dismount does.
        Note("> dismount");
        await session.DismountAsync();
    }
    else if (words is ["!at", var ax, var ay, var az] && float.TryParse(ax, System.Globalization.CultureInfo.InvariantCulture, out float atX)
        && float.TryParse(ay, System.Globalization.CultureInfo.InvariantCulture, out float atY)
        && float.TryParse(az, System.Globalization.CultureInfo.InvariantCulture, out float atZ))
    {
        // "!at X Y Z": report this position (0xA9) from now on: after the admin host moved the character at login, so the
        // keep-alive doesn't send the old one back.
        Note($"> at {atX} {atY} {atZ}");
        await session.MoveToAsync(atX, atY, atZ, session.World?.Position.Heading ?? 0);
    }
    else if (words is ["!buy", var bi, ..] && ushort.TryParse(bi, out ushort buyItem))
    {
        // "!buy ITEM [COUNT]": buy from the merchant window last opened (C→S 0x78; ITEM = page × 30 + index, as listed).
        byte buyCount = words.Length > 2 && byte.TryParse(words[2], out byte bc) ? bc : (byte)1;
        Note($"> buy item {buyItem} x{buyCount}");
        await session.BuyAsync(buyItem, buyCount, merchantWindow);
    }
    else if (words.Length >= 3 && words[0] == "!give" && ushort.TryParse(words[^1], out ushort giveSlot))
    {
        // "!give NAME SLOT": hand the item in that slot to the NPC of that name (C→S 0xDD to 1000 + its object id), as
        // dragging the item onto it does.
        string name = string.Join(' ', words[1..^1]);
        if (npcs.TryGetValue(name, out ushort giveTo))
        {
            Note($"> give slot {giveSlot} to {name} (#{giveTo})");
            await session.MoveItemAsync((ushort)(1000 + giveTo), giveSlot);
        }
        else
            Note($"> give to {name}: not seen");
    }
    else if (words is ["!target", var tid] && ushort.TryParse(tid, out ushort targetId))
    {
        // "!target OID": select an object (C→S 0xB0), e.g. a door from a 0xD9 line, before a command like /door kill.
        Note($"> target {targetId}");
        await session.SetTargetAsync(targetId);
    }
    else
    {
        Note($"> {command}");
        await session.SendCommandAsync(command);
    }
    await Collect(TimeSpan.FromSeconds(2), _ => false);
}

// NPCs by name (from 0xDA), for "!interact NAME".
void Remember(ServerPacket packet)
{
    if (packet.Code == NpcCreate.Code)
    {
        NpcCreate n = NpcCreate.Parse(packet.Payload);
        npcs[n.Name] = n.ObjectId;
    }
}

// Reads for up to `wait`, printing chat and system lines, until `done` accepts a packet (returned) or time runs out (null).
async Task<ServerPacket?> Collect(TimeSpan wait, Func<ServerPacket, bool> done, bool quiet = false)
{
    using var stop = new CancellationTokenSource(wait);
    try
    {
        while (true)
        {
            ServerPacket packet = await connection.ReceiveAsync(stop.Token);
            Remember(packet);
            if (packet.Code == CharacterJump.Code)
            {
                // Moved by the server (a GM or the admin host): follow it, or the next 0xA9 would put us back.
                WorldPosition moved = session.ApplyJump(CharacterJump.Parse(packet.Payload));
                Note($"  moved by the server (0x04): x {moved.Position.X} y {moved.Position.Y} z {moved.Position.Z}");
            }
            if (quiet)
            {
                if (done(packet))
                    return packet;
                continue;
            }
            if (packet.Code == ChatMessage.Code)
            {
                ChatMessage m = ChatMessage.Parse(packet.Payload);
                Note($"  chat {m.Type}: {m.Text}");
            }
            else if (packet.Code == Riding.Code)
            {
                Riding ride = Riding.Parse(packet.Payload);
                Note($"  riding (0xC8): rider {ride.RiderId} steed {ride.SteedId} {(ride.Mount ? "mounts" : "dismounts")}, seat {ride.Seat}");
            }
            else if (packet.Code == MerchantPage.Code)
            {
                MerchantPage page = MerchantPage.Parse(packet.Payload);
                merchantWindow = page.WindowType;
                foreach (MerchantItem item in page.Items)
                    Note($"  merchant item {page.Page * 30 + item.Index}: {item.Name}, {item.Price} copper");
            }
            else if (packet.Code == InventoryUpdate.Code)
            {
                foreach ((byte slot, InventoryItem item) in InventoryUpdate.Parse(packet.Payload).Items)
                    Note($"  inventory slot {slot}: {(item.IsEmpty ? "(empty)" : item.Name)}");
            }
            else if (packet.Code == DoorState.Code)
            {
                DoorState d = DoorState.Parse(packet.Payload);
                Note($"  door state {d.DoorId}: state {d.State}, sound {d.Sound}, start {d.Start}");
            }
            else if (packet.Code == ObjectCreate.Code)
            {
                // The object's name, then (for a door) a non-zero byte and its u32 door id: shown as the raw tail.
                ObjectCreate o = ObjectCreate.Parse(packet.Payload);
                Note($"  object {o.ObjectId} '{o.Name}' model {o.Model} at {o.X},{o.Y},{o.Z}; payload {Convert.ToHexString(packet.Payload)}");
            }
            if (done(packet))
                return packet;
        }
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
        return null;
    }
}

// --probe-hookpoints: the component's free hookpoints (0x6F response 1 → 0x65), then each hookpoint's store
// (response 2 → 0x65, 0x63), 1.1 s apart.
async Task ProbeHookpoints(ushort keep, ushort component)
{
    Step($"hookpoints of keep {keep}, component {component}");
    long lastSent = 0;
    async Task Send(ushort response, ushort index)
    {
        long wait = lastSent + 1100 - clock.ElapsedMilliseconds;
        if (wait > 0)
            await Task.Delay((int)wait);
        await connection.SendAsync(KeepComponentInteract.Code, KeepComponentInteract.Payload(keep, component, response, index));
        lastSent = clock.ElapsedMilliseconds;
    }

    await Send(KeepComponentInteract.ShowHookpoints, 0);
    IReadOnlyList<byte> free = [];
    if (await Collect(TimeSpan.FromSeconds(3), p => p.Code == KeepHookpoints.Code) is { } listed)
    {
        KeepHookpoints h = KeepHookpoints.Parse(listed.Payload);
        free = h.Free;
        Note($"0x65: keep {h.KeepId}, component {h.ComponentId}, {h.Free.Count} free, selected {h.Selected}: " +
             string.Join(" ", h.Free));
    }
    else
        Note("0x65: no reply");

    IEnumerable<int> fixedIds = Enumerable.Range(0, 38).Concat([65, 97, 129]);
    foreach (int id in free.Select(b => (int)b).Union(fixedIds).Order())
    {
        await Send(KeepComponentInteract.SelectHookpoint, (ushort)id);
        string? cleared = null;
        ServerPacket? store = await Collect(TimeSpan.FromSeconds(3), p =>
        {
            if (p.Code == KeepHookpoints.Code)
                cleared = $"0x65 selected {KeepHookpoints.Parse(p.Payload).Selected}";
            return p.Code == HookpointStore.Code;
        });
        if (store is null)
        {
            Note($"hookpoint {id} (0x{id:X2}){(free.Contains((byte)id) ? " [free]" : "")}: no reply{(cleared is null ? "" : $" ({cleared})")}");
            continue;
        }
        HookpointStore s = HookpointStore.Parse(store.Payload);
        Note($"hookpoint {id} (0x{id:X2}){(free.Contains((byte)id) ? " [free]" : "")}: 0x63 says hookpoint {s.HookpointId}, " +
             $"{s.Items.Count} item(s)" + (s.Items.Count == 0 ? "" : ": " +
             string.Join(", ", s.Items.Select(i => $"{i.Name} {i.Price}"))));
    }
}

void Step(string what) => Console.WriteLine($"\n[{clock.Elapsed.TotalSeconds,6:0.0}] === {what}");
void Note(string what) => Console.WriteLine($"[{clock.Elapsed.TotalSeconds,6:0.0}]     {what}");

// Packet-log sink for --quit-checks: chat in and out (0xAF), stand/sit requests (0xC7) and the
// sitting byte of 0xAD (byte 2 of the payload), nothing else.
void QuitWatch(string line)
{
    // "S→C [AF] <hex>"
    if (line.Length < 9)
        return;
    string dir = line[..3], code = line[5..7];
    if (code is not ("AF" or "AD" or "A4" or "C7"))
        return;   // includes 0xA7, which the log never writes as hex
    byte[] bytes = Convert.FromHexString(line[9..]);
    if (dir == "S→C" && code == "AF")
    {
        ChatMessage m = ChatMessage.Parse(bytes.AsSpan(3));
        Note($"S→C chat {m.Type} (0x{(byte)m.Type:X2}): {m.Text}");
    }
    else if (dir == "S→C" && code == "AD" && bytes.Length > 5)
        Note($"S→C 0xAD status: sitting {bytes[5]}");
    else if (dir == "S→C" && code == "A4")
        Note("S→C 0xA4 quit");
    else if (dir == "C→S" && code is "AF" or "C7")
        Note($"C→S 0x{code} {Convert.ToHexString(bytes.AsSpan(10, bytes.Length - 12))}");
}

static void Print(Realm realm, CharacterOverview overview)
{
    Console.WriteLine($"{realm}: {overview.Characters.Count} character(s), flags 0x{overview.Flags:X}");
    foreach (CharacterSummary c in overview.Characters)
        Console.WriteLine($"  slot {c.Slot}: {c.Name}, level {c.Level} {c.RaceName} {c.ClassName}, {c.Location}");
}

partial class Program
{
    private const string Usage = "usage: DAOC_PASSWORD=... DaocCli <host> <account> [--port 10300] [--realm albion|midgard|hibernia] [--create <Name> [--class <id>] | --delete <slot> | --enter <slot> [--goto <zone>] [--stay <seconds>]] [--idle <seconds> [--no-keepalive]] [--log | --hex] [--quit-checks] [--cmd \"<text>\"]... [--probe-hookpoints <keepId> <componentId>]";
}
