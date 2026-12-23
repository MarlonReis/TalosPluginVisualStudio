using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Navigation;

/// <summary>Where the user last worked in the text editor. A tool window has the focus when its buttons need this place.</summary>
internal sealed class LastCaret
{
    private volatile SourcePosition? place;

    /// <summary>The path, and the line and column from 1, or null when no file was open yet.</summary>
    public SourcePosition? Place => place;

    public void Set(SourcePosition value) => place = value;
}
