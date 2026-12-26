#pragma warning disable VSEXTPREVIEW_CODELENS, VSEXTPREVIEW_TAGGERS // Previews in 17.14. docs/architecture.md records the risk.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Editor;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;

namespace TalosStep.VisualStudio.Shell;

/// <summary>The newest usages of each open C# file. The tagger writes them and the lenses read them.</summary>
internal sealed class UsageBoard
{
    private readonly ConcurrentDictionary<string, UsageListResult> files = new(StringComparer.OrdinalIgnoreCase);

    public event Action? Changed;

    public UsageListResult? Find(string path) => files.GetValueOrDefault(path);

    public void Set(string path, UsageListResult usages)
    {
        files[path] = usages;
        Changed?.Invoke();
    }

    public void Remove(string path) => files.TryRemove(path, out _);
}

/// <summary>Marks each definition of a C# file, so that Visual Studio puts a CodeLens above it.</summary>
[VisualStudioContribution]
internal sealed class DefinitionTaggerProvider(
    NavigationService navigation, OpenDocuments documents, OpenSnapshots snapshots, UsageBoard board, OutputLog log) : ExtensionPart, ITextViewTaggerProvider<CodeLensTag>
{
    /// <inheritdoc/>
    public TextViewExtensionConfiguration TextViewExtensionConfiguration => new()
    {
        AppliesTo = [DocumentFilter.FromDocumentType(DefinitionTagger.CSharp)],
    };

    /// <inheritdoc/>
    public Task<TextViewTagger<CodeLensTag>> CreateTaggerAsync(ITextViewSnapshot textView, CancellationToken cancellationToken) =>
        Task.FromResult<TextViewTagger<CodeLensTag>>(new DefinitionTagger(Extensibility, navigation, documents, snapshots, board, log));
}

/// <inheritdoc cref="DefinitionTaggerProvider"/>
internal sealed class DefinitionTagger(
    VisualStudioExtensibility extensibility, NavigationService navigation, OpenDocuments documents, OpenSnapshots snapshots, UsageBoard board, OutputLog log)
    : LensTagger(documents, snapshots, log)
{
    /// <summary>The name that Visual Studio gives to C# files. The official lenses also use a document type and not a file pattern.</summary>
    internal const string CSharp = "CSharp";

    /// <summary>A kind of our own, so that no other provider adds its lens to a definition.</summary>
    internal static readonly CodeElementKind Kind = "TalosStepDefinition";

    /// <inheritdoc/>
    protected override async Task<IEnumerable<TaggedTrackingTextRange<CodeLensTag>>> CreateTagsAsync(
        ITextDocumentSnapshot document, CancellationToken cancellationToken)
    {
        string path = document.Uri.LocalPath;
        if (await navigation.ListUsagesAsync(path, cancellationToken) is not { } usages)
        {
            return [];
        }

        board.Set(path, usages);
        if (await EditorSettings.IsLensOnMethodAsync(extensibility, cancellationToken))
        {
            return [];
        }

        return
        [
            .. UsageQuery.Identify(usages)
                .Where(pair => pair.Value.Definition.Position.Line <= document.Lines.Count)
                .Select(pair =>
                {
                    ITextDocumentSnapshotLine line = document.Lines[pair.Value.Definition.Position.Line - 1];
                    int start = Math.Min(line.Text.Start.Offset + pair.Value.Definition.Position.Column - 1, line.Text.End.Offset);
                    return new TaggedTrackingTextRange<CodeLensTag>(
                        document,
                        start,
                        line.Text.End.Offset - start,
                        TextRangeTrackingMode.ExtendNone,
                        new CodeLensTag(Kind)
                        {
                            UniqueIdentifier = pair.Key,
                            Description = UsageText.NameOf(pair.Value),
                            DisplayBeforeCreatingCodeLenses = true,
                        });
                }),
        ];
    }
}

/// <summary>Shows how many cases use a definition, or all definitions of a method when the user chose that in the settings.</summary>
[VisualStudioContribution]
internal sealed class DefinitionLensProvider(UsageBoard board, DefinitionCommands commands) : ExtensionPart, ICodeLensProvider
{
    /// <inheritdoc/>
    public TextViewExtensionConfiguration TextViewExtensionConfiguration => new()
    {
        AppliesTo = [DocumentFilter.FromDocumentType(DefinitionTagger.CSharp)],
    };

    /// <inheritdoc/>
    public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("%TalosStep.Lens.DisplayName%");

    /// <inheritdoc/>
    public async Task<CodeLens?> TryCreateCodeLensAsync(
        CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken token)
    {
        if (codeElement.Kind == DefinitionTagger.Kind)
        {
            return new DefinitionLens(codeElement.UniqueIdentifier, board, commands);
        }

        return codeElement.Kind == CodeElementKind.KnownValues.Method
            && await EditorSettings.IsLensOnMethodAsync(Extensibility, token)
            && DefinitionLens.Find(board, null, codeElementContext).Count > 0
                ? new DefinitionLens(null, board, commands)
                : null;
    }
}

/// <param name="name">The name of the definition, or null for all definitions of the element.</param>
/// <param name="board">The usages.</param>
/// <param name="commands">Shows the list.</param>
internal sealed class DefinitionLens : InvokableCodeLens
{
    private readonly string? name;
    private readonly UsageBoard board;
    private readonly DefinitionCommands commands;

    public DefinitionLens(string? name, UsageBoard board, DefinitionCommands commands)
    {
        this.name = name;
        this.board = board;
        this.commands = commands;
        board.Changed += Invalidate;
    }

    /// <inheritdoc/>
    public override Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken token)
    {
        IReadOnlyList<DefinitionUsages> definitions = Find(board, name, codeElementContext);
        (string text, string detail) = definitions.Count == 0 ? (string.Empty, string.Empty) : UsageText.OfMethod(definitions);
        return Task.FromResult(new CodeLensLabel { Text = text, Tooltip = detail });
    }

    /// <inheritdoc/>
    public override Task ExecuteAsync(CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancelToken) =>
        commands.ShowAsync(Find(board, name, codeElementContext), board.Find(PathOf(codeElementContext))?.IsPartial == true, cancelToken);

    /// <inheritdoc/>
    public override void Dispose() => board.Changed -= Invalidate;

    internal static IReadOnlyList<DefinitionUsages> Find(UsageBoard board, string? name, CodeElementContext context)
    {
        if (board.Find(PathOf(context)) is not { } usages)
        {
            return [];
        }

        if (name is not null)
        {
            return UsageQuery.Identify(usages).TryGetValue(name, out DefinitionUsages? found) ? [found] : [];
        }

        ITextDocumentSnapshot document = context.Range.Document;
        return UsageQuery.Between(
            usages, document.GetLineNumberFromPosition(context.Range.Start) + 1, document.GetLineNumberFromPosition(context.Range.End) + 1);
    }

    private static string PathOf(CodeElementContext context) => context.Range.Document.Uri.LocalPath;
}
