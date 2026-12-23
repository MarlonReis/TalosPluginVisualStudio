using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Inspection;

/// <summary>The methods of the inspector process.</summary>
internal sealed class InspectorApi(Handshake handshake, InspectorSession session, IVideoReader videos) : ApiTarget
{
    [JsonRpcMethod(ProtocolInfo.InitializeMethod)]
    public InitializeResult Initialize(InitializeRequest request) => Accept(handshake, request);

    [JsonRpcMethod(ProtocolInfo.ScreenWindowsMethod)]
    public Task<ScreenWindowList> ListWindowsAsync(EmptyRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => session.ListWindowsAsync(cancellationToken));

    [JsonRpcMethod(ProtocolInfo.ScreenChildrenMethod)]
    public Task<ScreenChildrenResult> ListChildrenAsync(ScreenChildrenRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => session.ListChildrenAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.InspectMethod)]
    public Task<InspectionResult> InspectAsync(ScreenControlRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => session.InspectAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.TestSelectorMethod)]
    public Task<SelectorResult> TestAsync(SelectorRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => session.TestAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.HighlightMethod)]
    public Task<bool> HighlightAsync(HighlightRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => session.HighlightAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.PictureMethod)]
    public Task<PictureResult> TakePictureAsync(PictureRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => session.TakePictureAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.FrameMethod)]
    public Task<FrameResult> ReadFrameAsync(FrameRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => videos.ReadAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.DifferenceMethod)]
    public Task<DifferenceResult> CompareAsync(DifferenceRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => videos.CompareAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.PickMethod)]
    public Task<PickResult> PickAsync(ScreenWindowRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => session.PickAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.StartRecordingMethod)]
    public Task<RecordingState> StartRecordingAsync(StartRecordingRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => session.StartRecordingAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.ReadRecordingMethod)]
    public Task<RecordingState> ReadRecordingAsync(EmptyRequest request) => RunAsync(() => Task.FromResult(session.ReadRecording()));

    [JsonRpcMethod(ProtocolInfo.StopRecordingMethod)]
    public Task<RecordingState> StopRecordingAsync(EmptyRequest request) => RunAsync(() => Task.FromResult(session.StopRecording()));

    [JsonRpcMethod(ProtocolInfo.AddCheckMethod)]
    public Task<RecordingState> AddCheckAsync(AddCheckRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => session.AddCheckAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.IncludeValueMethod)]
    public Task<RecordedStep> IncludeValueAsync(RecordedStepRequest request) => RunAsync(() => Task.FromResult(session.IncludeValue(request)));
}
