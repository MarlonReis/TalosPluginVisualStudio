using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;
using TextChange = TalosStep.Ide.Engine.Editing.TextChange;

namespace TalosStep.Ide.Engine.Recorder;

/// <summary>Adds one command at the cursor, in a chain of commands or in the block of a step.</summary>
public static class CommandInserter
{
    private const string Actions = "TalosStep.IUiActions";
    private const string Checks = "TalosStep.IAssertions";

    public static InsertedCode Insert(ProjectSnapshot? project, InsertCommandRequest request)
    {
        if (project?.Sources.Find(request.Path) is not { } file)
        {
            return InsertedCode.Refuse(EditRefusal.NoProject);
        }

        SourceText lines = file.Tree.GetText();
        TextLine line = lines.Lines[Math.Clamp(request.Line - 1, 0, lines.Lines.Count - 1)];
        int offset = Math.Clamp(line.Start + request.Column - 1, line.Start, line.End);
        Cursor cursor = new(file.Tree, file.Model, offset);
        return cursor.Insert(request.Step);
    }

    private sealed class Cursor(SyntaxTree tree, SemanticModel model, int offset)
    {
        private readonly string source = tree.ToString();

        public InsertedCode Insert(RecordedStep step)
        {
            InvocationExpressionSyntax? call = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(item => item.SpanStart < offset && offset <= item.Span.End && item.Expression is MemberAccessExpressionSyntax)
                .Where(item => IsChain(item) || IsChain(ReceiverOf(item)))
                .MinBy(item => item.Span.Length);
            BlockSyntax? block = tree.GetRoot().DescendantNodes().OfType<BlockSyntax>()
                .LastOrDefault(item => item.OpenBraceToken.Span.End <= offset && offset <= item.CloseBraceToken.SpanStart);
            if (call is null || (block is not null && call.Span.Contains(block.Span)))
            {
                return block is null ? InsertedCode.Refuse(EditRefusal.NotInChain) : InsertStatement(step, block);
            }

            // Before the dot, or in a call that ends the chain, the new command goes before the call.
            ExpressionSyntax receiver = ReceiverOf(call);
            bool isBefore = !IsChain(call) || (IsChain(receiver) && offset <= ((MemberAccessExpressionSyntax)call.Expression).OperatorToken.SpanStart);
            ExpressionSyntax target = isBefore ? receiver : call;
            return RefusalOf(step, TypeOf(target)) is { } refusal ? InsertedCode.Refuse(refusal)
                : Change(TestInserter.EndOf(target.GetLastToken()), SeparatorOf(target) + Write(step));
        }

        private static ExpressionSyntax ReceiverOf(InvocationExpressionSyntax call) => ((MemberAccessExpressionSyntax)call.Expression).Expression;

        private static EditRefusal? RefusalOf(RecordedStep step, string type)
        {
            bool isCheck = CommandCatalog.IsCheck(step.Command);
            return isCheck && step.Scopes.Count > 0 ? EditRefusal.ScopedCheck
                : type == (isCheck ? Actions : Checks) ? EditRefusal.WrongStep
                : null;
        }

        private string TypeOf(ExpressionSyntax expression) => model.GetTypeInfo(expression).Type?.ToDisplayString() ?? string.Empty;

        private bool IsChain(ExpressionSyntax expression) => TypeOf(expression) is Actions or Checks or "TalosStep.IDirect";

        private string Write(RecordedStep step) =>
            CommandCode.Write(step, CommandCode.ValueOf(step), name => model.LookupSymbols(offset, name: name).IsEmpty);

        /// <summary>A chain with one call on each line stays that way.</summary>
        private string SeparatorOf(ExpressionSyntax target)
        {
            SourceText text = tree.GetText();
            int dot = target is InvocationExpressionSyntax call
                ? ((MemberAccessExpressionSyntax)call.Expression).OperatorToken.SpanStart
                : target.GetLastToken().GetNextToken().SpanStart;
            string line = text.Lines.GetLineFromPosition(dot).ToString()[..(dot - text.Lines.GetLineFromPosition(dot).Start)];
            bool isAfterLineComment = TestInserter.EndOf(target.GetLastToken()) != target.Span.End;
            return string.IsNullOrWhiteSpace(line) ? CodeStyle.NewLineOf(source) + line
                : isAfterLineComment ? CodeStyle.NewLineOf(source) + line[..(line.Length - line.TrimStart().Length)] + CodeStyle.UnitOf(source)
                : string.Empty;
        }

        /// <summary>The block must belong to a lambda that receives the commands, such as <c>ui => { }</c>.</summary>
        private InsertedCode InsertStatement(RecordedStep step, BlockSyntax block)
        {
            IParameterSymbol? parameter = block.Parent is SimpleLambdaExpressionSyntax lambda ? model.GetDeclaredSymbol(lambda.Parameter) as IParameterSymbol : null;
            string type = parameter?.Type.ToDisplayString() ?? string.Empty;
            if (type is not (Actions or Checks))
            {
                return InsertedCode.Refuse(EditRefusal.NotInChain);
            }

            if (RefusalOf(step, type) is { } refusal)
            {
                return InsertedCode.Refuse(refusal);
            }

            string statement = parameter!.Name + Write(step) + ";";
            StatementSyntax? before = block.Statements.LastOrDefault(item => item.SpanStart < offset);
            SyntaxToken last = before?.GetLastToken() ?? block.OpenBraceToken;
            SourceText text = tree.GetText();
            TextLine open = text.Lines.GetLineFromPosition(block.OpenBraceToken.SpanStart);
            if (open.Span.Contains(block.CloseBraceToken.SpanStart))
            {
                bool hasSpace = source[last.Span.End] == ' ';
                return Change(last.Span.End, " " + statement + (hasSpace ? string.Empty : " "));
            }

            string line = open.ToString();
            string indent = line[..(line.Length - line.TrimStart().Length)] + CodeStyle.UnitOf(source);
            return Change(TestInserter.EndOf(last), CodeStyle.NewLineOf(source) + indent + statement);
        }

        private InsertedCode Change(int place, string text) =>
            new(EditRefusal.None, [new FileChange(tree.FilePath, source, [TestInserter.ChangeAt(source, place, text)])]);
    }
}
