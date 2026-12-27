using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SeaPower;
using UnityEngine;

namespace WiModManager
{
    /// <summary>
    /// WiMod Manager's own line in the mod list. As a Workshop mod, Keel only starts it when that line is
    /// ticked. Copied into BepInEx\plugins it always starts, so there it adds a small folder the game lists
    /// as a mod, and that line's tick decides which menu opens.
    /// </summary>
    static class Self
    {
        const string FolderName = "WiModManager", FileName = "WiModManager.dll";
        static readonly Dictionary<string, bool> Known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>True when a mod loader started it from a mod folder, false when BepInEx did from its plugins folder.</summary>
        internal static readonly bool FromModFolder = !(typeof(Self).Assembly.Location ?? "").StartsWith(
            BepInEx.Paths.PluginPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        internal static bool Is(SearchDirectory d)
        {
            string folder = d.DirectoryInfo.FullName;
            bool known;
            if (!Known.TryGetValue(folder, out known))
                Known[folder] = known = IsListEntry(d) || File.Exists(Path.Combine(folder, FileName));
            return known;
        }

        /// <summary>The line whose tick decides about the copy that is running.</summary>
        internal static bool IsRunning(SearchDirectory d) { return FromModFolder ? Is(d) : IsListEntry(d); }

        static bool IsListEntry(SearchDirectory d)
        {
            return string.Equals(d.DirectoryInfo.Name, FolderName, StringComparison.OrdinalIgnoreCase);
        }

        internal static void AddToModList()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, FolderName), info = Path.Combine(folder, "_info.ini");
            if (FromModFolder)
            {
                // Left over from a copy in BepInEx\plugins: that line would do nothing now.
                if (File.Exists(info) && Directory.GetFileSystemEntries(folder).Length == 1) Directory.Delete(folder, true);
                return;
            }
            if (File.Exists(info)) return;
            Directory.CreateDirectory(folder);
            File.WriteAllText(info, string.Join("\r\n", new[]
            {
                "[Language_en]",
                "Name=WiMod Manager",
                "Description=The mod menu you can share mod lists with. Turn it off to get the game's own Mod Manager back. To return to this one, tick WiMod Manager there and press Accept.",
                "",
                "[Compatibility]",
                "ApproximateVersion=0.9.0",
                ""
            }));
        }

        /// <summary>The saved tick: true, false, or null when the list was never saved with this line in it.</summary>
        internal static bool? SavedTick()
        {
            if (FromModFolder) return true; // it would not have been started otherwise
            IniHandler ini = Utils.openPersistentIniFile("", "usersettings.ini", true, false);
            if (ini == null) return null;
            int count = ini.readValue("LoadOrder", "NumberOfModFiles", 0, true);
            for (int i = 1; i <= count; i++)
            {
                string[] parts = ini.readValue("LoadOrder", "Mod" + i + "Directory", "", true).Split(',');
                bool on;
                if (string.Equals(parts[0].Trim(), FolderName, StringComparison.OrdinalIgnoreCase))
                    return parts.Length < 2 || !bool.TryParse(parts[1], out on) || on;
            }
            return null;
        }
    }

    static class Restarter
    {
        /// <summary>
        /// Closes the game and has a hidden command start it again through Steam. Steam refuses to start
        /// a game that is still running, so the command first waits, up to a minute, for this one to end.
        /// </summary>
        internal static void Restart()
        {
            try
            {
                int pid = Process.GetCurrentProcess().Id;
                string wait = "%SystemRoot%\\System32\\ping.exe -n {0} 127.0.0.1 >nul";
                string command = "for /l %i in (1,1,60) do @(%SystemRoot%\\System32\\tasklist.exe /nh /fi \"PID eq " + pid +
                    "\" | %SystemRoot%\\System32\\find.exe \"" + pid + "\" >nul && " + string.Format(wait, 2) +
                    " || (" + string.Format(wait, 4) + " & start \"\" steam://rungameid/1286220 & exit))";
                ProcessStartInfo info = new ProcessStartInfo(Path.Combine(System.Environment.SystemDirectory, "cmd.exe"), "/d /s /c \"" + command + "\"");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                // BepInEx's marks for this run would keep it from starting in the next one.
                foreach (string key in new System.Collections.ArrayList(info.EnvironmentVariables.Keys))
                    if (key.StartsWith("DOORSTOP_", StringComparison.OrdinalIgnoreCase)) info.EnvironmentVariables.Remove(key);
                using (Process.Start(info)) { }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Could not arrange the restart, start the game again from Steam: " + e);
            }
            Application.Quit();
        }
    }
}