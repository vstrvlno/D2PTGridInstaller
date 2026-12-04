using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace D2PTGridInstaller
{
    public class Settings
    {
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "D2PTGridInstaller");
        static string FilePath => Path.Combine(Dir, "settings.json");

        public string LastAccount { get; set; }
        public string LastOption { get; set; } = "Most Played";
        public bool AllAccounts { get; set; }
        public bool Merge { get; set; } = true;

        public bool AutoEnabled { get; set; }
        public string AutoTime { get; set; } = "12:00";
        public string LastAutoRun { get; set; }      // "dd.MM.yyyy HH:mm — text"
        public bool LastAutoOk { get; set; }

        // option -> direct download URL seen when the site served the file
        public Dictionary<string, string> DirectUrls { get; set; } = new Dictionary<string, string>();
        // URLs that turned out to be shared by several options (can't tell grids apart)
        public List<string> BlockedUrls { get; set; } = new List<string>();
        // normalized names of grids that came from D2PT (used by merge to replace only them)
        public List<string> D2ptNames { get; set; } = new List<string>();
        // cfg folders chosen by hand
        public List<string> CustomFolders { get; set; } = new List<string>();

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        public static void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string p = Path.Combine(Dir, "auto.log");
                if (File.Exists(p) && new FileInfo(p).Length > 200_000) File.Delete(p);
                File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine);
            }
            catch { }
        }
    }
}
