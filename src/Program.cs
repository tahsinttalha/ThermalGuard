using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using ThermalGuard.UI;

namespace ThermalGuard
{
    public static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        private const int ATTACH_PARENT_PROCESS = -1;

        [STAThread]
        public static int Main(string[] args)
        {
            bool runVerify = false;
            bool runProbeFan = false;
            bool startTray = false;
            bool noElevate = false;
            bool alreadyElevatedFlag = false;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i].ToLowerInvariant();
                    if (a == "--verify") runVerify = true;
                    else if (a == "--probe-fan") runProbeFan = true;
                    else if (a == "--tray") startTray = true;
                    else if (a == "--no-elevate") noElevate = true;
                    else if (a == "--elevated") alreadyElevatedFlag = true;
                }
            }

            if (runProbeFan)
            {
                if (!Console.IsOutputRedirected) AttachConsole(ATTACH_PARENT_PROCESS);
                using (ThermalGuard.Hardware.IFanBackend fc = ThermalGuard.Hardware.FanBackendFactory.Create())
                {
                    Console.WriteLine("Version: " + AppVersion.Tag);
                    Console.WriteLine("Vendor: " + fc.VendorDisplayName + " (" + fc.BackendName + ")");
                    Console.WriteLine("Model: " + fc.SystemModel);
                    Console.WriteLine("Board: " + fc.BoardProduct);
                    Console.WriteLine("Admin: " + MainForm.IsAdministrator());
                    Console.WriteLine("Direct Fan Control: " + fc.IsDirectFanControlSupported);
                    Console.WriteLine("Probe: " + fc.RunDiagnosticProbe());
                }
                Console.Out.Flush();
                return 0;
            }

            if (runVerify)
            {
                if (!Console.IsOutputRedirected)
                {
                    AttachConsole(ATTACH_PARENT_PROCESS);
                }
                int code = VerificationSuite.RunAll();
                Console.Out.Flush();
                return code;
            }

            // Always request Administrator UAC once so HP BIOS WMI fan control, NVIDIA GPU
            // clock caps, elevated startup registration, and full process access work every time.
            // If user declines UAC, continue in standard mode.
            if (!MainForm.IsAdministrator() && !noElevate && !alreadyElevatedFlag)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Application.ExecutablePath;
                    psi.Arguments = startTray ? "--elevated --tray" : "--elevated";
                    psi.Verb = "runas";
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    return 0;
                }
                catch
                {
                    // User declined UAC; continue smoothly in standard monitoring mode
                }
            }

            bool createdNew;
            using (Mutex singleInstance = new Mutex(true, "Local\\ThermalGuard_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "ThermalGuard is already running (check the system tray temperature badge in the bottom-right taskbar).",
                        "ThermalGuard",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return 0;
                }

                try { SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(startTray));
                return 0;
            }
        }
    }
}
