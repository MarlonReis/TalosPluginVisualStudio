namespace TalosStep.Ide.Engine.Workspace;

/// <summary>Keeps the memory of the helper process bounded.</summary>
public sealed record WorkspaceLimits
{
    /// <summary>The project that was used least recently is dropped when another one is needed.</summary>
    public int Projects { get; init; } = 8;

    /// <summary>C# files of one project. The others are left out and the result is partial.</summary>
    public int SourceFiles { get; init; } = 10_000;

    /// <summary>Size of one file, in bytes on disk or in characters in the editor.</summary>
    public int FileSize { get; init; } = 4 * 1024 * 1024;
}
