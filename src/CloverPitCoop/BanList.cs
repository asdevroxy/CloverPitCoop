using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;

namespace CloverPitCoop
{
    /// <summary>
    /// Players you never want to link with. Ids look like "steam:7656119..." or "ip:203.0.113.5".
    /// Session bans last until the game closes; permanent ones are kept in BepInEx/config/CloverPitCoop.bans.txt
    /// (one id per line, anything after '#' is a note, usually the player's name).
    /// </summary>
    internal static class BanList
    {
        private static readonly HashSet<string> _session = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> _permanent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static bool _loaded;

        private static string FilePath => Path.Combine(Paths.ConfigPath, "CloverPitCoop.bans.txt");

        public static int SessionCount => _session.Count;
        public static int PermanentCount { get { Load(); return _permanent.Count; } }

        public static bool IsBanned(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            Load();
            return _session.Contains(id) || _permanent.ContainsKey(id);
        }

        public static void BanSession(string id) { if (!string.IsNullOrEmpty(id)) _session.Add(id); }

        public static void BanPermanent(string id, string name)
        {
            if (string.IsNullOrEmpty(id)) return;
            Load();
            _permanent[id] = name ?? "";
            Save();
        }

        public static void ClearSession() => _session.Clear();

        public static void ClearPermanent()
        {
            Load();
            _permanent.Clear();
            Save();
        }

        private static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int hash = line.IndexOf('#');
                    string id = (hash >= 0 ? line.Substring(0, hash) : line).Trim();
                    string note = hash >= 0 ? line.Substring(hash + 1).Trim() : "";
                    if (id.Length > 0) _permanent[id] = note;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Ban list unreadable: " + e.Message); }
        }

        private static void Save()
        {
            try
            {
                var lines = new List<string> { "# CloverPit Co-op permanent bans. One id per line; text after # is a note. Delete a line to unban." };
                foreach (var kv in _permanent) lines.Add(kv.Value.Length > 0 ? $"{kv.Key}  # {kv.Value}" : kv.Key);
                File.WriteAllLines(FilePath, lines);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Ban list save failed: " + e.Message); }
        }
    }
}
