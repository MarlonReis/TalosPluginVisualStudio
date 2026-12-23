using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine.Evidence;
using TalosStep.Ide.Engine.Live;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host;

/// <summary>Joins the files of an attempt with the history and with the code of the project.</summary>
internal sealed class EvidenceService(Navigator navigator, SettingsEditor settings, Func<RunHistory> history, IStepMatcher matcher)
{
    private readonly EvidenceFolderReader reader = new();

    public async Task<EvidenceResult> ReadAsync(EvidenceRequest request, CancellationToken cancellationToken)
    {
        EvidenceResult found = reader.Read(request.Folder, request.CaseId);
        if (found.Attempt is not { } attempt || request.ProjectFile is not { } projectFile)
        {
            return found;
        }

        ProjectSnapshot project = await navigator.ReadProjectAsync(projectFile, cancellationToken).ConfigureAwait(false);
        SettingInfo limit = await FindSettingAsync(projectFile, "stepTimeoutMs", cancellationToken).ConfigureAwait(false);
        CaseOutline? outline = CaseOutline.Read(project, [attempt.CaseId], matcher, cancellationToken).FirstOrDefault();
        HistoryEntry? entry = history().List(projectFile, attempt.CaseId).FirstOrDefault(item => IsSame(item.EvidenceFolder, request.Folder));
        string? now = outline is null ? null : EvidenceDescriber.HashOf(project.Find(outline.FeaturePath)!.Text);
        EvidenceAttempt described = EvidenceDescriber.Describe(
            attempt, outline, project.Sources, double.TryParse(limit.Value, CultureInfo.InvariantCulture, out double milliseconds) ? milliseconds : null, MaskReader.Read(project, cancellationToken).Ids);
        return found with
        {
            Attempt = described with
            {
                DateUtc = entry?.DateUtc,
                Revision = entry?.Revision,
                HasFeatureChanged = entry?.FeatureHash is { } then ? then != now : null,
            },
        };
    }

    /// <summary>The last run that passed counts, also when it is newer than the failure.</summary>
    public async Task<EvidenceComparison> CompareAsync(EvidenceRequest request, CancellationToken cancellationToken)
    {
        if (request.ProjectFile is not { } projectFile || reader.Read(request.Folder, request.CaseId).Attempt is not { } current)
        {
            return new EvidenceComparison { PassedStatus = EvidenceStatus.Missing };
        }

        HistoryEntry? last = history().List(projectFile, current.CaseId)
            .FirstOrDefault(item => item.Outcome == CaseOutcome.Passed && !IsSame(item.EvidenceFolder, request.Folder));
        string? folder = last?.EvidenceFolder;
        if (folder is null)
        {
            return new EvidenceComparison { PassedStatus = EvidenceStatus.Missing };
        }

        EvidenceResult passed = await ReadAsync(new EvidenceRequest(folder, current.CaseId, projectFile), cancellationToken).ConfigureAwait(false);
        if (passed.Attempt is not { } attempt)
        {
            return new EvidenceComparison { PassedStatus = passed.Status };
        }

        (ImmutableArray<EvidencePair> pairs, int? first) = EvidenceComparer.Compare(current.Steps, attempt.Steps);
        return new EvidenceComparison { PassedStatus = EvidenceStatus.Valid, Passed = attempt, Pairs = pairs, FirstDifference = first };
    }

    public async Task<EvidenceList> ListAsync(string projectFile, CancellationToken cancellationToken)
    {
        string root = await FindRootAsync(projectFile, cancellationToken).ConfigureAwait(false);
        return new EvidenceList(new EvidenceCleaner(reader).List(root));
    }

    public async Task<DeleteEvidenceResult> DeleteAsync(DeleteEvidenceRequest request, CancellationToken cancellationToken)
    {
        string root = await FindRootAsync(request.ProjectFile, cancellationToken).ConfigureAwait(false);
        return new EvidenceCleaner(reader).Delete(root, request.Folders);
    }

    private static bool IsSame(string? first, string second) =>
        first is not null && Path.TrimEndingDirectorySeparator(first).Equals(Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    /// <summary>A folder that the code calculates is unknown here, so the default one counts.</summary>
    private async Task<string> FindRootAsync(string projectFile, CancellationToken cancellationToken) =>
        (await FindSettingAsync(projectFile, "evidenceDirectory", cancellationToken).ConfigureAwait(false)).Value is { } value && Path.IsPathFullyQualified(value)
            ? value
            : Path.Combine(Path.GetDirectoryName(projectFile)!, "artifacts", "evidence");

    private async Task<SettingInfo> FindSettingAsync(string projectFile, string name, CancellationToken cancellationToken) =>
        (await settings.ReadAsync(Path.Combine(Path.GetDirectoryName(projectFile)!, "talosstep.json"), cancellationToken).ConfigureAwait(false))
            .Settings.Single(item => item.Name == name);
}
