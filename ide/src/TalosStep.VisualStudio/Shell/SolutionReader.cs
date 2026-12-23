using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.ProjectSystem.Query;
using TalosStep.VisualStudio.Activation;

namespace TalosStep.VisualStudio.Shell;

/// <summary>Reads the open solution through the project query API.</summary>
internal sealed class SolutionReader(VisualStudioExtensibility extensibility, SolutionCloseWatcher watcher)
    : ISolutionReader, IDisposable
{
    private readonly Lazy<ProjectQueryableSpace> events = new(() =>
    {
        ProjectQueryableSpace space = new(extensibility.ServiceBroker, joinableTaskContext: null);
        space.QueryableSpaceChanged += change => watcher.OnSolutionChangedAsync(change.SolutionPath);
        return space;
    });

    public async Task<SolutionInfo> ReadAsync(CancellationToken cancellationToken)
    {
        WorkspacesExtensibility workspaces = extensibility.Workspaces();
        IQueryResults<ISolutionSnapshot> solutions = await workspaces
            .QuerySolutionAsync(solution => solution.With(item => item.Path), cancellationToken).ConfigureAwait(false);
        string? path = solutions.FirstOrDefault()?.Path;
        watcher.Track(string.IsNullOrEmpty(path) ? null : path);
        _ = events.Value;
        if (string.IsNullOrEmpty(path))
        {
            return SolutionInfo.None;
        }

        IQueryResults<IProjectSnapshot> projects = await workspaces.QueryProjectsAsync(
            query => query
                .With(project => project.Name)
                .With(project => project.ProjectReferences.With(reference => reference.ReferencedProjectPath))
                .With(project => project.ActiveConfigurations
                    .With(configuration => configuration.PackageReferences.With(package => package.Name))),
            cancellationToken).ConfigureAwait(false);

        List<string> references = [];
        foreach (IProjectSnapshot project in projects)
        {
            references.AddRange(project.ProjectReferences.Select(reference => reference.ReferencedProjectPath).OfType<string>());
            references.AddRange(project.ActiveConfigurations.SelectMany(configuration => configuration.PackageReferences).Select(package => package.Name));
        }

        return new SolutionInfo(path, references);
    }

    public void Dispose()
    {
        if (events.IsValueCreated)
        {
            events.Value.Dispose();
        }
    }
}
