// SPDX-License-Identifier: GPL-3.0-or-later
//
// animsound.csv (gamedata.mpk): Anim Set, Anim Num, Description, Sound Id: a clip that plays a sound from the figure's
// creature sound row (that column) when it starts (daoc-re). The install's has only the horse's emote clips (set 315,
// slots 129–135, sounds 16–22).

namespace DaocAssets.Sound;

public static class AnimSounds
{
    /// <summary>Sound column by clip slot (the anim set isn't kept: ours).</summary>
    public static Dictionary<int, int> Parse(string csv)
    {
        var sounds = new Dictionary<int, int>();
        foreach (string line in csv.Split('\n'))
        {
            string[] c = line.TrimEnd('\r').Split(',');
            if (c.Length >= 4 && int.TryParse(c[1].Trim(), out int slot) && int.TryParse(c[3].Trim(), out int sound))
                sounds.TryAdd(slot, sound);
        }
        return sounds;
    }
}
