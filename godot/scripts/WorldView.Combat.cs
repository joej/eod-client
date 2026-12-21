// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: swings and hit reactions from S→C 0xBC (roadmap M10), as the retail client plays them (daoc-re RE/75 "Combat
// animation from 0xBC", RE/83 "Combat reaction timing"):
// - the attacker swings, unless there is none or the result is 0x14 or more; our own swing shows only when the defender is
//   our current target. The weapon's Combat Stance gives a base canims slot, plus a random 0-2; the dual-wield codes pick
//   the left-hand or both-hands swings.
// - at T the defender reacts: a parry, block or evade by its own weapon, or on a hit (0x0A and up) a flinch (the run
//   flinch on the move), unless it is busy in another clip. T is the swing clip's hit time (ClipHits), 400 ms when that is
//   0, as it is for most clips, or when no swing is shown; a parry, block or evade starts at T minus its own clip's hit
//   time (not before now), so its hit lands on the swing's. Hit sounds play at T.
// - the defender's health % updates its target window; when we are hit with no target, the attacker becomes it
//   (retail: inferred), and it is our last attacker (Shift+Tab).
// The figures carry the clips as "c<slot>" (MonsterTables.CombatSlots); an empty slot falls back to slot 0, as retail's
// does. A style (1-15999) whose styles.csv Animation is set swings that slot instead (an anytime style: its weapon's
// generic row; StyleLooks), and a styled hit draws the weapon trail (WorldView.Trails). Not here yet: ranged (ready, aim,
// fire, the arrow), the set's No Flinch flag.

using DaocProtocol.Packets;
using Godot;

namespace EodClient;

public partial class WorldView
{
    private ushort _lastAttacker;
    private bool _runningForward;
    private bool _holdMoving;   // our body's clip (the run flinch) keeps playing on the move

    private void OnCombatAnimated(CombatAnimation c)
    {
        int? healthBefore = c.DefenderId == SelfId ? _vitals?.HealthPercent
            : _entities.TryGetValue(c.DefenderId, out Entity? was) ? was.Health : null;
        if (_entities.TryGetValue(c.DefenderId, out Entity? defender))
        {
            defender.Health = c.DefenderHealth;
            TargetDown(c.DefenderId, c.DefenderHealth);
        }
        if (c.DefenderId == SelfId && c.AttackerId != 0)
        {
            _lastAttacker = c.AttackerId;
            if (_target == 0 && _entities.ContainsKey(c.AttackerId))
                SetTarget(c.AttackerId, examine: false);
        }

        string swing = "";
        if (c.Swings && !c.IsRanged && (c.AttackerId != SelfId || c.DefenderId == _target))
        {
            // A style with its own Animation swings that canims slot; otherwise the stance's swings, one of three.
            int styleSwing = c.StyleId > 0 ? StyleOf(c).Animation : 0;
            int slot = styleSwing > 0 ? styleSwing : c.Style switch
            {
                CombatAnimation.LeftHand => 25,
                CombatAnimation.BothHands => 28,
                _ => SwingBase(FigureLook.Stance(GearPath, c.WeaponModel)),
            } + (int)(GD.Randi() % 3);
            swing = PlayCombatClip(c.AttackerId, slot);
        }
        double hit = ClipHits.SwingSeconds(swing == "" ? null : AnimOf(c.AttackerId), swing);
        CombatSound(c, healthBefore, hit);
        StartTrail(c);   // a styled hit's weapon trail (WorldView.Trails)
        Log.Print($"[combat] #{c.AttackerId} -> #{c.DefenderId}: result {c.Result}, weapon {c.WeaponModel}, style {c.Style}, " +
                $"health {c.DefenderHealth}%, swing {(swing == "" ? "-" : swing)}");

        if (ReactionSlot(c.DefenderId, c.Result) is int reaction)
        {
            // Started early by the reaction clip's own hit time, so it lands on the swing's.
            double lead = ClipHits.Seconds(AnimOf(c.DefenderId), CombatClipOf(c.DefenderId, reaction));
            AfterSeconds(Math.Max(0, hit - lead), () => React(c.DefenderId, c.Result));
        }
        else if (c.IsHit)
            AfterSeconds(hit, () => React(c.DefenderId, c.Result));
    }

    private void AfterSeconds(double seconds, System.Action action)
    {
        if (seconds <= 0)
            action();
        else
            GetTree().CreateTimer(seconds).Timeout += action;
    }

    // Our body's or a figure's animation player.
    private AnimationPlayer? AnimOf(ushort id) =>
        id == SelfId ? _bodyAnim : _entities.TryGetValue(id, out Entity? e) ? e.Player : null;

    // The clip a combat slot plays on a figure (its own, else slot 0's).
    private string CombatClipOf(ushort id, int slot) =>
        AnimOf(id) is { } p && !p.HasAnimation($"c{slot}") && p.HasAnimation("c0") ? "c0" : $"c{slot}";

    // A parry, block or evade's clip slot, by the defender's own weapon; null for anything else.
    private int? ReactionSlot(ushort id, byte result)
    {
        if (result is not (CombatAnimation.Parried or CombatAnimation.Blocked or CombatAnimation.Evaded))
            return null;
        int stance = DefenderStance(id);
        return result switch
        {
            CombatAnimation.Parried => stance switch { 2 => 38, 3 => 35, 9 => 100, 10 => 101, 11 => 102, 12 => 103, _ => 32 },
            CombatAnimation.Blocked => 41,   // always, whatever the defender holds (retail doesn't check for a shield)
            _ => stance switch { 2 => 39, 3 => 36, _ => 33 },
        };
    }

    private string GearPath => (_libraryPath ?? "").PathJoin("models").PathJoin("cata_gear.json");

    // objects.csv Combat Stance -> the first of its three swings (canims slots).
    private static int SwingBase(int stance) => stance switch
    {
        7 => 57, 2 => 8, 3 => 11, 4 => 18, 9 => 91, 10 or 12 => 94, 11 => 97, 13 => 105, 14 => 114, _ => 0,
    };

    // The defender's own weapon stance: ours from what we wear, another's from its last 0x15.
    private int DefenderStance(ushort id) =>
        id == SelfId ? FigureLook.ActiveStance(GearPath, PlayerWorn, PlayerActiveWeapons)
        : _equipment.TryGetValue(id, out EquipmentUpdate? g) ? FigureLook.ActiveStance(GearPath, g.Items, g.ActiveWeapons) : 0;

    private void React(ushort id, byte result)
    {
        if (ReactionSlot(id, result) is { } s)
        {
            PlayCombatClip(id, s);
            return;
        }
        // A hit: the flinch, unless busy in another clip (a swing, a parry, landing).
        Entity? e = null;
        if (id != SelfId && !_entities.TryGetValue(id, out e))
            return;
        if (e is null ? _landLeft > 0 : _seconds < e.HoldUntil)
            return;
        bool running = e is null ? _runningForward : e.Moved && e.MoveSpeed > 0;
        if (!(running && PlayCombatClip(id, "run_flinch", holdMoving: true) != ""))
            PlayCombatClip(id, 3);
    }

    private string PlayCombatClip(ushort id, int slot) => PlayCombatClip(id, $"c{slot}", "c0");

    // Plays a clip once from its start on us or a figure in view, holding off the motion clips until it ends. Moving takes
    // over, except from the run flinch (ours: retail's handover isn't traced). Not while dead, sitting, swimming or in the
    // air. Returns the clip played, or "".
    private string PlayCombatClip(ushort id, string clip, string? fallback = null, bool holdMoving = false)
    {
        AnimationPlayer? player;
        Entity? e = null;
        if (id == SelfId)
        {
            if (_dead || _sitting || _quitting || _swimming || _airborne)
                return "";
            player = _bodyAnim;
        }
        else if (_entities.TryGetValue(id, out e) && !e.Dead && e.Posture == PlayerPosture.Normal)
            player = e.Player;
        else
            return "";
        if (player is null)
            return "";
        if (!player.HasAnimation(clip))
        {
            if (fallback is null || !player.HasAnimation(fallback))
                return "";
            clip = fallback;
        }
        player.SpeedScale = 1f;
        float length = StartOnce(player, clip);
        if (e is null)
            (_bodyClip, _landLeft, _holdMoving) = (clip, length, holdMoving);
        else
            (e.Clip, e.HoldUntil, e.HoldMoving) = (clip, _seconds + length, holdMoving);
        return clip;
    }

    // Plays a clip once (no loop) from its start, blending in unless it is already the current clip; its length.
    // Shared by the one-shots: swings and reactions here, jump and land (PlayOnce, PlayHeld).
    private static float StartOnce(AnimationPlayer player, string clip)
    {
        Animation a = player.GetAnimation(clip);
        SetLoop(a, Animation.LoopModeEnum.None);
        if (player.CurrentAnimation == clip)
            player.Seek(0, true);
        else
            player.Play(clip, customBlend: 0.1);
        return (float)a.Length;
    }

    // Last Attacker (Shift+Tab): whoever last attacked us, if still in view and in sight (RE/76). "In range" is ours: the
    // server still shows it to us.
    private void TargetLastAttacker()
    {
        if (_lastAttacker == 0 || !_entities.TryGetValue(_lastAttacker, out Entity? e) || e.Dead)
            AppendChat("Your last attacker is not in range.", LocalReply);
        else if (!InSight(e))
            AppendChat("Your last attacker is not visible.", LocalReply);
        else
            SetTarget(_lastAttacker, examine: false);
    }
}
