using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ServiceHub.Framework;
using Microsoft.VisualStudio.Sdk.TestFramework;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.Utilities;

[assembly: DoNotParallelize]

namespace TalosStep.VisualStudio.InProc.Tests;

/// <summary>The services of devenv.exe, from the test framework of Microsoft. It also has a thread of the interface.</summary>
[TestClass]
public abstract class StudioTest
{
    private static GlobalServiceProvider? _services;

    public TestContext TestContext { get; set; } = null!;

    protected static GlobalServiceProvider Services => _services!;

    protected CancellationToken Token => TestContext.CancellationToken;

    [AssemblyInitialize]
    public static void Start(TestContext context) => _services = new GlobalServiceProvider();

    [AssemblyCleanup]
    public static void Stop() => _services?.Dispose();

    [TestInitialize]
    public void Reset()
    {
        Services.Reset();
        MarginBoard.Set("reset", []);
    }

    /// <summary>Runs the code on the thread of the interface.</summary>
    protected async Task OnInterfaceAsync(Action action)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(Token);
        action();
        await TaskScheduler.Default;
    }

    /// <summary>The parts of an extension read their services from this context, which Visual Studio sets before it creates them.</summary>
    protected static void SetExtensionContext(IServiceProvider provider, IServiceBroker broker)
    {
        Type context = Assembly.Load("Microsoft.VisualStudio.Extensibility.Framework")
            .GetType("Microsoft.Internal.VisualStudio.Extensibility.Framework.ExtensionContext", throwOnError: true)!;
        object scope = context.GetMethod("CreateAndSetInitialContext", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
        Set("ServiceProvider", provider);
        Set("ServiceBroker", broker);
        Set("TraceSource", new System.Diagnostics.TraceSource("test"));

        void Set(string name, object value) => scope.GetType().GetProperty(name)!.GetSetMethod(nonPublic: true)!.Invoke(scope, [value]);
    }

    /// <summary>A file in the editor. Each line has ten characters and a line break.</summary>
    protected sealed class Editor
    {
        private const int LineLength = 11;
        private EventHandler? closed;

        public Editor(string path, int lines)
        {
            Snapshot = Stub.Of<ITextSnapshot>((name, arguments) => name switch
            {
                "get_Length" => lines * LineLength,
                "get_LineCount" => lines,
                "GetLineFromLineNumber" => LineOf((int)arguments[0]!),
                _ => null,
            });
            Document = Stub.Of<ITextDocument>((name, _) => name == "get_FilePath" ? path : null);
            PropertyCollection properties = new();
            properties.AddProperty(typeof(ITextDocument), Document);
            Buffer = Stub.Of<ITextBuffer>((name, _) => name == "get_Properties" ? properties : null);
            View = Stub.Of<ITextView>((name, arguments) =>
            {
                closed = name switch
                {
                    "add_Closed" => closed + (EventHandler)arguments[0]!,
                    "remove_Closed" => closed - (EventHandler)arguments[0]!,
                    _ => closed,
                };
                return name switch { "get_TextBuffer" => Buffer, "get_TextSnapshot" => Snapshot, _ => null };
            });
        }

        public ITextSnapshot Snapshot { get; }

        public ITextDocument Document { get; }

        public ITextBuffer Buffer { get; }

        public ITextView View { get; }

        public bool IsWatched => closed is not null;

        public NormalizedSnapshotSpanCollection All => new(new SnapshotSpan(Snapshot, 0, Snapshot.Length));

        public void Close() => closed?.Invoke(View, EventArgs.Empty);

        public ITextSnapshotLine LineOf(int number) =>
            Stub.Of<ITextSnapshotLine>((name, _) => name == "get_Extent" ? new SnapshotSpan(Snapshot, number * LineLength, LineLength - 1) : null);
    }

    /// <summary>The shell of Visual Studio, which only knows its version.</summary>
    protected sealed class Shell(object? version) : IVsShell
    {
        public int GetProperty(int propid, out object pvar)
        {
            pvar = propid == (int)__VSSPROPID5.VSSPROPID_ReleaseVersion ? version! : null!;
            return 0;
        }

        public int GetPackageEnum(out IEnumPackages ppenum) => throw new NotSupportedException();

        public int SetProperty(int propid, object var) => throw new NotSupportedException();

        public int AdviseBroadcastMessages(IVsBroadcastMessageEvents pSink, out uint pdwCookie) => throw new NotSupportedException();

        public int UnadviseBroadcastMessages(uint dwCookie) => throw new NotSupportedException();

        public int AdviseShellPropertyChanges(IVsShellPropertyEvents pSink, out uint pdwCookie) => throw new NotSupportedException();

        public int UnadviseShellPropertyChanges(uint dwCookie) => throw new NotSupportedException();

        public int LoadPackage(ref Guid guidPackage, out IVsPackage ppPackage) => throw new NotSupportedException();

        public int LoadPackageString(ref Guid guidPackage, uint resid, out string pbstrOut) => throw new NotSupportedException();

        public int LoadUILibrary(ref Guid guidPackage, uint dwExFlags, out IntPtr phinstOut) => throw new NotSupportedException();

        public int IsPackageInstalled(ref Guid guidPackage, out int pfInstalled) => throw new NotSupportedException();

        public int IsPackageLoaded(ref Guid guidPackage, out IVsPackage ppPackage) => throw new NotSupportedException();
    }

    protected static class Native
    {
        /// <summary>Changes what the keyboard looks like to the current thread. No key is sent to another program.</summary>
        public static void HoldControl(bool isDown)
        {
            byte[] keys = new byte[256];
            Assert.IsTrue(GetKeyboardState(keys));
            keys[0x11] = keys[0xA2] = isDown ? (byte)0x80 : (byte)0;
            Assert.IsTrue(SetKeyboardState(keys));
        }

        [DllImport("user32.dll")]
        public static extern bool OpenClipboard(IntPtr owner);

        [DllImport("user32.dll")]
        public static extern bool CloseClipboard();

        [DllImport("user32.dll")]
        private static extern bool GetKeyboardState(byte[] keys);

        [DllImport("user32.dll")]
        private static extern bool SetKeyboardState(byte[] keys);
    }
}
