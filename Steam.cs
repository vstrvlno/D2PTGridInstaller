using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace D2PTGridInstaller
{
    public class SteamAccount
    {
        public string AccountId;      // 32-bit id = folder name in userdata
        public string PersonaName;
        public string AccountName;
        public string CfgPath;        // ...\userdata\<id>\570\remote\cfg
        public bool HasDota;
        public DateTime LastUsed;
        public string AvatarPath;     // Steam\config\avatarcache\<steamid64>.png

        public override string ToString()
        {
            string name = !string.IsNullOrEmpty(PersonaName) ? PersonaName : "(имя неизвестно)";
            if (!string.IsNullOrEmpty(AccountName)) name += " [" + AccountName + "]";
            name += "  —  ID " + AccountId;
            if (!HasDota) name += "  (нет папки Dota 2)";
            return name;
        }
    }

    public static class Steam
    {
        const ulong SteamId64Base = 76561197960265728UL;

        public static string FindSteamPath()
        {
            string[] candidates =
            {
                ReadReg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                ReadReg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                ReadReg(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
                @"C:\Program Files (x86)\Steam",
                @"C:\Program Files\Steam",
            };
            foreach (var c in candidates)
            {
                if (string.IsNullOrWhiteSpace(c)) continue;
                string p = c.Replace('/', '\\');
                if (Directory.Exists(Path.Combine(p, "userdata"))) return p;
            }
            return null;
        }

        static string ReadReg(RegistryKey root, string sub, string name)
        {
            try
            {
                using (var k = root.OpenSubKey(sub))
                    return k?.GetValue(name) as string;
            }
            catch { return null; }
        }

        public static List<SteamAccount> GetAccounts(string steamPath)
        {
            var result = new List<SteamAccount>();
            if (steamPath == null) return result;

            var names = ReadLoginUsers(Path.Combine(steamPath, "config", "loginusers.vdf"));
            string userdata = Path.Combine(steamPath, "userdata");

            foreach (var dir in Directory.GetDirectories(userdata))
            {
                string id = Path.GetFileName(dir);
                if (!ulong.TryParse(id, out _) || id == "0") continue;

                var acc = new SteamAccount
                {
                    AccountId = id,
                    CfgPath = Path.Combine(dir, "570", "remote", "cfg"),
                    HasDota = Directory.Exists(Path.Combine(dir, "570")),
                    LastUsed = Directory.GetLastWriteTime(dir),
                };
                string avatar = Path.Combine(steamPath, "config", "avatarcache", (ulong.Parse(id) + SteamId64Base) + ".png");
                if (File.Exists(avatar)) acc.AvatarPath = avatar;
                if (names.TryGetValue(id, out var n))
                {
                    acc.PersonaName = n.Item1;
                    acc.AccountName = n.Item2;
                }
                if (string.IsNullOrEmpty(acc.PersonaName))
                    acc.PersonaName = ReadPersonaFromLocalConfig(Path.Combine(dir, "config", "localconfig.vdf"));
                result.Add(acc);
            }
            return result.OrderByDescending(a => a.HasDota).ThenByDescending(a => a.LastUsed).ToList();
        }

        // key: 32-bit account id, value: (PersonaName, AccountName)
        static Dictionary<string, Tuple<string, string>> ReadLoginUsers(string file)
        {
            var map = new Dictionary<string, Tuple<string, string>>();
            try
            {
                if (!File.Exists(file)) return map;
                string text = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(text, "\"(\\d{17})\"\\s*\\{([^}]*)\\}"))
                {
                    if (!ulong.TryParse(m.Groups[1].Value, out ulong id64) || id64 < SteamId64Base) continue;
                    string accId = (id64 - SteamId64Base).ToString();
                    string body = m.Groups[2].Value;
                    map[accId] = Tuple.Create(VdfValue(body, "PersonaName"), VdfValue(body, "AccountName"));
                }
            }
            catch { }
            return map;
        }

        static string ReadPersonaFromLocalConfig(string file)
        {
            try
            {
                if (!File.Exists(file)) return null;
                using (var r = new StreamReader(file))
                {
                    // PersonaName is near the top of the file; don't read the whole (large) file.
                    char[] buf = new char[200000];
                    int len = r.Read(buf, 0, buf.Length);
                    return VdfValue(new string(buf, 0, len), "PersonaName");
                }
            }
            catch { return null; }
        }

        static string VdfValue(string body, string key)
        {
            var m = Regex.Match(body, "\"" + key + "\"\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\") : null;
        }
    }
}
