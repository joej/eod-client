// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the chat log (work list B11; commands note, chat note). /chatlog [name] starts writing every chat line to a
// file, each as "[hh:mm:ss] text" (no timestamps on screen); /chatlog again, or the Chat Logging key (Ctrl+L in every
// preset), stops it. Retail's stop hint: "To stop logging, type /chatlog again.".
// Ours: the file lives in the client's own data folder (retail: chat.log in the game folder), named after the argument
// (letters, digits, '-', '_' and '.' only; ".log" added when there's no extension); the lines that say where it is and
// that it stopped; the "*** Chat Log Opened/Closed" lines around a session (unconfirmed). Lines are appended, and the log
// carries on across region changes.

using Godot;

namespace EodClient;

public partial class WorldView
{
    private static System.IO.StreamWriter? _chatFile;   // static: a region change builds a new WorldView

    private bool ChatLogKey(InputEvent e)
    {
        if (!KeyBindings.Pressed(e, ControlAction.ChatLog) || ChatInputActive)
            return false;
        ChatLogCommand(["/chatlog"]);
        return true;
    }

    private void ChatLogCommand(string[] words)
    {
        if (_chatFile is not null)
        {
            StopChatLog();
            Reply("Chat logging stopped.");   // (ours)
            return;
        }
        string name = words.Length > 1 ? words[1] : "chat.log";
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z0-9_.-]{1,64}$") || name.StartsWith('.'))
        {
            Reply("Usage: /chatlog [file name]");   // (ours)
            return;
        }
        if (System.IO.Path.GetExtension(name).Length == 0)
            name += ".log";
        string folder = ProjectSettings.GlobalizePath("user://logs");
        string path = System.IO.Path.Combine(folder, name);
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            _chatFile = new System.IO.StreamWriter(path, append: true, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            _chatFile.WriteLine($"*** Chat Log Opened: {System.DateTime.Now:ddd MMM dd HH:mm:ss yyyy}");
        }
        catch (System.Exception ex)
        {
            GD.PrintErr($"[chat] log {path}: {ex.Message}");
            Reply("The chat log could not be opened.");   // (ours)
            _chatFile = null;
            return;
        }
        GD.Print($"[chat] logging to {path}");
        Reply($"Chat logging to {path}.");   // (ours)
        Reply("To stop logging, type /chatlog again.");
    }

    internal static void StopChatLog()
    {
        if (_chatFile is null)
            return;
        try
        {
            _chatFile.WriteLine($"*** Chat Log Closed: {System.DateTime.Now:ddd MMM dd HH:mm:ss yyyy}");
            _chatFile.Dispose();
        }
        catch (System.Exception ex)
        {
            GD.PrintErr($"[chat] log close: {ex.Message}");
        }
        _chatFile = null;
    }

    private static void LogChatLine(string text)
    {
        if (_chatFile is null)
            return;
        try
        {
            _chatFile.WriteLine($"[{System.DateTime.Now:HH:mm:ss}] {text}");
        }
        catch (System.Exception ex)
        {
            GD.PrintErr($"[chat] log write: {ex.Message}");
            _chatFile = null;
        }
    }
}
