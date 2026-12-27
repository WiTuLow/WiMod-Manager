using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SeaPower;
using Steamworks;
using UnityEngine;

namespace WiModManager
{
    sealed class Friend
    {
        internal CSteamID Id;
        internal string Name;
        internal SharedList List;
    }

    /// <summary>
    /// Shares the mod list with Steam friends through rich presence. Steam lobbies are deliberately
    /// not used: Seapower Multiplayer reacts to every lobby this game creates by starting to host.
    /// </summary>
    static class Presence
    {
        const string CountKey = "wimod_n", PartKey = "wimod_";
        const int PartSize = 240, MaxParts = 12;
        static int _partsSet;

        internal static bool Sharing { get; private set; }

        internal static bool Share(string code)
        {
            if (!SteamManager.Initialized) return false;
            int parts = (code.Length + PartSize - 1) / PartSize;
            if (parts > MaxParts) return false;
            bool ok = true;
            for (int i = 0; i < parts; i++)
                ok &= SteamFriends.SetRichPresence(PartKey + i, code.Substring(i * PartSize, Math.Min(PartSize, code.Length - i * PartSize)));
            for (int i = parts; i < _partsSet; i++) SteamFriends.SetRichPresence(PartKey + i, "");
            ok &= SteamFriends.SetRichPresence(CountKey, parts.ToString());
            _partsSet = Math.Max(_partsSet, parts);
            Sharing = ok;
            if (!ok) Stop();
            return ok;
        }

        internal static void Stop()
        {
            Sharing = false;
            if (!SteamManager.Initialized) return;
            SteamFriends.SetRichPresence(CountKey, "");
            for (int i = 0; i < _partsSet; i++) SteamFriends.SetRichPresence(PartKey + i, "");
            _partsSet = 0;
        }

        /// <summary>Friends who have Sea Power open now, with their list when they share one.</summary>
        internal static List<Friend> FriendsInGame()
        {
            List<Friend> found = new List<Friend>();
            if (!SteamManager.Initialized) return found;
            int n = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            AppId_t app = SteamUtils.GetAppID();
            for (int i = 0; i < n; i++)
            {
                CSteamID id = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                FriendGameInfo_t game;
                if (!SteamFriends.GetFriendGamePlayed(id, out game) || game.m_gameID.AppID() != app) continue;
                SteamFriends.RequestFriendRichPresence(id); // answer arrives later and shows on the next refresh
                Friend f = new Friend();
                f.Id = id;
                f.Name = ShareCode.Plain(SteamFriends.GetFriendPersonaName(id));
                if (f.Name.Length == 0) f.Name = "Steam friend";
                f.List = Read(id);
                found.Add(f);
            }
            return found.OrderBy(f => f.List == null).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static SharedList Read(CSteamID id)
        {
            int parts;
            if (!int.TryParse(SteamFriends.GetFriendRichPresence(id, CountKey), out parts) || parts < 1 || parts > MaxParts) return null;
            string code = "";
            for (int i = 0; i < parts; i++) code += SteamFriends.GetFriendRichPresence(id, PartKey + i);
            SharedList list; string error;
            return ShareCode.TryDecode(code, out list, out error) ? list : null;
        }
    }

    enum SyncStep { Idle, Checking, Review, Downloading, Done }

    sealed class Missing
    {
        internal ulong Id;
        internal string Name;
        internal ulong Size;
    }

    /// <summary>Compares a friend's list with this PC, downloads what is missing and matches the list.</summary>
    sealed class Sync
    {
        const float StallSeconds = 180f;
        readonly Mods _mods;
        int _run; // raising this abandons any coroutine still going
        int _subscribed; // mods this download subscribed to, or was subscribing to

        internal SyncStep Step = SyncStep.Idle;
        internal string From = "your friend";
        internal string Error;
        internal string Note; // what a stopped download left behind
        internal SharedList Target;
        internal List<Missing> ToGet = new List<Missing>();
        internal List<string> Unavailable = new List<string>();
        internal List<SearchDirectory> Outdated = new List<SearchDirectory>();
        internal List<SearchDirectory> NewerHere = new List<SearchDirectory>();
        internal List<string> Failed = new List<string>();
        internal ulong BytesDone, BytesTotal;
        internal bool Dirty;
        internal string SavedAs; // set when the list was kept as a profile instead of put in use

        internal Sync(Mods mods) { _mods = mods; }

        internal void Cancel()
        {
            Note = Step == SyncStep.Downloading && _subscribed > 0
                ? "Stopped. You are still subscribed to " + Mods.Count(_subscribed) + " from this list, so Steam keeps downloading. Unsubscribe in Steam if you don't want them."
                : null;
            _run++; Step = SyncStep.Idle; Target = null; Error = null; Dirty = true;
        }

        internal void Start(SharedList target, string from)
        {
            _run++;
            Target = target;
            From = from;
            Error = null;
            Note = null;
            SavedAs = null;
            ToGet.Clear(); Unavailable.Clear(); Outdated.Clear(); NewerHere.Clear(); Failed.Clear();
            Step = SyncStep.Checking;
            Dirty = true;
            Runner.Run(Check(_run));
        }

        IEnumerator Check(int run)
        {
            List<ulong> missing = new List<ulong>();
            foreach (SharedMod m in Target.Mods)
            {
                SearchDirectory d = _mods.Find(m.Id);
                if (d == null) { missing.Add(m.Id); continue; }
                uint mine = Mods.FactsOf(d).Updated;
                if (mine != 0 && m.Updated != 0 && mine < m.Updated) Outdated.Add(d);
                else if (mine != 0 && m.Updated != 0 && mine > m.Updated) NewerHere.Add(d);
            }
            if (missing.Count > 0 && !SteamManager.Initialized)
            {
                Error = "Steam is not connected, so missing mods can't be looked up.";
                Step = SyncStep.Idle; Dirty = true;
                yield break;
            }

            AppId_t app = missing.Count > 0 ? SteamUtils.GetAppID() : default(AppId_t);
            for (int start = 0; start < missing.Count; start += 50)
            {
                PublishedFileId_t[] page = missing.Skip(start).Take(50).Select(i => new PublishedFileId_t(i)).ToArray();
                bool done = false, failed = false;
                SteamUGCQueryCompleted_t result = default(SteamUGCQueryCompleted_t);
                UGCQueryHandle_t handle = SteamUGC.CreateQueryUGCDetailsRequest(page, (uint)page.Length);
                CallResult<SteamUGCQueryCompleted_t> call = CallResult<SteamUGCQueryCompleted_t>.Create(null);
                call.Set(SteamUGC.SendQueryUGCRequest(handle), delegate(SteamUGCQueryCompleted_t r, bool io) { result = r; failed = io; done = true; });
                float until = Time.realtimeSinceStartup + 20f;
                while (!done && Time.realtimeSinceStartup < until) yield return null;
                bool ok = done && !failed && result.m_eResult == EResult.k_EResultOK;
                HashSet<ulong> answered = new HashSet<ulong>();
                if (ok)
                {
                    for (uint i = 0; i < result.m_unNumResultsReturned; i++)
                    {
                        SteamUGCDetails_t det;
                        if (!SteamUGC.GetQueryUGCResult(handle, i, out det)) continue;
                        // Only items made for this game: a list from someone else must not pull in anything more.
                        if (det.m_eResult != EResult.k_EResultOK || det.m_bBanned || det.m_nConsumerAppID != app) continue;
                        Missing m = new Missing();
                        m.Id = det.m_nPublishedFileId.m_PublishedFileId;
                        if (!missing.Contains(m.Id) || !answered.Add(m.Id)) continue;
                        m.Name = Short(det.m_rgchTitle);
                        m.Size = det.m_ulTotalFilesSize > 0 ? det.m_ulTotalFilesSize : (ulong)Math.Max(0, det.m_nFileSize);
                        if (run == _run) ToGet.Add(m);
                    }
                }
                SteamUGC.ReleaseQueryUGCRequest(handle);
                call.Dispose();
                if (run != _run) yield break;
                if (!ok)
                {
                    Error = "The Workshop didn't answer. Check your connection and try again.";
                    Step = SyncStep.Idle; Dirty = true;
                    yield break;
                }
                foreach (PublishedFileId_t id in page)
                    if (!answered.Contains(id.m_PublishedFileId)) Unavailable.Add("Workshop item " + id.m_PublishedFileId);
            }
            if (run != _run) yield break;
            Step = SyncStep.Review;
            Dirty = true;
        }

        internal static string Short(string s)
        {
            s = ShareCode.Plain(s);
            return s.Length > 80 ? s.Substring(0, 80) + "..." : s;
        }

        internal ulong DownloadSize { get { ulong t = 0; foreach (Missing m in ToGet) t += m.Size; return t; } }

        internal void Accept(bool asProfile)
        {
            if (Step != SyncStep.Review) return;
            Step = SyncStep.Downloading;
            BytesDone = 0; BytesTotal = DownloadSize;
            _subscribed = 0;
            Dirty = true;
            Runner.Run(Fetch(_run, asProfile));
        }

        IEnumerator Fetch(int run, bool asProfile)
        {
            Dictionary<ulong, string> waiting = new Dictionary<ulong, string>();
            foreach (Missing m in ToGet)
            {
                bool done = false; EResult res = EResult.k_EResultFail;
                _subscribed++;
                CallResult<RemoteStorageSubscribePublishedFileResult_t> call = CallResult<RemoteStorageSubscribePublishedFileResult_t>.Create(null);
                call.Set(SteamUGC.SubscribeItem(new PublishedFileId_t(m.Id)),
                    delegate(RemoteStorageSubscribePublishedFileResult_t r, bool io) { res = io ? EResult.k_EResultIOFailure : r.m_eResult; done = true; });
                float until = Time.realtimeSinceStartup + 20f;
                while (!done && Time.realtimeSinceStartup < until) yield return null;
                call.Dispose();
                if (run != _run) yield break;
                if (res == EResult.k_EResultOK) { waiting[m.Id] = m.Name; SteamUGC.DownloadItem(new PublishedFileId_t(m.Id), true); }
                else { _subscribed--; Plugin.Log.LogWarning("Could not subscribe to " + m.Id + ": " + res); Failed.Add(m.Name); }
            }
            foreach (SearchDirectory d in Outdated)
            {
                if (SteamUGC.DownloadItem(d.steamId, true)) waiting[d.steamId.m_PublishedFileId] = Mods.NameOf(d);
                else Failed.Add(Mods.NameOf(d));
            }

            Dictionary<ulong, ulong> got = new Dictionary<ulong, ulong>();
            Dictionary<ulong, ulong> size = ToGet.ToDictionary(m => m.Id, m => m.Size);
            float lastProgress = Time.realtimeSinceStartup;
            ulong lastBytes = 0;
            int lastCount = waiting.Count;
            while (waiting.Count > 0)
            {
                foreach (ulong id in waiting.Keys.ToList())
                {
                    PublishedFileId_t file = new PublishedFileId_t(id);
                    EItemState st = (EItemState)SteamUGC.GetItemState(file);
                    bool busy = (st & (EItemState.k_EItemStateDownloading | EItemState.k_EItemStateDownloadPending | EItemState.k_EItemStateNeedsUpdate)) != 0;
                    if ((st & EItemState.k_EItemStateInstalled) != 0 && !busy)
                    {
                        waiting.Remove(id);
                        if (size.ContainsKey(id)) got[id] = size[id];
                        continue;
                    }
                    ulong now, total;
                    if (SteamUGC.GetItemDownloadInfo(file, out now, out total) && total > 0)
                    {
                        got[id] = now;
                        if (!size.ContainsKey(id)) size[id] = total;
                    }
                }
                ulong sum = 0, all = 0;
                foreach (ulong v in got.Values) sum += v;
                foreach (ulong v in size.Values) all += v;
                BytesDone = sum; BytesTotal = Math.Max(all, sum);
                if (sum != lastBytes || waiting.Count != lastCount) { lastBytes = sum; lastCount = waiting.Count; lastProgress = Time.realtimeSinceStartup; }
                if (Time.realtimeSinceStartup - lastProgress > StallSeconds) break;
                Dirty = true;
                yield return new WaitForSecondsRealtime(0.5f);
                if (run != _run) yield break;
            }
            Failed.AddRange(waiting.Values);

            try
            {
                foreach (SearchDirectory d in Outdated) Mods.Forget(d);
                _mods.PickUpNewMods();
                if (asProfile) SavedAs = _mods.SaveAsProfile(Target);
                else
                {
                    FileManager files = Singleton<FileManager>.Instance;
                    // Kept as an ordinary profile, so it can be restored even without this mod.
                    if (!files.GetLoadOrderProfileNames().Contains(Mods.BackupProfile)) files.SaveLoadOrderProfile(Mods.BackupProfile, _mods.Dirs);
                    _mods.Match(Target);
                }
                Step = SyncStep.Done;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(e);
                Error = "The mods downloaded, but your list couldn't be changed. Nothing was applied.";
                Step = SyncStep.Idle;
            }
            Dirty = true;
        }
    }
}
