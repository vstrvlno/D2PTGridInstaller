using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;

namespace D2PTGridInstaller
{
    /// <summary>Daily auto-update through Windows Task Scheduler (per user, no admin rights).</summary>
    public static class Scheduler
    {
        const string TaskName = "D2PT Hero Grid";
        static string InstalledExe => Path.Combine(Settings.Dir, "D2PTGridInstaller.exe");

        public static bool IsEnabled() => Run("/Query /TN \"" + TaskName + "\"") == 0;

        public static void Enable(string time)
        {
            if (!TimeSpan.TryParse(time, out var t)) t = new TimeSpan(12, 0, 0);

            // the task runs a copy in %LOCALAPPDATA%, so moving or deleting the downloaded exe doesn't break it
            string self = Environment.ProcessPath;
            Directory.CreateDirectory(Settings.Dir);
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Copy(self, InstalledExe, true); }
                catch (IOException) when (File.Exists(InstalledExe)) { /* in use by a running auto-update: keep it */ }
            }

            string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>Daily update of the Dota 2 hero grid from dota2protracker.com</Description></RegistrationInfo>
  <Triggers>
    <CalendarTrigger>
      <StartBoundary>2026-01-01T{t.Hours:00}:{t.Minutes:00}:00</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
    </CalendarTrigger>
  </Triggers>
  <Principals><Principal id=""Author""><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>
    <ExecutionTimeLimit>PT12H</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context=""Author"">
    <Exec><Command>{SecurityElement.Escape(InstalledExe)}</Command><Arguments>--auto</Arguments></Exec>
  </Actions>
</Task>";
            string xmlPath = Path.Combine(Path.GetTempPath(), "d2pt_task.xml");
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            int code = Run("/Create /TN \"" + TaskName + "\" /XML \"" + xmlPath + "\" /F");
            try { File.Delete(xmlPath); } catch { }
            if (code != 0) throw new Exception("не удалось создать задачу в Планировщике Windows (код " + code + ")");
        }

        public static void Disable()
        {
            if (IsEnabled()) Run("/Delete /TN \"" + TaskName + "\" /F");
        }

        static int Run(string args)
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                return p.ExitCode;
            }
        }
    }
}
