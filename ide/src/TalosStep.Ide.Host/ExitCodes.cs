namespace TalosStep.Ide.Host;

internal static class ExitCodes
{
    public const int Success = 0;

    /// <summary>The protocol asks for this code when "exit" arrives without "shutdown".</summary>
    public const int ExitWithoutShutdown = 1;

    public const int InvalidArguments = 2;
    public const int NoClient = 3;

    /// <summary>The application under inspection did not answer in time.</summary>
    public const int Stalled = 4;
}
