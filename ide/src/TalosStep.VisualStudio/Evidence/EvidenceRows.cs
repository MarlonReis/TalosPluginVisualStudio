using System;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using Microsoft.VisualStudio.Extensibility.UI;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Live;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Evidence;

/// <summary>One line of the list: a step of this run, or one that only the passed run has.</summary>
[DataContract]
internal sealed class EvidenceRow
{
    /// <param name="step">The step to show.</param>
    /// <param name="pair">Its positions in both runs.</param>
    /// <param name="isFirstDifference">True for the first line where the runs are not the same.</param>
    /// <param name="hasComparison">False when no passed run is known.</param>
    public EvidenceRow(EvidenceStep step, EvidencePair pair, bool isFirstDifference, bool hasComparison)
    {
        Pair = pair;
        Key = pair.Current is { } index ? $"{index}" : $"passed {pair.Passed}";
        Mark = pair.Current is null ? "\u2212" : step.State == "Passed" ? "\u2713" : "\u2717";
        Text = EvidenceTexts.Command(step);
        Sentence = step.Sentence ?? string.Empty;
        Time = LiveTexts.Seconds(step.DurationMs);
        Difference = (isFirstDifference ? Strings.EvidenceFirstDifference + ": " : string.Empty) + (hasComparison ? EvidenceTexts.Difference(pair) : string.Empty);
        IsFirstDifference = isFirstDifference;
        Name = string.Join(", ", new[] { Text, Sentence, EvidenceTexts.State(step), Time, Difference }.Where(part => part.Length != 0));
    }

    public EvidencePair Pair { get; }

    [DataMember]
    public string Key { get; }

    /// <summary>A symbol. <see cref="Name"/> says the same in words.</summary>
    [DataMember]
    public string Mark { get; }

    [DataMember]
    public string Text { get; }

    [DataMember]
    public string Sentence { get; }

    [DataMember]
    public string Time { get; }

    [DataMember]
    public string Difference { get; }

    [DataMember]
    public bool IsFirstDifference { get; }

    /// <summary>The whole line for a screen reader.</summary>
    [DataMember]
    public string Name { get; }
}

/// <summary>One picture below the timeline.</summary>
[DataContract]
internal sealed class PictureRow(EvidencePicture picture, string path)
{
    public EvidencePicture Picture { get; } = picture;

    [DataMember]
    public string Key { get; } = picture.Name;

    /// <summary>The copy, never the original.</summary>
    [DataMember]
    public string Path { get; } = path;

    /// <summary>For the eyes and for a screen reader.</summary>
    [DataMember]
    public string Name { get; } = Describe(picture);

    internal static string Describe(EvidencePicture picture)
    {
        string name = picture.Name == "failure.png" ? Strings.EvidenceFailurePicture : System.IO.Path.GetFileNameWithoutExtension(picture.Name);
        return picture.Order is { } order ? UsageText.Format(Strings.EvidencePictureOfStep, name, order) : name;
    }
}

/// <summary>One attempt that can be deleted.</summary>
[DataContract]
internal sealed class CleanRow(EvidenceItem item) : NotifyPropertyChangedObject
{
    private bool isChosen;

    public EvidenceItem Item { get; } = item;

    [DataMember]
    public string Text { get; } = string.Join("  ", item.CaseId, EvidenceTexts.Outcome(item.Outcome),
        item.DateUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), EvidenceTexts.Size(item.Bytes));

    [DataMember]
    public bool IsChosen
    {
        get => isChosen;
        set => SetProperty(ref isChosen, value);
    }
}
