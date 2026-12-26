using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace TalosStep.Ide.Inspector;

/// <summary>Functions that read the state of Windows. None of them sends input.</summary>
internal static partial class NativeMethods
{
    public const nint PerMonitorAwareV2 = -4;
    public const int OwnerRelation = 4;
    public const int ExtendedStyle = -20;
    public const int ToolWindow = 0x80;
    public const int Topmost = 8;
    public const int Cloaked = 14;
    public const int KeyboardHook = 13;
    public const int MouseHook = 14;
    public const int LeftButtonDown = 0x201;
    public const int LeftButtonUp = 0x202;
    public const int KeyDown = 0x100;
    public const int EscapeKey = 27;
    public const uint RootAncestor = 2;

    private const uint QueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 8;
    private const nint FirstOfAll = -1;
    private const nint FirstOfNormal = -2;

    /// <summary>Keeps the place, the size and the active window.</summary>
    private const uint OnlyOrder = 0x13;
    private const int TokenElevation = 20;

    public delegate bool WindowCallback(nint window, nint argument);

    public delegate nint HookCallback(int code, nint message, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetProcessDpiAwarenessContext(nint value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumWindows(WindowCallback callback, nint argument);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int GetWindowText(nint window, [Out] char[] text, int length);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    public static partial int GetWindowLong(nint window, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint window, out Bounds bounds);

    [LibraryImport("user32.dll")]
    public static partial nint WindowFromPoint(Position position);

    [LibraryImport("user32.dll")]
    public static partial nint GetAncestor(nint window, uint relation);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    public static partial nint SetWindowsHookEx(int kind, HookCallback callback, nint module, uint thread);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    public static partial nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    public static partial nint GetModuleHandle(nint name);

    /// <summary>
    /// Keeps a window over the other ones, without making it active. Windows lets only the active application put a window first, but every
    /// application can make one stay on top. Returns the order that <see cref="Reorder"/> gives back.
    /// </summary>
    public static nint KeepOnTop(nint window)
    {
        bool isTopmost = (GetWindowLong(window, ExtendedStyle) & Topmost) != 0;
        Reorder(window, FirstOfAll);
        return isTopmost ? FirstOfAll : FirstOfNormal;
    }

    public static void Reorder(nint window, nint order) => SetWindowPos(window, order, 0, 0, 0, 0, OnlyOrder);

    /// <summary>How long ago the user last used the mouse or the keyboard.</summary>
    public static TimeSpan SinceInput()
    {
        LastInput input = new() { Size = (uint)Marshal.SizeOf<LastInput>() };

        // Without an answer the time is the one since the start of Windows. Both counters wrap around after 49 days, and so does the difference.
        GetLastInputInfo(ref input);
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - input.Time));
    }

    /// <summary>Returns null when Windows does not let this process ask.</summary>
    public static bool? IsElevated(int processId)
    {
        // A refused call gives 0, and the next one refuses that, so one check is enough.
        nint process = OpenProcess(QueryLimitedInformation, false, processId);
        OpenProcessToken(process, TokenQuery, out nint token);
        bool isKnown = GetTokenInformation(token, TokenElevation, out int elevation, sizeof(int), out _);
        CloseHandle(token);
        CloseHandle(process);
        return isKnown ? elevation != 0 : null;
    }

    /// <summary>Where the pointer is. The corner of the screen when Windows does not say it, for example while the desktop is locked.</summary>
    public static Position Pointer()
    {
        GetCursorPos(out Position position);
        return position;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInput input);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Position position);

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(nint token, int kind, out int value, int length, out int needed);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    public struct Bounds
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Position
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size;
        public uint Time;
    }
}
