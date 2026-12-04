using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace D2PTGridInstaller
{
    /// <summary>Silent daily update started by Task Scheduler with --auto.</summary>
    public class AutoRunner : ApplicationContext
    {
        readonly Settings s = Settings.Load();
        readonly NotifyIcon tray = new NotifyIcon { Text = "D2PT Hero Grid — обновление", Visible = true };

        public AutoRunner()
        {
            try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { tray.Icon = SystemIcons.Application; }
            // the message loop must be running before WebView2 starts
            var t = new Timer { Interval = 100 };
            t.Tick += async (o, e) => { t.Stop(); t.Dispose(); await RunAsync(); };
            t.Start();
        }

        async Task RunAsync()
        {
            try
            {
                if (!s.AutoEnabled) return;

                // never touch the file while Dota 2 is running: it would overwrite it on exit
                var waitUntil = DateTime.Now.AddHours(10);
                if (Installer.DotaRunning())
                {
                    Settings.Log("Dota 2 is running, waiting for it to close");
                    tray.Text = "D2PT Hero Grid — ждёт закрытия Dota 2";
                    while (Installer.DotaRunning() && DateTime.Now < waitUntil) await Task.Delay(TimeSpan.FromMinutes(2));
                    if (Installer.DotaRunning()) { Finish(false, "Dota 2 не закрывалась весь день — обновление пропущено"); return; }
                    await Task.Delay(TimeSpan.FromSeconds(20)); // let Steam Cloud finish syncing
                }

                var targets = Targets();
                if (targets.Count == 0) { Finish(false, "не выбран аккаунт для обновления"); return; }

                string option = Downloader.Options.Contains(s.LastOption) ? s.LastOption : Downloader.Options[0];
                var env = await Downloader.CreateEnvironment();
                string json;
                using (var dl = new Downloader(s, env))
                    json = await dl.Download(option, msg => Settings.Log(msg));

                foreach (var acc in targets) Installer.Install(acc, json, s.Merge, s);
                Finish(true, "«" + option + "» → " + string.Join(", ", targets.Select(Name)));
                tray.ShowBalloonTip(5000, "Сетка героев обновлена", "«" + option + "» установлена. Можно запускать Dota 2.", ToolTipIcon.Info);
                await Task.Delay(6000);
            }
            catch (Exception ex)
            {
                Finish(false, ex.Message);
            }
            finally
            {
                tray.Visible = false;
                tray.Dispose();
                ExitThread();
            }
        }

        List<SteamAccount> Targets()
        {
            var all = Installer.GetAccounts(s);
            if (s.AllAccounts) return all.Where(a => a.HasDota).ToList();
            return all.Where(a => a.AccountId == s.LastAccount).ToList();
        }

        static string Name(SteamAccount a) => string.IsNullOrEmpty(a.PersonaName) ? a.AccountId : a.PersonaName;

        void Finish(bool ok, string text)
        {
            Settings.Log((ok ? "OK: " : "ERROR: ") + text);
            s.LastAutoOk = ok;
            s.LastAutoRun = DateTime.Now.ToString("dd.MM.yyyy HH:mm") + " — " + text;
            s.Save();
        }
    }
}
