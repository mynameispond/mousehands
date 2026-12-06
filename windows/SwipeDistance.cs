using System;
using System.Globalization;
using System.IO;

namespace MouseHands
{
    internal static class SwipeDistance
    {
        public const int Minimum = 15;
        public const int Maximum = 150;
        public const int Default = 45;

        public static int Load(string path)
        {
            string saved;
            try { saved = File.ReadAllText(path); }
            catch (FileNotFoundException) { return Default; }
            catch (DirectoryNotFoundException) { return Default; }
            return Parse(saved);
        }

        internal static int Parse(string saved)
        {
            if (saved == null) { return Default; }
            int distance;
            if (!int.TryParse(saved.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out distance)
                || distance < Minimum || distance > Maximum)
            {
                throw new InvalidDataException("The saved swipe distance is invalid.");
            }
            return distance;
        }

        public static void Save(string path, int distance)
        {
            if (distance < Minimum || distance > Maximum)
            {
                throw new ArgumentOutOfRangeException("distance");
            }
            SettingsFile.WriteLines(path, new[] { distance.ToString(CultureInfo.InvariantCulture) });
        }
    }
}
