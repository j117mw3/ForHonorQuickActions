using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace ForHonorQuickActions
{
internal enum CleanupState { Ready, Pending, Unavailable }

internal sealed class ActionCoordinator
{
    public bool IsBusy;
    public bool LaunchOutstanding { get; private set; }
    private int generation;
    public bool TryBegin(bool launches)
    {
        if (IsBusy || (launches && LaunchOutstanding)) return false;
        IsBusy = true; return true;
    }
    public void CancelLaunch() { generation++; LaunchOutstanding = false; }
    public async Task<bool> ObserveLaunchAsync(Func<bool> exists, int budget = 60000, int interval = 250)
    {
        int current = ++generation;
        LaunchOutstanding = true;
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < budget && generation == current)
        {
            if (await Task.Run(exists))
            { if (generation == current) LaunchOutstanding = false; return true; }
            await Task.Delay(interval);
        }
        if (generation == current) { LaunchOutstanding = false; return false; }
        return true; // Superseded by a close, not a launch failure.
    }
}

internal static class CleanupGate
{
    public static async Task<bool> VerifyAbsenceAsync(Func<bool?> present, int quiet = 750)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            if (await Task.Run(present) != false) return false;
            if (clock.ElapsedMilliseconds >= quiet) return true;
            await Task.Delay(Math.Min(50, Math.Max(1, quiet - (int)clock.ElapsedMilliseconds)));
        } while (true);
    }

    public static async Task<CleanupState> WaitAsync(Func<CleanupState> probe, int budget = 30000, int interval = 250)
    {
        var clock = Stopwatch.StartNew();
        CleanupState previous = (CleanupState)(-1);
        while (clock.ElapsedMilliseconds < budget)
        {
            var task = Task.Run(probe);
            if (await Task.WhenAny(task, Task.Delay(Math.Max(1, budget - (int)clock.ElapsedMilliseconds))) != task)
            {
                IncidentReporting.Record("service-discovery", "unavailable", 0, 0, clock.ElapsedMilliseconds);
                return CleanupState.Unavailable;
            }
            CleanupState state;
            try { state = await task; } catch { state = CleanupState.Unavailable; }
            if (state != previous) IncidentReporting.Record("service-discovery", state == CleanupState.Ready ? "success" : state == CleanupState.Pending ? "timeout" : "unavailable", 0, 0, clock.ElapsedMilliseconds);
            previous = state;
            if (state != CleanupState.Pending) return state;
            await Task.Delay(Math.Min(interval, Math.Max(1, budget - (int)clock.ElapsedMilliseconds)));
        }
        IncidentReporting.Record("service-discovery", "timeout", 0, 0, clock.ElapsedMilliseconds);
        return CleanupState.Pending;
    }
}

// Queries only: the application never starts, stops, deletes, or reconfigures EAC.
internal static class EacStatus
{
    [StructLayout(LayoutKind.Sequential)] private struct Status
    { public uint Type, State, Controls, Win32Error, ServiceError, Checkpoint, WaitHint; }
    [StructLayout(LayoutKind.Sequential)] private struct Config
    {
        public uint Type, Start, Error;
        public IntPtr Binary, Group;
        public uint Tag;
        public IntPtr Dependencies, Account, DisplayName;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenSCManager(string machine, string database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceStatus(IntPtr service, out Status status);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryServiceConfig(IntPtr service, IntPtr config, uint length, out uint needed);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr handle);

    public static CleanupState Read()
    {
        var manager = OpenSCManager(null, null, 1);
        if (manager == IntPtr.Zero) return Unavailable(Marshal.GetLastWin32Error());
        bool pending = false;
        try
        {
            foreach (var name in new[] { "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheatSys", "EasyAntiCheat_EOSSys" })
            {
                var service = OpenService(manager, name, 5); // QUERY_CONFIG | QUERY_STATUS only
                if (service == IntPtr.Zero)
                { int error = Marshal.GetLastWin32Error(); if (error == 1060) continue; return Unavailable(error); }
                try
                {
                    uint needed;
                    QueryServiceConfig(service, IntPtr.Zero, 0, out needed);
                    if (needed == 0 || needed > 65536) return Unavailable();
                    var buffer = Marshal.AllocHGlobal((int)needed);
                    try
                    {
                        if (!QueryServiceConfig(service, buffer, needed, out needed)) return Unavailable(Marshal.GetLastWin32Error());
                        var config = (Config)Marshal.PtrToStructure(buffer, typeof(Config));
                        string path = ImagePath(Marshal.PtrToStringUni(config.Binary));
                        bool driver = (config.Type & 3) != 0;
                        string file = Path.GetFileName(path);
                        bool expected = driver
                            ? file.Equals("EasyAntiCheat.sys", StringComparison.OrdinalIgnoreCase) || file.Equals("EasyAntiCheat_EOS.sys", StringComparison.OrdinalIgnoreCase)
                            : file.Equals("EasyAntiCheat.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("EasyAntiCheat_EOS.exe", StringComparison.OrdinalIgnoreCase);
                        if (!expected || !Path.IsPathRooted(path) || !RecoveryHelper.TrustedEacBinary(path)) return Unavailable();
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                    Status status;
                    if (!QueryServiceStatus(service, out status)) return Unavailable(Marshal.GetLastWin32Error());
                    RecordState(name, status.State);
                    if (status.State == 2 || status.State == 3 || status.State == 5 || status.State == 6) pending = true;
                    else if (status.State != 1 && status.State != 4) return Unavailable();
                }
                finally { CloseServiceHandle(service); }
            }
            return pending ? CleanupState.Pending : CleanupState.Ready;
        }
        catch { return Unavailable(); }
        finally { CloseServiceHandle(manager); }
    }

    private static CleanupState Unavailable(int error = 0)
    { IncidentReporting.Record("service-discovery", "unavailable", 0, error); return CleanupState.Unavailable; }

    private static readonly System.Collections.Generic.Dictionary<string, uint> lastStates = new System.Collections.Generic.Dictionary<string, uint>();
    private static void RecordState(string name, uint state)
    {
        lock (lastStates)
        {
            uint last;
            if (lastStates.TryGetValue(name, out last) && last == state) return;
            lastStates[name] = state;
            IncidentReporting.Record(name.IndexOf("EOS", StringComparison.Ordinal) >= 0 ? "eac-eos-service" : "eac-service",
                state == 1 ? "stopped" : state == 4 ? "success" : state == 7 ? "refused" : "timeout");
        }
    }

    private static string ImagePath(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        value = Environment.ExpandEnvironmentVariables(value.Trim());
        if (value.StartsWith("\"")) { int end = value.IndexOf('"', 1); if (end < 0) return ""; value = value.Substring(1, end - 1); }
        else
        {
            int end = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (end >= 0) value = value.Substring(0, end + 4);
        }
        if (value.StartsWith(@"\??\")) value = value.Substring(4);
        if (value.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) value = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), value.Substring(12));
        return value;
    }
}
}
