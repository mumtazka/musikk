using System;
using System.Linq;
using System.Threading;
using System.Security.Principal;
using System.Windows;
namespace DesktopLyrics;
public partial class App : System.Windows.Application
{
    Mutex? instance;
    EventWaitHandle? reopen;
    RegisteredWaitHandle? reopenWait;
    static string InstanceName(string userSid, bool qa)
        => @"Local\Musikk.DesktopLyrics." + userSid + (qa ? ".QA" : ".Production");
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try {
            string? userSid = WindowsIdentity.GetCurrent().User?.Value;
            if (string.IsNullOrEmpty(userSid)) { Shutdown(1); return; }
            bool qa = e.Args.Contains("--qa-preview");
            string name = InstanceName(userSid, qa);
            var mutex = new Mutex(false, name, out bool created);
            if (!created) {
                if (!qa && EventWaitHandle.TryOpenExisting(name + ".Reopen", out var signal)) {
                    using (signal) signal.Set();
                }
                mutex.Dispose(); Shutdown(); return;
            }
            instance = mutex;
            if (!qa) {
                reopen = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Reopen");
                reopenWait = ThreadPool.RegisterWaitForSingleObject(reopen, (_, _) => {
                    if (!Dispatcher.HasShutdownStarted)
                        Dispatcher.BeginInvoke(new Action(() => (MainWindow as MainWindow)?.ShowControls()));
                }, null, Timeout.Infinite, false);
            }
        } catch {
            Shutdown(1);
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        reopenWait?.Unregister(null);
        reopen?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}