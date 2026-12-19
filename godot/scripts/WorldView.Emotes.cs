// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: emotes (S→C 0xF9), as the retail client plays them (daoc-re RE/80 "Emotes"). The server sends 0xF9 to every
// player in range, the emoter included, and the chat line separately. emotes.csv (models/emotes.csv, `mpk figures`) gives
// each emote its anims.csv slot, played once as the figure's "a<slot>" clip (a figure without it falls back to the walk,
// column 0 of its row, as for cast clips), and a spells.csv overlay: its Buildup effect, then its Target effect 2 s later
// (at once without a Buildup), and its Sound Set column 2.
// - Not played on a figure moving faster than 32 units/s (ours: our own by its ground speed last physics frame), nor on one
//   riding, except the horse emotes (slots 129–135), which play on the rider's horse with animsound.csv's horse sound.
// - The horse whistle (67) also plays the emoter's creature sound column 22 (from 0; inferred: the horse row's is Summoned).
// - Smile (47) sets the face's expression channel to 0 for 4 s, Angry (48) to 8 (4 none): morph targets 10 and 9, the mood
//   pair skipped meanwhile (daoc-re 2026-12-05).
// - Then the idle resumes (inferred).
// An ignored player's emotes are dropped (WorldView.Ignore). Not built: siege weapons' load and fire frames (200, 201).

using DaocAssets.Figures;
using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private const float EmoteMaxSpeed = 32;     // units/s
    private const int EmoteSmile = 47, EmoteAngry = 48, EmoteHorseWhistle = 67;
    private const int HorseWhistleSound = 22;   // the creature row's column 22 (counted from 0: the horse's misc08, Summoned)
    private const double MoodSeconds = 4;

    private float _ownSpeed;   // region units/s over the last physics frame
    private bool _ownBackward;  // backing up (a movement key)
    private Dictionary<int, Emote>? _emotes;
    private readonly Dictionary<ushort, int> _moodRuns = [];

    private Emote? EmoteOf(int id)
    {
        if (_emotes is null)
        {
            _emotes = [];
            string path = (_libraryPath ?? "").PathJoin("models").PathJoin("emotes.csv");
            if (Godot.FileAccess.FileExists(path))
                foreach (string line in Godot.FileAccess.GetFileAsString(path).Split('\n').Skip(1))
                {
                    string[] c = line.Trim().Split(',');
                    if (c.Length >= 3 && int.TryParse(c[0], out int e) && int.TryParse(c[1], out int slot) && int.TryParse(c[2], out int spell))
                        _emotes[e] = new Emote(e, c.Length > 3 ? c[3] : "", slot, spell);
                }
        }
        return _emotes.GetValueOrDefault(id);
    }

    private void OnEmote(EmoteAnimation m)
    {
        ushort id = m.ObjectId;
        Entity? e = null;
        if (id != SelfId && !_entities.TryGetValue(id, out e))
            return;
        if (e?.GroundObject == true || EmoteOf(m.Emote) is not { } emote)
        {
            Log.Print($"[emote] {id} emote {m.Emote}: {(e?.GroundObject == true ? "an object (not built)" : "not in emotes.csv")}");
            return;
        }
        if (e is { IsPlayer: true } && IsIgnored(e.Name))
        {
            Log.Print($"[emote] {id} {emote.Name}: from an ignored player, not played");
            return;
        }
        if (MountOf(id) is { HorseAnim: AnimationPlayer horseAnim } mount && AnimSoundOf(emote.Slot) is not null
            && horseAnim.HasAnimation($"a{emote.Slot}"))
        {
            HorseEmote(id, mount, horseAnim, emote.Slot);
            return;
        }
        if (emote.Id == EmoteHorseWhistle)
            FigureSound(id, CreatureSound(id, HorseWhistleSound));
        if (IsRiding(id))
        {
            Log.Print($"[emote] {id} {emote.Name}: riding, not played");
            return;
        }
        bool moving = e is null ? _ownSpeed > EmoteMaxSpeed : e.Moved && Math.Abs(e.MoveSpeed) > EmoteMaxSpeed;
        if (moving)
        {
            Log.Print($"[emote] {id} {emote.Name}: moving ({(e is null ? _ownSpeed : e.MoveSpeed):0} units/s), not played");
            return;
        }
        string clip = emote.Slot > 0 ? PlayCombatClip(id, $"a{emote.Slot}", "walk") : "";
        if (emote.Spell > 0 && SpellVisualOf((ushort)emote.Spell) is { } v)
        {
            if (v.Buildup > 0)
            {
                AddFx(v.Buildup, id, "");
                Later(2, () => AddFx(v.Target, id, ""));
            }
            else
                AddFx(v.Target, id, "");
            if (v.SoundSet > 0)
                SpellSound(id, v.SoundSet, SpellCastSound, stoppable: false);
        }
        if (emote.Id is EmoteSmile or EmoteAngry)
            Mood(id, e, emote.Id == EmoteSmile ? 0 : 8);
        AnimationPlayer? anim = e is null ? _bodyAnim : e.Player;
        Log.Print($"[emote] {id} {emote.Name}: clip {(clip == "" ? "none" : clip)}{(emote.Spell > 0 ? $", spell {emote.Spell}" : "")}" +
            (anim is null ? "" : $" (now {anim.CurrentAnimation} at {anim.CurrentAnimationPosition:0.00} s, playing {anim.IsPlaying()})"));
    }

    // A horse emote (&horse …: slots 129–135) on our own kind of horse (0x4E): its clip once, then its motion clips again,
    // and animsound.csv's creature sound for that clip from the horse's sound row, at its start (ours: on the horse only,
    // not a server steed; the anim set isn't checked).
    private void HorseEmote(ushort id, Mount m, AnimationPlayer anim, int slot)
    {
        string clip = $"a{slot}";
        Animation a = anim.GetAnimation(clip);
        SetLoop(a, Animation.LoopModeEnum.None);
        anim.SpeedScale = 1;
        anim.Play(clip, customBlend: 0.2);
        (m.HorseClip, m.HorseHoldUntil) = (clip, _seconds + a.Length);
        int? column = AnimSoundOf(slot) - 1;   // animsound.csv counts the creature row's sounds from 1 (16 = misc01, Courbette)
        string? sound = column is int c && Audio is GameAudio audio && _soundSets?.Creature(m.HorseModel) is int row
            ? audio.Tables.Creatures.Get(row, c) : null;
        FigureSound(id, sound);
        Log.Print($"[emote] {id} horse {clip} ({a.Length:0.00} s){(sound is null ? "" : $", sound {sound}")}");
    }

    private Dictionary<int, int>? _animSounds;

    private int? AnimSoundOf(int slot)
    {
        if (_animSounds is null)
        {
            string path = System.IO.Path.Combine(_libraryPath ?? "", "sounds", "animsound.csv");
            _animSounds = [];
            if (System.IO.File.Exists(path))
                foreach (string line in System.IO.File.ReadAllLines(path).Skip(1))   // slot,sound (make sounds)
                    if (line.Split(',') is [string sl, string so] && int.TryParse(sl, out int k) && int.TryParse(so, out int v))
                        _animSounds[k] = v;
        }
        return _animSounds.TryGetValue(slot, out int s) ? s : null;
    }

    // A Catacombs figure's face held at an expression for 4 s, then back to none; a later Smile or Angry restarts the time.
    private void Mood(ushort id, Entity? e, int mood)
    {
        Node3D? figure = e is null ? _ownFigure : e.Figure;
        CharacterLook look = e is null ? PlayerLook : e.Look;
        if (figure is null || !IsInstanceValid(figure))
            return;
        FigureLook.SetExpression(figure, look, mood);
        int run = _moodRuns[id] = _moodRuns.GetValueOrDefault(id) + 1;
        Later(MoodSeconds, () =>
        {
            if (_moodRuns.GetValueOrDefault(id) == run && IsInstanceValid(figure))
                FigureLook.SetExpression(figure, look, 4);
        });
    }
}
