using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>Finds the files of a project without compiling it.</summary>
public interface IProjectLoader
{
    /// <param name="projectFile">Absolute path of an existing project.</param>
    /// <param name="isTrusted">False forbids MSBuild, because an evaluation can run logic of the project.</param>
    /// <param name="cancellationToken">Stops the search and the MSBuild process.</param>
    Task<ProjectSources> LoadAsync(string projectFile, bool isTrusted, CancellationToken cancellationToken);
}
