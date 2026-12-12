using System;
using System.Diagnostics;
using System.Security.Principal;
using System.Threading;

namespace ForHonorQuickActions
{
internal sealed class ApplicationInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle activation;
    public readonly bool IsPrimary;
    public ApplicationInstance(string testSuffix = "")
    {
        string name = @"Local\FHQA-" + WindowsIdentity.GetCurrent().User.Value + "-" + Process.GetCurrentProcess().SessionId + testSuffix;
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-activate");
        bool created;
        mutex = new Mutex(true, name, out created);
        IsPrimary = created;
        if (!created) activation.Set();
    }
    public bool ActivationRequested() { return activation.WaitOne(0); }
    public void Dispose()
    {
        if (IsPrimary) mutex.ReleaseMutex();
        mutex.Dispose(); activation.Dispose();
    }
}
}
