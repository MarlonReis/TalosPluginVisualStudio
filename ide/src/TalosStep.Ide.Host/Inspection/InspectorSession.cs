using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Inspection;

/// <summary>Answers questions about the screen, with a time limit for every one of them.</summary>
internal sealed class InspectorSession(IScreen screen, IScreenWorker worker, TimeSpan limit) : IDisposable
{
    private readonly TaskCompletionSource stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock gate = new();
    private (string Window, IReadOnlyList<string> Masks, ScreenRecorder Recorder, IDisposable Watch)? recording;

    /// <summary>Ends when an application did not answer. Its thread is lost, so only a new process can continue.</summary>
    public Task Stalled => stalled.Task;

    public Task<ScreenWindowList> ListWindowsAsync(CancellationToken cancellationToken) =>
        InvokeAsync(() => new ScreenWindowList(screen.ListWindows()), cancellationToken);

    public Task<ScreenChildrenResult> ListChildrenAsync(ScreenChildrenRequest request, CancellationToken cancellationToken) =>
        InvokeAsync(() => screen.ListChildren(request.Window, request.Parent), cancellationToken);

    public Task<InspectionResult> InspectAsync(ScreenControlRequest request, CancellationToken cancellationToken) => InvokeAsync(
        () => screen.Read(request.Window, request.Control) is { } detail
            ? new InspectionResult(
                detail,
                Advise(request.Window, detail, request.Masks),
                [.. CommandCatalog.For(detail).Select(command => command.ToString())])
            : new InspectionResult(null, [], []),
        cancellationToken);

    public async Task<SelectorResult> TestAsync(SelectorRequest request, CancellationToken cancellationToken)
    {
        if (request.Scopes.Select(scope => scope.Selector).Append(request.Selector).Any(text => string.IsNullOrWhiteSpace(text) || text == "#"))
        {
            return new SelectorResult(SelectorStatus.Invalid, []);
        }

        SelectorResult result = await InvokeAsync(() => screen.Find(request.Window, request.Selector, request.Scopes), cancellationToken).ConfigureAwait(false);
        return result with { Warnings = SelectorAdvisor.WarningsOf(request.Selector, request.Masks) };
    }

    public Task<bool> HighlightAsync(HighlightRequest request, CancellationToken cancellationToken) => InvokeAsync(
        () =>
        {
            screen.Highlight(request.Window, request.Controls);
            return true;
        },
        cancellationToken);

    public Task<PictureResult> TakePictureAsync(PictureRequest request, CancellationToken cancellationToken) =>
        InvokeAsync(() => new PictureResult(screen.TakePicture(request)), cancellationToken);

    /// <summary>The user decides how long it takes, so it has no time limit.</summary>
    public async Task<PickResult> PickAsync(ScreenWindowRequest request, CancellationToken cancellationToken) =>
        new(await screen.PickAsync(request.Window, cancellationToken).ConfigureAwait(false));

    /// <summary>Starts again when a recording is already open. Its steps are lost, so the user interface asks first.</summary>
    public Task<RecordingState> StartRecordingAsync(StartRecordingRequest request, CancellationToken cancellationToken)
    {
        StopWatching();
        return InvokeAsync(
            () =>
            {
                ScreenRecorder recorder = new(request.Masks);
                IDisposable watch = screen.Record(request.Window, recorder);
                lock (gate)
                {
                    recording = (request.Window, request.Masks, recorder, watch);
                }

                return recorder.Read();
            },
            cancellationToken);
    }

    public RecordingState ReadRecording() => Current().Recorder.Read();

    public RecordingState StopRecording()
    {
        ScreenRecorder recorder = Current().Recorder;
        StopWatching();
        return recorder.Read();
    }

    public RecordedStep IncludeValue(RecordedStepRequest request) => Current().Recorder.Include(request.Number);

    /// <summary>Adds a check. A refused check returns with its reason as the last doubt.</summary>
    public Task<RecordingState> AddCheckAsync(AddCheckRequest request, CancellationToken cancellationToken)
    {
        (string window, IReadOnlyList<string> masks, ScreenRecorder recorder, _) = Current();
        if (!CommandCatalog.IsCheck(request.Check))
        {
            throw new EngineException(ProtocolErrorCodes.NoRecording, "Only a check can be added.");
        }

        return InvokeAsync(
            () =>
            {
                ControlDetail? detail = screen.Read(window, request.Control);

                // A check has no scope, so a selector without one is better here even when it is not the first.
                SelectorSuggestion? suggestion = detail is null ? null
                    : Advise(window, detail, masks).OrderBy(item => item.Scopes.Count).FirstOrDefault();
                string? value = request.Check == TestCommand.ShouldHaveValue && detail is { Control.IsPassword: false }
                    ? screen.ReadValue(window, request.Control)
                    : null;
                DoubtReason? reason = recorder.AddCheck(new ScreenAction(request.Check, detail, suggestion) { Argument = value });
                RecordingState state = recorder.Read();
                return reason is { } refused
                    ? state with { Doubts = [.. state.Doubts, new RecordingDoubt(request.Check, detail?.Control.Name ?? string.Empty, refused)] }
                    : state;
            },
            cancellationToken);
    }

    public void Dispose() => StopWatching();

    private ImmutableArray<SelectorSuggestion> Advise(string window, ControlDetail detail, IReadOnlyCollection<string> masks) =>
        SelectorAdvisor.Advise(detail, masks, (selector, scopes) => screen.Find(window, selector, scopes));

    private (string Window, IReadOnlyList<string> Masks, ScreenRecorder Recorder, IDisposable Watch) Current()
    {
        lock (gate)
        {
            return recording ?? throw new EngineException(ProtocolErrorCodes.NoRecording, "There is no recording.");
        }
    }

    private void StopWatching()
    {
        lock (gate)
        {
            recording?.Recorder.Stop();
            recording?.Watch.Dispose();
        }
    }

    /// <summary>A provider that hangs keeps the thread, so the limit counts from the request, with the wait for the thread.</summary>
    private async Task<T> InvokeAsync<T>(Func<T> action, CancellationToken cancellationToken)
    {
        try
        {
            return await worker.InvokeAsync(action, cancellationToken).WaitAsync(limit, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            stalled.TrySetResult();
            throw new EngineException(ProtocolErrorCodes.ScreenStalled, "The application does not answer.");
        }
    }
}
