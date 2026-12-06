using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MouseHands
{
    internal sealed record MouseAction(string Id, string Argument = "")
    {
        internal bool UsesWindowsGesture => Id == "native";
        internal bool LaunchesShell => Id is "open.file" or "open.url";
    }

    internal sealed record ActionOption(string Id, string Label, string Group, string Prompt = "");

    internal static class ActionCatalog
    {
        private sealed record Preset(ActionOption Option, Shortcut[] Keys);

        private static readonly Preset[] Catalog =
        {
            new(new("native", "Windows gesture", "Defaults"), Array.Empty<Shortcut>()),
            new(new("none", "Do nothing", "Defaults"), Array.Empty<Shortcut>()),
            new(new("keys", "Key sequence", "Keyboard", "Chords separated by commas, for example Ctrl+K, Ctrl+C"),
                Array.Empty<Shortcut>()),
            KeysPreset("copy", "Copy", "Editing", "Ctrl+C"),
            KeysPreset("cut", "Cut", "Editing", "Ctrl+X"),
            KeysPreset("paste", "Paste", "Editing", "Ctrl+V"),
            KeysPreset("undo", "Undo", "Editing", "Ctrl+Z"),
            KeysPreset("redo", "Redo", "Editing", "Ctrl+Y"),
            KeysPreset("select.all", "Select all", "Editing", "Ctrl+A"),
            KeysPreset("find", "Find", "Editing", "Ctrl+F"),
            KeysPreset("browser.back", "Back", "Browser", "BrowserBack"),
            KeysPreset("browser.forward", "Forward", "Browser", "BrowserForward"),
            KeysPreset("browser.refresh", "Refresh", "Browser", "Ctrl+R"),
            KeysPreset("tab.new", "New tab", "Browser", "Ctrl+T"),
            KeysPreset("tab.close", "Close tab", "Browser", "Ctrl+W"),
            KeysPreset("tab.reopen", "Reopen closed tab", "Browser", "Ctrl+Shift+T"),
            KeysPreset("tab.next", "Next tab", "Browser", "Ctrl+Tab"),
            KeysPreset("tab.previous", "Previous tab", "Browser", "Ctrl+Shift+Tab"),
            KeysPreset("browser.address", "Address bar", "Browser", "Ctrl+L"),
            KeysPreset("media.play", "Play / pause", "Media", "MediaPlayPause"),
            KeysPreset("media.stop", "Stop media", "Media", "MediaStop"),
            KeysPreset("media.next", "Next track", "Media", "MediaNextTrack"),
            KeysPreset("media.previous", "Previous track", "Media", "MediaPreviousTrack"),
            KeysPreset("volume.up", "Volume up", "Media", "VolumeUp"),
            KeysPreset("volume.down", "Volume down", "Media", "VolumeDown"),
            KeysPreset("volume.mute", "Mute / unmute", "Media", "VolumeMute"),
            KeysPreset("window.switch", "Switch apps", "Windows", "Alt+Tab"),
            KeysPreset("window.taskview", "Task View", "Windows", "Win+Tab"),
            KeysPreset("window.snapleft", "Snap window left", "Windows", "Win+Left"),
            KeysPreset("window.snapright", "Snap window right", "Windows", "Win+Right"),
            KeysPreset("window.maximize", "Maximize window", "Windows", "Win+Up"),
            KeysPreset("window.minimize", "Minimize / restore window", "Windows", "Win+Down"),
            KeysPreset("window.close", "Close window", "Windows", "Alt+F4"),
            KeysPreset("desktop.show", "Show desktop", "Windows", "Win+D"),
            KeysPreset("desktop.next", "Next virtual desktop", "Windows", "Win+Ctrl+Right"),
            KeysPreset("desktop.previous", "Previous virtual desktop", "Windows", "Win+Ctrl+Left"),
            KeysPreset("desktop.new", "New virtual desktop", "Windows", "Win+Ctrl+D"),
            KeysPreset("explorer", "Open File Explorer", "Windows", "Win+E"),
            KeysPreset("screenshot", "Select a screenshot area", "Windows", "Win+Shift+S"),
            new(new("open.file", "Open an app or file", "Launch", @"Full path, for example C:\Apps\MyApp.exe"), Array.Empty<Shortcut>()),
            new(new("open.url", "Open a website", "Launch", "An http:// or https:// address"), Array.Empty<Shortcut>())
        };

        public static IReadOnlyList<ActionOption> Options { get; } =
            Array.AsReadOnly(Catalog.Select(item => item.Option).ToArray());

        private static readonly Dictionary<string, Preset> ById =
            Catalog.ToDictionary(item => item.Option.Id, StringComparer.Ordinal);

        private static Preset KeysPreset(string id, string label, string group, string keys)
        {
            return new Preset(new ActionOption(id, label, group), ParseKeys(keys));
        }

        public static bool TryValidate(MouseAction action, bool allowNative, out string error)
        {
            error = null;
            if (action?.Id == null || !ById.TryGetValue(action.Id, out Preset preset) ||
                (!allowNative && action.UsesWindowsGesture))
            {
                error = "Choose a valid action.";
                return false;
            }

            string argument = action.Argument ?? "";
            if (argument.Length > 2048 || argument.Any(char.IsControl))
            {
                error = "The action input contains invalid characters or is too long.";
                return false;
            }
            if (preset.Option.Prompt.Length == 0 && argument.Length != 0)
            {
                error = "This action does not take additional input.";
            }
            else if (action.Id == "keys")
            {
                try { ParseKeys(argument); }
                catch (FormatException failure) { error = failure.Message; }
            }
            else if (action.Id == "open.file" && !Path.IsPathFullyQualified(argument))
            {
                error = "Enter a full path for the app or file.";
            }
            else if (action.Id == "open.url" &&
                (!Uri.TryCreate(argument, UriKind.Absolute, out Uri uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            {
                error = "Enter a website address starting with http:// or https://.";
            }
            return error == null;
        }

        public static Shortcut[] ParseKeys(string sequence)
        {
            string[] parts = sequence.Split(',');
            if (parts.Length > 16)
            {
                throw new FormatException("Use up to 16 key chords per action.");
            }

            var result = new Shortcut[parts.Length];
            for (int index = 0; index < parts.Length; index++)
            {
                string[] chord = parts[index].Split('+', StringSplitOptions.TrimEntries);
                ShortcutModifiers modifiers = ShortcutModifiers.None;
                for (int modifier = 0; modifier < chord.Length - 1; modifier++)
                {
                    ShortcutModifiers flag = chord[modifier].ToUpperInvariant() switch
                    {
                        "CTRL" or "CONTROL" => ShortcutModifiers.Control,
                        "ALT" => ShortcutModifiers.Alt,
                        "SHIFT" => ShortcutModifiers.Shift,
                        "WIN" or "WINDOWS" => ShortcutModifiers.Windows,
                        _ => ShortcutModifiers.None
                    };
                    if (flag == ShortcutModifiers.None || (modifiers & flag) != 0)
                    {
                        throw new FormatException("Use Ctrl, Alt, Shift and Win at most once per chord.");
                    }
                    modifiers |= flag;
                }

                string keyName = chord[chord.Length - 1];
                if (!TryParseKey(keyName, out Keys key))
                {
                    throw new FormatException("Choose a main key for every chord, for example Ctrl+K, Ctrl+C.");
                }
                result[index] = new Shortcut(modifiers, key);
            }
            return result;
        }

        private static bool TryParseKey(string name, out Keys key)
        {
            if (name.Length == 1 && name[0] >= '0' && name[0] <= '9')
            {
                key = Keys.D0 + (name[0] - '0');
                return true;
            }

            string token = name.Replace(" ", "");
            token = token.ToUpperInvariant() switch
            {
                "PLUS" or "PLUS/EQUAL" => "Oemplus",
                "MINUS" => "OemMinus",
                "COMMA" => "Oemcomma",
                "PERIOD" => "OemPeriod",
                "SLASH" => "OemQuestion",
                "BACKSLASH" => "OemPipe",
                "BACKSPACE" => "Back",
                _ => token
            };
            if (token.Length == 0 || !char.IsLetter(token[0]) || !Enum.TryParse(token, true, out key))
            {
                key = Keys.None;
                return false;
            }
            return (key >= Keys.Back && (int)key <= byte.MaxValue)
                && key is not (Keys.ShiftKey or Keys.ControlKey or Keys.Menu or Keys.LShiftKey or Keys.RShiftKey
                    or Keys.LControlKey or Keys.RControlKey or Keys.LMenu or Keys.RMenu);
        }

        public static bool Run(MouseAction action)
        {
            if (action.Id == "none")
            {
                return true;
            }
            if (action.Id == "keys")
            {
                return ShortcutKeyboard.Send(ParseKeys(action.Argument));
            }
            if (action.LaunchesShell)
            {
                try
                {
                    using Process process = Process.Start(new ProcessStartInfo(action.Argument) { UseShellExecute = true });
                    // ShellExecute can activate an existing app without returning a process handle.
                    return true;
                }
                catch (Win32Exception) { return false; }
                catch (InvalidOperationException) { return false; }
            }
            return ShortcutKeyboard.Send(ById[action.Id].Keys);
        }
    }
}
