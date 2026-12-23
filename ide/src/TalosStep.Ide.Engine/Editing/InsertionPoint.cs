using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Editing;

/// <summary>The end of a chain of <c>Define</c> calls, where another call can follow.</summary>
internal sealed class InsertionPoint
{
    private readonly SourceCode code;
    private readonly SemanticModel model;
    private readonly ExpressionSyntax start;
    private readonly SyntaxToken last;
    private readonly string source;
    private readonly string indent;

    private InsertionPoint(SourceCode code, SemanticModel model, ExpressionSyntax start, ExpressionSyntax end)
    {
        this.code = code;
        this.model = model;
        this.start = start;
        last = end.GetLastToken();
        source = model.SyntaxTree.ToString();
        Unit = CodeStyle.UnitOf(source);
        indent = IndentOf(start, end);
    }

    public string Path => model.SyntaxTree.FilePath;

    /// <summary>One level of indentation.</summary>
    public string Unit { get; }

    /// <summary>
    /// Finds the chain that creates the registry, or else the last definition that always runs. Returns null when the registry has none
    /// of them.
    /// </summary>
    public static InsertionPoint? Find(SourceCode code, RegistryInfo registry)
    {
        (SyntaxNode node, SemanticModel model) = code.Locate(registry.Position);
        if (node is BaseObjectCreationExpressionSyntax creation)
        {
            return new InsertionPoint(code, model, creation, EndOf(creation, model));
        }

        SourcePosition? definition = registry.Definitions.LastOrDefault(item => !item.IsConditional)?.Position;
        if (definition is null)
        {
            return null;
        }

        InvocationExpressionSyntax call = code.CallAt(definition);
        SemanticModel other = code.Locate(definition).Model;
        return new InsertionPoint(code, other, call, EndOf(call, other));
    }

    /// <summary>The type that every definition receives.</summary>
    public ITypeSymbol Context => ((INamedTypeSymbol)model.GetTypeInfo(start).Type!).TypeArguments[0];

    /// <summary>Writes a type with its short name when that means the same type here.</summary>
    public string NameOf(string space, string name) => code.NameOf(model, start.SpanStart, space, name);

    /// <summary>Adds calls after the last one. A comment on the same line stays with the call that it explains.</summary>
    public FileChange Insert(IEnumerable<string> lines)
    {
        EditorText text = new(source);
        List<TextChange> changes = [];
        if (start is ImplicitObjectCreationExpressionSyntax implicitCreation)
        {
            // No call can follow "new()", because it has no type of its own.
            string type = model.GetTypeInfo(start).Type!.ToMinimalDisplayString(model, start.SpanStart);
            changes.Add(Replace(implicitCreation.NewKeyword.Span, "new " + type));
        }

        int offset = last.TrailingTrivia
            .Where(trivia => trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia)
            .Select(trivia => trivia.Span.End)
            .Append(last.Span.End)
            .Max();
        changes.Add(Replace(new TextSpan(offset, 0), string.Concat(lines.Select(line => CodeStyle.NewLineOf(source) + indent + line))));
        return new FileChange(Path, source, [.. changes]);

        TextChange Replace(TextSpan span, string newText) =>
            new(new TextRange(text.PositionOf(span.Start), text.PositionOf(span.End)), newText);
    }

    /// <summary>Follows the calls that return the same type, such as <c>Define</c> and the extension methods of the project.</summary>
    private static ExpressionSyntax EndOf(ExpressionSyntax start, SemanticModel model)
    {
        ExpressionSyntax end = start;
        while (end.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } access
            && (access.Name.Identifier.ValueText is "Define" or "DefineAsync" || model.GetTypeInfo(call).Type!.Name == "Bindings"))
        {
            end = call;
        }

        return end;
    }

    /// <summary>The indentation of the last call that starts a line, or one level more than the line where the chain starts.</summary>
    private string IndentOf(ExpressionSyntax first, ExpressionSyntax end)
    {
        SourceText text = model.SyntaxTree.GetText();
        int? dot = end.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
            .Where(access => access.Span.Contains(first.Span))
            .Select(access => access.OperatorToken.SpanStart)
            .Where(position => string.IsNullOrWhiteSpace(text.ToString(TextSpan.FromBounds(text.Lines.GetLineFromPosition(position).Start, position))))
            .Select(position => (int?)position)
            .Max();
        string line = text.Lines.GetLineFromPosition(dot ?? first.GetFirstToken().SpanStart).ToString();
        string space = line[..(line.Length - line.TrimStart().Length)];
        return dot is null ? space + Unit : space;
    }
}
