using System;
using System.Windows.Forms;

namespace ForHonorQuickActions
{

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--recovery-helper")
        { Environment.ExitCode = RecoveryHelper.RunCommand(args); return; }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var startedWithWindows = Array.Exists(args,
            delegate(string argument) { return string.Equals(argument, "--startup", StringComparison.OrdinalIgnoreCase); });
        using (var instance = new ApplicationInstance())
        {
            if (!instance.IsPrimary) return;
            using (var form = new MainForm(startedWithWindows))
            using (var activation = new Timer { Interval = 250 })
            {
                activation.Tick += delegate { if (instance.ActivationRequested()) form.ActivateExistingInstance(); };
                activation.Start();
                Application.Run(form);
            }
        }
    }
}
}
