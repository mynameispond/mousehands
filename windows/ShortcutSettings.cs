using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace MouseHands
{
    internal enum SwipeDirection { Up, UpRight, Right, DownRight, Down, DownLeft, Left, UpLeft }

    internal static class SwipeDirections
    {
        public static SwipeDirection FromOffset(Point offset)
        {
            double angle = Math.Atan2(offset.X, -(double)offset.Y);
            int sector = (int)Math.Floor(angle / (Math.PI / 4) + 0.5);
            return (SwipeDirection)((sector + 8) % 8);
        }
    }

    [Flags]
    internal enum ShortcutModifiers { None = 0, Control = 1, Alt = 2, Shift = 4, Windows = 8 }

    internal struct Shortcut
    {
        public readonly ShortcutModifiers Modifiers;
        public readonly Keys Key;

        public Shortcut(ShortcutModifiers modifiers, Keys key)
        {
            Modifiers = modifiers;
            Key = key;
        }

        public bool IsAssigned { get { return Key != Keys.None; } }

        public static IEnumerable<Keys> SupportedKeys()
        {
            for (Keys key = Keys.A; key <= Keys.Z; key++) { yield return key; }
            for (Keys key = Keys.D0; key <= Keys.D9; key++) { yield return key; }
            for (Keys key = Keys.F1; key <= Keys.F24; key++) { yield return key; }
            foreach (Keys key in new[] { Keys.Up, Keys.Right, Keys.Down, Keys.Left, Keys.Space,
                Keys.Tab, Keys.Enter, Keys.Escape, Keys.Back, Keys.Delete, Keys.Insert, Keys.Home,
                Keys.End, Keys.PageUp, Keys.PageDown, Keys.Oemplus, Keys.OemMinus })
            {
                yield return key;
            }
        }

        public static string KeyName(Keys key)
        {
            if (key >= Keys.D0 && key <= Keys.D9)
            {
                return ((int)(key - Keys.D0)).ToString(CultureInfo.InvariantCulture);
            }
            switch (key)
            {
                case Keys.Back: return "Backspace";
                case Keys.PageUp: return "Page Up";
                case Keys.PageDown: return "Page Down";
                case Keys.Oemplus: return "Plus / Equal";
                case Keys.OemMinus: return "Minus";
                default: return key.ToString();
            }
        }

        public override string ToString()
        {
            if (!IsAssigned) { return "Windows gesture"; }
            var parts = new List<string>();
            if ((Modifiers & ShortcutModifiers.Control) != 0) { parts.Add("Ctrl"); }
            if ((Modifiers & ShortcutModifiers.Alt) != 0) { parts.Add("Alt"); }
            if ((Modifiers & ShortcutModifiers.Shift) != 0) { parts.Add("Shift"); }
            if ((Modifiers & ShortcutModifiers.Windows) != 0) { parts.Add("Win"); }
            parts.Add(KeyName(Key));
            return string.Join(" + ", parts);
        }
    }

    internal sealed class ShortcutSettings
    {
        private readonly Shortcut[,] bindings = new Shortcut[2, 8];

        public Shortcut Get(int fingers, SwipeDirection direction)
        {
            return bindings[fingers - 3, (int)direction];
        }

        public void Set(int fingers, SwipeDirection direction, Shortcut shortcut)
        {
            bindings[fingers - 3, (int)direction] = shortcut;
        }

        public ShortcutSettings Copy()
        {
            var copy = new ShortcutSettings();
            Array.Copy(bindings, copy.bindings, bindings.Length);
            return copy;
        }

        public static ShortcutSettings Load(string path)
        {
            try { return Parse(File.ReadAllText(path)); }
            catch (FileNotFoundException) { return new ShortcutSettings(); }
            catch (DirectoryNotFoundException) { return new ShortcutSettings(); }
        }

        internal static ShortcutSettings Parse(string saved)
        {
            var result = new ShortcutSettings();
            if (saved == null) { return result; }
            using var lines = new StringReader(saved);
            var allowedKeys = new HashSet<Keys>(Shortcut.SupportedKeys());
            string line;
            while ((line = lines.ReadLine()) != null)
            {
                string[] fields = line.Split(',');
                int fingers, direction, modifiers, key;
                if (fields.Length != 4 || !Parse(fields[0], out fingers) ||
                    !Parse(fields[1], out direction) || !Parse(fields[2], out modifiers) ||
                    !Parse(fields[3], out key) || fingers < 3 || fingers > 4 ||
                    direction < 0 || direction >= 8 || modifiers < 0 || modifiers > 15 ||
                    !allowedKeys.Contains((Keys)key) || result.Get(fingers, (SwipeDirection)direction).IsAssigned)
                {
                    throw new InvalidDataException("The saved shortcut file contains an invalid or duplicate binding.");
                }
                result.Set(fingers, (SwipeDirection)direction, new Shortcut((ShortcutModifiers)modifiers, (Keys)key));
            }
            return result;
        }

        private static bool Parse(string text, out int value)
        {
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        public void Save(string path)
        {
            var lines = new List<string>();
            for (int fingers = 3; fingers <= 4; fingers++)
            {
                for (int direction = 0; direction < 8; direction++)
                {
                    Shortcut shortcut = Get(fingers, (SwipeDirection)direction);
                    if (shortcut.IsAssigned)
                    {
                        lines.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}",
                            fingers, direction, (int)shortcut.Modifiers, (int)shortcut.Key));
                    }
                }
            }

            SettingsFile.WriteLines(path, lines);
        }
    }

    internal static class SettingsFile
    {
        public static void WriteLines(string path, IEnumerable<string> lines, string backup = null, bool? replaceExisting = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllLines(pending, lines);
                if (replaceExisting ?? File.Exists(path)) { File.Replace(pending, path, backup); }
                else { File.Move(pending, path); }
            }
            finally
            {
                File.Delete(pending);
            }
        }
    }
}
