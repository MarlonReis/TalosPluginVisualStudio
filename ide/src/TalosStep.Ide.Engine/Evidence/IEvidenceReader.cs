using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Evidence;

/// <summary>Reads one attempt. It never changes the folder, and it leaves no file open.</summary>
public interface IEvidenceReader
{
    /// <summary>Reads the manifest and only the files that it lists.</summary>
    /// <param name="folder">The absolute path of the attempt.</param>
    /// <param name="caseId">The case that must own it, or null for any case.</param>
    EvidenceResult Read(string folder, string? caseId);
}
