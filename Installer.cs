using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace D2PTGridInstaller
{
    public class BackupItem
    {
        public string Path;
        public DateTime Date;
        public string Description;
    }

    public static class Installer
    {
        public const string ConfigName = "hero_grid_config.json";
        public const string BackupName = "hero_grid_config_backup.json";
        const int KeepBackups = 30;

        public static string BackupDir(SteamAccount acc) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "D2PT Hero Grid Backups", SafeName(acc.AccountId));

        static string SafeName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

        public static bool DotaRunning() => Process.GetProcessesByName("dota2").Length > 0;

        /// <summary>All Steam accounts plus folders the user picked by hand.</summary>
        public static List<SteamAccount> GetAccounts(Settings s)
        {
            var list = new List<SteamAccount>();
            for (int i = 0; i < s.CustomFolders.Count; i++)
                list.Add(new SteamAccount
                {
                    AccountId = "custom" + (i + 1),
                    PersonaName = "Своя папка",
                    AccountName = s.CustomFolders[i],
                    CfgPath = s.CustomFolders[i],
                    HasDota = true,
                });
            try { list.AddRange(Steam.GetAccounts(Steam.FindSteamPath())); } catch { }
            return list;
        }

        /// <summary>Throws if the text is not a hero grid file.</summary>
        public static JsonObject ParseGrid(string json)
        {
            JsonObject node;
            try { node = JsonNode.Parse(json) as JsonObject; }
            catch (JsonException) { throw new Exception("скачался не файл сетки (возможно, сайт поменялся)"); }
            if (node == null || !(node["configs"] is JsonArray))
                throw new Exception("файл не похож на hero grid (нет списка \"configs\")");
            return node;
        }

        static string NormalizeName(string name)
        {
            string s = (name ?? "").ToLowerInvariant();
            s = Regex.Replace(s, @"[\d\-_.:/()\[\],|]+", " ");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        static IEnumerable<string> ConfigNames(JsonObject grid) =>
            ((JsonArray)grid["configs"]).OfType<JsonObject>().Select(c => (string)c["config_name"] ?? "");

        /// <summary>Installs a D2PT grid into the account; returns a short description.</summary>
        public static string Install(SteamAccount acc, string d2ptJson, bool merge, Settings s)
        {
            var d2pt = ParseGrid(d2ptJson);
            foreach (var n in ConfigNames(d2pt).Select(NormalizeName))
                if (n != "" && !s.D2ptNames.Contains(n)) s.D2ptNames.Add(n);

            Directory.CreateDirectory(acc.CfgPath);
            string target = Path.Combine(acc.CfgPath, ConfigName);
            string output = d2ptJson;
            int kept = 0;

            if (File.Exists(target))
            {
                string old = File.ReadAllText(target);
                Backup(acc, target);

                if (merge)
                {
                    try
                    {
                        var existing = ParseGrid(old);
                        var d2ptNames = new HashSet<string>(s.D2ptNames);
                        var mine = ((JsonArray)existing["configs"]).OfType<JsonObject>()
                            .Where(c => !d2ptNames.Contains(NormalizeName((string)c["config_name"])))
                            .ToList();
                        var configs = (JsonArray)d2pt["configs"];
                        foreach (var c in mine) configs.Add(c.DeepClone());
                        kept = mine.Count;
                        output = d2pt.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
                    }
                    catch { /* old file unreadable: just replace it (it is backed up) */ }
                }
            }

            File.WriteAllText(target, output);
            return merge && kept > 0 ? "ваших сеток сохранено: " + kept : "";
        }

        static void Backup(SteamAccount acc, string target)
        {
            // as in the site instructions: hero_grid_config_backup.json next to the config
            File.Copy(target, Path.Combine(acc.CfgPath, BackupName), true);

            // dated history in Documents
            string dir = BackupDir(acc);
            Directory.CreateDirectory(dir);
            File.Copy(target, Path.Combine(dir, "hero_grid_config_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".json"), true);

            foreach (var old in new DirectoryInfo(dir).GetFiles("hero_grid_config_*.json")
                         .OrderByDescending(f => f.Name).Skip(KeepBackups))
            {
                try { old.Delete(); } catch { }
            }
        }

        public static List<BackupItem> ListBackups(SteamAccount acc)
        {
            var items = new List<BackupItem>();
            string dir = BackupDir(acc);
            if (Directory.Exists(dir))
                foreach (var f in new DirectoryInfo(dir).GetFiles("hero_grid_config_*.json"))
                    items.Add(Describe(f.FullName, f.LastWriteTime));

            string near = Path.Combine(acc.CfgPath, BackupName);
            if (File.Exists(near) && !items.Any(i => Math.Abs((i.Date - File.GetLastWriteTime(near)).TotalSeconds) < 2 &&
                                                      new FileInfo(i.Path).Length == new FileInfo(near).Length))
                items.Add(Describe(near, File.GetLastWriteTime(near)));

            return items.OrderByDescending(i => i.Date).ToList();
        }

        static BackupItem Describe(string path, DateTime date)
        {
            string desc;
            try
            {
                var names = ConfigNames(ParseGrid(File.ReadAllText(path))).Where(n => n != "").ToList();
                desc = names.Count == 0 ? "пустая сетка" : string.Join(", ", names.Take(4)) + (names.Count > 4 ? " и ещё " + (names.Count - 4) : "");
            }
            catch { desc = "файл не читается"; }
            if (System.IO.Path.GetFileName(path) == BackupName) desc += " (hero_grid_config_backup.json)";
            // the dated name holds the exact time of the backup
            var m = Regex.Match(System.IO.Path.GetFileName(path), @"(\d{4}-\d{2}-\d{2})_(\d{2})-(\d{2})-(\d{2})");
            if (m.Success && DateTime.TryParse(m.Groups[1].Value + " " + m.Groups[2].Value + ":" + m.Groups[3].Value + ":" + m.Groups[4].Value, out var d)) date = d;
            return new BackupItem { Path = path, Date = date, Description = desc };
        }

        public static void Restore(SteamAccount acc, string backupPath)
        {
            string target = Path.Combine(acc.CfgPath, ConfigName);
            string text = File.ReadAllText(backupPath);
            if (File.Exists(target)) Backup(acc, target);   // the current grid goes to history too
            File.WriteAllText(target, text);
        }
    }
}
