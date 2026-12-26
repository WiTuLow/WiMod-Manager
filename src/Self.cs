using System;
using System.Diagnostics;
using System.IO;
using SeaPower;
using UnityEngine;

namespace WiModManager
{
    /// <summary>
    /// WiMod Manager's own line in the mod list. The plugin is loaded by BepInEx whatever the list says,
    /// so it adds a small folder the game lists as a mod, and that line's tick decides which menu opens.
    /// </summary>
    static class Self
    {
        const string FolderName = "WiModManager";

        internal static bool Is(SearchDirectory d)
        {
            return string.Equals(d.DirectoryInfo.Name, FolderName, StringComparison.OrdinalIgnoreCase);
        }

        internal static void AddToModList()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, FolderName), info = Path.Combine(folder, "_info.ini");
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
                ProcessStartInfo info = new ProcessStartInfo("cmd.exe", "/d /s /c \"" + command + "\"");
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