namespace TalosStep.VisualStudio.Hosting;

/// <summary>Diagnostic messages in English. Never pass typed values, secrets or text read from the screen.</summary>
internal interface IExtensionLog
{
    void Write(string message);
}
