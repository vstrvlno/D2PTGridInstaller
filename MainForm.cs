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
        const string PageUrl = "https://dota2protracker.com/meta-hero-grids";
        const string ConfigName = "hero_grid_config.json";
        const string BackupName = "hero_grid_config_backup.json";

        readonly WebView2 ui = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(13, 15, 20) };
        SiteForm site;                       // hidden window with the D2PT page

        List<SteamAccount> accounts = new List<SteamAccount>();
        readonly List<SteamAccount> manualAccounts = new List<SteamAccount>();

        bool siteReady;
        TaskCompletionSource<bool> downloadDone;   // set when a download from the site finishes
        SteamAccount pendingAccount;
        string pendingOption;

        public MainForm()
        {
            Text = "D2PT Hero Grid";
            ClientSize = new Size(1000, 660);
            MinimumSize = new Size(900, 600);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(13, 15, 20);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Controls.Add(ui);
            Load += async (s, e) => await InitAsync();
            FormClosed += (s, e) => site?.Dispose();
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
                string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "D2PTGridInstaller", "WebView2");
                var opts = new CoreWebView2EnvironmentOptions(
                    "--disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-background-timer-throttling --disable-features=CalculateNativeWinOcclusion");
                env = await CoreWebView2Environment.CreateAsync(null, dataDir, opts);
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
            core.WebMessageReceived += (s, e) => OnUiMessage(e.TryGetWebMessageAsString());
            core.NavigateToString(LoadUiHtml());

            // hidden browser with the D2PT page
            site = new SiteForm();
            site.Show();
            await site.Web.EnsureCoreWebView2Async(env);
            site.Web.CoreWebView2.DownloadStarting += OnDownloadStarting;
            site.Web.CoreWebView2.NewWindowRequested += (s, e) => { e.Handled = true; site.Web.CoreWebView2.Navigate(e.Uri); };
            site.Web.CoreWebView2.NavigationCompleted += (s, e) =>
            {
                siteReady = e.IsSuccess;
                if (downloadDone == null)
                    Status(e.IsSuccess ? "Готово к установке. Выберите аккаунт и сетку." : "Не удалось открыть dota2protracker.com — проверьте интернет.",
                           e.IsSuccess ? "ok" : "err");
            };
            site.Web.CoreWebView2.Navigate(PageUrl);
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

        void Busy(bool value) => Post(new { type = "busy", value });

        async void OnUiMessage(string raw)
        {
            JsonElement m;
            try { m = JsonDocument.Parse(raw).RootElement; } catch { return; }
            string type = m.GetProperty("type").GetString();
            SteamAccount acc = null;
            if (m.TryGetProperty("account", out var a) && a.ValueKind == JsonValueKind.String)
                acc = AllAccounts().FirstOrDefault(x => x.AccountId == a.GetString());

            switch (type)
            {
                case "ready":
                case "refresh":
                    LoadAccounts();
                    break;
                case "browse":
                    BrowseFolder();
                    break;
                case "folder":
                    if (acc != null) { Directory.CreateDirectory(acc.CfgPath); Process.Start("explorer.exe", "\"" + acc.CfgPath + "\""); }
                    break;
                case "restore":
                    if (acc != null) RestoreBackup(acc);
                    break;
                case "showSite":
                    site?.Reveal();
                    break;
                case "install":
                    if (acc != null) await InstallFromSite(acc, m.GetProperty("option").GetString());
                    break;
            }
        }

        IEnumerable<SteamAccount> AllAccounts() => manualAccounts.Concat(accounts);

        void LoadAccounts(string select = null)
        {
            try { accounts = Steam.GetAccounts(Steam.FindSteamPath()); }
            catch (Exception ex) { accounts = new List<SteamAccount>(); Status("Ошибка поиска аккаунтов: " + ex.Message, "err"); }

            var list = AllAccounts().Select(x => new
            {
                id = x.AccountId,
                name = string.IsNullOrEmpty(x.PersonaName) ? "Аккаунт " + x.AccountId : x.PersonaName,
                login = x.AccountName,
                hasDota = x.HasDota,
                cfg = x.CfgPath,
                avatar = AvatarDataUri(x.AvatarPath),
                current = FileDate(Path.Combine(x.CfgPath, ConfigName)),
                backup = FileDate(Path.Combine(x.CfgPath, BackupName)),
            }).ToList();
            Post(new { type = "accounts", accounts = list, select });
        }

        static string FileDate(string path) => File.Exists(path) ? File.GetLastWriteTime(path).ToString("dd.MM.yyyy HH:mm") : null;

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
                string id = "custom" + (manualAccounts.Count + 1);
                manualAccounts.Insert(0, new SteamAccount { AccountId = id, PersonaName = "Своя папка", AccountName = d.SelectedPath, CfgPath = d.SelectedPath, HasDota = true });
                LoadAccounts(id);
            }
        }

        // ---------------------------------------------------------------- download via hidden site

        async Task InstallFromSite(SteamAccount acc, string option)
        {
            if (downloadDone != null) return;
            Busy(true);
            try
            {
                Status("Загрузка D2PT…", "work");
                for (int i = 0; i < 60 && !siteReady; i++) await Task.Delay(250);
                if (!siteReady)
                {
                    site.Web.CoreWebView2.Navigate(PageUrl);
                    for (int i = 0; i < 80 && !siteReady; i++) await Task.Delay(250);
                    if (!siteReady) { Status("Сайт dota2protracker.com не отвечает. Проверьте интернет и попробуйте ещё раз.", "err"); return; }
                }

                pendingAccount = acc;
                pendingOption = option;
                downloadDone = new TaskCompletionSource<bool>();
                Status("Скачиваю «" + option + "»…", "work");

                await site.Web.CoreWebView2.ExecuteScriptAsync(BuildClickScript(option));

                var finished = await Task.WhenAny(downloadDone.Task, Task.Delay(TimeSpan.FromSeconds(25)));
                if (finished != downloadDone.Task)
                {
                    string r = "";
                    try { r = JsonSerializer.Deserialize<string>(await site.Web.CoreWebView2.ExecuteScriptAsync("String(window.__d2ptResult || '')")) ?? ""; } catch { }
                    Status("Не удалось скачать автоматически" + (r != "" ? " (" + r + ")" : "") +
                           ". Можно открыть сайт и нажать кнопку скачивания самому.", "err", showSite: true);
                }
            }
            finally
            {
                downloadDone = null;
                Busy(false);
            }
        }

        // Clicks the download control for the chosen grid on the page, the same way a user's left click does
        // (the site only allows the download through a real click on the page).
        static string BuildClickScript(string option)
        {
            string opt = JsonSerializer.Serialize(option.ToLowerInvariant());
            return @"window.__d2ptResult = ''; (async () => {
  const opt = " + opt + @";
  const norm = s => (s || '').replace(/\s+/g, ' ').trim().toLowerCase();
  const visible = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
  const sel = 'button, a, [role=button], [role=tab], label, input[type=radio], input[type=button], option, li, div[onclick], span';
  const txt = el => norm(el.innerText || el.value || el.getAttribute('aria-label') || el.title);
  const isDl = el => /download|скачать/.test(txt(el)) && !/upload|merge/.test(txt(el));
  const isBtn = e => e.tagName === 'BUTTON' || e.tagName === 'A' || e.getAttribute('role') === 'button';
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const all = () => Array.from(document.querySelectorAll(sel)).filter(visible);

  // the page may still be rendering: wait until any download control exists
  for (let i = 0; i < 40 && !all().some(isDl); i++) await sleep(250);

  // 1) a download control that mentions the option itself
  let el = all().find(e => isDl(e) && txt(e).includes(opt) && isBtn(e));
  if (el) { el.click(); return 'кнопка с названием сетки'; }

  // 2) a <select> with that option
  for (const s of document.querySelectorAll('select')) {
    const o = Array.from(s.options).find(o => norm(o.text).includes(opt));
    if (o) { s.value = o.value; s.dispatchEvent(new Event('input', {bubbles:true})); s.dispatchEvent(new Event('change', {bubbles:true})); break; }
  }
  // 3) a tab / button / radio with that text
  const cands = all().filter(e => txt(e) === opt || (txt(e).startsWith(opt) && txt(e).length < opt.length + 20));
  cands.sort((a, b) => txt(a).length - txt(b).length);
  if (cands.length) {
    const c = cands[0];
    (c.closest('button, a, [role=tab], [role=button], label') || c).click();
    await sleep(900);
  }
  // 4) a download control (prefer one inside the same block as the option)
  const dls = all().filter(e => isDl(e) && isBtn(e));
  if (!dls.length) return 'кнопка Download не найдена';
  let best = dls[0];
  if (cands.length) {
    let node = cands[0];
    for (let up = 0; up < 6 && node; up++, node = node.parentElement) {
      const inside = dls.find(d => node.contains(d));
      if (inside) { best = inside; break; }
    }
  }
  best.click();
  return cands.length ? 'вкладка + Download' : 'сетка «' + opt + '» не найдена на странице';
})().then(r => window.__d2ptResult = r, e => window.__d2ptResult = 'ошибка: ' + e);";
        }

        void OnDownloadStarting(object sender, CoreWebView2DownloadStartingEventArgs e)
        {
            // When the site is shown to the user, accept their manual click for the selected/first account.
            var acc = pendingAccount ?? AllAccounts().FirstOrDefault(a => a.HasDota);
            string label = pendingOption ?? Path.GetFileNameWithoutExtension(e.ResultFilePath ?? "hero grid");
            var done = downloadDone;
            pendingAccount = null; pendingOption = null;

            if (acc == null) { e.Cancel = true; return; }

            string tempDir = Path.Combine(Path.GetTempPath(), "D2PTGridInstaller");
            Directory.CreateDirectory(tempDir);
            string tmp = Path.Combine(tempDir, "download_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".json");
            e.ResultFilePath = tmp;
            e.Handled = true;

            var op = e.DownloadOperation;
            op.StateChanged += (s, _) =>
            {
                if (op.State == CoreWebView2DownloadState.Completed)
                    BeginInvoke(new Action(() => { Install(tmp, acc, label); done?.TrySetResult(true); }));
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                    BeginInvoke(new Action(() => { Status("Скачивание прервано: " + op.InterruptReason, "err"); done?.TrySetResult(false); }));
            };
        }

        // ---------------------------------------------------------------- install / backup

        void Install(string downloaded, SteamAccount acc, string label)
        {
            try
            {
                string json = File.ReadAllText(downloaded);
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("configs", out _))
                        throw new Exception("скачанный файл не похож на hero grid (нет поля \"configs\")");
                }

                string cfg = acc.CfgPath;
                Directory.CreateDirectory(cfg);
                string target = Path.Combine(cfg, ConfigName);

                if (File.Exists(target))
                {
                    // as in the site instructions: hero_grid_config_backup.json next to the config
                    File.Copy(target, Path.Combine(cfg, BackupName), true);
                    // plus a dated copy that is never overwritten
                    string archDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                                                  "D2PT Hero Grid Backups", acc.AccountId);
                    Directory.CreateDirectory(archDir);
                    File.Copy(target, Path.Combine(archDir, "hero_grid_config_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".json"), true);
                }

                File.Copy(downloaded, target, true);
                try { File.Delete(downloaded); } catch { }

                string who = string.IsNullOrEmpty(acc.PersonaName) ? acc.AccountId : acc.PersonaName;
                Status("Сетка «" + label + "» установлена для " + who + ". Старая сохранена в бэкап. " +
                       (Process.GetProcessesByName("dota2").Length > 0 ? "Dota 2 запущена — перезапустите её." : "Запустите Dota 2."), "ok");
                LoadAccounts(acc.AccountId);
                site?.Conceal();
            }
            catch (Exception ex)
            {
                Status("Ошибка установки: " + ex.Message, "err");
            }
        }

        void RestoreBackup(SteamAccount acc)
        {
            string backup = Path.Combine(acc.CfgPath, BackupName);
            if (!File.Exists(backup)) { Status("Бэкап не найден.", "err"); return; }
            if (MessageBox.Show(this, "Вернуть предыдущую сетку из бэкапа?", "D2PT Hero Grid",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            File.Copy(backup, Path.Combine(acc.CfgPath, ConfigName), true);
            Status("Предыдущая сетка восстановлена. Перезапустите Dota 2.", "ok");
            LoadAccounts(acc.AccountId);
        }
    }

    /// <summary>Window holding the D2PT page. Kept off-screen; shown only if the user asks for it.</summary>
    public class SiteForm : Form
    {
        public readonly WebView2 Web = new WebView2 { Dock = DockStyle.Fill };

        public SiteForm()
        {
            Text = "dota2protracker.com — нажмите кнопку скачивания";
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(1200, 850);
            Location = new Point(-20000, -20000);
            Controls.Add(Web);
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Conceal(); } };
        }

        protected override bool ShowWithoutActivation => true;

        public void Reveal()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
            ShowInTaskbar = true;
            Activate();
        }

        public void Conceal()
        {
            Location = new Point(-20000, -20000);
            ShowInTaskbar = false;
        }
    }
}
