using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Tests;

internal sealed class FakeLog : IExtensionLog
{
    public ConcurrentQueue<string> Messages { get; } = new();

    public void Write(string message) => Messages.Enqueue(message);
}

internal sealed class FakeClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Now.UtcTicks;
}

internal sealed class FakeSession : IHostSession
{
    public bool IsAlive { get; set; } = true;

    public bool Disposed { get; private set; }

    public string ProtocolVersion { get; init; } = ProtocolInfo.Version;

    public Exception? Failure { get; init; }

    /// <summary>The folders that the extension sent.</summary>
    public string TrustedFolders { get; private set; } = string.Empty;

    public Task<InitializeResult> InitializeAsync(InitializeRequest request, CancellationToken cancellationToken)
    {
        TrustedFolders = request.TrustedFolders;
        return Failure is null
            ? Task.FromResult(new InitializeResult
            {
                ProtocolVersion = ProtocolVersion,
                HostVersion = "1.0.0",
                RuntimeVersion = "10.0.1",
            })
            : Task.FromException<InitializeResult>(Failure);
    }

    public List<(string Method, object Request)> Requests { get; } = [];

    /// <summary>Answers a request, or throws.</summary>
    public Func<string, object> Answer { get; init; } = _ => true;

    public Task<T> InvokeAsync<T>(string method, object request, CancellationToken cancellationToken)
    {
        Requests.Add((method, request));
        try
        {
            return Task.FromResult((T)Answer(method));
        }
        catch (HostStartException exception)
        {
            IsAlive = false;
            return Task.FromException<T>(exception);
        }
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        IsAlive = false;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeLauncher(Func<int, CancellationToken, Task<IHostSession>> launch) : IHostLauncher
{
    public int Launches { get; private set; }

    public Task<IHostSession> LaunchAsync(CancellationToken cancellationToken) => launch(++Launches, cancellationToken);
}

internal sealed class FakeHost(Func<Task<InitializeResult>> connect) : IHostConnection
{
    public int Connections { get; private set; }

    public int Restarts { get; private set; }

    public int Stops { get; private set; }

    public Task<InitializeResult> ConnectAsync(string solutionFolder, CancellationToken cancellationToken)
    {
        Connections++;
        return connect();
    }

    public Task<InitializeResult> RestartAsync(string solutionFolder, CancellationToken cancellationToken)
    {
        Restarts++;
        return connect();
    }

    public Task<T> InvokeAsync<T>(string solutionFolder, string method, object request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task StopAsync()
    {
        Stops++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeDotnet(string? path, string? output) : IDotnetCommand
{
    public string? Path { get; } = path;

    public Task<string?> ReadAsync(IReadOnlyList<string> arguments, string? folder, CancellationToken cancellationToken) =>
        Task.FromResult(output);
}

internal sealed class FakeSolutions(SolutionInfo solution) : ISolutionReader
{
    public int Reads { get; private set; }

    public Task<SolutionInfo> ReadAsync(CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(solution);
    }
}

/// <summary>Gives the queued answers in order.</summary>
internal sealed class AnsweringHost : IHostConnection
{
    public Queue<object> Answers { get; } = new();

    public List<object> Requests { get; } = [];

    public Task<InitializeResult> ConnectAsync(string solutionFolder, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<InitializeResult> RestartAsync(string solutionFolder, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<T> InvokeAsync<T>(string solutionFolder, string method, object request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult((T)Answers.Dequeue());
    }

    public Task StopAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Answers each method with a function.</summary>
internal sealed class ScriptedHost : IHostConnection
{
    public Func<string, object, CancellationToken, Task<object>> Answer { get; set; } = (_, _, _) => Task.FromResult<object>(true);

    public ConcurrentQueue<(string Method, object Request)> Requests { get; } = new();

    /// <summary>Answers a connection. The argument is true for a restart.</summary>
    public Func<bool, InitializeResult> Connect { get; set; } = _ => throw new NotSupportedException();

    public async Task<InitializeResult> ConnectAsync(string solutionFolder, CancellationToken cancellationToken)
    {
        await Task.Yield();
        return Connect(false);
    }

    public async Task<InitializeResult> RestartAsync(string solutionFolder, CancellationToken cancellationToken)
    {
        await Task.Yield();
        return Connect(true);
    }

    public async Task<T> InvokeAsync<T>(string solutionFolder, string method, object request, CancellationToken cancellationToken)
    {
        Requests.Enqueue((method, request));
        return (T)await Answer(method, request, cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Visual Studio with prepared answers.</summary>
internal sealed class FakeShell : IShell
{
    public List<string> Told { get; } = [];

    public List<string> Opened { get; } = [];

    public List<string> Added { get; } = [];

    public List<Exception> Reported { get; } = [];

    public bool Answer { get; set; }

    public string? Program { get; set; }

    public string? Folder { get; set; }

    public ProjectAddition Addition { get; set; }

    public Task TellAsync(string message, CancellationToken cancellationToken)
    {
        Told.Add(message);
        return Task.CompletedTask;
    }

    public Task<bool> AskAsync(string message, string yes, string no, CancellationToken cancellationToken) => Task.FromResult(Answer);

    /// <summary>The index of the answer to each question with choices. Another number closes the question.</summary>
    public int Choice { get; set; }

    public List<string> Asked { get; } = [];

    public IReadOnlyList<string> Projects { get; set; } = [];

    public Task<string?> ChooseAsync(string message, IReadOnlyList<string> choices, CancellationToken cancellationToken)
    {
        Asked.Add(message);
        return Task.FromResult(choices.ElementAtOrDefault(Choice));
    }

    public Task<IReadOnlyList<string>> ListTestProjectsAsync(CancellationToken cancellationToken) => Task.FromResult(Projects);

    public Task<string?> PickProgramAsync(CancellationToken cancellationToken) => Task.FromResult(Program);

    public Task<string?> PickFolderAsync(CancellationToken cancellationToken) => Task.FromResult(Folder);

    public Task OpenAsync(string path, int line, int column, CancellationToken cancellationToken)
    {
        Opened.Add($"{path}:{line}:{column}");
        return Task.CompletedTask;
    }

    public Task<ProjectAddition> AddProjectAsync(string projectFile, CancellationToken cancellationToken)
    {
        Added.Add(projectFile);
        return Task.FromResult(Addition);
    }

    public List<FileEditInfo> Applied { get; } = [];

    public bool CanApply { get; set; } = true;

    public Task<bool> ApplyAsync(IReadOnlyList<FileEditInfo> files, CancellationToken cancellationToken)
    {
        Applied.AddRange(files);
        return Task.FromResult(CanApply);
    }

    public List<(string Title, string Description, byte[] Png)> Pictures { get; } = [];

    public Task ShowPictureAsync(string title, string description, byte[] png, CancellationToken cancellationToken)
    {
        Pictures.Add((title, description, png));
        return Task.CompletedTask;
    }

    public int EvidenceWindows { get; private set; }

    public Task ShowEvidenceAsync(CancellationToken cancellationToken)
    {
        EvidenceWindows++;
        return Task.CompletedTask;
    }

    public Task OpenExternalAsync(string path, CancellationToken cancellationToken)
    {
        Opened.Add(path);
        return Task.CompletedTask;
    }

    public List<string> Copied { get; } = [];

    public Task CopyAsync(string text, CancellationToken cancellationToken)
    {
        Copied.Add(text);
        return Task.CompletedTask;
    }

    public Task ReportAsync(Exception exception, CancellationToken cancellationToken)
    {
        Reported.Add(exception);
        return Task.CompletedTask;
    }
}
