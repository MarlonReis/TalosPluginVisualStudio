using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>Reads properties and items of a project.</summary>
internal interface IMsBuildEvaluator
{
    /// <summary>Returns the JSON of <c>dotnet msbuild -getItem</c>, or null when the project could not be evaluated.</summary>
    /// <param name="projectFile">Absolute path of the project.</param>
    /// <param name="framework">The target framework, or null for the project as it is.</param>
    /// <param name="cancellationToken">Ends the process.</param>
    Task<JsonElement?> EvaluateAsync(string projectFile, string? framework, CancellationToken cancellationToken);
}
