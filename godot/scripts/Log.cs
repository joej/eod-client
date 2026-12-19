// SPDX-License-Identifier: GPL-3.0-or-later
//
// Log: the client's console output, in two levels.
// - Log.Info: milestones a player's log should show (login, entering the world, region changes, quitting). Always printed.
// - Log.Print: everything else, the "[tag] ..." detail lines checks and debugging read. Printed with --debug, in headless
//   runs and in the dev run modes tools read the output of (--offline, --autologin, --shots, ...); `--log world,sound`
//   prints only the named tags' detail lines.
// Errors and warnings (GD.PrintErr, GD.PushWarning) are always printed and don't go through here.
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace EodClient;

public static class Log
{
    // Run modes whose output tools and checks read (tools/shots.sh, uicheck.sh, audit-runtime.sh, the catalog jobs).
    private static readonly string[] DevModes =
        ["--debug", "--offline", "--autologin", "--shots", "--shot", "--crowd", "--ui-dump", "--jobs", "--perf"];

    private static readonly bool s_all;
    private static readonly HashSet<string>? s_tags;

    static Log()
    {
        string[] args = OS.GetCmdlineUserArgs();
        s_all = DisplayServer.GetName() == "headless" || args.Any(a => DevModes.Contains(a));
        int at = System.Array.IndexOf(args, "--log");
        if (at >= 0 && at + 1 < args.Length)
            s_tags = args[at + 1].Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries)
                .ToHashSet(System.StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether detail lines are printed at all (to skip building costly ones).</summary>
    public static bool Detail => s_all || s_tags is not null;

    /// <summary>A milestone line: always printed.</summary>
    public static void Info(string line) => GD.Print(line);

    /// <summary>A detail line, "[tag] text": printed when detail is on for everything or for its tag.</summary>
    public static void Print(string line)
    {
        if (s_all || s_tags is not null && s_tags.Contains(Tag(line)))
            GD.Print(line);
    }

    // "[chat 12] ..." -> "chat"; a line without a tag has none.
    private static string Tag(string line)
    {
        if (line.Length < 2 || line[0] != '[')
            return "";
        int end = line.IndexOfAny([']', ' '], 1);
        return end < 0 ? "" : line[1..end];
    }
}
