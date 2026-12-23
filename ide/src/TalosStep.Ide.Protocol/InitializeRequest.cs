namespace TalosStep.Ide.Protocol;

/// <summary>First message sent by the extension.</summary>
public sealed class InitializeRequest
{
    public required string ProtocolVersion { get; init; }

    /// <summary>Absolute path of the folder that contains the solution.</summary>
    public required string SolutionFolder { get; init; }

    /// <summary>
    /// The folders that the user trusts, with a semicolon between them. Evaluating a project with MSBuild can run logic of that project, so
    /// for any other project the helper process only reads the files of its folder.
    /// </summary>
    public string TrustedFolders { get; init; } = string.Empty;
}
