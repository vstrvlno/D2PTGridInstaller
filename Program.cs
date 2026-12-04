using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace D2PTGridInstaller
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetHighDpiMode(HighDpiMode.SystemAware);

            bool auto = args.Any(a => a.Equals("--auto", StringComparison.OrdinalIgnoreCase));
            using (var mutex = new Mutex(true, auto ? "D2PTGridInstaller.Auto" : "D2PTGridInstaller.UI", out bool first))
            {
                if (!first) return; // already running
                if (auto) Application.Run(new AutoRunner());
                else Application.Run(new MainForm());
            }
        }
    }
}
