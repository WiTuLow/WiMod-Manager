using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WiModManager
{
    /// <summary>One Workshop mod in a shared list: its id and when the sharer's copy was updated.</summary>
    public struct SharedMod
    {
        public ulong Id;
        public uint Updated;
    }

    public sealed class SharedList
    {
        public List<SharedMod> Mods = new List<SharedMod>();
        /// <summary>Mods the sharer uses that are not on the Workshop, so cannot be sent.</summary>
        public int LocalCount;
        /// <summary>Name of the shared profile, or null when it is just the mods in use.</summary>
        public string Name;
    }

    /// <summary>
    /// Turns an ordered mod list into text and back. Everything read here comes from another
    /// person, so only plain numbers are accepted and anything unexpected rejects the whole code.
    /// Form: SPM1-id_time.id_time.!local.~name-check  (numbers in base 36, name as UTF-8 in hex)
    /// </summary>
    public static class ShareCode
    {
        const string Prefix = "SPM1-";
        const int MaxMods = 400, MaxName = 60;
        public const int MaxLength = 20000;
        const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";

        public static string Encode(SharedList list)
        {
            StringBuilder sb = new StringBuilder();
            foreach (SharedMod m in list.Mods)
            {
                if (sb.Length > 0) sb.Append('.');
                sb.Append(To36(m.Id)).Append('_').Append(To36(m.Updated));
            }
            if (list.LocalCount > 0)
            {
                if (sb.Length > 0) sb.Append('.');
                sb.Append('!').Append(To36((ulong)list.LocalCount));
            }
            string name = CleanName(list.Name);
            if (name != null)
            {
                if (sb.Length > 0) sb.Append('.');
                sb.Append('~');
                foreach (byte b in Encoding.UTF8.GetBytes(name)) sb.Append(b.ToString("x2"));
            }
            string body = sb.ToString();
            return Prefix + body + "-" + To36(Hash(body));
        }

        public static bool TryDecode(string text, out SharedList list, out string error)
        {
            list = null;
            error = "That is not a mod code. Copy the whole code, starting with SPM1.";
            if (string.IsNullOrEmpty(text) || text.Length > MaxLength) return false;
            StringBuilder clean = new StringBuilder();
            foreach (char c in text) if (!char.IsWhiteSpace(c) && c != '`') clean.Append(c);
            string s = clean.ToString();
            if (!s.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            int end = s.LastIndexOf('-');
            if (end < Prefix.Length) return false;
            string body = s.Substring(Prefix.Length, end - Prefix.Length);
            ulong check;
            if (!From36(s.Substring(end + 1), out check) || check != Hash(body))
            {
                error = "Part of the code is missing. Copy it again from start to end.";
                return false;
            }
            SharedList result = new SharedList();
            HashSet<ulong> seen = new HashSet<ulong>();
            if (body.Length > 0)
            {
                foreach (string item in body.Split('.'))
                {
                    ulong n;
                    if (item.StartsWith("!", StringComparison.Ordinal))
                    {
                        if (!From36(item.Substring(1), out n) || n > MaxMods) return false;
                        result.LocalCount = (int)n;
                        continue;
                    }
                    if (item.StartsWith("~", StringComparison.Ordinal))
                    {
                        if (!TryReadName(item.Substring(1), out result.Name)) return false;
                        continue;
                    }
                    string[] parts = item.Split('_');
                    ulong time;
                    if (parts.Length != 2 || !From36(parts[0], out n) || !From36(parts[1], out time)) return false;
                    if (n == 0 || time > uint.MaxValue || result.Mods.Count >= MaxMods) return false;
                    if (!seen.Add(n)) continue;
                    SharedMod m = new SharedMod();
                    m.Id = n;
                    m.Updated = (uint)time;
                    result.Mods.Add(m);
                }
            }
            list = result;
            error = null;
            return true;
        }

        /// <summary>
        /// A name from someone else without line breaks or invisible characters, such as those that
        /// reverse the direction of the text around them.
        /// </summary>
        public static string Plain(string s)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < (s ?? "").Length; i++)
            {
                UnicodeCategory kind = CharUnicodeInfo.GetUnicodeCategory(s, i);
                int size = char.IsSurrogatePair(s, i) ? 2 : 1;
                if (kind == UnicodeCategory.Control || kind == UnicodeCategory.LineSeparator || kind == UnicodeCategory.ParagraphSeparator) sb.Append(' ');
                else if (kind != UnicodeCategory.Format && kind != UnicodeCategory.Surrogate) sb.Append(s, i, size);
                i += size - 1;
            }
            return sb.ToString().Trim();
        }

        /// <summary>Profile names become section names in the settings file, so characters that mean something there go.</summary>
        static string CleanName(string s)
        {
            if (s == null) return null;
            StringBuilder sb = new StringBuilder();
            foreach (char c in Plain(s))
                if (!char.IsSurrogate(c) && "[];#\uFFFD".IndexOf(c) < 0 && sb.Length < MaxName) sb.Append(c);
            string clean = sb.ToString().Trim();
            return clean.Length == 0 ? null : clean;
        }

        static bool TryReadName(string hex, out string name)
        {
            name = null;
            if (hex.Length % 2 != 0 || hex.Length > MaxName * 8) return false;
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < hex.Length; i++)
            {
                int d = "0123456789abcdef".IndexOf(hex[i]);
                if (d < 0) return false;
                bytes[i / 2] = (byte)(bytes[i / 2] * 16 + d);
            }
            name = CleanName(Encoding.UTF8.GetString(bytes));
            return true;
        }

        /// <summary>Six letters that are the same for two people only when mods and order are the same.</summary>
        public static string Letters(SharedList list)
        {
            StringBuilder sb = new StringBuilder();
            foreach (SharedMod m in list.Mods) sb.Append(To36(m.Id)).Append('.');
            sb.Append('!').Append(list.LocalCount);
            ulong h = Hash64(sb.ToString());
            char[] letters = new char[6];
            for (int i = 0; i < 6; i++) { letters[i] = (char)('A' + (int)(h % 26)); h /= 26; }
            return new string(letters);
        }

        static ulong Hash(string s) { return Hash64(s) & 0xFFFFFFFFUL; }

        static ulong Hash64(string s)
        {
            unchecked
            {
                ulong h = 14695981039346656037UL;
                foreach (char c in s) { h ^= c; h *= 1099511628211UL; }
                h ^= h >> 32;
                h *= 0x9E3779B97F4A7C15UL;
                h ^= h >> 29;
                return h;
            }
        }

        static string To36(ulong v)
        {
            if (v == 0) return "0";
            StringBuilder sb = new StringBuilder();
            while (v > 0) { sb.Insert(0, Digits[(int)(v % 36)]); v /= 36; }
            return sb.ToString();
        }

        static bool From36(string s, out ulong v)
        {
            v = 0;
            if (string.IsNullOrEmpty(s) || s.Length > 12) return false;
            foreach (char c in s)
            {
                int d = Digits.IndexOf(c);
                if (d < 0) return false;
                v = v * 36 + (ulong)d;
            }
            return true;
        }
    }
}
