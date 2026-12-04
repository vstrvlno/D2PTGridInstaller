using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace D2PTGridInstaller
{
    /// <summary>
    /// Gets a hero grid from D2PT: first by a remembered direct link, otherwise by clicking
    /// the download button on the page loaded in a hidden browser window.
    /// </summary>
    public class Downloader : IDisposable
    {
        public const string PageUrl = "https://dota2protracker.com/meta-hero-grids";
        public static readonly string[] Options = { "Most Played", "High Winrate", "D2PT Rating" };

        readonly Settings settings;
        readonly CoreWebView2Environment env;
        SiteForm site;
        bool siteReady;
        TaskCompletionSource<string> pending;
        string pendingOption;

        /// <summary>Raised when the user downloads a file by hand in the revealed site window.</summary>
        public event Action<string> ManualDownload;

        public Downloader(Settings settings, CoreWebView2Environment env)
        {
            this.settings = settings;
            this.env = env;
        }

        public static Task<CoreWebView2Environment> CreateEnvironment()
        {
            string dataDir = Path.Combine(Settings.Dir, "WebView2");
            var opts = new CoreWebView2EnvironmentOptions(
                "--disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-background-timer-throttling --disable-features=CalculateNativeWinOcclusion");
            return CoreWebView2Environment.CreateAsync(null, dataDir, opts);
        }

        public void RevealSite() => site?.Reveal();

        /// <summary>Starts loading the page in the background so the first install is faster.</summary>
        public async Task WarmUp()
        {
            if (site != null) return;
            site = new SiteForm();
            site.Show();
            await site.Web.EnsureCoreWebView2Async(env);
            var core = site.Web.CoreWebView2;
            core.DownloadStarting += OnDownloadStarting;
            core.NewWindowRequested += (s, e) => { e.Handled = true; core.Navigate(e.Uri); };
            core.NavigationCompleted += (s, e) => siteReady = e.IsSuccess;
            core.Navigate(PageUrl);
        }

        /// <summary>Returns the grid JSON text. Throws with a user-readable message on failure.</summary>
        public async Task<string> Download(string option, Action<string> progress)
        {
            // 1) remembered direct link
            if (settings.DirectUrls.TryGetValue(option, out string url))
            {
                progress("Скачиваю «" + option + "» напрямую…");
                try
                {
                    string json = await DirectGet(url);
                    Installer.ParseGrid(json);
                    return json;
                }
                catch (Exception ex)
                {
                    Settings.Log("direct link failed for " + option + ": " + ex.Message);
                    settings.DirectUrls.Remove(option);
                    settings.Save();
                }
            }

            // 2) the page in a hidden window
            progress("Открываю D2PT…");
            await WarmUp();
            for (int i = 0; i < 120 && !siteReady; i++) await Task.Delay(250);
            if (!siteReady)
            {
                site.Web.CoreWebView2.Navigate(PageUrl);
                for (int i = 0; i < 120 && !siteReady; i++) await Task.Delay(250);
                if (!siteReady) throw new Exception("сайт dota2protracker.com не отвечает");
            }

            progress("Скачиваю «" + option + "»…");
            pending = new TaskCompletionSource<string>();
            pendingOption = option;
            try
            {
                await site.Web.CoreWebView2.ExecuteScriptAsync(BuildClickScript(option));
                var done = await Task.WhenAny(pending.Task, Task.Delay(TimeSpan.FromSeconds(30)));
                if (done != pending.Task)
                {
                    string r = "";
                    try { r = JsonSerializer.Deserialize<string>(await site.Web.CoreWebView2.ExecuteScriptAsync("String(window.__d2ptResult || '')")) ?? ""; } catch { }
                    throw new Exception("кнопка скачивания на сайте не сработала" + (r != "" ? " (" + r + ")" : ""));
                }
                string json = await pending.Task;
                Installer.ParseGrid(json);
                return json;
            }
            finally
            {
                pending = null;
                pendingOption = null;
                // reload so the next download starts from a clean page
                siteReady = false;
                site.Web.CoreWebView2.Navigate(PageUrl);
            }
        }

        static async Task<string> DirectGet(string url)
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
                http.DefaultRequestHeaders.Referrer = new Uri(PageUrl);
                return await http.GetStringAsync(url);
            }
        }

        void OnDownloadStarting(object sender, CoreWebView2DownloadStartingEventArgs e)
        {
            var tcs = pending;
            string option = pendingOption;
            string uri = e.DownloadOperation.Uri;

            string tempDir = Path.Combine(Path.GetTempPath(), "D2PTGridInstaller");
            Directory.CreateDirectory(tempDir);
            string tmp = Path.Combine(tempDir, "download_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".json");
            e.ResultFilePath = tmp;
            e.Handled = true;

            var op = e.DownloadOperation;
            op.StateChanged += (s, _) =>
            {
                if (op.State == CoreWebView2DownloadState.Completed)
                {
                    string json;
                    try { json = File.ReadAllText(tmp); File.Delete(tmp); }
                    catch (Exception ex) { tcs?.TrySetException(ex); return; }

                    if (option != null) RememberUrl(option, uri);
                    if (tcs != null) tcs.TrySetResult(json);
                    else { site?.Conceal(); ManualDownload?.Invoke(json); }
                }
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                {
                    tcs?.TrySetException(new Exception("скачивание прервано: " + op.InterruptReason));
                }
            };
        }

        void RememberUrl(string option, string uri)
        {
            if (string.IsNullOrEmpty(uri) || !(uri.StartsWith("http://") || uri.StartsWith("https://"))) return;
            if (settings.BlockedUrls.Contains(uri)) return;
            // a link with a date or a long hash in it is a one-off file: next time it would give a stale grid
            if (System.Text.RegularExpressions.Regex.IsMatch(uri, @"20\d{2}[-_./]?[01]\d[-_./]?[0-3]\d|[0-9a-f]{16,}|token=|expires=|signature=", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                Settings.Log("one-off download link, not remembered: " + uri);
                return;
            }

            // the same link for different grids means the link alone doesn't pick the grid: never use it
            var clash = settings.DirectUrls.Where(kv => kv.Key != option && kv.Value == uri).Select(kv => kv.Key).ToList();
            if (clash.Count > 0)
            {
                foreach (var k in clash) settings.DirectUrls.Remove(k);
                settings.BlockedUrls.Add(uri);
            }
            else settings.DirectUrls[option] = uri;
            settings.Save();
            Settings.Log("download link for " + option + ": " + uri);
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

        public void Dispose() => site?.Dispose();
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
