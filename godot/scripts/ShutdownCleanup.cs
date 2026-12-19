// SPDX-License-Identifier: GPL-3.0-or-later
//
// Releases our static caches of Godot objects while the engine is still whole (CharacterScreen._ExitTree).
// Without it, Godot unloads the game assembly at shutdown, every static cache (textures, images, shaders, template nodes)
// becomes garbage at once, and .NET's finalizer thread calls into the engine for each wrapper while the main thread is
// tearing the engine down: in about 1 run in 12 the main thread then locks an already destroyed mutex and the process
// aborts ("libc++abi: mutex lock failed: Invalid argument"; full audit 2026-12-07, crash report: finalizer thread in
// FinalizeAllObjects, main thread in mutex::lock). Found by reflection, so a cache added later is covered too.

using System.Collections;
using System.Reflection;
using Godot;

namespace EodClient;

public static class ShutdownCleanup
{
    private static bool _done;

    public static void Run()
    {
        if (_done)
            return;
        _done = true;
        int released = 0;
        foreach (System.Type type in typeof(ShutdownCleanup).Assembly.GetTypes())
        {
            if (type.ContainsGenericParameters)
                continue;
            foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (field.IsLiteral)
                    continue;
                object? value;
                try { value = field.GetValue(null); }
                catch (System.Exception) { continue; }
                switch (value)
                {
                    case GodotObject one:
                        released += Release(one);
                        if (!field.IsInitOnly)
                            field.SetValue(null, null);
                        break;
                    case IDictionary map:
                        foreach (object? v in map.Values) released += Release(v);
                        foreach (object? k in map.Keys) released += Release(k);
                        if (!map.IsReadOnly) map.Clear();
                        break;
                    case IList list when value is not System.Array:
                        foreach (object? v in list) released += Release(v);
                        if (!list.IsReadOnly) list.Clear();
                        break;
                }
            }
        }
        System.GC.Collect();
        System.GC.WaitForPendingFinalizers();
        System.GC.Collect();
        Log.Print($"[exit] released {released} cached engine object(s)");
    }

    // A node outside the tree is freed (the tree frees its own); any other wrapper lets go of its engine object now, not on
    // the finalizer thread later.
    private static int Release(object? o)
    {
        if (o is not GodotObject g || !GodotObject.IsInstanceValid(g))
            return 0;
        if (g is Node node)
        {
            if (node.IsInsideTree())
                return 0;
            node.Free();
            return 1;
        }
        g.Dispose();
        return 1;
    }
}
