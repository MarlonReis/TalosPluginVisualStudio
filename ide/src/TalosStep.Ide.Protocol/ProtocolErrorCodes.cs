namespace TalosStep.Ide.Protocol;

/// <summary>JSON-RPC error codes returned by the helper process.</summary>
public static class ProtocolErrorCodes
{
    public const int IncompatibleVersion = -32050;
    public const int InvalidSolutionFolder = -32051;
    public const int NotInitialized = -32052;
    public const int InvalidProject = -32053;
    public const int InvalidDocument = -32054;

    /// <summary>A case ID does not exist in the project.</summary>
    public const int InvalidCase = -32055;

    /// <summary>The window does not exist any more.</summary>
    public const int WindowGone = -32056;

    /// <summary>The application does not answer. The inspector process ends after this answer.</summary>
    public const int ScreenStalled = -32057;

    /// <summary>There is no recording, or it has no such step.</summary>
    public const int NoRecording = -32058;

    /// <summary>The value belongs to a password field.</summary>
    public const int SecretValue = -32059;
}
