using OpenCode.Companion.Infrastructure;
using OpenCode.Companion.Ui;

namespace OpenCode.Companion;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        if (!OperatingSystem.IsWindows())
        {
            MessageBox.Show("OpenCode Companion is Windows-only.", "OpenCode Companion", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new CompanionForm(AppConfig.Load()));
    }
}
