#nullable enable

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MouseHands
{
    internal static class AppIcon
    {
        internal static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "MouseHands.ico");

        internal static Icon? LoadTrayIcon()
        {
            try
            {
                return new Icon(FilePath, SystemInformation.SmallIconSize);
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or ExternalException)
            {
                return null;
            }
        }
    }

    internal sealed class TrayIcons : IDisposable
    {
        private readonly ContextMenuStrip menu;
        private readonly ToolStripItem pauseItem;
        private readonly NotifyIcon icon;
        private readonly Icon? ownedIcon;

        internal TrayIcons(Action open, Action togglePause, Action quit)
        {
            menu = new ContextMenuStrip();
            menu.Items.Add("Settings", null, (_, _) => open());
            pauseItem = menu.Items.Add("Pause", null, (_, _) => togglePause());
            menu.Items.Add("Exit", null, (_, _) => quit());

            ownedIcon = AppIcon.LoadTrayIcon();
            icon = new NotifyIcon
            {
                ContextMenuStrip = menu,
                Icon = ownedIcon ?? SystemIcons.Application,
                Text = "MouseHands"
            };
            icon.MouseClick += (_, args) =>
            {
                if (args.Button == MouseButtons.Left)
                {
                    open();
                }
            };
            icon.Visible = true;
        }

        internal void SetPaused(bool paused)
        {
            pauseItem.Text = paused ? "Resume" : "Pause";
            icon.Text = paused ? "MouseHands (Paused)" : "MouseHands";
        }

        internal void ShowError(string message)
        {
            icon.ShowBalloonTip(5000, "MouseHands", message, ToolTipIcon.Error);
        }

        public void Dispose()
        {
            icon.Dispose();
            ownedIcon?.Dispose();
            menu.Dispose();
        }
    }

    internal static class WindowsStartup
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovalKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string ValueName = "MouseHands";
        private const string CommandSuffix = "\" --background";
        private const int MaxRunCommandLength = 260;
        private static readonly string InstalledPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MouseHands", "MouseHands.exe");

        internal static bool IsEnabled(string exePath) => IsEnabled(Registry.CurrentUser, exePath);

        internal static bool IsEnabled(RegistryKey root, string exePath)
        {
            using var runKey = root.OpenSubKey(RunKeyPath);
            return GetOwnedPath(ReadCommand(runKey), exePath) is not null && !HasDisabledApproval(root);
        }

        internal static bool Refresh(string exePath, out string? warning) =>
            Refresh(Registry.CurrentUser, exePath, InstalledPath, out warning);

        internal static bool Refresh(RegistryKey root, string exePath, string installedPath, out string? warning)
        {
            warning = null;
            using var runKey = root.OpenSubKey(RunKeyPath);
            object? command = ReadCommand(runKey);
            string? registeredPath = GetOwnedPath(command, exePath);
            if (registeredPath is null)
            {
                return false;
            }

            bool enabled = !HasDisabledApproval(root);
            if (!SamePath(exePath, installedPath) || SamePath(registeredPath, exePath))
            {
                return enabled;
            }

            try
            {
                string installedCommand = GetCommand(exePath);
                using var writableRun = root.OpenSubKey(RunKeyPath, writable: true);
                if (writableRun is null || !Equals(ReadCommand(writableRun), command))
                {
                    return IsEnabled(root, exePath);
                }

                // Retain the existing per-entry approval so migration does not undo a system disable.
                writableRun.SetValue(ValueName, installedCommand, RegistryValueKind.String);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
            {
                warning = "MouseHands still uses its previous Windows startup path. " + error.Message;
            }

            return enabled;
        }

        internal static string? GetMissingEntry(string exePath) => GetMissingEntry(Registry.CurrentUser, exePath);

        internal static string? GetMissingEntry(RegistryKey root, string exePath)
        {
            using var runKey = root.OpenSubKey(RunKeyPath);
            return ReadCommand(runKey) is string command && IsMissingPortableEntry(command, exePath) ? command : null;
        }

        internal static void SetEnabled(string exePath, bool enabled, string? confirmedEntry = null) =>
            SetEnabled(Registry.CurrentUser, exePath, enabled, confirmedEntry);

        internal static void SetEnabled(RegistryKey root, string exePath, bool enabled, string? confirmedEntry = null)
        {
            using var approvalKey = enabled && HasDisabledApproval(root)
                ? root.OpenSubKey(ApprovalKeyPath, writable: true)
                : null;
            if (!enabled)
            {
                using var runKey = root.OpenSubKey(RunKeyPath, writable: true);
                CheckOwnership(ReadCommand(runKey), exePath);
                runKey?.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }

            string command = GetCommand(exePath);
            using var writableRun = root.CreateSubKey(RunKeyPath);
            object? previous = ReadCommand(writableRun);
            if (confirmedEntry is null)
            {
                CheckOwnership(previous, exePath);
            }
            else if (!Equals(previous, confirmedEntry) || !IsMissingPortableEntry(confirmedEntry, exePath))
            {
                throw new InvalidOperationException("The missing MouseHands startup entry changed. Check the startup setting and try again.");
            }
            RegistryValueKind previousKind = previous is null ? RegistryValueKind.None : writableRun.GetValueKind(ValueName);
            writableRun.SetValue(ValueName, command, RegistryValueKind.String);
            try
            {
                approvalKey?.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                if (Equals(ReadCommand(writableRun), command))
                {
                    if (previous is null)
                    {
                        writableRun.DeleteValue(ValueName, throwOnMissingValue: false);
                    }
                    else
                    {
                        writableRun.SetValue(ValueName, previous, previousKind);
                    }
                }

                throw;
            }
        }

        private static object? ReadCommand(RegistryKey? runKey) =>
            runKey?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);

        private static void CheckOwnership(object? command, string exePath)
        {
            if (command is not null && GetOwnedPath(command, exePath) is null)
            {
                throw new InvalidOperationException("The Windows startup entry named MouseHands points to another command.");
            }
        }

        private static string? GetCommandTarget(object? value)
        {
            if (value is not string command || command.Length <= CommandSuffix.Length + 1 ||
                command.Length > MaxRunCommandLength || command[0] != '"' ||
                !command.EndsWith(CommandSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string target = command[1..^CommandSuffix.Length];
            return target.IndexOfAny(new[] { '"', '\0' }) < 0 && Path.IsPathFullyQualified(target) ? target : null;
        }

        private static bool IsMissingPortableEntry(string command, string exePath)
        {
            string? target = GetCommandTarget(command);
            if (target is null || SamePath(target, exePath) ||
                !string.Equals(Path.GetFileName(target), "MouseHands.exe", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            try
            {
                string? drive = Path.GetPathRoot(target);
                if (drive?.Length != 3 || new DriveInfo(drive).DriveType != DriveType.Fixed)
                {
                    return false;
                }
                File.GetAttributes(target);
                return false;
            }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
            {
                return false;
            }
        }

        private static string? GetOwnedPath(object? value, string exePath)
        {
            string? target = GetCommandTarget(value);
            if (target is null)
            {
                return null;
            }
            if (SamePath(target, exePath))
            {
                return target;
            }

            if (!string.Equals(Path.GetFileName(target), "MouseHands.exe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                // Avoid checking remote files on the thread that owns the mouse hook.
                string? drive = Path.GetPathRoot(target);
                if (drive?.Length != 3 || new DriveInfo(drive).DriveType is DriveType.Network or DriveType.Unknown or DriveType.NoRootDirectory)
                {
                    return null;
                }

                FileVersionInfo version = FileVersionInfo.GetVersionInfo(target);
                return version.ProductName == "MouseHands" && version.OriginalFilename == "MouseHands.dll"
                    ? target : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
            {
                return null;
            }
        }

        private static bool SamePath(string left, string right) =>
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private static string GetCommand(string exePath)
        {
            if (!Path.IsPathFullyQualified(exePath) || exePath.IndexOfAny(new[] { '"', '\0' }) >= 0)
            {
                throw new ArgumentException("A valid executable path is required.", nameof(exePath));
            }

            string command = "\"" + exePath + CommandSuffix;
            if (command.Length > MaxRunCommandLength)
            {
                throw new ArgumentException("Windows limits startup commands to 260 characters.", nameof(exePath));
            }

            return command;
        }

        private static bool HasDisabledApproval(RegistryKey root)
        {
            using var approvalKey = root.OpenSubKey(ApprovalKeyPath);
            // Explorer records the disabled flag in the low bit of a 12-byte approval value.
            return approvalKey?.GetValue(ValueName) is byte[] approval && approval.Length == 12 && (approval[0] & 1) != 0;
        }
    }
}
