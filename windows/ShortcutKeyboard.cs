using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MouseHands
{
    internal static class ShortcutKeyboard
    {
        private const uint Extended = 1;
        private const uint KeyUp = 2;

        private static readonly ShortcutModifiers[] ModifierFlags =
        {
            ShortcutModifiers.Control, ShortcutModifiers.Alt,
            ShortcutModifiers.Shift, ShortcutModifiers.Windows
        };
        private static readonly Keys[] ModifierKeys = { Keys.ControlKey, Keys.Menu, Keys.ShiftKey, Keys.LWin };

        public static bool Send(IReadOnlyList<Shortcut> shortcuts)
        {
            if (shortcuts.Count == 0) { return true; }
            ShortcutModifiers held = ShortcutModifiers.None;
            for (int index = 0; index < ModifierKeys.Length; index++)
            {
                if (IsDown(ModifierKeys[index])) { held |= ModifierFlags[index]; }
            }
            if (IsDown(Keys.RWin)) { held |= ShortcutModifiers.Windows; }
            var sequence = new List<KeyboardInput>();
            foreach (Shortcut shortcut in shortcuts)
            {
                if ((held & ~shortcut.Modifiers) != 0 || IsDown(shortcut.Key))
                {
                    return false;
                }
                sequence.AddRange(BuildInput(shortcut, held));
            }

            KeyboardInput[] input = sequence.ToArray();
            int size = Marshal.SizeOf(typeof(KeyboardInput));
            uint sent = SendInput((uint)input.Length, input, size);
            if (sent == input.Length)
            {
                return true;
            }
            if (sent != 0)
            {
                // Release only keys whose press was sent and whose release was not.
                KeyboardInput[] release = RemainingReleases(input, (int)sent);
                if (release.Length != 0)
                {
                    SendInput((uint)release.Length, release, size);
                }
            }
            return false;
        }

        internal static KeyboardInput[] RemainingReleases(KeyboardInput[] input, int sent)
        {
            var down = new List<KeyboardInput>();
            for (int index = 0; index < sent; index++)
            {
                KeyboardInput entry = input[index];
                if ((entry.Flags & KeyUp) == 0)
                {
                    entry.Flags |= KeyUp;
                    down.Add(entry);
                }
                else
                {
                    down.RemoveAll(key => key.VirtualKey == entry.VirtualKey);
                }
            }
            down.Reverse();
            return down.ToArray();
        }

        internal static KeyboardInput[] BuildInput(Shortcut shortcut, ShortcutModifiers held)
        {
            var input = new List<KeyboardInput>();
            for (int index = 0; index < ModifierKeys.Length; index++)
            {
                if ((shortcut.Modifiers & ~held & ModifierFlags[index]) != 0)
                {
                    input.Add(Press(ModifierKeys[index]));
                }
            }
            input.Add(Press(shortcut.Key));
            for (int index = input.Count - 1; index >= 0; index--)
            {
                KeyboardInput release = input[index];
                release.Flags |= KeyUp;
                input.Add(release);
            }
            return input.ToArray();
        }

        private static KeyboardInput Press(Keys key)
        {
            bool extended = (key >= Keys.PageUp && key <= Keys.Down)
                || (key >= Keys.BrowserBack && key <= Keys.LaunchApplication2)
                || key is Keys.Insert or Keys.Delete or Keys.LWin or Keys.RWin or Keys.Apps or Keys.Divide or Keys.NumLock;
            return new KeyboardInput { Type = 1, VirtualKey = (ushort)key, Flags = extended ? Extended : 0 };
        }

        private static bool IsDown(Keys key)
        {
            return GetAsyncKeyState((int)key) < 0;
        }

        // x64 INPUT with its KEYBDINPUT union member, including the full mouse union size.
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        internal struct KeyboardInput
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public ushort VirtualKey;
            [FieldOffset(12)] public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        private static extern uint SendInput(uint count, [In] KeyboardInput[] input, int size);
    }
}
