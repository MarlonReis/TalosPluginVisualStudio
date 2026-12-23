using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Projects;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>Finds the definitions with the C# compiler, one compilation for each target framework.</summary>
public sealed class BindingIndex : IBindingIndex
{
    /// <summary>
    /// The base libraries and the portable TalosStep assemblies of this process. They make the calls readable even in a project that was never
    /// restored or built.
    /// </summary>
    private static readonly ImmutableArray<MetadataReference> _baseReferences =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => path.StartsWith(RuntimeEnvironment.GetRuntimeDirectory(), StringComparison.OrdinalIgnoreCase))
            .Append(typeof(Bindings<>).Assembly.Location)
            .Append(typeof(Talos).Assembly.Location)
            .Append(typeof(Core.IPlanExecutor).Assembly.Location)
            .Append(typeof(Lifecycle.ApplicationLifecycle).Assembly.Location)
            .Select(path => MetadataReference.CreateFromFile(path)),
    ];

    private ImmutableArray<Target> targets;
    private Dictionary<string, StepPattern?> patterns = [];

    private BindingIndex(ImmutableArray<Target> targets)
    {
        this.targets = targets;
        Current = Link(targets);
    }

    public BindingSnapshot Current { get; private set; }

    /// <summary>The code that <see cref="Current"/> was read from.</summary>
    public SourceCode Sources => new([.. targets.Select(target => target.Compilation)], targets.All(target => target.AreUsingsCertain));

    /// <summary>True when a target compiles the file.</summary>
    public bool Contains(string path) => targets.Any(target => target.Files.ContainsKey(path));

    /// <param name="sources">The files of the project.</param>
    /// <param name="read">Returns the text of a file, or null when it cannot be read.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public static BindingIndex Create(ProjectSources sources, Func<string, string?> read, CancellationToken cancellationToken) =>
        new([.. sources.Targets.Select(target => Target.Create(target, read, cancellationToken).ReadFacts(cancellationToken))]);

    public BindingSnapshot Update(IReadOnlyCollection<SourceChange> changes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        targets = [.. targets.Select(target => target.Apply(changes, cancellationToken).ReadFacts(cancellationToken))];
        return Current = Link(targets);
    }

    private BindingSnapshot Link(ImmutableArray<Target> current)
    {
        Dictionary<string, StepPattern?> used = [];
        BindingSnapshot snapshot = new(
            [.. current.Select(target => RegistryLinker.Link(
                target.Framework,
                SourceFacts.Join(target.Facts.OrderBy(file => file.Key, StringComparer.Ordinal).Select(file => file.Value)),
                Compile))]);
        patterns = used;
        return snapshot;

        StepPattern? Compile(string text)
        {
            if (!used.TryGetValue(text, out StepPattern? pattern))
            {
                pattern = patterns.TryGetValue(text, out StepPattern? known) ? known : StepPattern.TryCreate(text);
                used.Add(text, pattern);
            }

            return pattern;
        }
    }

    /// <param name="Framework">The name of the target framework.</param>
    /// <param name="Options">Used to parse changed files.</param>
    /// <param name="Compilation">Supplies symbols and constants.</param>
    /// <param name="AreUsingsCertain">See <see cref="ProjectTarget.AreUsingsCertain"/>.</param>
    /// <param name="Files">The parsed files.</param>
    /// <param name="Facts">What the relevant files say. An entry is missing when it must be read again.</param>
    private sealed record Target(
        string Framework,
        CSharpParseOptions Options,
        CSharpCompilation Compilation,
        bool AreUsingsCertain,
        ImmutableDictionary<string, SourceFile> Files,
        ImmutableDictionary<string, SourceFacts> Facts)
    {
        private static readonly ImmutableDictionary<string, SourceFacts> _noFacts =
            ImmutableDictionary.Create<string, SourceFacts>(ProjectPaths.Comparer);

        public static Target Create(ProjectTarget project, Func<string, string?> read, CancellationToken cancellationToken)
        {
            CSharpParseOptions options = new(LanguageVersion.Preview, DocumentationMode.None, SourceCodeKind.Regular, project.Symbols);
            ImmutableDictionary<string, SourceFile> files = project.SourceFiles
                .AsParallel()
                .WithCancellation(cancellationToken)
                .Select(path => (Path: path, Text: read(path)))
                .Where(file => file.Text is not null)
                .Select(file => Parse(file.Path, file.Text!, options, cancellationToken))
                .ToImmutableDictionary(file => file.Tree.FilePath, ProjectPaths.Comparer);
            string usings = string.Concat(project.GlobalUsings.Select(name => $"global using {name};\n"));
            CSharpCompilation compilation = CSharpCompilation.Create(
                "Analysis",
                [.. files.Values.Select(file => file.Tree), CSharpSyntaxTree.ParseText(usings, options, cancellationToken: cancellationToken)],
                [.. _baseReferences, .. PackageReferences(project.References)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, concurrentBuild: true));
            return new Target(project.Framework, options, compilation, project.AreUsingsCertain, files, _noFacts);
        }

        public Target Apply(IReadOnlyCollection<SourceChange> changes, CancellationToken cancellationToken)
        {
            Target result = this;
            foreach (SourceChange change in changes)
            {
                result = result.Apply(change, cancellationToken);
            }

            return result;
        }

        /// <summary>Reads the relevant files that have no facts.</summary>
        public Target ReadFacts(CancellationToken cancellationToken)
        {
            SyntaxTree[] missing =
            [
                .. Files.Values
                    .Where(file => file.IsRelevant && !Facts.ContainsKey(file.Tree.FilePath))
                    .Select(file => file.Tree),
            ];
            KeyValuePair<string, SourceFacts>[] read = new KeyValuePair<string, SourceFacts>[missing.Length];
            Parallel.For(0, missing.Length, new ParallelOptions { CancellationToken = cancellationToken }, index =>
            {
                SourceFacts facts = new();
                new SourceFactReader(Compilation.GetSemanticModel(missing[index]), facts, cancellationToken).Read();
                read[index] = new(missing[index].FilePath, facts);
            });
            return this with { Facts = Facts.AddRange(read) };
        }

        private static SourceFile Parse(string path, string text, CSharpParseOptions options, CancellationToken cancellationToken) =>
            new(CSharpSyntaxTree.ParseText(text, options, path, cancellationToken: cancellationToken), SourceFactReader.IsRelevant(text));

        /// <summary>The base libraries of this process win over the ones of a package.</summary>
        private static IEnumerable<MetadataReference> PackageReferences(ImmutableArray<string> paths) => paths
            .Where(path => !_baseReferences.Any(known =>
                Path.GetFileName(known.Display!).Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)))
            .Select(path => MetadataReference.CreateFromFile(path));

        private Target Apply(SourceChange change, CancellationToken cancellationToken)
        {
            Files.TryGetValue(change.Path, out SourceFile? old);
            if (change.Text is null)
            {
                return old is null ? this : this with
                {
                    Compilation = Compilation.RemoveSyntaxTrees(old.Tree),
                    Files = Files.Remove(change.Path),
                    Facts = _noFacts,
                };
            }

            SourceFile file = Parse(change.Path, change.Text, Options, cancellationToken);
            if (old is null)
            {
                return this with
                {
                    Compilation = Compilation.AddSyntaxTrees(file.Tree),
                    Files = Files.Add(change.Path, file),
                    Facts = _noFacts,
                };
            }

            // Other files only see declarations and constants. Most changes are inside a method, so their facts stay valid.
            bool hasSameDeclarations = SyntaxFactory.AreEquivalent(old.Tree, file.Tree, topLevel: true);
            return this with
            {
                Compilation = Compilation.ReplaceSyntaxTree(old.Tree, file.Tree),
                Files = Files.SetItem(change.Path, file),
                Facts = hasSameDeclarations ? Facts.Remove(change.Path) : _noFacts,
            };
        }
    }

    private sealed record SourceFile(SyntaxTree Tree, bool IsRelevant);
}
