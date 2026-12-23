using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Cases;

/// <summary>Reads the cases of the solution and runs whole groups of them. Nothing is compiled to list them.</summary>
internal sealed class CaseSource(HostService host, IShell shell, RunCenter runs)
{
    public async Task<IReadOnlyList<ProjectCases>> LoadAsync(CancellationToken cancellationToken)
    {
        List<ProjectCases> result = [];
        foreach (string project in await shell.ListTestProjectsAsync(cancellationToken).ConfigureAwait(false))
        {
            CaseListResult list = await host.InvokeAsync<CaseListResult>(
                ProtocolInfo.ListCasesMethod, new ProjectRequest { ProjectFile = project }, cancellationToken).ConfigureAwait(false);
            if (list.Features.Count > 0)
            {
                result.Add(new ProjectCases(project, list));
            }
        }

        return result;
    }

    public async Task RunAllAsync(CancellationToken cancellationToken) =>
        await RunAsync(await LoadAsync(cancellationToken).ConfigureAwait(false), CaseQuery.Everything, Strings.CasesNone, cancellationToken).ConfigureAwait(false);

    public async Task RunFailedAsync(CancellationToken cancellationToken) =>
        await RunAsync(
            await LoadAsync(cancellationToken).ConfigureAwait(false),
            CaseQuery.Everything with { Result = ResultFilter.Failed },
            Strings.CasesNoneFailed,
            cancellationToken).ConfigureAwait(false);

    /// <summary>Runs what a filter accepts, with one build for each project.</summary>
    public async Task RunAsync(IReadOnlyList<ProjectCases> projects, CaseQuery query, string noneText, CancellationToken cancellationToken)
    {
        RunRequest[] requests =
        [
            .. CaseTree.Build(projects, query, new HashSet<string>()).Shown.GroupBy(item => item.ProjectFile)
                .Select(project => new RunRequest { ProjectFile = project.Key, CaseIds = [.. project.Select(item => item.Item.Case.Id)] }),
        ];
        if (requests.Length == 0)
        {
            await shell.TellAsync(noneText, cancellationToken).ConfigureAwait(false);
            return;
        }

        await runs.StartAsync(requests, cancellationToken).ConfigureAwait(false);
    }
}
