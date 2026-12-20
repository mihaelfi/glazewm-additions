// Compiled on the build PC as a .NET Framework Windows application. No console
// is created for either the bootstrapper or the Windows PowerShell WPF host.
using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

internal static class GuiInstaller
{
    [STAThread]
    private static int Main()
    {
        try
        {
            string tools = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools");
            string script = Path.Combine(tools, "Wizard.ps1");
            if (!File.Exists(script))
                throw new FileNotFoundException("Extract the entire ZIP to a folder before starting setup.");
            string home = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0");
            var start = new ProcessStartInfo(Path.Combine(home, "powershell.exe"),
                "-NoProfile -STA -ExecutionPolicy Bypass -File \"" + script + "\"");
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.WorkingDirectory = tools;
            start.EnvironmentVariables["PSModulePath"] = Path.Combine(home, "Modules");
            using (var host = Process.Start(start))
            {
                host.WaitForExit();
                if (host.ExitCode != 0)
                    throw new InvalidOperationException("The wizard closed unexpectedly. Run CLI Installer.cmd -PlanOnly to check the package and PowerShell policy.");
            }
            return 0;
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "Glaze Desktop Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
