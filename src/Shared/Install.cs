using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace ClaudeMonitor
{
    /// <summary>Where the two Claudes live on this PC, found the same way by the installer and the program.</summary>
    static class ClaudeFound
    {
        /// <summary>The desktop app: its data folder for either kind of installation (Microsoft Store or the plain installer).</summary>
        public static bool Desktop()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            try
            {
                return (Directory.Exists(Path.Combine(local, "Claude-Data")) && Directory.GetDirectories(Path.Combine(local, "Claude-Data"), "claude_*").Length > 0)
                    || (Directory.Exists(Path.Combine(local, "Packages")) && Directory.GetDirectories(Path.Combine(local, "Packages"), "Claude_*").Length > 0)
                    || Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude"))
                    || Directory.Exists(Path.Combine(local, "AnthropicClaude"));
            }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>Claude Code, the terminal Claude: its own folder in the profile, npm's folder, then the PATH. Null when it is not installed.</summary>
        public static string CodeExe()
        {
            var places = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm") };
            places.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries));
            foreach (string place in places)
                foreach (string name in new[] { "claude.exe", "claude.cmd" })
                    try { string file = Path.Combine(place.Trim(), name); if (File.Exists(file)) return file; }
                    catch (ArgumentException) { }
            return null;
        }
    }

    /// <summary>What an installation leaves on the PC besides its folder: two shortcuts and the entry in Windows' list of installed apps.</summary>
    static class Install
    {
        public const string ExeName = "ClaudeMonitor.exe";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ClaudeMonitor";

        public static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Brand.Name + ".lnk"); } }
        public static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Brand.Name + ".lnk"); } }

        /// <summary>Where the program goes unless the user picks another folder: their own profile, so no administrator is needed.</summary>
        public static string DefaultFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Brand.Name); } }

        /// <summary>Writes a shortcut through the Windows Script Host, which every Windows has.</summary>
        public static void Shortcut(string link, string target, string arguments)
        {
            Type type = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(type);
            dynamic shortcut = shell.CreateShortcut(link);
            shortcut.TargetPath = target;
            shortcut.Arguments = arguments;
            shortcut.WorkingDirectory = Path.GetDirectoryName(target);
            shortcut.Description = "Keeps Claude running and shows why it closed";
            shortcut.Save();
        }

        public static void Register(string folder, long sizeKb)
        {
            string exe = Path.Combine(folder, ExeName);
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", Brand.Name);
                key.SetValue("DisplayVersion", Brand.Version);
                key.SetValue("Publisher", Brand.Author);
                key.SetValue("URLInfoAbout", Brand.Repo);
                key.SetValue("InstallLocation", folder);
                key.SetValue("DisplayIcon", exe);
                key.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                key.SetValue("EstimatedSize", (int)sizeKb, RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        public static void Unregister()
        {
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            foreach (string link in new[] { StartMenuLink, DesktopLink })
                try { File.Delete(link); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        /// <summary>The folder of an existing installation, or null.</summary>
        public static string Existing()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                return key == null ? null : key.GetValue("InstallLocation") as string;
        }
    }
}
