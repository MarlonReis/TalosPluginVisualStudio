using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>The parsed C# files of a project at one moment.</summary>
public sealed class SourceCode
{
    private readonly ImmutableArray<CSharpCompilation> compilations;

    private readonly bool areUsingsCertain;

    /// <param name="compilations">One for each target framework.</param>
    /// <param name="areUsingsCertain">False when the global usings of the project are a guess.</param>
    internal SourceCode(ImmutableArray<CSharpCompilation> compilations, bool areUsingsCertain)
    {
        this.compilations = compilations;
        this.areUsingsCertain = areUsingsCertain;
    }

    internal IEnumerable<SyntaxTree> Trees => compilations.SelectMany(compilation => compilation.SyntaxTrees).Where(IsFile);

    /// <summary>Every file with a model that is created when it is needed.</summary>
    internal IEnumerable<(SyntaxTree Tree, Lazy<SemanticModel> Model)> Models => compilations.SelectMany(
        compilation => compilation.SyntaxTrees.Where(IsFile),
        (compilation, tree) => (tree, new Lazy<SemanticModel>(() => compilation.GetSemanticModel(tree))));

    /// <summary>The global usings of the project come without a file.</summary>
    private static bool IsFile(SyntaxTree tree) => tree.FilePath is not "";

    /// <summary>True when the project declares a type or a member with the name.</summary>
    internal bool Declares(string name) => compilations.Any(compilation => compilation.ContainsSymbolsWithName(name));

    /// <summary>True when the file or the project certainly imports the namespace.</summary>
    internal bool Imports(SyntaxTree file, string space) => areUsingsCertain || Trees
        .SelectMany(tree => tree.GetRoot().DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<UsingDirectiveSyntax>()
            .Where(directive => tree == file || !directive.GlobalKeyword.IsKind(SyntaxKind.None)))
        .Any(directive => directive.NamespaceOrType.ToString() == space);

    /// <summary>Writes a type with its short name when that means the same type at this place.</summary>
    internal string NameOf(SemanticModel model, int offset, string space, string name) =>
        model.LookupNamespacesAndTypes(offset, name: name).Where(symbol => symbol is not INamedTypeSymbol { Arity: > 0 }).ToArray() is [INamedTypeSymbol type] && type.ToDisplayString() == $"{space}.{name}"
            && Imports(model.SyntaxTree, space)
            ? name
            : $"global::{space}.{name}";

    /// <summary>A file with its semantic model, or null when the project does not compile it.</summary>
    internal (SyntaxTree Tree, SemanticModel Model)? Find(string path) => Models
        .Where(pair => ProjectPaths.Comparer.Equals(pair.Tree.FilePath, path))
        .Select(pair => ((SyntaxTree, SemanticModel)?)(pair.Tree, pair.Model.Value))
        .FirstOrDefault();

    /// <summary>Returns the syntax that starts at a place, with the model that explains it.</summary>
    internal (SyntaxNode Node, SemanticModel Model) Locate(SourcePosition position)
    {
        (CSharpCompilation compilation, SyntaxTree tree) = compilations
            .SelectMany(compilation => compilation.SyntaxTrees, (compilation, tree) => (compilation, tree))
            .First(pair => ProjectPaths.Comparer.Equals(pair.tree.FilePath, position.Path));
        int offset = tree.GetText().Lines[position.Line - 1].Start + position.Column - 1;
        return (tree.GetRoot().FindToken(offset).Parent!, compilation.GetSemanticModel(tree));
    }

    /// <summary>Returns the call of a definition of this code.</summary>
    internal InvocationExpressionSyntax CallAt(SourcePosition definition) =>
        Locate(definition).Node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().First();
}
