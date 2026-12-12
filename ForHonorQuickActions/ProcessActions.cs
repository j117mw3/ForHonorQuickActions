using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ForHonorQuickActions
{

internal static class ProcessActions
{
    private const int StopTimeoutMilliseconds = 6000;
    private const int QuietPeriodMilliseconds = 750;
    private const int GwOwner = 4;

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);

    public static readonly string[] GameProcesses = { "forhonor" };

    public static readonly string[] UbisoftProcesses =
    {
        "upc", "UbisoftGameLauncher", "UbisoftGameLauncher64",
        "UbisoftConnect", "UbisoftConnectWebCore", "UplayWebCore", "UplayService"
    };

    public static StopResult Stop(IEnumerable<string> processNames, bool requireQuiet = true)
    {
        return ProcessStopper.Stop(processNames, StopTimeoutMilliseconds, requireQuiet ? QuietPeriodMilliseconds : 0);
    }

    public static bool IsForHonorRunning() { return ForHonorPresence() != false; }

    public static bool? ForHonorPresence()
    {
        try { return ProcessCatalog.Read().Any(p => p.Name.Equals("forhonor", StringComparison.OrdinalIgnoreCase)); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            IncidentReporting.Record("enumeration", "unavailable", 0, ex.NativeErrorCode);
            return null; // Unknown must not permit a launch or Ubisoft shutdown.
        }
    }

    public static bool IsUbisoftRunning()
    {
        return AreAnyRunning(UbisoftProcesses);
    }

    public static Screen FindForHonorScreen()
    {
        var processIds = new HashSet<int>();
        var mainWindowHandles = new List<IntPtr>();

        try
        {
            foreach (var process in Process.GetProcessesByName("forhonor"))
            {
                try
                {
                    process.Refresh();
                    processIds.Add(process.Id);
                    var window = process.MainWindowHandle;
                    if (window != IntPtr.Zero) mainWindowHandles.Add(window);
                }
                catch (InvalidOperationException) { /* The game exited while its window was being inspected. */ }
                catch (System.ComponentModel.Win32Exception) { /* The game window is not available yet. */ }
                finally { process.Dispose(); }
            }
        }
        catch (System.ComponentModel.Win32Exception) { /* Process enumeration can race with exits. */ }

        if (processIds.Count == 0) return null;

        // MainWindowHandle can point at a launcher/splash window (or be zero)
        // with some fullscreen modes. Enumerate all top-level windows owned by
        // every For Honor process and choose the largest visible game window.
        IntPtr bestWindow = IntPtr.Zero;
        long bestVisibleArea = 0;
        EnumWindows(delegate(IntPtr window, IntPtr parameter)
        {
            uint processId;
            GetWindowThreadProcessId(window, out processId);
            if (!processIds.Contains((int)processId) || !IsWindowVisible(window) || IsIconic(window))
                return true;
            if (GetWindow(window, GwOwner) != IntPtr.Zero) return true;

            NativeRect nativeBounds;
            if (!GetWindowRect(window, out nativeBounds)) return true;
            var bounds = Rectangle.FromLTRB(nativeBounds.Left, nativeBounds.Top, nativeBounds.Right, nativeBounds.Bottom);
            if (bounds.Width <= 0 || bounds.Height <= 0) return true;

            var screen = Screen.FromRectangle(bounds);
            var visibleBounds = Rectangle.Intersect(bounds, screen.Bounds);
            var visibleArea = (long)visibleBounds.Width * visibleBounds.Height;
            if (visibleArea > bestVisibleArea)
            {
                bestVisibleArea = visibleArea;
                bestWindow = window;
            }
            return true;
        }, IntPtr.Zero);

        if (bestWindow != IntPtr.Zero) return Screen.FromHandle(bestWindow);

        // Retain the framework's process-level result as a fallback while the
        // native game window is still transitioning between display modes.
        foreach (var window in mainWindowHandles)
        {
            if (IsWindowVisible(window) && !IsIconic(window)) return Screen.FromHandle(window);
        }

        return null;
    }

    private static bool AreAnyRunning(IEnumerable<string> processNames)
    {
        try
        {
            var names = new HashSet<string>(processNames, StringComparer.OrdinalIgnoreCase);
            return ProcessCatalog.Read().Any(p => names.Contains(p.Name));
        }
        catch (System.ComponentModel.Win32Exception ex)
        { IncidentReporting.Record("enumeration", "unavailable", 0, ex.NativeErrorCode); return true; }
    }
}
}
