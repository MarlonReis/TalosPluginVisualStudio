using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE80;
using EnvDTE90;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.ServiceHub.Framework;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.RpcContracts;
using Microsoft.VisualStudio.RpcContracts.ToolWindows;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace TalosStep.VisualStudio.InProc.Tests;

/// <summary>The services that the other process of the extension calls.</summary>
[TestClass]
public sealed class BridgeTests : StudioTest
{
    private static readonly Process Own = Process.GetCurrentProcess();

    [TestMethod]
    public async Task TheVersionComesFromTheShell()
    {
        VisualStudioInfoService service = new();
        Assert.IsNull(await service.GetVersionAsync(Token));

        Services.AddService(typeof(SVsShell), new Shell("17.14.9"));
        Assert.AreEqual("17.14.9", await service.GetVersionAsync(Token));
    }

    [TestMethod]
    public async Task OnlyTheProcessOfTheRunIsDebugged()
    {
        RunBridge bridge = new();
        DateTime start = Own.StartTime.ToUniversalTime();
        Assert.IsFalse(await bridge.AttachAsync(Own.Id, start, Own.ProcessName, Token), "There is no debugger.");

        List<(int Id, string Engine)> attached = [];
        List<object> processes = [ProcessOf(1), ProcessOf(Own.Id)];
        AddDebugger(processes);
        Assert.IsTrue(await bridge.AttachAsync(Own.Id, start, Own.ProcessName.ToUpperInvariant(), Token));
        Assert.AreEqual((Own.Id, "{2E36F1D4-B23C-435D-AB41-18E608940038}"), attached.Single());

        // Windows gives the ID of a process that ended to another one.
        Assert.IsFalse(await bridge.AttachAsync(Own.Id, start.AddSeconds(1), Own.ProcessName, Token));
        Assert.IsFalse(await bridge.AttachAsync(Own.Id, start, "other", Token));
        Assert.IsFalse(await bridge.AttachAsync(-1, start, Own.ProcessName, Token));
        processes.RemoveAt(1);
        Assert.IsFalse(await bridge.AttachAsync(Own.Id, start, Own.ProcessName, Token));
        processes.Add(ProcessOf(Own.Id, new COMException("Another debugger has it.")));
        Assert.IsFalse(await bridge.AttachAsync(Own.Id, start, Own.ProcessName, Token));
        Assert.HasCount(1, attached);

        Process3 ProcessOf(int id, Exception? failure = null) => Stub.Of<Process3>((name, arguments) =>
        {
            if (name == "Attach2")
            {
                attached.Add(failure is null ? (id, (string)arguments[0]!) : throw failure);
            }

            return name == "get_ProcessID" ? id : null;
        });
    }

    [TestMethod]
    public async Task AVisualStudioWithoutADebuggerAttachesNothing()
    {
        Services.AddService(typeof(EnvDTE.DTE), Stub.Of<DTE2>((_, _) => null));
        Assert.IsFalse(await new RunBridge().AttachAsync(Own.Id, Own.StartTime.ToUniversalTime(), Own.ProcessName, Token));
    }

    [TestMethod]
    public async Task MarksAndClicksGoThroughTheBridge()
    {
        RunBridge bridge = new();
        RunMark mark = new() { Line = 3, State = RunMarkState.Passed, Text = "passed" };
        string? changed = null;
        void OnChanged(string path) => changed = path;
        MarginBoard.Changed += OnChanged;
        await bridge.SetMarksAsync(@"C:\a.feature", [mark], Token);
        MarginBoard.Changed -= OnChanged;

        Assert.AreEqual(@"C:\a.feature", changed);
        Assert.AreSame(mark, MarginBoard.Find(@"c:\A.feature").Single());
        Assert.IsEmpty(MarginBoard.Find(@"C:\b.feature"));

        Task<RunClick> click = bridge.WaitForClickAsync(Token);
        Assert.IsFalse(click.IsCompleted);
        MarginBoard.Click(@"C:\a.feature", 3);
        Assert.AreEqual((@"C:\a.feature", 3), ((await click).Path, (await click).Line));
    }

    [TestMethod]
    public async Task APictureOpensItsWindow()
    {
        Broker broker = new();
        PictureBridge bridge = new(CreateExtensibility(broker));
        await bridge.ShowAsync("title", "description", [1, 2], Token);

        Assert.AreEqual("title", PictureBoard.Current!.Value.Title);
        Assert.AreEqual(typeof(PictureWindow).FullName, broker.Shown.Single());
        PictureBoard.Set(null);
    }

    [TestMethod]
    public async Task ATextIsCopiedUnlessAnotherProgramUsesTheClipboard()
    {
        PictureBridge bridge = new(null!);
        Assert.IsTrue(await bridge.CopyTextAsync("summary", Token));
        await OnInterfaceAsync(() => Assert.AreEqual("summary", System.Windows.Clipboard.GetText()));

        using ManualResetEventSlim isOpen = new();
        using ManualResetEventSlim done = new();
        bool hasClipboard = false;
        Thread other = new(() =>
        {
            hasClipboard = Native.OpenClipboard(IntPtr.Zero);
            isOpen.Set();
            done.Wait();
            Native.CloseClipboard();
        });
        other.Start();
        try
        {
            isOpen.Wait(Token);
            Assert.IsTrue(hasClipboard);
            Assert.IsFalse(await bridge.CopyTextAsync("other", Token));
        }
        finally
        {
            done.Set();
            other.Join();
        }
    }

    [TestMethod]
    public void EveryServiceIsRegistered()
    {
        InProcEntrypoint entrypoint = new();
        Assert.IsTrue(entrypoint.ExtensionConfiguration.RequiresInProcessHosting);
        ServiceCollection collection = new();
        typeof(InProcEntrypoint).GetMethod("InitializeServices", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(entrypoint, [collection]);
        Assert.IsNotEmpty(collection);

        (BrokeredServiceConfiguration Service, ServiceRpcDescriptor Descriptor, string Name)[] services =
        [
            (VisualStudioInfoService.BrokeredServiceConfiguration, IVisualStudioInfoService.Configuration.ServiceDescriptor, "TalosStep.VisualStudioInfoService"),
            (RunBridge.BrokeredServiceConfiguration, IRunBridge.Configuration.ServiceDescriptor, "TalosStep.RunBridge"),
            (PictureBridge.BrokeredServiceConfiguration, IPictureBridge.Configuration.ServiceDescriptor, "TalosStep.PictureBridge"),
        ];
        foreach ((BrokeredServiceConfiguration service, ServiceRpcDescriptor descriptor, string name) in services)
        {
            Assert.AreEqual(name, descriptor.Moniker.Name);
            Assert.AreEqual(new Version(1, 0), descriptor.Moniker.Version);
            Assert.AreEqual(BrokeredServiceAudience.Local | BrokeredServiceAudience.Public, service.ServiceAudience);
        }
    }

    [TestMethod]
    public void TheSettingsHaveSafeDefaults()
    {
        Assert.IsNotNull(EditorSettingDefinitions.Category);
        Assert.AreEqual(string.Empty, EditorSettingDefinitions.TrustedFolders.DefaultValue);
        CollectionAssert.AreEqual(
            new[] { true, false, true, true, false },
            new[]
            {
                EditorSettingDefinitions.EditorEnabled, EditorSettingDefinitions.LensOnMethod, EditorSettingDefinitions.WarnBeforeRun,
                EditorSettingDefinitions.ExplainBreakpoints, EditorSettingDefinitions.KeepPassingVideo,
            }.Select(setting => setting.DefaultValue).ToArray());
    }

    private static void AddDebugger(IEnumerable processes)
    {
        EnvDTE.Processes all = Stub.Of<EnvDTE.Processes>((name, _) => name == "GetEnumerator" ? processes.GetEnumerator() : null);
        Debugger3 debugger = Stub.Of<Debugger3>((name, _) => name == "get_LocalProcesses" ? all : null);
        Services.AddService(typeof(EnvDTE.DTE), Stub.Of<DTE2>((name, _) => name == "get_Debugger" ? debugger : null));
    }

    internal static VisualStudioExtensibility CreateExtensibility(IServiceBroker broker) => new(
        broker, new ServiceCollection().AddSingleton(new TraceSource("test")).BuildServiceProvider(), Stub.Of<IStringResourceDictionary>((_, _) => null));

    /// <summary>Visual Studio, which only opens windows.</summary>
    internal sealed class Broker : IServiceBroker
    {
        public event EventHandler<BrokeredServicesChangedEventArgs>? AvailabilityChanged
        {
            add { }
            remove { }
        }

        public List<string> Shown { get; } = [];

        public ValueTask<IDuplexPipe?> GetPipeAsync(ServiceMoniker serviceMoniker, ServiceActivationOptions options = default, CancellationToken cancellationToken = default) => default;

        public ValueTask<T?> GetProxyAsync<T>(ServiceRpcDescriptor serviceDescriptor, ServiceActivationOptions options = default, CancellationToken cancellationToken = default)
            where T : class => new(Stub.Of<T>((name, arguments) =>
            {
                if (name == "ShowAsync")
                {
                    Shown.Add((string)arguments[0]!);
                }

                return name.StartsWith("get_", StringComparison.Ordinal) || name == "Dispose" ? null : Task.CompletedTask;
            }));
    }
}
