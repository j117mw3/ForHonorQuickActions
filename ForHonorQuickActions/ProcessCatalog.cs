using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace ForHonorQuickActions
{
internal sealed class ProcessEntry
{
    public int Pid;
    public string Name;
}

// Toolhelp does not rely on System.Diagnostics.Process's cached exit information.
internal static class ProcessCatalog
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public uint Size, Usage, Pid;
        public UIntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32First(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32Next(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    public static List<ProcessEntry> Read()
    {
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var result = new List<ProcessEntry>();
            var entry = new Entry { Size = (uint)Marshal.SizeOf(typeof(Entry)) };
            if (!Process32First(snapshot, ref entry))
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 18) throw new Win32Exception(error);
                return result;
            }
            do { result.Add(new ProcessEntry { Pid = (int)entry.Pid, Name = Path.GetFileNameWithoutExtension(entry.Exe) }); }
            while (Process32Next(snapshot, ref entry));
            int last = Marshal.GetLastWin32Error();
            if (last != 18) throw new Win32Exception(last);
            return result;
        }
        finally { CloseHandle(snapshot); }
    }
}
}
