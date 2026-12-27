using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;
using Steamworks;

namespace WiModManager
{
    sealed class Facts
    {
        internal bool Queued;
        internal volatile bool Scanned;
        internal volatile bool RunsCode;
        internal volatile bool HasContent;
        internal ulong Size;
        internal uint Updated;
    }

    /// <summary>
    /// The mod list being edited. It is the game's own ModMenuViewModel.Directories, so the game's
    /// dependency checks, profiles and saving all keep working on it.
    /// </summary>
    sealed class Mods
    {
        internal const ulong KeelId = 3835527459, AlpineId = 3832006068;
        internal const string BackupProfile = "My mods before friend sync";

        static readonly Dictionary<string, Facts> FactCache = new Dictionary<string, Facts>();
        static readonly FieldInfo CompatField = AccessTools.Field(typeof(SearchDirectory), "_compatibility");
        internal static volatile bool FactsChanged;

        internal readonly ModMenuViewModel Vm;
        List<KeyValuePair<SearchDirectory, bool>> _saved;

        internal Mods(ModMenuViewModel vm)
        {
            Vm = vm;
            if (Self.SavedTick() == null) KeepSelfOn(true); // new in the list, and running
            Remember();
            ScanInBackground();
        }

        internal TrulyObservableCollection<SearchDirectory> Dirs { get { return Vm.Directories; } }
        internal IEnumerable<SearchDirectory> All { get { return Dirs.Where(d => d.IsSettingsMod); } }
        internal List<SearchDirectory> Active { get { return All.Where(d => d.IsChecked).ToList(); } }

        // ---- facts about one mod

        internal static Facts FactsOf(SearchDirectory d)
        {
            string key = d.DirectoryInfo.FullName;
            Facts f;
            if (FactCache.TryGetValue(key, out f)) return f;
            f = new Facts();
            FactCache[key] = f;
            ReadSteamFacts(d, f);
            return f;
        }

        static void ReadSteamFacts(SearchDirectory d, Facts f)
        {
            if (!d.IsSteam || !SteamManager.Initialized) return;
            ulong size; string folder; uint time;
            if (SteamUGC.GetItemInstallInfo(d.steamId, out size, out folder, 1024, out time)) { f.Size = size; f.Updated = time; }
        }

        internal static void Forget(SearchDirectory d) { FactCache.Remove(d.DirectoryInfo.FullName); }

        internal void ScanInBackground()
        {
            List<KeyValuePair<string, Facts>> todo = new List<KeyValuePair<string, Facts>>();
            foreach (SearchDirectory d in All)
            {
                Facts f = FactsOf(d);
                if (f.Queued) continue;
                f.Queued = true;
                todo.Add(new KeyValuePair<string, Facts>(d.DirectoryInfo.FullName, f));
            }
            if (todo.Count == 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                foreach (KeyValuePair<string, Facts> t in todo)
                {
                    try { t.Value.RunsCode = Directory.EnumerateFiles(t.Key, "*.dll", SearchOption.AllDirectories).Any(); }
                    catch (Exception) { t.Value.RunsCode = true; } // unreadable: assume it may need a restart
                    try { t.Value.HasContent = Directory.GetDirectories(t.Key).Any(p => ContentFolders.Contains(Path.GetFileName(p))); }
                    catch (Exception) { t.Value.HasContent = false; }
                    t.Value.Scanned = true;
                }
                FactsChanged = true;
            });
        }

        internal static string NameOf(SearchDirectory d)
        {
            string n = ShareCode.Plain(d.Name);
            return n.Length == 0 ? d.DirectoryInfo.Name : n;
        }

        internal static ModCompatibility CompatOf(SearchDirectory d)
        {
            return CompatField == null ? null : CompatField.GetValue(d) as ModCompatibility;
        }

        internal static bool WrongVersion(SearchDirectory d)
        {
            ModCompatibility c = CompatOf(d);
            return c != null && c.HasInfo && !c.Matches(ModCompatibility.AppVersion);
        }

        internal static string MadeFor(SearchDirectory d)
        {
            ModCompatibility c = CompatOf(d);
            if (c == null || !c.HasInfo) return "Not stated";
            if (!string.IsNullOrEmpty(c.ExactVersion)) return c.ExactVersion + " only";
            if (!string.IsNullOrEmpty(c.ApproximateVersion)) return c.ApproximateVersion;
            string low = !string.IsNullOrEmpty(c.GreaterThanEqualToVersion) ? c.GreaterThanEqualToVersion : c.GreaterThanVersion;
            string high = !string.IsNullOrEmpty(c.LessThanEqualToVersion) ? c.LessThanEqualToVersion : c.LessThanVersion;
            if (!string.IsNullOrEmpty(low) && !string.IsNullOrEmpty(high)) return low + " up to " + high;
            return !string.IsNullOrEmpty(low) ? low + " or later" : "Up to " + high;
        }

        /// <summary>Folders that hold units, weapons, models or a campaign. Tools have none of these.</summary>
        static readonly HashSet<string> ContentFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "aircraft", "vessels", "ships", "land_units", "weapons", "ammunition", "assets", "dynamic_campaigns", "career"
        };

        /// <summary>Only what the files show. Mod names say too little to sort by subject.</summary>
        internal static readonly string[] Groups = { "Tools and features", "Ships, aircraft and other content" };

        internal static bool IsTool(SearchDirectory d)
        {
            return Self.Is(d) || FactsOf(d).RunsCode && !FactsOf(d).HasContent;
        }

        internal static string GroupOf(SearchDirectory d)
        {
            return IsTool(d) ? Groups[0] : Groups[1];
        }

        internal static string SizeText(ulong bytes)
        {
            if (bytes == 0) return "";
            double mb = bytes / 1048576.0;
            if (mb >= 1000) return (mb / 1024).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB";
            return Math.Max(1, Math.Round(mb)) + " MB";
        }

        internal static string Count(int n) { return n + (n == 1 ? " mod" : " mods"); }

        // ---- editing

        internal SearchDirectory Own { get { return All.FirstOrDefault(d => Self.IsRunning(d)); } }

        /// <summary>Only its own switch turns WiMod Manager off, not a profile that does not know it.</summary>
        void KeepSelfOn(bool on)
        {
            SearchDirectory own = Own;
            if (own == null || own.IsChecked == on) return;
            if (on) Toggle(own); else own.IsChecked = false;
        }

        internal bool LoadProfile(string name)
        {
            SearchDirectory own = Own;
            bool on = own != null && own.IsChecked;
            // Started from its mod folder, it needs Keel, which a profile such as an empty one turns off.
            SearchDirectory keel = on && Self.FromModFolder ? Active.FirstOrDefault(d => d.IsSteam && d.steamId.m_PublishedFileId == KeelId) : null;
            bool ok = Singleton<FileManager>.Instance.ApplyLoadOrderProfile(name, Dirs);
            KeepSelfOn(on);
            if (keel != null && !keel.IsChecked) Toggle(keel);
            return ok;
        }

        internal void Toggle(SearchDirectory d)
        {
            if (d.IsChecked) { d.IsChecked = false; return; }
            List<SearchDirectory> act = Active;
            d.IsChecked = true;
            if (act.Count > 0) PlaceAfter(d, act[act.Count - 1]); // new mods join at the end of the list in use
        }

        /// <summary>The player's own click on a mod, which can bring the mods it needs along.</summary>
        internal void Switch(SearchDirectory d)
        {
            Toggle(d);
            if (d.IsChecked && Plugin.WithNeeds.Value) BringNeeds(d, new HashSet<SearchDirectory>());
        }

        /// <summary>Turns on a mod that another one needs, above it when that one is in use.</summary>
        internal void TurnOnFor(SearchDirectory needed, SearchDirectory by)
        {
            if (!needed.IsChecked) Toggle(needed);
            PlaceAbove(needed, by);
            if (Plugin.WithNeeds.Value) BringNeeds(needed, new HashSet<SearchDirectory>());
        }

        /// <summary>Turns on the installed mods this one needs, and what those need, each above the mod that needs it.</summary>
        void BringNeeds(SearchDirectory d, HashSet<SearchDirectory> seen)
        {
            if (!seen.Add(d)) return; // two mods can name each other
            foreach (Need n in Needs.Of(this, d))
            {
                if (n.Here == null || n.Replaced || n.Here.IsChecked && !n.TooLow || seen.Contains(n.Here)) continue;
                if (!n.Here.IsChecked) Toggle(n.Here);
                PlaceAbove(n.Here, d);
                BringNeeds(n.Here, seen);
            }
        }

        void PlaceAbove(SearchDirectory d, SearchDirectory other)
        {
            int at = Active.IndexOf(other);
            if (at >= 0 && Active.IndexOf(d) > at) MoveTo(d, at);
        }

        void PlaceAfter(SearchDirectory d, SearchDirectory target)
        {
            Dirs.Remove(d);
            Dirs.Insert(Dirs.IndexOf(target) + 1, d);
        }

        /// <summary>Moves a mod to a position counted among the mods in use.</summary>
        internal void MoveTo(SearchDirectory d, int position)
        {
            List<SearchDirectory> act = Active;
            int now = act.IndexOf(d);
            if (now < 0) return;
            position = Math.Max(0, Math.Min(position, act.Count - 1));
            if (position == now) return;
            act.RemoveAt(now);
            Dirs.Remove(d);
            if (position < act.Count) Dirs.Insert(Dirs.IndexOf(act[position]), d);
            else Dirs.Insert(Dirs.IndexOf(act[act.Count - 1]) + 1, d);
        }

        // ---- unsaved changes

        internal void Remember()
        {
            _saved = All.Select(d => new KeyValuePair<SearchDirectory, bool>(d, d.IsChecked)).ToList();
        }

        internal List<SearchDirectory> SavedActive { get { return _saved.Where(p => p.Value).Select(p => p.Key).ToList(); } }

        internal bool Changed { get { return !SavedActive.SequenceEqual(Active); } }

        internal void Undo()
        {
            int at = FirstModIndex();
            foreach (KeyValuePair<SearchDirectory, bool> p in _saved)
            {
                p.Key.IsChecked = p.Value;
                Dirs.Remove(p.Key);
                Dirs.Insert(at++, p.Key);
            }
            foreach (SearchDirectory d in All.ToList())
                if (!_saved.Any(p => p.Key == d)) d.IsChecked = false; // downloaded since: keep it, switched off
        }

        internal bool RestartNeeded
        {
            get
            {
                List<SearchDirectory> a = SavedActive, b = Active;
                return a.Except(b).Concat(b.Except(a)).Any(d => FactsOf(d).RunsCode || !FactsOf(d).Scanned);
            }
        }

        /// <summary>Mods that are not in use yet and will be after Accept.</summary>
        internal List<SearchDirectory> TurnedOn { get { return Active.Except(SavedActive).ToList(); } }

        int FirstModIndex()
        {
            for (int i = 0; i < Dirs.Count; i++) if (Dirs[i].IsSettingsMod) return i;
            return Math.Max(0, Dirs.Count - 1);
        }

        // ---- sharing

        internal SharedList ToShared(IEnumerable<SearchDirectory> mods)
        {
            SharedList list = new SharedList();
            foreach (SearchDirectory d in mods)
            {
                if (Self.Is(d)) continue; // a menu, not something the game plays with
                if (!d.IsSteam) { list.LocalCount++; continue; }
                SharedMod m = new SharedMod();
                m.Id = d.steamId.m_PublishedFileId;
                m.Updated = FactsOf(d).Updated;
                list.Mods.Add(m);
            }
            return list;
        }

        internal SearchDirectory Find(ulong id)
        {
            return All.FirstOrDefault(d => d.IsSteam && d.steamId.m_PublishedFileId == id);
        }

        /// <summary>A mod loader the player relies on stays on even if the friend uses a different one.</summary>
        internal static bool IsLoader(SearchDirectory d)
        {
            return d.IsSteam && (d.steamId.m_PublishedFileId == KeelId || d.steamId.m_PublishedFileId == AlpineId);
        }

        internal List<SearchDirectory> LoadersToKeep(SharedList target)
        {
            HashSet<ulong> ids = new HashSet<ulong>(target.Mods.Select(m => m.Id));
            return Active.Where(d => IsLoader(d) && !ids.Contains(d.steamId.m_PublishedFileId)).ToList();
        }

        /// <summary>Adds mods that finished downloading since the menu opened.</summary>
        internal void PickUpNewMods()
        {
            HashSet<string> have = new HashSet<string>(All.Select(d => d.DirectoryInfo.FullName), StringComparer.OrdinalIgnoreCase);
            foreach (SearchDirectory d in Singleton<FileManager>.Instance.GetSearchDirectories())
            {
                if (!d.IsSettingsMod || have.Contains(d.DirectoryInfo.FullName)) continue;
                d.IsChecked = false;
                Forget(d); // an earlier copy in the same folder may have been different
                Dirs.Insert(Math.Max(0, Dirs.Count - 1), d); // the base game stays last
            }
            ScanInBackground();
        }

        /// <summary>Makes the list in use match a friend's. Mods that could not be had are skipped.</summary>
        internal void Match(SharedList target) { Arrange(Dirs, target, KeepIds(target)); }

        /// <summary>Saves a friend's list as a profile without touching the mods in use. Returns the name it got.</summary>
        internal string SaveAsProfile(SharedList target)
        {
            FileManager files = Singleton<FileManager>.Instance;
            TrulyObservableCollection<SearchDirectory> copy = files.GetSearchDirectories();
            Arrange(copy, target, KeepIds(target));
            string wanted = target.Name ?? "Friend's mods", name = wanted;
            List<string> taken = files.GetLoadOrderProfileNames();
            taken.Add(BackupProfile);
            for (int n = 2; taken.Contains(name, StringComparer.OrdinalIgnoreCase); n++) name = wanted + " (" + n + ")";
            files.SaveLoadOrderProfile(name, copy);
            return name;
        }

        List<ulong> KeepIds(SharedList target) { return LoadersToKeep(target).Select(d => d.steamId.m_PublishedFileId).ToList(); }

        static void Arrange(TrulyObservableCollection<SearchDirectory> dirs, SharedList target, List<ulong> first)
        {
            List<SearchDirectory> mods = dirs.Where(d => d.IsSettingsMod).ToList(), order = new List<SearchDirectory>();
            foreach (ulong id in first.Concat(target.Mods.Select(m => m.Id)))
            {
                SearchDirectory d = mods.FirstOrDefault(x => x.IsSteam && x.steamId.m_PublishedFileId == id);
                if (d != null) order.Add(d);
            }
            foreach (SearchDirectory d in mods) if (d.IsChecked && !order.Contains(d) && !Self.Is(d)) d.IsChecked = false;
            int at = 0;
            while (at < dirs.Count - 1 && !dirs[at].IsSettingsMod) at++;
            foreach (SearchDirectory d in order)
            {
                d.IsChecked = true;
                dirs.Remove(d);
                dirs.Insert(at++, d);
            }
        }

        /// <summary>
        /// Reads a saved profile the way the game stores it, ModN=folder,on,workshopId. Mods that are
        /// not installed here right now are included, since a friend can still download them.
        /// </summary>
        internal SharedList ReadProfile(string name)
        {
            IniHandler ini = Utils.openPersistentIniFile("", "usersettings.ini", true, false);
            string section = "LoadOrderProfile_" + name.Trim();
            if (ini == null || !ini.doesSectionExist(section)) return null;
            SharedList list = new SharedList();
            list.Name = name;
            int count = ini.readValue(section, "NumberOfModFiles", 0, true);
            for (int i = 1; i <= count; i++)
            {
                string[] parts = ini.readValue(section, "Mod" + i + "Directory", "", true).Split(',');
                bool on;
                if (parts[0].Trim().Length == 0 || string.Equals(parts[0].Trim(), "WiModManager", StringComparison.OrdinalIgnoreCase) || (parts.Length > 1 && bool.TryParse(parts[1], out on) && !on)) continue;
                ulong id = 0;
                if (parts.Length > 2) ulong.TryParse(parts[2].Trim(), out id);
                if (id == 0) { list.LocalCount++; continue; }
                if (list.Mods.Any(m => m.Id == id)) continue;
                SharedMod mod = new SharedMod();
                mod.Id = id;
                SearchDirectory here = Find(id);
                if (here != null && Self.Is(here)) continue;
                if (here != null) mod.Updated = FactsOf(here).Updated;
                list.Mods.Add(mod);
            }
            return list;
        }
    }
}