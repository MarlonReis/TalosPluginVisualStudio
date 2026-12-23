using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.ServiceHub.Framework;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.RpcContracts;
using Microsoft.VisualStudio.RpcContracts.Documents;
using Microsoft.VisualStudio.RpcContracts.Editor;
using Microsoft.VisualStudio.RpcContracts.Notifications;
using Microsoft.VisualStudio.RpcContracts.UnifiedSettings;
using Microsoft.VisualStudio.Threading;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.InProc;
using TalosStep.VisualStudio.Shell;
using ReadResult = Microsoft.VisualStudio.RpcContracts.UnifiedSettings.ReadResult;

namespace TalosStep.VisualStudio.Tests;

/// <summary>
/// Visual Studio as the extension sees it from its own process: brokered services that record the calls and answer what a test prepared.
/// The extension classes and the services of the entry point are the real ones.
/// </summary>
internal sealed class FakeStudio : IServiceBroker, System.IAsyncDisposable
{
    private readonly ConcurrentDictionary<Type, object> proxies = new();
    private readonly ServiceProvider services;

    /// <param name="change">Replaces services.</param>
    /// <param name="isReal">True keeps the connections of the extension instead of <see cref="Host"/>.</param>
    public FakeStudio(Action<IServiceCollection>? change = null, bool isReal = false)
    {
        Answers["IUserPromptService.ShowUserPromptWithConfigurationAsync"] = _ => Choices.TryDequeue(out string? choice)
            ? new UserPromptResult(new UserPromptOption(choice))
            : UserPromptResult.UserDismissed;
        Answers["IUnifiedSettingsService.GetValuesAsync"] = arguments => ReadSettings(arguments[0]);
        Answers["IUnifiedSettingsService.RequestCommitAsync"] = _ => CommitResult.Success([]);
        Answers["IUnifiedSettingsService.SubscribeAsync"] = arguments =>
        {
            Observer = (IObserver<SettingsUpdate>)arguments[0]!;
            return Fake<IDisposable>();
        };
        Answers["IQueryExecutionService.ExecuteQueryAsync"] = arguments => ((string)arguments[0]!).Contains("Solutions", StringComparison.Ordinal) ? Solution : Projects;
        Answers["IDocumentService.OpenDocumentAsync"] = arguments =>
            new DocumentSnapshot(new Uri(((Uri)arguments[0]!).AbsoluteUri + "?vs-version=1"), isDirty: false, isReadOnly: false, isInitialized: true);
        Answers["IEditorHostService.CreateTextDocumentAsync"] = arguments => Documents[((TextDocumentContract)arguments[0]!).Uri!.LocalPath];
        Answers["IRunBridge.WaitForClickAsync"] = _ => new TaskCompletionSource<RunClick>().Task;
        Answers["ITextEditorSynchronizationServiceContract.ApplyEditAsync"] = _ => EditAnswer();
        Answers["IEditorHostService.CreateActiveTextViewAsync"] = _ => View;
        ServiceCollection collection = new();
        MethodInfo initialize = typeof(ExtensionEntrypoint).GetMethod("InitializeServices", BindingFlags.Instance | BindingFlags.NonPublic)!;
        initialize.Invoke(new ExtensionEntrypoint(), [collection]);
        collection.AddSingleton(new TraceSource("test"));
        collection.AddSingleton<IServiceBroker>(this);
        collection.AddSingleton(new JoinableTaskContext());
        collection.AddSingleton(Fake<IEditorHostService>());
        collection.AddSingleton<TimeProvider>(Clock);
        if (!isReal)
        {
            collection.AddSingleton<IHostConnection>(Host);
            collection.AddSingleton(new InspectorHost(Host));
        }

        collection.AddSingleton(_ => Extensibility!);
        if (!isReal || change is not null)
        {
            collection.AddSingleton<IDotnetCommand>(new FakeDotnet("dotnet", "10.0.100"));
        }

        change?.Invoke(collection);
        services = collection.BuildServiceProvider();
        Extensibility = new VisualStudioExtensibility(this, services, Fake<IStringResourceDictionary>());
    }

    public event EventHandler<BrokeredServicesChangedEventArgs>? AvailabilityChanged
    {
        add { }
        remove { }
    }

    public VisualStudioExtensibility Extensibility { get; }

    public ScriptedHost Host { get; } = new();

    public FakeClock Clock { get; } = new();

    /// <summary>Receives the changes of the settings, after the extension subscribed.</summary>
    public IObserver<SettingsUpdate>? Observer { get; private set; }

    /// <summary>The calls that reached Visual Studio, as "Interface.Method".</summary>
    public ConcurrentQueue<(string Name, object?[] Arguments)> Calls { get; } = new();

    /// <summary>The answer to each "Interface.Method". Without one, the answer is the default value.</summary>
    public ConcurrentDictionary<string, Func<object?[], object?>> Answers { get; } = new();

    /// <summary>Services that this Visual Studio does not have.</summary>
    public HashSet<Type> Missing { get; } = [];

    /// <summary>Texts that the user chooses in the next prompts. Without one, the user closes the prompt.</summary>
    public ConcurrentQueue<string> Choices { get; } = new();

    /// <summary>The settings that the user changed. The value is JSON.</summary>
    public ConcurrentDictionary<string, (SettingValueType Type, string Json)> Settings { get; } = new();

    /// <summary>The answer to a query about the solution and to one about its projects.</summary>
    public string Solution { get; set; } = """{"Items":[]}""";

    public string Projects { get; set; } = """{"Items":[]}""";

    /// <summary>The files of the editor by path.</summary>
    public ConcurrentDictionary<string, ITextDocumentSnapshot> Documents { get; } = new();

    /// <summary>What Visual Studio answers to a change of the text.</summary>
    public bool CanEdit { get; set; } = true;

    /// <summary>The view with the caret, or null.</summary>
    public ITextViewSnapshot? View { get; set; }

    /// <summary>The messages of the prompts.</summary>
    public string[] Prompts => [.. Calls.Where(call => call.Name == "IUserPromptService.ShowUserPromptWithConfigurationAsync").Select(call => (string)call.Arguments[0]!)];

    /// <summary>The windows that opened, by the name of the class.</summary>
    public string[] Windows => [.. Calls.Where(call => call.Name == "IToolWindowManager.ShowAsync").Select(call => ((string)call.Arguments[0]!).Split('.')[^1])];

    /// <summary>True when every window that opened also took the keyboard.</summary>
    public bool HasFocus => Calls.Where(call => call.Name == "IToolWindowManager.ShowAsync").All(call => (bool)call.Arguments[1]!);

    /// <summary>A path that is absolute on this system.</summary>
    public static string PathOf(string name) => System.IO.Path.Combine(OperatingSystem.IsWindows() ? @"C:\p" : "/p", name);

    /// <summary>Makes the solution use TalosStep.</summary>
    public void UseTalosStep()
    {
        Solution = JsonSerializer.Serialize(new { Items = new[] { new { Path = PathOf("App.sln") } } });
        Projects = JsonSerializer.Serialize(new
        {
            Items = new[]
            {
                new
                {
                    Name = "App.Tests",
                    Path = PathOf("App.Tests.csproj"),
                    ProjectReferences = new[] { new { ReferencedProjectPath = PathOf("App.csproj") } },
                    ActiveConfigurations = new[] { new { PackageReferences = new[] { new { Name = "TalosStep" } } } },
                },
            },
        });
    }

    /// <summary>Opens a file with the caret at an offset.</summary>
    public ITextViewSnapshot Open(string path, string text, int caret = 0)
    {
        ITextDocumentSnapshot document = FakeDocument.Create(path, text);
        ((FakeDocument)(object)document).Editor = Fake<ITextDocumentEditor>();
        Documents[path] = document;
        return View = FakeView.Create(document, caret);
    }

    public IClientContext Context(params (string Key, string Value)[] values) =>
        new ClientContext(values.ToDictionary(item => item.Key, item => item.Value), Extensibility);

    public IReadOnlyCollection<ReadResult> ReadSettings(object? names) =>
    [
        .. ((IEnumerable<string>)names!).Select(name => Settings.TryGetValue(name, out (SettingValueType Type, string Json) found)
            ? ReadResult.Success(name, new SettingValue(found.Type, found.Json), default)
            : ReadResult.NotPersisted(name)),
    ];

    public T Get<T>()
        where T : notnull => services.GetRequiredService<T>();

    /// <summary>Creates a command, a window or another part, as Visual Studio does.</summary>
    public T Create<T>(params object[] arguments)
        where T : notnull => (T)Create(typeof(T), arguments);

    /// <inheritdoc cref="Create{T}"/>
    public object Create(Type type, params object[] arguments) => Within(() => ActivatorUtilities.CreateInstance(services, type, arguments));

    public IServiceProvider Services => services;

    /// <summary>Runs code that belongs to the extension.</summary>
    public T Within<T>(Func<T> action)
    {
        // The parts read the services of the extension from this context, which Visual Studio sets before it creates them.
        Type context = typeof(Microsoft.VisualStudio.Extensibility.ExtensionCore).Assembly.GetType("Microsoft.Internal.VisualStudio.Extensibility.Framework.ExtensionContext")
            ?? Assembly.Load("Microsoft.VisualStudio.Extensibility.Framework").GetType("Microsoft.Internal.VisualStudio.Extensibility.Framework.ExtensionContext", throwOnError: true)!;
        object scope = context.GetMethod("CreateAndSetInitialContext", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
        Set("ServiceProvider", services);
        Set("ServiceBroker", this);
        Set("TraceSource", Get<TraceSource>());
        return action();

        void Set(string name, object value) => scope.GetType().GetProperty(name)!.GetSetMethod(nonPublic: true)!.Invoke(scope, [value]);
    }

    public int Count(string name) => Calls.Count(call => call.Name == name);

    public ValueTask<IDuplexPipe?> GetPipeAsync(
        ServiceMoniker serviceMoniker, ServiceActivationOptions options = default, CancellationToken cancellationToken = default) => default;

    public ValueTask<T?> GetProxyAsync<T>(
        ServiceRpcDescriptor serviceDescriptor, ServiceActivationOptions options = default, CancellationToken cancellationToken = default)
        where T : class => new(Missing.Contains(typeof(T)) ? null : Fake<T>());

    public T Fake<T>()
        where T : class => (T)proxies.GetOrAdd(typeof(T), _ =>
        {
            T proxy = DispatchProxy.Create<T, FakeProxy>();
            ((FakeProxy)(object)proxy).Studio = this;
            return proxy;
        });

    /// <summary>For an interface that is internal in its library.</summary>
    public object Fake(Type contract) => typeof(FakeStudio).GetMethod(nameof(Fake), 1, [])!.MakeGenericMethod(contract).Invoke(this, null)!;

    /// <summary>The type of the answer is internal.</summary>
    private object EditAnswer()
    {
        Type type = typeof(TextDocumentContract).Assembly.GetType("Microsoft.VisualStudio.RpcContracts.Editor.EditResponseContract", throwOnError: true)!;
        object answer = Activator.CreateInstance(type)!;
        type.GetProperty("Succeeded")!.SetValue(answer, CanEdit);
        foreach (string name in (string[])["DocumentEditResults", "TextViewEditResults"])
        {
            PropertyInfo results = type.GetProperty(name)!;
            results.SetValue(answer, Activator.CreateInstance(results.PropertyType));
        }

        return answer;
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();
}

/// <summary>Sends every call of an interface to <see cref="FakeStudio"/>.</summary>
public class FakeProxy : DispatchProxy
{
    internal FakeStudio Studio { get; set; } = null!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        string name = $"{targetMethod!.DeclaringType!.Name}.{targetMethod.Name}";
        Studio.Calls.Enqueue((name, args!));
        object? answer = Studio.Answers.TryGetValue(name, out Func<object?[], object?>? find) ? find(args!) : null;
        Type type = targetMethod.ReturnType;
        if (answer is not null && type.IsInstanceOfType(answer))
        {
            return answer;
        }

        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) || type.GetGenericTypeDefinition() == typeof(ValueTask<>)))
        {
            return typeof(FakeProxy).GetMethod(type.BaseType == typeof(Task) ? nameof(TaskOf) : nameof(ValueTaskOf), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(type.GetGenericArguments()).Invoke(null, [answer]);
        }

        return type == typeof(Task) ? Task.CompletedTask : type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
    }

    private static Task<T> TaskOf<T>(object? answer) => Task.FromResult(answer is null ? default! : (T)answer);

    private static ValueTask<T> ValueTaskOf<T>(object? answer) => new(answer is null ? default! : (T)answer);
}
