using System.Runtime.Serialization;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Evidence;

/// <summary>The fixed texts of the evidence window.</summary>
[DataContract]
internal sealed class EvidenceLabels
{
    [DataMember]
    public string Steps { get; } = Strings.LiveSteps;

    [DataMember]
    public string OpenFolder { get; } = Strings.EvidenceOpenFolder;

    [DataMember]
    public string GoToStep { get; } = Strings.EvidenceGoToStep;

    [DataMember]
    public string GoToDefinition { get; } = Strings.EvidenceGoToDefinition;

    [DataMember]
    public string RunAgain { get; } = Strings.EvidenceRunAgain;

    [DataMember]
    public string CopySummary { get; } = Strings.EvidenceCopySummary;

    [DataMember]
    public string ShowFolder { get; } = Strings.EvidenceShowFolder;

    [DataMember]
    public string OpenPlayer { get; } = Strings.EvidenceOpenPlayer;

    [DataMember]
    public string Enlarge { get; } = Strings.EvidenceEnlarge;

    [DataMember]
    public string Timeline { get; } = Strings.EvidenceTimelineLabel;

    [DataMember]
    public string ThisRun { get; } = Strings.EvidenceThisRun;

    [DataMember]
    public string PassedRun { get; } = Strings.EvidencePassedRun;

    [DataMember]
    public string Pictures { get; } = Strings.EvidencePictures;

    [DataMember]
    public string Mark { get; } = Strings.EvidenceMark;

    [DataMember]
    public string KeepVideos { get; } = Strings.EvidenceKeepVideos;

    [DataMember]
    public string Restart { get; } = Strings.ScreenRestart;

    [DataMember]
    public string Clean { get; } = Strings.EvidenceClean;

    [DataMember]
    public string ChooseAll { get; } = Strings.EvidenceChooseAll;

    [DataMember]
    public string Delete { get; } = Strings.EvidenceDelete;

    [DataMember]
    public string Close { get; } = Strings.CloseAction;
}
