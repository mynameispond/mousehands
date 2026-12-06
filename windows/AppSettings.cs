using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MouseHands
{
    internal enum ButtonMode { PassThrough, Action, ThreeFingers, FourFingers }

    internal sealed class ButtonBinding
    {
        public ButtonMode Mode { get; set; }
        public MouseAction Action { get; set; } = new("none");
        public MouseAction ShortPressAction { get; set; } = new("native");

        public ButtonBinding Copy()
        {
            return new ButtonBinding { Mode = Mode, Action = Action, ShortPressAction = ShortPressAction };
        }
    }

    internal sealed class AppSettings
    {
        public int SchemaVersion { get; set; } = 1;
        internal bool RequiresReload { get; set; }
        internal bool RequiresRepair { get; set; }
        internal (bool Tracked, string Text) FileRevision { get; set; }
        internal (string Distance, string Shortcuts) LegacyRevision { get; set; }
        public int SwipeDistance { get; set; } = MouseHands.SwipeDistance.Default;
        public ButtonBinding ButtonFour { get; set; } = new() { Mode = ButtonMode.ThreeFingers };
        public ButtonBinding ButtonFive { get; set; } = new() { Mode = ButtonMode.FourFingers };
        public MouseAction[] ThreeFingerSwipes { get; set; } = Enumerable.Repeat(new MouseAction("native"), 8).ToArray();
        public MouseAction[] FourFingerSwipes { get; set; } = Enumerable.Repeat(new MouseAction("native"), 8).ToArray();

        public AppSettings Copy()
        {
            return new AppSettings
            {
                SchemaVersion = SchemaVersion,
                RequiresReload = RequiresReload,
                RequiresRepair = RequiresRepair,
                FileRevision = FileRevision,
                LegacyRevision = LegacyRevision,
                SwipeDistance = SwipeDistance,
                ButtonFour = ButtonFour.Copy(),
                ButtonFive = ButtonFive.Copy(),
                ThreeFingerSwipes = (MouseAction[])ThreeFingerSwipes.Clone(),
                FourFingerSwipes = (MouseAction[])FourFingerSwipes.Clone()
            };
        }

        public MouseAction GetSwipe(int fingers, SwipeDirection direction)
        {
            return (fingers == 3 ? ThreeFingerSwipes : FourFingerSwipes)[(int)direction];
        }

        public void SetSwipe(int fingers, SwipeDirection direction, MouseAction action)
        {
            (fingers == 3 ? ThreeFingerSwipes : FourFingerSwipes)[(int)direction] = action;
        }
    }

    internal static class AppSettingsStore
    {
        public const string FileName = "settings-v1.json";
        private const string LegacyDistanceFile = "swipe-distance.txt";
        private const string LegacyShortcutFile = "shortcuts.txt";
        internal const string ReloadMessage = "Restart MouseHands after the settings file is available and try again.";
        internal const string RepairMessage = "Mouse buttons pass through until you review and save the repaired settings.";
        private const string ChangedMessage = "The settings file changed outside MouseHands. Restart MouseHands to load those changes before saving again.";

        private static readonly JsonSerializerOptions Format = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
        };

        public static AppSettings Load(string directory, out string warning)
        {
            warning = null;
            string text = null;
            try
            {
                text = ReadFile(Path.Combine(directory, FileName));
                if (text != null)
                {
                    var loaded = Parse(text);
                    loaded.FileRevision = (true, text);
                    return loaded;
                }
            }
            catch (Exception error) when (error is InvalidDataException or JsonException)
            {
                warning = "Could not read MouseHands settings. " + RepairMessage + " The original will be kept if repaired. " + error.Message;
                return new AppSettings { FileRevision = (true, text), RequiresRepair = true };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                warning = "Could not read MouseHands settings. " + ReloadMessage + " " + error.Message;
                return new AppSettings { RequiresReload = true };
            }

            AppSettings migrated = new() { FileRevision = (true, null) };
            var warnings = new List<string>();
            string distanceText = null;
            string shortcutText = null;
            try
            {
                distanceText = ReadFile(Path.Combine(directory, LegacyDistanceFile));
                migrated.SwipeDistance = MouseHands.SwipeDistance.Parse(distanceText);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                migrated.RequiresReload |= error is not InvalidDataException;
                migrated.RequiresRepair |= error is InvalidDataException;
                warnings.Add("Could not import the previous swipe distance.");
            }

            try
            {
                shortcutText = ReadFile(Path.Combine(directory, LegacyShortcutFile));
                var shortcuts = ShortcutSettings.Parse(shortcutText);
                for (int fingers = 3; fingers <= 4; fingers++)
                {
                    foreach (SwipeDirection direction in Enum.GetValues<SwipeDirection>())
                    {
                        Shortcut shortcut = shortcuts.Get(fingers, direction);
                        if (shortcut.IsAssigned)
                        {
                            migrated.SetSwipe(fingers, direction, new MouseAction("keys", shortcut.ToString()));
                        }
                    }
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                migrated.RequiresReload |= error is not InvalidDataException;
                migrated.RequiresRepair |= error is InvalidDataException;
                warnings.Add("Could not import the previous swipe shortcuts.");
            }
            migrated.LegacyRevision = (distanceText, shortcutText);
            if (migrated.RequiresReload)
            {
                warnings.Add(ReloadMessage);
            }
            else if (migrated.RequiresRepair)
            {
                warnings.Add(RepairMessage);
            }
            if (warnings.Count != 0)
            {
                warning = string.Join(" ", warnings);
            }
            return migrated;
        }

        public static void Save(string directory, AppSettings settings)
        {
            Validate(settings);
            if (settings.RequiresReload)
            {
                throw new InvalidOperationException(ReloadMessage);
            }

            string path = Path.Combine(directory, FileName);
            string previous = ReadFile(path);
            if (settings.FileRevision.Tracked)
            {
                bool changed = settings.FileRevision.Text != previous;
                if (!changed && previous == null)
                {
                    var legacyOnDisk = (ReadFile(Path.Combine(directory, LegacyDistanceFile)),
                        ReadFile(Path.Combine(directory, LegacyShortcutFile)));
                    changed = legacyOnDisk != settings.LegacyRevision;
                }
                if (changed)
                {
                    throw new InvalidOperationException(ChangedMessage);
                }
            }

            string text = JsonSerializer.Serialize(settings, Format);
            string backup = previous == null ? null : path + ".backup-" + Guid.NewGuid().ToString("N");
            SettingsFile.WriteLines(path, new[] { text }, backup, replaceExisting: previous != null);
            settings.FileRevision = (true, text + Environment.NewLine);
            settings.LegacyRevision = default;
            settings.RequiresRepair = false;

            if (backup != null)
            {
                // Keep the bytes replaced by an external writer racing this save, and keep corrupt originals.
                try
                {
                    if (File.ReadAllText(backup) == previous)
                    {
                        Parse(previous);
                        File.Delete(backup);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                {
                    System.Diagnostics.Trace.WriteLine(error.Message);
                }
            }
        }

        private static string ReadFile(string path)
        {
            try { return File.ReadAllText(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static AppSettings Parse(string text)
        {
            AppSettings stored = JsonSerializer.Deserialize<AppSettings>(text, Format);
            Validate(stored);
            return stored;
        }

        private static void Validate(AppSettings settings)
        {
            if (settings == null || settings.SchemaVersion != 1 ||
                settings.SwipeDistance < MouseHands.SwipeDistance.Minimum || settings.SwipeDistance > MouseHands.SwipeDistance.Maximum ||
                settings.ThreeFingerSwipes?.Length != 8 || settings.FourFingerSwipes?.Length != 8)
            {
                throw new InvalidDataException("Unsupported settings format or swipe distance.");
            }
            ValidateButton(settings.ButtonFour, "Button 4");
            ValidateButton(settings.ButtonFive, "Button 5");
            for (int fingers = 3; fingers <= 4; fingers++)
            {
                foreach (SwipeDirection direction in Enum.GetValues<SwipeDirection>())
                {
                    if (!ActionCatalog.TryValidate(settings.GetSwipe(fingers, direction), true, out string error))
                    {
                        throw new InvalidDataException($"{fingers} fingers, {direction}: {error}");
                    }
                }
            }
        }

        private static void ValidateButton(ButtonBinding binding, string name)
        {
            if (binding == null || !Enum.IsDefined(binding.Mode))
            {
                throw new InvalidDataException($"{name}: choose a valid button mode.");
            }
            if (!ActionCatalog.TryValidate(binding.Action, false, out string error))
            {
                throw new InvalidDataException($"{name}: {error}");
            }
            if (!ActionCatalog.TryValidate(binding.ShortPressAction, true, out error))
            {
                throw new InvalidDataException($"{name}, short press: {error}");
            }
        }
    }
}
