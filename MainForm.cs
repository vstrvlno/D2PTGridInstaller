using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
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

        static readonly string[] Options = { "Most Played", "High Winrate", "D2PT Rating" };

        readonly ComboBox cbAccount = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 520 };
        readonly Button btnBrowse = new Button { Text = "Указать папку вручную…", AutoSize = true };
        readonly Button btnOpenCfg = new Button { Text = "Открыть папку cfg", AutoSize = true };
        readonly RadioButton[] rbOptions = new RadioButton[Options.Length];
        readonly Button btnAuto = new Button { Text = "Скачать и установить", AutoSize = true, Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold) };
        readonly Button btnRestore = new Button { Text = "Восстановить из бэкапа", AutoSize = true };
        readonly Label lblStatus = new Label { AutoSize = true, ForeColor = Color.DarkBlue, Text = "Загрузка страницы…" };
        readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill };

        string pendingOption;            // option chosen when "Скачать и установить" was pressed
        string manualCfgPath;            // folder chosen by hand
        bool downloadSeen;

        public MainForm()
        {
            Text = "D2PT Hero Grid Installer";
            Width = 1200; Height = 850;
            StartPosition = FormStartPosition.CenterScreen;

            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(8) };

            var row1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row1.Controls.Add(new Label { Text = "Аккаунт Steam:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            row1.Controls.Add(cbAccount);
            row1.Controls.Add(btnBrowse);
            row1.Controls.Add(btnOpenCfg);
            top.Controls.Add(row1);

            var row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row2.Controls.Add(new Label { Text = "Сетка:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            for (int i = 0; i < Options.Length; i++)
            {
                rbOptions[i] = new RadioButton { Text = Options[i], AutoSize = true, Checked = i == 0, Margin = new Padding(8, 5, 8, 3) };
                row2.Controls.Add(rbOptions[i]);
            }
            row2.Controls.Add(btnAuto);
            row2.Controls.Add(btnRestore);
            top.Controls.Add(row2);

            top.Controls.Add(new Label
            {
                AutoSize = true, ForeColor = Color.DimGray,
                Text = "Если автоматически не получилось — просто нажмите нужную кнопку скачивания на странице ниже левой кнопкой мыши: файл будет установлен в выбранный аккаунт."
            });
            top.Controls.Add(lblStatus);

            Controls.Add(web);
            Controls.Add(top);

            btnBrowse.Click += (s, e) => BrowseFolder();
            btnOpenCfg.Click += (s, e) => OpenCfg();
            btnAuto.Click += async (s, e) => await AutoDownload();
            btnRestore.Click += (s, e) => RestoreBackup();
            Load += async (s, e) => { LoadAccounts(); await InitWeb(); };
        }

        // ---------------- Steam accounts ----------------

        void LoadAccounts()
        {
            cbAccount.Items.Clear();
            try
            {
                string steam = Steam.FindSteamPath();
                if (steam == null)
                {
                    SetStatus("Steam не найден. Укажите папку cfg вручную.", true);
                    return;
                }
                foreach (var a in Steam.GetAccounts(steam)) cbAccount.Items.Add(a);
                if (cbAccount.Items.Count > 0) cbAccount.SelectedIndex = 0;
                else SetStatus("В " + steam + "\\userdata нет аккаунтов.", true);
            }
            catch (Exception ex) { SetStatus("Ошибка поиска аккаунтов: " + ex.Message, true); }
        }

        string TargetCfg()
        {
            if (cbAccount.SelectedItem is SteamAccount a) return a.CfgPath;
            return manualCfgPath;
        }

        void BrowseFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Выберите папку ...\\userdata\\<ID>\\570\\remote\\cfg" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                manualCfgPath = d.SelectedPath;
                var acc = new SteamAccount { AccountId = "вручную", PersonaName = d.SelectedPath, CfgPath = d.SelectedPath, HasDota = true };
                cbAccount.Items.Insert(0, acc);
                cbAccount.SelectedIndex = 0;
            }
        }

        void OpenCfg()
        {
            string cfg = TargetCfg();
            if (cfg == null) return;
            Directory.CreateDirectory(cfg);
            Process.Start("explorer.exe", "\"" + cfg + "\"");
        }

        // ---------------- WebView ----------------

        async Task InitWeb()
        {
            try
            {
                string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "D2PTGridInstaller", "WebView2");
                var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
                await web.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "Не удалось запустить встроенный браузер (Microsoft Edge WebView2).\n" +
                    "Установите WebView2 Runtime: https://go.microsoft.com/fwlink/p/?LinkId=2124703\n\n" + ex.Message,
                    "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            web.CoreWebView2.DownloadStarting += OnDownloadStarting;
            web.CoreWebView2.NavigationCompleted += (s, e) => SetStatus(e.IsSuccess ? "Страница загружена. Выберите аккаунт и сетку." : "Не удалось открыть страницу.", !e.IsSuccess);
            web.CoreWebView2.Navigate(PageUrl);
        }

        string SelectedOption() => Options[Array.FindIndex(rbOptions, r => r.Checked)];

        async Task AutoDownload()
        {
            if (web.CoreWebView2 == null) return;
            if (TargetCfg() == null) { SetStatus("Сначала выберите аккаунт Steam.", true); return; }

            pendingOption = SelectedOption();
            downloadSeen = false;
            SetStatus("Ищу кнопку «" + pendingOption + "» на странице…", false);

            await web.CoreWebView2.ExecuteScriptAsync(BuildClickScript(pendingOption));

            for (int i = 0; i < 40 && !downloadSeen; i++) await Task.Delay(250);
            if (!downloadSeen)
            {
                string r = "";
                try { r = JsonSerializer.Deserialize<string>(await web.CoreWebView2.ExecuteScriptAsync("String(window.__d2ptResult || '')")) ?? ""; } catch { }
                SetStatus("Автоматически скачать не вышло (" + r + "). Нажмите кнопку скачивания «" + pendingOption + "» на странице вручную.", true);
            }
        }

        // Best-effort page automation: clicks the download control for the chosen grid
        // exactly as a user's left click would (the site only allows downloads by click).
        static string BuildClickScript(string option)
        {
            string opt = JsonSerializer.Serialize(option.ToLowerInvariant());
            return @"window.__d2ptResult = ''; (async () => {
  const opt = " + opt + @";
  const norm = s => (s || '').replace(/\s+/g, ' ').trim().toLowerCase();
  const visible = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
  const sel = 'button, a, [role=button], [role=tab], label, input[type=radio], input[type=button], option, li, div[onclick], span';
  const all = () => Array.from(document.querySelectorAll(sel)).filter(visible);
  const txt = el => norm(el.innerText || el.value || el.getAttribute('aria-label') || el.title);
  const isDl = el => /download|скачать/.test(txt(el)) && !/upload|merge/.test(txt(el));
  const sleep = ms => new Promise(r => setTimeout(r, ms));

  // 1) a download control that mentions the option itself
  let el = all().find(e => isDl(e) && txt(e).includes(opt) && (e.tagName === 'BUTTON' || e.tagName === 'A'));
  if (el) { el.click(); return 'clicked combined button'; }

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
    await sleep(800);
  }
  // 4) a download control (prefer one inside the same section as the option)
  const dls = all().filter(e => isDl(e) && (e.tagName === 'BUTTON' || e.tagName === 'A' || e.getAttribute('role') === 'button'));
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
  return cands.length ? 'clicked option + download' : 'опция не найдена, нажата общая кнопка Download';
})().then(r => window.__d2ptResult = r, e => window.__d2ptResult = 'ошибка: ' + e);";
        }

        void OnDownloadStarting(object sender, CoreWebView2DownloadStartingEventArgs e)
        {
            downloadSeen = true;
            string cfg = TargetCfg();
            if (cfg == null)
            {
                e.Cancel = true;
                SetStatus("Сначала выберите аккаунт Steam, потом скачивайте.", true);
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "D2PTGridInstaller");
            Directory.CreateDirectory(tempDir);
            string tmp = Path.Combine(tempDir, "download_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".json");
            string suggested = Path.GetFileName(e.ResultFilePath ?? "");

            e.ResultFilePath = tmp;
            e.Handled = true; // hide Edge download bubble
            var op = e.DownloadOperation;
            string label = pendingOption ?? suggested;
            pendingOption = null;
            SetStatus("Скачивание: " + suggested + " …", false);

            op.StateChanged += (s, _) =>
            {
                if (op.State == CoreWebView2DownloadState.Completed)
                    BeginInvoke(new Action(() => Install(tmp, cfg, label)));
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                    BeginInvoke(new Action(() => SetStatus("Скачивание прервано: " + op.InterruptReason, true)));
            };
        }

        // ---------------- Install / backup ----------------

        void Install(string downloaded, string cfg, string label)
        {
            try
            {
                string json = File.ReadAllText(downloaded);
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("configs", out _))
                        throw new Exception("скачанный файл не похож на hero grid (нет поля \"configs\")");
                }

                if (Process.GetProcessesByName("dota2").Length > 0)
                {
                    var r = MessageBox.Show(this,
                        "Dota 2 сейчас запущена — она может перезаписать файл при выходе.\nВсё равно установить? (после установки перезапустите Dota 2)",
                        "Dota 2 запущена", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r != DialogResult.Yes) { SetStatus("Установка отменена.", true); return; }
                }

                Directory.CreateDirectory(cfg);
                string target = Path.Combine(cfg, ConfigName);
                string backupInfo = "предыдущего файла не было";

                if (File.Exists(target))
                {
                    // 1) as in the site instructions: hero_grid_config_backup.json next to the config
                    string backup = Path.Combine(cfg, BackupName);
                    File.Copy(target, backup, true);
                    // 2) plus a dated copy that is never overwritten
                    string archDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                                                  "D2PT Hero Grid Backups", new DirectoryInfo(cfg).Parent?.Parent?.Parent?.Name ?? "account");
                    Directory.CreateDirectory(archDir);
                    string arch = Path.Combine(archDir, "hero_grid_config_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".json");
                    File.Copy(target, arch, true);
                    backupInfo = "бэкап: " + backup + "\nи копия: " + arch;
                }

                File.Copy(downloaded, target, true);
                try { File.Delete(downloaded); } catch { }

                SetStatus("Готово: «" + label + "» установлена в " + target + ". Перезапустите Dota 2.", false);
                MessageBox.Show(this, "Сетка «" + label + "» установлена:\n" + target + "\n\n" + backupInfo + "\n\nЗапустите или перезапустите Dota 2.",
                    "Готово", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                SetStatus("Ошибка установки: " + ex.Message, true);
                MessageBox.Show(this, "Ошибка установки: " + ex.Message, "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void RestoreBackup()
        {
            string cfg = TargetCfg();
            if (cfg == null) return;
            string backup = Path.Combine(cfg, BackupName);
            if (!File.Exists(backup)) { SetStatus("Бэкап не найден: " + backup, true); return; }
            if (MessageBox.Show(this, "Вернуть " + BackupName + " вместо текущего " + ConfigName + "?", "Восстановление",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            File.Copy(backup, Path.Combine(cfg, ConfigName), true);
            SetStatus("Восстановлено из бэкапа. Перезапустите Dota 2.", false);
        }

        void SetStatus(string text, bool error)
        {
            lblStatus.Text = text;
            lblStatus.ForeColor = error ? Color.DarkRed : Color.DarkGreen;
        }
    }
}
