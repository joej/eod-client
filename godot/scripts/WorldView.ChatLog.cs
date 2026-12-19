// SPDX-License-Identifier: GPL-3.0-or-later
//
// WorldView: the chat log (work list B11; commands note, chat note; siege note part 2, question 7). /chatlog [name] starts
// writing every chat line to chat.log (or <name>.log, the name cut at 32 characters) as "[hh:mm:ss] text" (no timestamps
// on screen), appending; /chatlog again, or the Chat Logging key (Ctrl+L in every preset), stops it. As retail: the file
// gets "*** Chat Log Opened: <asctime>" and then the last 100 lines of the chat window, and "*** Chat Log Closed:
// <asctime>" at the end; chat says "Chat Logging Enabled to file: <file>" (or "Couldn't open file [<file>]") and "Chat
// Logging Disabled"; a name with special characters is refused with retail's line.
// Ours: the file lives in the client's own data folder (retail: the game folder), and <file> in the line is its full path;
// "special characters" = anything but letters and digits (inferred); the scrollback lines are written without retail's
// stored prefix (a sender or channel tag of up to 20 characters such as "[YOU]", "[ALL]" or "Name: ", siege note part 4;
// our lines already carry their speaker); "\n" line ends. The log carries on across region changes.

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
            Reply("Chat Logging Disabled");
            return;
        }
        string name = "chat";
        if (words.Length > 1)
        {
            name = words[1].Length > 32 ? words[1][..32] : words[1];
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9]+$"))
            {
                Reply("Invalid chat log name - your name may not contain any special characters.");
                return;
            }
        }
        string folder = ProjectSettings.GlobalizePath("user://logs");
        string path = System.IO.Path.Combine(folder, name + ".log");
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            _chatFile = new System.IO.StreamWriter(path, append: true, new System.Text.UTF8Encoding(false)) { AutoFlush = false, NewLine = "\n" };
            _chatFile.Write($"\n*** Chat Log Opened: {AscTime()}\n");
            int from = System.Math.Max(0, _chatHistory.Count - 100);
            for (int i = from; i < _chatHistory.Count; i++)
                _chatFile.Write(_chatHistory[i].Text + "\n");
            _chatFile.Flush();
            _chatFile.AutoFlush = true;
        }
        catch (System.Exception ex)
        {
            GD.PrintErr($"[chat] log {path}: {ex.Message}");
            Reply($"Couldn't open file [{path}]");
            _chatFile = null;
            return;
        }
        Log.Print($"[chat] logging to {path}");
        Reply($"Chat Logging Enabled to file: {path}");
        Reply("To stop logging, type /chatlog again.");
    }

    // C's asctime: "Thu Dec  4 10:00:00 2026\n" (the day padded to two places, the newline included).
    private static string AscTime()
    {
        System.DateTime t = System.DateTime.Now;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        return t.ToString("ddd MMM", c) + " " + t.Day.ToString(c).PadLeft(2) + " " + t.ToString("HH:mm:ss yyyy", c) + "\n";
    }

    internal static void StopChatLog()
    {
        if (_chatFile is null)
            return;
        try
        {
            _chatFile.Write($"\n*** Chat Log Closed: {AscTime()}\n");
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
