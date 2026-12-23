using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>Finds the <c>dotnet</c> command that runs this process.</summary>
public static class DotnetProgram
{
    /// <summary>The runtime folder is <c>shared/Microsoft.NETCore.App/version</c>, three levels below the command.</summary>
    public static string Current { get; } = Directory
        .EnumerateFiles(Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), "dotnet*")
        .First(path => Path.GetFileNameWithoutExtension(path) == "dotnet");
}
