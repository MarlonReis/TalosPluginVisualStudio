using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;
using TextChange = TalosStep.Ide.Engine.Editing.TextChange;

namespace TalosStep.Ide.Engine.Recorder;

/// <summary>What must change, or why nothing can.</summary>
public sealed record InsertedCode(EditRefusal Refusal, ImmutableArray<FileChange> Files)
{
    internal static InsertedCode Refuse(EditRefusal refusal) => new(refusal, []);
}

/// <summary>Puts the code that the user accepted in the files. It refuses code that would break one of them.</summary>
public sealed class TestInserter(IFeatureAnalyzer analyzer)
{
    private static readonly Regex _newLine = new(@"\r\n|\n|\r", RegexOptions.CultureInvariant);

    public InsertedCode Insert(ProjectSnapshot? project, InsertTestRequest request, CancellationToken cancellationToken) =>
        project is null ? InsertedCode.Refuse(EditRefusal.NoProject)
        : request.Style == TestStyle.Fluent ? InsertMethod(project, request)
        : InsertScenario(project, request, cancellationToken);

    /// <summary>Adds the method after the member at the cursor.</summary>
    private static InsertedCode InsertMethod(ProjectSnapshot project, InsertTestRequest request)
    {
        if (SyntaxFactory.ParseMemberDeclaration(request.Code) is not MethodDeclarationSyntax { ContainsDiagnostics: false } method
            || method.FullSpan.Length != request.Code.Length)
        {
            return InsertedCode.Refuse(EditRefusal.InvalidCode);
        }

        if (project.Sources.Find(request.Path)?.Tree is not { } tree)
        {
            return InsertedCode.Refuse(EditRefusal.NoProject);
        }

        SourceText lines = tree.GetText();
        TextSpan line = lines.Lines[Math.Clamp(request.Line - 1, 0, lines.Lines.Count - 1)].Span;
        ClassDeclarationSyntax[] types = [.. tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Where(item => !item.CloseBraceToken.IsMissing)];

        // The innermost class around the cursor. A cursor above or below the only class means that class.
        ClassDeclarationSyntax? type = types.LastOrDefault(item => item.Span.IntersectsWith(line)) ?? (types.Length == 1 ? types[0] : null);
        if (type is null)
        {
            return InsertedCode.Refuse(EditRefusal.NotInClass);
        }

        string source = lines.ToString();
        MemberDeclarationSyntax? before = type.Members.LastOrDefault(member => lines.Lines.IndexOf(member.SpanStart) < request.Line);
        SyntaxToken last = before?.GetLastToken() ?? type.OpenBraceToken;
        string newLine = CodeStyle.NewLineOf(source);
        string text = lines.Lines.GetLineFromPosition(type.SpanStart).ToString();
        string indent = text[..(text.Length - text.TrimStart().Length)] + CodeStyle.UnitOf(source);
        string code = string.Concat(LinesOf(request.Code).Select(item => newLine + (item.Length == 0 ? string.Empty : indent + item)));
        bool isAlone = last.TrailingTrivia.Any(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
        return new InsertedCode(
            EditRefusal.None,
            [new FileChange(request.Path, source, [ChangeAt(source, EndOf(last), (before is null ? string.Empty : newLine) + code + (isAlone ? string.Empty : newLine))])]);
    }

    private InsertedCode InsertScenario(ProjectSnapshot project, InsertTestRequest request, CancellationToken cancellationToken)
    {
        if (project.Find(request.Path) is not { } document)
        {
            return InsertedCode.Refuse(EditRefusal.InvalidFeature);
        }

        string source = document.Text;
        string newLine = CodeStyle.NewLineOf(source);
        int? last = document.Tree?.Scenarios.Concat(document.Tree.Rules.SelectMany(rule => rule.Scenarios)).Select(scenario => (int?)scenario.At.Line).LastOrDefault();
        string model = last is { } number ? _newLine.Split(source)[number - 1] : string.Empty;
        string indent = last is null ? "  " : model[..(model.Length - model.TrimStart().Length)];
        string code = string.Concat(LinesOf(request.Code).Select(item => (item.Length == 0 ? string.Empty : indent + item) + newLine));
        int end = source.TrimEnd().Length;
        string added = newLine + newLine + code;
        FeatureDocument after = analyzer.Analyze(document.Path, source[..end] + added, document.Version, null, cancellationToken);
        if (!after.IsValid || after.Cases.Length <= document.Cases.Length)
        {
            return InsertedCode.Refuse(EditRefusal.InvalidFeature);
        }

        EditorText text = new(source);
        FileChange scenario = new(document.Path, source, [new TextChange(new TextRange(text.PositionOf(end), text.PositionOf(source.Length)), added)]);
        if (string.IsNullOrWhiteSpace(request.Definitions))
        {
            return new InsertedCode(EditRefusal.None, [scenario]);
        }

        // Only calls that follow a value are valid here, so the text cannot close the statement and start another one.
        ExpressionSyntax calls = SyntaxFactory.ParseExpression("x" + request.Definitions);
        if (calls.ContainsDiagnostics || calls is not InvocationExpressionSyntax || calls.FullSpan.Length != request.Definitions.Length + 1)
        {
            return InsertedCode.Refuse(EditRefusal.InvalidCode);
        }

        return StepGenerator.RegistryOf(project, request.Path) is { } registry && InsertionPoint.Find(project.Sources, registry.Info) is { } place
            ? new InsertedCode(EditRefusal.None, [scenario, place.Insert(LinesOf(request.Definitions))])
            : InsertedCode.Refuse(EditRefusal.NoRegistry);
    }

    private static string[] LinesOf(string code) => _newLine.Split(code.TrimEnd());

    /// <summary>A comment on the same line stays with the code that it explains.</summary>
    internal static int EndOf(SyntaxToken token) => token.TrailingTrivia
        .Where(trivia => trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia)
        .Select(trivia => trivia.Span.End)
        .Append(token.Span.End)
        .Max();

    internal static TextChange ChangeAt(string source, int offset, string text)
    {
        TextPosition place = new EditorText(source).PositionOf(offset);
        return new TextChange(new TextRange(place, place), text);
    }
}
