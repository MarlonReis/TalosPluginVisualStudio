#pragma warning disable VSEXTPREVIEW_CODELENS, VSEXTPREVIEW_TAGGERS // Previews in 17.14. docs/architecture.md records the risk.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.Extensibility.Shell;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;

namespace TalosStep.VisualStudio.Shell;

/// <summary>Marks the scenarios, for the lenses above them and for the icons in the margin.</summary>
[VisualStudioContribution]
internal sealed class ScenarioTaggerProvider(
    NavigationService navigation, OpenDocuments documents, OpenSnapshots snapshots, RunCenter runs, MarginLink margin, OutputLog log)
    : ExtensionPart, ITextViewTaggerProvider<CodeLensTag>
{
    /// <inheritdoc/>
    public TextViewExtensionConfiguration TextViewExtensionConfiguration => new()
    {
        AppliesTo = [DocumentFilter.FromDocumentType(GherkinLanguageServer.GherkinDocumentType)],
    };

    /// <inheritdoc/>
    public Task<TextViewTagger<CodeLensTag>> CreateTaggerAsync(ITextViewSnapshot textView, CancellationToken cancellationToken) =>
        Task.FromResult<TextViewTagger<CodeLensTag>>(new ScenarioTagger(navigation, documents, snapshots, runs, margin, log));
}

/// <inheritdoc cref="ScenarioTaggerProvider"/>
internal sealed class ScenarioTagger : LensTagger
{
    /// <summary>The mark of a scenario. The result and the case IDs are in the properties.</summary>
    internal static readonly CodeElementKind Kind = "TalosStepScenario";

    internal const string ResultProperty = "Result";
    internal const string CasesProperty = "Cases";

    private readonly NavigationService navigation;
    private readonly RunCenter runs;
    private readonly MarginLink margin;

    public ScenarioTagger(
        NavigationService navigation, OpenDocuments documents, OpenSnapshots snapshots, RunCenter runs, MarginLink margin, OutputLog log)
        : base(documents, snapshots, log)
    {
        this.navigation = navigation;
        this.runs = runs;
        this.margin = margin;
        runs.Changed += OnRunChanged;
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        runs.Changed -= OnRunChanged;
        base.Dispose();
    }

    /// <inheritdoc/>
    protected override async Task<IEnumerable<TaggedTrackingTextRange<CodeLensTag>>> CreateTagsAsync(
        ITextDocumentSnapshot document, CancellationToken cancellationToken)
    {
        string path = document.Uri.LocalPath;
        ResultListResult? results = await navigation.ListResultsAsync(path, cancellationToken);
        IReadOnlyList<ScenarioState> scenarios = ScenarioStates.Of(results?.Cases ?? [], runs.StateOf);
        await margin.ShowAsync(path, scenarios, cancellationToken);
        return
        [
            .. scenarios
                .Where(scenario => scenario.Line <= document.Lines.Count)
                .Select(scenario =>
                {
                    TextRange line = document.Lines[scenario.Line - 1].Text;
                    return new TaggedTrackingTextRange<CodeLensTag>(line, TextRangeTrackingMode.ExtendNone, new CodeLensTag(Kind)
                    {
                        UniqueIdentifier = scenario.CaseIds[0],
                        Description = line.CopyToString().Trim(),
                        DisplayBeforeCreatingCodeLenses = true,
                        Properties = new Dictionary<string, string>
                        {
                            [ResultProperty] = scenario.Text.Length == 0 ? Strings.NotRun : scenario.Text,
                            [CasesProperty] = string.Join('\n', scenario.CaseIds),
                        },
                    });
                }),
        ];
    }

    private void OnRunChanged(RunInfo run) => RequestRefresh();
}

/// <summary>Shows the last result of a scenario, or what its run is doing. A click opens the evidence.</summary>
[VisualStudioContribution]
internal sealed class ScenarioLensProvider : ExtensionPart, ICodeLensProvider
{
    /// <inheritdoc/>
    public TextViewExtensionConfiguration TextViewExtensionConfiguration => new()
    {
        AppliesTo = [DocumentFilter.FromDocumentType(GherkinLanguageServer.GherkinDocumentType)],
    };

    /// <inheritdoc/>
    public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("%TalosStep.ResultLens.DisplayName%");

    /// <inheritdoc/>
    public Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken token) =>
        Task.FromResult<CodeLens?>(codeElement.Kind == ScenarioTagger.Kind ? new ScenarioLens(Extensibility) : null);

    // Visual Studio only accepts a lens with an action or with a visual. It refuses any other and shows nothing.
    private sealed class ScenarioLens(VisualStudioExtensibility extensibility) : InvokableCodeLens
    {
        /// <inheritdoc/>
        public override Task ExecuteAsync(CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancelToken) =>
            extensibility.Shell().ShowToolWindowAsync<EvidenceWindow>(activate: true, cancelToken);

        /// <inheritdoc/>
        public override Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken token) =>
            Task.FromResult(new CodeLensLabel
            {
                Text = codeElementContext.Properties.TryGetValue(ScenarioTagger.ResultProperty, out string? text) ? text : string.Empty,
                Tooltip = string.Empty,
            });

        /// <inheritdoc/>
        public override void Dispose()
        {
        }
    }
}

/// <summary>Runs a scenario with all its examples.</summary>
[VisualStudioContribution]
internal sealed class RunLensProvider(RunCenter runs, ShellActions shell) : ExtensionPart, ICodeLensProvider
{
    /// <inheritdoc/>
    public TextViewExtensionConfiguration TextViewExtensionConfiguration => new()
    {
        AppliesTo = [DocumentFilter.FromDocumentType(GherkinLanguageServer.GherkinDocumentType)],
    };

    /// <inheritdoc/>
    public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("%TalosStep.RunLens.DisplayName%");

    /// <inheritdoc/>
    public Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken token) =>
        Task.FromResult<CodeLens?>(codeElement.Kind == ScenarioTagger.Kind ? new StartLens(runs, shell, isDebug: false) : null);
}

/// <summary>Debugs a scenario with all its examples.</summary>
[VisualStudioContribution]
internal sealed class DebugLensProvider(RunCenter runs, ShellActions shell) : ExtensionPart, ICodeLensProvider
{
    /// <inheritdoc/>
    public TextViewExtensionConfiguration TextViewExtensionConfiguration => new()
    {
        AppliesTo = [DocumentFilter.FromDocumentType(GherkinLanguageServer.GherkinDocumentType)],
    };

    /// <inheritdoc/>
    public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("%TalosStep.DebugLens.DisplayName%");

    /// <inheritdoc/>
    public Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken token) =>
        Task.FromResult<CodeLens?>(codeElement.Kind == ScenarioTagger.Kind ? new StartLens(runs, shell, isDebug: true) : null);
}

/// <inheritdoc cref="RunLensProvider"/>
internal sealed class StartLens(RunCenter runs, ShellActions shell, bool isDebug) : InvokableCodeLens
{
    /// <inheritdoc/>
    public override Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken token) =>
        Task.FromResult(new CodeLensLabel { Text = isDebug ? Strings.DebugAction : Strings.RunAction, Tooltip = string.Empty });

    /// <inheritdoc/>
    public override Task ExecuteAsync(CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancelToken) =>
        codeElementContext.Properties.TryGetValue(ScenarioTagger.CasesProperty, out string? cases)
            ? new ExclusiveCommand(shell).RunAsync(
                token => runs.StartAsync(
                    new RunRequest { FeaturePath = codeElementContext.Range.Document.Uri.LocalPath, CaseIds = cases.Split('\n'), IsDebug = isDebug }, token),
                cancelToken)
            : Task.CompletedTask;

    /// <inheritdoc/>
    public override void Dispose()
    {
    }
}
