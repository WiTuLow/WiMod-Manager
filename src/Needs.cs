using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;
using Steamworks;
using UnityEngine;

namespace WiModManager
{
    /// <summary>A mod that another mod needs, as listed on its Workshop page.</summary>
    sealed class Need
    {
        internal ulong Id;
        internal SearchDirectory Here; // null when it is not installed
        internal bool TooLow;          // in use, but it has to load above the mod that needs it
        internal bool Replaced;        // Keel starts Anchor Chain mods itself
    }

    /// <summary>What Steam says about a mod that is not installed.</summary>
    sealed class Offer
    {
        internal ulong Size;
        internal bool Usable; // made for this game and not banned
        internal List<PublishedFileId_t> Needs = new List<PublishedFileId_t>();
    }

    /// <summary>One needed mod being downloaded.</summary>
    sealed class Fetching
    {
        internal ulong For; // the mod that needs it
        internal int Percent;
        internal bool Failed;
    }

    /// <summary>
    /// Which mods a mod needs. The game asks Steam for that when its menu opens; only the names of
    /// mods that are not installed are looked up here.
    /// </summary>
    static class Needs
    {
        const ulong AnchorChainId = 3380210757, SeaLifterId = 3390724600;
        static readonly FieldInfo CacheField = AccessTools.Field(typeof(ModMenuViewModel), "_dependencyCache");
        static readonly Dictionary<ulong, string> Names = new Dictionary<ulong, string>
        {
            { AnchorChainId, "Anchor Chain" }, { SeaLifterId, "SeaLifter" }
        };
        static readonly HashSet<ulong> Gone = new HashSet<ulong>();
        static readonly HashSet<ulong> Asked = new HashSet<ulong>();
        static readonly Dictionary<ulong, Offer> Offers = new Dictionary<ulong, Offer>();
        static readonly Dictionary<ulong, Fetching> Downloads = new Dictionary<ulong, Fetching>();
        static readonly List<ulong> Arrived = new List<ulong>();
        const float StallSeconds = 180f;
        internal static bool Changed;

        static Dictionary<PublishedFileId_t, List<PublishedFileId_t>> Cache(Mods mods)
        {
            return CacheField == null ? null : CacheField.GetValue(mods.Vm) as Dictionary<PublishedFileId_t, List<PublishedFileId_t>>;
        }

        /// <summary>How many mods the game has an answer for; it grows when Steam replies.</summary>
        internal static int Known(Mods mods)
        {
            Dictionary<PublishedFileId_t, List<PublishedFileId_t>> cache = Cache(mods);
            return cache == null ? 0 : cache.Count;
        }

        internal static List<Need> Of(Mods mods, SearchDirectory d)
        {
            List<Need> needs = new List<Need>();
            Dictionary<PublishedFileId_t, List<PublishedFileId_t>> cache = Cache(mods);
            List<PublishedFileId_t> ids;
            if (cache == null || !d.IsSteam || !cache.TryGetValue(d.steamId, out ids) || ids == null) return needs;
            bool keel = mods.Active.Any(m => m.IsSteam && m.steamId.m_PublishedFileId == Mods.KeelId);
            foreach (ulong id in ids.Select(i => i.m_PublishedFileId).Distinct())
            {
                Need n = new Need();
                n.Id = id;
                n.Here = mods.Find(id);
                bool on = n.Here != null && n.Here.IsChecked;
                n.TooLow = on && d.IsChecked && !Loader(id) && mods.Dirs.IndexOf(n.Here) > mods.Dirs.IndexOf(d);
                n.Replaced = !on && keel && id == AnchorChainId;
                needs.Add(n);
            }
            return needs;
        }

        /// <summary>The game leaves these two out of its checks, since another mod loader can take their place.</summary>
        static bool Loader(ulong id) { return id == AnchorChainId || id == SeaLifterId; }

        /// <summary>True for what "Fix this" can solve: turning on or moving a mod that is installed.</summary>
        internal static bool Fixable(Need n) { return n.Here != null && !Loader(n.Id) && (!n.Here.IsChecked || n.TooLow); }

        /// <summary>The name, or null while Steam has not given one.</summary>
        internal static string KnownName(Need n)
        {
            if (n.Here != null) return Mods.NameOf(n.Here);
            string name;
            return Names.TryGetValue(n.Id, out name) ? name : null;
        }

        /// <summary>Steam answered that it has no such item, or none that everyone can see.</summary>
        internal static bool IsGone(Need n) { return n.Here == null && Gone.Contains(n.Id); }

        internal static string NameOf(Need n) { return KnownName(n) ?? "Workshop item " + n.Id; }

        internal static void OpenPage(ulong id)
        {
            if (SteamManager.Initialized) SteamFriends.ActivateGameOverlayToWebPage("steam://url/CommunityFilePage/" + id);
        }

        internal static Offer OfferOf(Need n)
        {
            Offer o;
            return Offers.TryGetValue(n.Id, out o) ? o : null;
        }

        internal static Fetching DownloadOf(Need n)
        {
            Fetching f;
            return Downloads.TryGetValue(n.Id, out f) ? f : null;
        }

        /// <summary>Subscribes to a needed mod and downloads it. Only for items made for this game.</summary>
        internal static void Download(Need n, SearchDirectory by)
        {
            Offer o = OfferOf(n);
            Fetching old = DownloadOf(n);
            if (o == null || !o.Usable || !SteamManager.Initialized || old != null && !old.Failed) return;
            Fetching f = new Fetching();
            f.For = by.steamId.m_PublishedFileId;
            Downloads[n.Id] = f;
            Changed = true;
            Runner.Run(Fetch(n.Id, f));
        }

        static IEnumerator Fetch(ulong id, Fetching f)
        {
            PublishedFileId_t file = new PublishedFileId_t(id);
            bool done = false; EResult res = EResult.k_EResultFail;
            CallResult<RemoteStorageSubscribePublishedFileResult_t> call = CallResult<RemoteStorageSubscribePublishedFileResult_t>.Create(null);
            call.Set(SteamUGC.SubscribeItem(file),
                delegate(RemoteStorageSubscribePublishedFileResult_t r, bool io) { res = io ? EResult.k_EResultIOFailure : r.m_eResult; done = true; });
            float until = Time.realtimeSinceStartup + 20f;
            while (!done && Time.realtimeSinceStartup < until) yield return null;
            call.Dispose();
            if (res != EResult.k_EResultOK)
            {
                Plugin.Log.LogWarning("Could not subscribe to " + id + ": " + res);
                f.Failed = true; Changed = true;
                yield break;
            }
            SteamUGC.DownloadItem(file, true);
            ulong last = 0;
            float lastProgress = Time.realtimeSinceStartup;
            while (true)
            {
                EItemState st = (EItemState)SteamUGC.GetItemState(file);
                bool busy = (st & (EItemState.k_EItemStateDownloading | EItemState.k_EItemStateDownloadPending | EItemState.k_EItemStateNeedsUpdate)) != 0;
                if ((st & EItemState.k_EItemStateInstalled) != 0 && !busy) break;
                ulong now, total;
                if (SteamUGC.GetItemDownloadInfo(file, out now, out total) && total > 0)
                {
                    int percent = (int)Math.Min(100, now * 100.0 / total);
                    if (percent != f.Percent) { f.Percent = percent; Changed = true; }
                    if (now != last) { last = now; lastProgress = Time.realtimeSinceStartup; }
                }
                if (Time.realtimeSinceStartup - lastProgress > StallSeconds) { f.Failed = true; Changed = true; yield break; }
                yield return new WaitForSecondsRealtime(0.5f);
            }
            Arrived.Add(id);
        }

        /// <summary>Puts finished downloads in the open menu's list, and turns them on when the player wants that.</summary>
        internal static void TakeArrived(Mods mods)
        {
            if (Arrived.Count == 0) return;
            List<ulong> ids = Arrived.ToList();
            Arrived.Clear();
            mods.PickUpNewMods();
            Dictionary<PublishedFileId_t, List<PublishedFileId_t>> cache = Cache(mods);
            foreach (ulong id in ids)
            {
                Fetching f = Downloads[id];
                Offer o;
                PublishedFileId_t file = new PublishedFileId_t(id);
                // The game only asked what mods need when its menu opened, before this one was here.
                if (cache != null && Offers.TryGetValue(id, out o) && !cache.ContainsKey(file)) cache[file] = o.Needs;
                SearchDirectory here = mods.Find(id), by = mods.Find(f.For);
                if (here == null) { f.Failed = true; continue; }
                Downloads.Remove(id);
                if (Plugin.WithNeeds.Value && by != null && by.IsChecked) mods.TurnOnFor(here, by);
            }
            Changed = true;
        }

        /// <summary>Lets Steam be asked again, each time the menu opens.</summary>
        internal static void Retry() { Asked.Clear(); }

        internal static void LookUpNames(IEnumerable<Need> needs)
        {
            if (!SteamManager.Initialized) return;
            PublishedFileId_t[] ids = needs.Where(n => n.Here == null && !Asked.Contains(n.Id))
                .Take(50).Select(n => new PublishedFileId_t(n.Id)).ToArray();
            if (ids.Length == 0) return;
            foreach (PublishedFileId_t id in ids) Asked.Add(id.m_PublishedFileId);
            Runner.Run(Ask(ids));
        }

        static IEnumerator Ask(PublishedFileId_t[] ids)
        {
            bool done = false, failed = false;
            SteamUGCQueryCompleted_t result = default(SteamUGCQueryCompleted_t);
            UGCQueryHandle_t handle = SteamUGC.CreateQueryUGCDetailsRequest(ids, (uint)ids.Length);
            SteamUGC.SetReturnChildren(handle, true);
            CallResult<SteamUGCQueryCompleted_t> call = CallResult<SteamUGCQueryCompleted_t>.Create(null);
            call.Set(SteamUGC.SendQueryUGCRequest(handle), delegate(SteamUGCQueryCompleted_t r, bool io) { result = r; failed = io; done = true; });
            float until = Time.realtimeSinceStartup + 20f;
            while (!done && Time.realtimeSinceStartup < until) yield return null;
            if (done && !failed && result.m_eResult == EResult.k_EResultOK)
            {
                HashSet<ulong> found = new HashSet<ulong>();
                for (uint i = 0; i < result.m_unNumResultsReturned; i++)
                {
                    SteamUGCDetails_t det;
                    if (!SteamUGC.GetQueryUGCResult(handle, i, out det) || det.m_eResult != EResult.k_EResultOK) continue;
                    found.Add(det.m_nPublishedFileId.m_PublishedFileId);
                    Offer o = new Offer();
                    o.Usable = !det.m_bBanned && det.m_nConsumerAppID == SteamUtils.GetAppID();
                    o.Size = det.m_ulTotalFilesSize > 0 ? det.m_ulTotalFilesSize : (ulong)Math.Max(0, det.m_nFileSize);
                    PublishedFileId_t[] children = new PublishedFileId_t[det.m_unNumChildren];
                    if (children.Length > 0 && SteamUGC.GetQueryUGCChildren(handle, i, children, det.m_unNumChildren)) o.Needs.AddRange(children);
                    Offers[det.m_nPublishedFileId.m_PublishedFileId] = o;
                    string name = Sync.Short(det.m_rgchTitle);
                    if (name.Length > 0) Names[det.m_nPublishedFileId.m_PublishedFileId] = name;
                }
                foreach (PublishedFileId_t id in ids)
                    if (found.Contains(id.m_PublishedFileId)) Gone.Remove(id.m_PublishedFileId); else Gone.Add(id.m_PublishedFileId);
            }
            SteamUGC.ReleaseQueryUGCRequest(handle);
            call.Dispose();
            Changed = true;
        }
    }
}
