using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Running;

/// <summary>The runs and the results of the open solution. They live in the <c>.vs/TalosStep</c> folder.</summary>
/// <param name="runner">Runs the cases.</param>
/// <param name="matcher">Finds the definition of each step.</param>
/// <param name="readProject">Returns the current state of a project.</param>
/// <param name="findProject">Returns the project of a file, or null.</param>
internal sealed class RunService(
    ICaseRunner runner, IStepMatcher matcher, Func<string, CancellationToken, Task<ProjectSnapshot>> readProject, Func<string, string?> findProject) : ICaseResults, IAsyncDisposable
{
    private RunHistory? history;
    private RunQueue? queue;

    /// <summary>A client can ask with a number of an older process. The time makes the numbers of this one greater.</summary>
    public RunBoard Board { get; } = new(start: DateTime.UtcNow.Ticks);

    /// <summary>Exists after <see cref="Open(string)"/>, which the first request of a session calls.</summary>
    public RunQueue Queue => queue!;

    /// <summary>The results of this solution. It exists after <see cref="Open(string)"/>.</summary>
    public RunHistory History => history!;

    /// <summary>Uses the history of a solution. A second call for the same session changes nothing.</summary>
    public void Open(string solutionFolder)
    {
        string folder = Path.Combine(solutionFolder, ".vs", "TalosStep");
        history ??= new RunHistory(folder);
        queue ??= new RunQueue(runner, history, Board, folder, matcher, readProject, findProject);
    }

    /// <inheritdoc/>
    public Func<FeatureDocument, string, CaseResult?> Open(ProjectSnapshot project) => history!.Open(project);

    public ValueTask DisposeAsync() => queue?.DisposeAsync() ?? ValueTask.CompletedTask;
}
