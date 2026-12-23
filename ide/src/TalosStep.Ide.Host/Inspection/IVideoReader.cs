using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Inspection;

/// <summary>Takes pictures out of a recording and compares them. It never changes the file, and it leaves it closed.</summary>
internal interface IVideoReader
{
    /// <summary>The picture is the one that the recording shows at the position. A position after the end means the last picture.</summary>
    Task<FrameResult> ReadAsync(FrameRequest request, CancellationToken cancellationToken);

    /// <summary>Marks what changed between two pictures. It never makes one of them larger to fit the other.</summary>
    Task<DifferenceResult> CompareAsync(DifferenceRequest request, CancellationToken cancellationToken);
}
