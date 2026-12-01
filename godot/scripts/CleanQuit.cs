// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Godot;

namespace EodClient;

/// <summary>
/// Ends the program without racing .NET's finalizer thread: every pending finalizer runs now, on this thread, while the
/// engine is whole, and the quit itself waits for the next frame. A finalizer releasing a Godot object during the engine's
/// teardown aborted the client on Cmd-Q (owner's crash report, 2026-11-10; the same race after --shots, and in the UI
/// check's runs, 2026-11-30: SIGABRT locking a mutex inside NSApplication terminate). Every quit goes through here.
/// </summary>
public static class CleanQuit
{
    public static void Quit(SceneTree tree, int code = 0)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        tree.CallDeferred(SceneTree.MethodName.Quit, code);
    }
}
