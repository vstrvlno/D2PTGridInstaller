using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace D2PTGridInstaller
{
    public class MainForm : Form
    {
        readonly WebView2 ui = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(13, 15, 20) };
        readonly Settings s = Settings.Load();
        Downloader downloader;
        List<SteamAccount> accounts = new List<SteamAccount>();
        bool busy;

        public MainForm()
        {
            Text = "D2PT Hero Grid";
            ClientSize = new Size(1000, 780);
            MinimumSize = new Size(920, 700);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(13, 15, 20);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Controls.Add(ui);
            Load += async (o, e) => await InitAsync();
            FormClosed += (o, e) => downloader?.Dispose();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int on = 1; DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)); } catch { } // dark title bar
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        // ---------------------------------------------------------------- init

        async Task InitAsync()
        {
            CoreWebView2Environment env;
            try
            {
                env = await Downloader.CreateEnvironment();
                await ui.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "Не удалось запустить Microsoft Edge WebView2.\nУстановите WebView2 Runtime: https://go.microsoft.com/fwlink/p/?LinkId=2124703\n\n" + ex.Message,
                    "D2PT Hero Grid", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
                return;
            }

            var core = ui.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.WebMessageReceived += (o, e) => OnUiMessage(e.TryGetWebMessageAsString());
            core.NavigateToString(LoadUiHtml());

            downloader = new Downloader(s, env);
            downloader.ManualDownload += json => InstallJson(json, s.LastOption);

            // keep the scheduled task pointing at this (possibly newer) version
            if (s.AutoEnabled)
                try { Scheduler.Enable(s.AutoTime); } catch { }

            // with no remembered link the page will be needed: load it in the background now
            if (!s.DirectUrls.ContainsKey(s.LastOption ?? ""))
                _ = downloader.WarmUp();
        }

        static string LoadUiHtml()
        {
            var asm = Assembly.GetExecutingAssembly();
            string name = asm.GetManifestResourceNames().First(n => n.EndsWith("ui.html"));
            using (var r = new StreamReader(asm.GetManifestResourceStream(name)))
                return r.ReadToEnd();
        }

        // ---------------------------------------------------------------- UI bridge

        void Post(object msg) => ui.CoreWebView2?.PostWebMessageAsString(JsonSerializer.Serialize(msg));
        void Status(string text, string kind = "", bool showSite = false) => Post(new { type = "status", text, kind, showSite });
        void Busy(bool value) { busy = value; Post(new { type = "busy", value }); }

        SteamAccount Acc(string id) => accounts.FirstOrDefault(a => a.AccountId == id);

        async void OnUiMessage(string raw)
        {
            JsonElement m;
            try { m = JsonDocument.Parse(raw).RootElement; } catch { return; }
            string Str(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            bool Bool(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

            try
            {
                switch (Str("type"))
                {
                    case "ready":
                        SendState();
                        Status("Готово. Выберите аккаунт и сетку.", "ok");
                        break;
                    case "refresh":
                        SendState();
                        break;
                    case "select":
                        s.LastAccount = Str("account");
                        s.LastOption = Str("option");
                        s.AllAccounts = Bool("allAccounts");
                        s.Merge = Bool("merge");
                        s.Save();
                        break;
                    case "browse":
                        BrowseFolder();
                        break;
                    case "folder":
                        var fa = Acc(Str("account"));
                        if (fa != null) { Directory.CreateDirectory(fa.CfgPath); Process.Start("explorer.exe", "\"" + fa.CfgPath + "\""); }
                        break;
                    case "backups":
                        var ba = Acc(Str("account"));
                        if (ba != null)
                            Post(new
                            {
                                type = "backups",
                                account = ba.AccountId,
                                name = DisplayName(ba),
                                items = Installer.ListBackups(ba).Select(b => new { path = b.Path, date = b.Date.ToString("dd.MM.yyyy HH:mm"), desc = b.Description }),
                            });
                        break;
                    case "restore":
                        var ra = Acc(Str("account"));
                        string path = Str("path");
                        if (ra != null && path != null && File.Exists(path))
                        {
                            Installer.Restore(ra, path);
                            Status("Сетка из бэкапа восстановлена для " + DisplayName(ra) + ". " + RestartHint(), "ok");
                            SendState();
                        }
                        break;
                    case "openBackups":
                        var oa = Acc(Str("account"));
                        if (oa != null) { Directory.CreateDirectory(Installer.BackupDir(oa)); Process.Start("explorer.exe", "\"" + Installer.BackupDir(oa) + "\""); }
                        break;
                    case "showSite":
                        downloader?.RevealSite();
                        break;
                    case "auto":
                        SetAuto(Bool("enabled"), Str("time"));
                        break;
                    case "install":
                        await Install();
                        break;
                }
            }
            catch (Exception ex)
            {
                Status("Ошибка: " + ex.Message, "err");
            }
        }

        void SendState()
        {
            accounts = Installer.GetAccounts(s);
            Post(new
            {
                type = "state",
                accounts = accounts.Select(x => new
                {
                    id = x.AccountId,
                    name = DisplayName(x),
                    login = x.AccountName,
                    hasDota = x.HasDota,
                    cfg = x.CfgPath,
                    avatar = AvatarDataUri(x.AvatarPath),
                    current = FileDate(Path.Combine(x.CfgPath, Installer.ConfigName)),
                }),
                settings = new
                {
                    account = s.LastAccount,
                    option = s.LastOption,
                    allAccounts = s.AllAccounts,
                    merge = s.Merge,
                    autoEnabled = s.AutoEnabled,
                    autoTime = s.AutoTime,
                    lastAuto = s.LastAutoRun,
                    lastAutoOk = s.LastAutoOk,
                },
            });
        }

        static string DisplayName(SteamAccount a) => string.IsNullOrEmpty(a.PersonaName) ? "Аккаунт " + a.AccountId : a.PersonaName;
        static string FileDate(string path) => File.Exists(path) ? File.GetLastWriteTime(path).ToString("dd.MM.yyyy HH:mm") : null;
        static string RestartHint() => Installer.DotaRunning() ? "Dota 2 запущена — перезапустите её." : "Запустите Dota 2.";

        static string AvatarDataUri(string path)
        {
            try { return path != null ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(path)) : null; }
            catch { return null; }
        }

        void BrowseFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Папка ...\\userdata\\<ID>\\570\\remote\\cfg", UseDescriptionForTitle = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!s.CustomFolders.Contains(d.SelectedPath)) s.CustomFolders.Add(d.SelectedPath);
                s.LastAccount = "custom" + (s.CustomFolders.IndexOf(d.SelectedPath) + 1);
                s.AllAccounts = false;
                s.Save();
                SendState();
            }
        }

        void SetAuto(bool enabled, string time)
        {
            if (TimeSpan.TryParse(time ?? "", out var t)) s.AutoTime = $"{t.Hours:00}:{t.Minutes:00}";
            try
            {
                if (enabled) Scheduler.Enable(s.AutoTime); else Scheduler.Disable();
                s.AutoEnabled = enabled;
                Status(enabled ? "Автообновление включено: каждый день в " + s.AutoTime + " (если компьютер выключен — при следующем включении)." : "Автообновление выключено.", "ok");
            }
            catch (Exception ex)
            {
                s.AutoEnabled = Scheduler.IsEnabled();
                Status("Автообновление: " + ex.Message, "err");
            }
            s.Save();
            SendState();
        }

        // ---------------------------------------------------------------- install

        List<SteamAccount> Targets()
        {
            if (s.AllAccounts) return accounts.Where(a => a.HasDota).ToList();
            var a1 = Acc(s.LastAccount);
            return a1 != null ? new List<SteamAccount> { a1 } : new List<SteamAccount>();
        }

        async Task Install()
        {
            if (busy || downloader == null) return;
            if (Targets().Count == 0) { Status("Выберите аккаунт.", "err"); return; }
            Busy(true);
            try
            {
                string option = s.LastOption;
                string json = await downloader.Download(option, msg => Status(msg, "work"));
                InstallJson(json, option);
            }
            catch (Exception ex)
            {
                Status("Не получилось: " + ex.Message + ". Можно открыть сайт и нажать кнопку скачивания самому.", "err", showSite: true);
            }
            finally { Busy(false); }
        }

        void InstallJson(string json, string label)
        {
            var targets = Targets();
            if (targets.Count == 0) { Status("Выберите аккаунт.", "err"); return; }
            try
            {
                var notes = new List<string>();
                foreach (var acc in targets)
                {
                    string note = Installer.Install(acc, json, s.Merge, s);
                    notes.Add(DisplayName(acc) + (note != "" ? " (" + note + ")" : ""));
                }
                s.Save();
                Status("«" + label + "» установлена: " + string.Join(", ", notes) + ". Старая сетка — в бэкапах. " + RestartHint(), "ok");
                SendState();
            }
            catch (Exception ex)
            {
                Status("Ошибка установки: " + ex.Message, "err");
            }
        }
    }
}
