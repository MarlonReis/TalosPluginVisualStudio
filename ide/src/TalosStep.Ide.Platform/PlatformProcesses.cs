using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TalosStep.Ide.Platform;

/// <summary>What each system does in its own way. A test run only reaches the side of its own system, so the pipeline adds the runs of all of them.</summary>
internal static partial class PlatformProcesses
{
    private const int Interruption = 2;

    /// <summary>The ID and the parent ID of every process.</summary>
    public static IReadOnlyList<(int Id, int Parent)> Read() => OperatingSystem.IsWindows() ? WindowsProcesses.Read() : ReadUnix();

    /// <summary>Ctrl+Break reaches a whole group of Windows, and this process must not be in it.</summary>
    public static void Separate(ProcessStartInfo start)
    {
        if (OperatingSystem.IsWindows())
        {
            start.CreateNewProcessGroup = true;
        }
    }

    /// <summary>Asks the processes of a tree for a normal end.</summary>
    public static void Interrupt(int root, IEnumerable<int> tree)
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsProcesses.Interrupt(root);
            return;
        }

        foreach (int id in tree)
        {
            _ = Signal(id, Interruption);
        }
    }

    /// <inheritdoc cref="WindowsProcesses.Guard"/>
    public static nint Guard(Process process) => OperatingSystem.IsWindows() ? WindowsProcesses.Guard(process.Handle) : 0;

    /// <inheritdoc cref="WindowsProcesses.Release"/>
    public static void Release(nint job)
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsProcesses.Release(job);
        }
    }

    [LibraryImport("libc", EntryPoint = "kill")]
    private static partial int Signal(int processId, int signal);

    private static List<(int Id, int Parent)> ReadUnix()
    {
        using Process list = Process.Start(new ProcessStartInfo("/bin/ps", ["-A", "-o", "pid=,ppid="]) { RedirectStandardOutput = true })!;
        string[] lines = list.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        list.WaitForExit();
        return
        [
            .. lines.Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Select(parts => (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture))),
        ];
    }
}

/// <summary>The calls of Windows that .NET does not offer. They only run on Windows.</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsProcesses
{
    private const uint SnapshotProcesses = 0x2;
    private const uint ControlBreak = 1;
    private const int ExtendedLimits = 9;
    private const uint EndOnClose = 0x2000;

    public static List<(int Id, int Parent)> Read()
    {
        List<(int, int)> result = [];
        nint snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        Check(snapshot != -1);
        try
        {
            ProcessEntry entry = new() { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (bool found = Process32First(snapshot, ref entry); found; found = Process32Next(snapshot, ref entry))
            {
                result.Add(((int)entry.Id, (int)entry.ParentId));
            }

            return result;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    /// <exception cref="Win32Exception">Windows refused the call before this one. The exception has its reason.</exception>
    public static void Check(bool isDone)
    {
        if (!isDone)
        {
            throw new Win32Exception();
        }
    }

    /// <summary>Sends Ctrl+Break to the group of a process that has its own hidden console.</summary>
    public static bool Interrupt(int processId)
    {
        // This process talks through pipes, so it can leave its own console for a moment.
        FreeConsole();
        if (!AttachConsole((uint)processId))
        {
            return false;
        }

        try
        {
            return GenerateConsoleCtrlEvent(ControlBreak, (uint)processId);
        }
        finally
        {
            FreeConsole();
        }
    }

    /// <summary>
    /// Puts a process and the ones that it starts in a job. Windows ends them if this process disappears, for example after a crash.
    /// </summary>
    /// <returns>The job, or 0 when Windows refused it.</returns>
    public static nint Guard(nint process)
    {
        // Without a job the other calls are refused too, so one check is enough.
        nint job = CreateJobObject(0, null);
        if (!SetLimit(job, EndOnClose) || !AssignProcessToJobObject(job, process))
        {
            CloseHandle(job);
            return 0;
        }

        return job;
    }

    /// <summary>Closes the job after a normal end. What the lifecycle of the user left open stays open. Windows ignores the 0 of a refused job.</summary>
    public static void Release(nint job)
    {
        SetLimit(job, 0);
        CloseHandle(job);
    }

    private static bool SetLimit(nint job, uint flags)
    {
        JobLimits limits = new() { Flags = flags };
        return SetInformationJobObject(job, ExtendedLimits, ref limits, (uint)Marshal.SizeOf<JobLimits>());
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GenerateConsoleCtrlEvent(uint controlEvent, uint group);

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObject(nint security, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int kind, ref JobLimits limits, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    /// <summary>PROCESSENTRY32W.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint Id;
        public nuint Heap;
        public uint Module;
        public uint Threads;
        public uint ParentId;
        public int Priority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string File;
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long ProcessTime;
        public long JobTime;
        public uint Flags;
        public nuint SmallestSet;
        public nuint LargestSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority;
        public uint Scheduling;
        public ulong ReadCount;
        public ulong WriteCount;
        public ulong OtherCount;
        public ulong ReadBytes;
        public ulong WriteBytes;
        public ulong OtherBytes;
        public nuint ProcessMemory;
        public nuint JobMemory;
        public nuint PeakProcessMemory;
        public nuint PeakJobMemory;
    }
}
