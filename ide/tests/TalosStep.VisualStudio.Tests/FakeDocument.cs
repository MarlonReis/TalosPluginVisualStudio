using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.RpcContracts.Editor;

namespace TalosStep.VisualStudio.Tests;

/// <summary>
/// One version of a file in the editor. Visual Studio has the only implementation of the interface, and one member of it is internal, so the
/// class that declares the interface is made at run time.
/// </summary>
public class FakeDocument
{
    private static readonly Type _type = FakeTypes.Declare(typeof(FakeDocument), typeof(ITextDocumentSnapshot));
    private readonly string text;
    private readonly List<ITextDocumentSnapshotLine> lines = [];

    public FakeDocument(string path, string text)
    {
        this.text = text;
        Uri = new Uri(path);
        int start = 0;
        while (true)
        {
            int end = text.IndexOf('\n', start);
            int stop = end < 0 ? text.Length : end > start && text[end - 1] == '\r' ? end - 1 : end;
            lines.Add(new Line((ITextDocumentSnapshot)(object)this, lines.Count, start, stop, end < 0 ? text.Length : end + 1));
            if (end < 0)
            {
                return;
            }

            start = end + 1;
        }
    }

    /// <summary>Records the changes.</summary>
    internal ITextDocumentEditor? Editor { get; set; }

    public virtual int Length => text.Length;

    public virtual TextRange Text => new((ITextDocumentSnapshot)(object)this, 0, text.Length);

    public virtual IReadOnlyList<ITextDocumentSnapshotLine> Lines => lines;

    public virtual Uri Uri { get; }

    public virtual bool IsDirty => false;

    public virtual TextDocumentContract RpcContract => new() { Uri = Uri, Version = 1 };

    public virtual char this[int position] => text[position];

    public static ITextDocumentSnapshot Create(string path, string text) => (ITextDocumentSnapshot)Activator.CreateInstance(_type, path, text)!;

    public virtual void CopyTo(TextRange range, Span<char> target) => text.AsSpan(range.Start.Offset, range.Length).CopyTo(target);

    public virtual ITextDocumentSnapshotLine GetLineFromPosition(int position) => lines[GetLineNumberFromPosition(position)];

    public virtual int GetLineNumberFromPosition(int position) => lines.FindLastIndex(line => line.Text.Start.Offset <= position);

    public virtual Task<EditorOptionValue<T>> GetEditorOptionValueAsync<T>(TextDocumentOption<T> option, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public virtual TextPosition TranslatePositionTo(TextPosition position, TextPositionTrackingMode trackingMode) => position;

    public virtual TextRange TranslateRangeTo(TextRange range, TextRangeTrackingMode trackingMode) => range;

    public virtual ITextDocumentEditor AsEditable(IEditBatch batch) => Editor!;

    public virtual ITextDocumentEditor CreateEditor(IEditBatch batch) => Editor!;

    private sealed class Line(ITextDocumentSnapshot document, int number, int start, int end, int next) : ITextDocumentSnapshotLine
    {
        public ITextDocumentSnapshot Document => document;

        public TextRange Text => new(document, start, end - start);

        public TextRange TextIncludingLineBreak => new(document, start, next - start);

        public int LineNumber => number;

        public int LineBreakLength => next - end;

        public string GetLineBreakText() => new TextRange(document, end, next - end).CopyToString();
    }
}

/// <summary>A view with only a caret.</summary>
public class FakeView
{
    private static readonly Type _type = FakeTypes.Declare(typeof(FakeView), typeof(ITextViewSnapshot));
    private readonly TextPosition caret;

    public FakeView(ITextDocumentSnapshot document, int caret)
    {
        Document = document;
        this.caret = new TextPosition(document, caret);
    }

    public virtual ITextDocumentSnapshot Document { get; }

    public virtual Selection Selection => new(caret, caret, caret);

    public virtual IReadOnlyList<Selection> Selections => [Selection];

    public virtual Uri Uri => Document.Uri;

    public virtual string FilePath => Uri.LocalPath;

    public virtual TextViewContract RpcContract => new() { Document = Document.RpcContract };

    public static ITextViewSnapshot Create(ITextDocumentSnapshot document, int caret) => (ITextViewSnapshot)Activator.CreateInstance(_type, document, caret)!;

    public virtual Task<EditorOptionValue<T>> GetOptionValueAsync<T>(TextDocumentOption<T> option, CancellationToken cancellationToken) => throw new NotSupportedException();

    public virtual Task<EditorOptionValue<T>> GetOptionValueAsync<T>(TextViewOption<T> option, CancellationToken cancellationToken) => throw new NotSupportedException();

    public virtual ITextViewEditor AsEditable(IEditBatch batch) => throw new NotSupportedException();

    public virtual ITextViewEditor CreateEditor(IEditBatch batch) => throw new NotSupportedException();

    public virtual void Dispose() => GC.SuppressFinalize(this);
}

/// <summary>Makes a class that has the members of an interface also declare it, when the compiler cannot because a member is internal.</summary>
internal static class FakeTypes
{
    public static Type Declare(Type members, Type contract)
    {
        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName($"{members.Name}s"), AssemblyBuilderAccess.Run);
        TypeBuilder type = assembly.DefineDynamicModule("Fakes").DefineType(contract.Name, TypeAttributes.Public, members, [contract]);
        ConstructorInfo inherited = members.GetConstructors()[0];
        Type[] parameters = [.. inherited.GetParameters().Select(item => item.ParameterType)];
        ILGenerator code = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, parameters).GetILGenerator();
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Ldarg_1);
        code.Emit(OpCodes.Ldarg_2);
        code.Emit(OpCodes.Call, inherited);
        code.Emit(OpCodes.Ret);
        return type.CreateType();
    }
}
