// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: back to the player's defaults on a transition: death, revival, a move by the server within the region
// (0x04: a release to the bind point, a portal, /jump) and a region change (0xB7). Modes set before don't carry over
// into the new place: attack mode ends (the server is told, so its copy matches), auto-run, walk-to and follow/stick
// stop, and the merchant and trainer windows close. The target is cleared on death, and on a region change (a new view), as
// retail does (the targeting note lists both).
// Which of these retail itself resets, and which it tells the server about, isn't known (ours; inferred).

namespace EodClient;

public partial class WorldView
{
    private void ResetOnTransition(string why, bool tellServer)
    {
        bool wasAttacking = _attacking;
        (_autoRun, _walkTo, _walkPoint, _follow, _face) = (false, 0, null, 0, 0);
        CloseMerchant();
        CloseTrainer();
        if (wasAttacking)
        {
            // On death the server has already ended the attack (OpenDAoC sends no 0x74 then); elsewhere it may still
            // think we're attacking, and a stop is never refused.
            if (tellServer)
                _ = SendAttack(false, byPlayer: false);
            else
                OnAttackModeChanged(false);
        }
        else if (why == "region change")
        {
            // Retail plays the sheathe sound on a region change even with the weapons already away (heard live 2026-12-02,
            // admin move region 1 → 27); attack mode ending plays it anyway (OnAttackModeChanged).
            WeaponModeSound(false);
        }
        Godot.GD.Print($"[world] reset on {why}{(wasAttacking ? " (attack mode off)" : "")}");
    }
}
