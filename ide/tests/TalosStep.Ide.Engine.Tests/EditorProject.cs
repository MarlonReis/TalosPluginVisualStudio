using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Workspace;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>A project on disk with one feature under test.</summary>
internal sealed class EditorProject : IDisposable
{
    /// <summary>A comment that all features can use to mark the cursor.</summary>
    public const char Cursor = '\u2588';

    public TestFolder Folder { get; } = new();

    public string ProjectFile => Folder.PathOf("P/P.csproj");

    public EditorProject()
    {
        Folder.Write("P/P.csproj", "<Project><ItemGroup><PackageReference Include=\"TalosStep\" /></ItemGroup></Project>");
        Folder.Write("P/AppSteps.cs", "class AppContext { public void Run(string text) { } }");
    }

    public string Write(string name, string text) => Folder.Write("P/" + name, text);

    /// <summary>Writes a suite class with its own registry. Each definition is one line of C#, starting on line 5.</summary>
    public string WriteSuite(string name, params string[] definitions) => Write(name + "FeatureTests.cs",
        $$"""
        partial class {{name}}FeatureTests
        {
            object Bind(ScenarioCase item) =>
                new Bindings<AppContext>()
                    {{string.Join("\n            ", definitions)}}
                    .Bind(item);
        }
        """);

    public Task<ProjectSnapshot> ReadAsync(CancellationToken cancellationToken) =>
        AnalysisWorkspace.CreateDefault().ReadAsync(ProjectFile, cancellationToken);

    public void Dispose() => Folder.Dispose();

    /// <summary>The text inside a range of the editor, which only ends lines at CR and LF.</summary>
    public static string TextIn(string text, TextRange range) => text[OffsetOf(text, range.Start)..OffsetOf(text, range.End)];

    public static int OffsetOf(string text, TextPosition position)
    {
        List<int> starts = [0];
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] == '\n' || (text[index] == '\r' && (index + 1 == text.Length || text[index + 1] != '\n')))
            {
                starts.Add(index + 1);
            }
        }

        return starts[position.Line] + position.Character;
    }

    /// <summary>Removes the cursor mark and returns its place.</summary>
    public static (string Text, TextPosition Position) ReadCursor(string marked)
    {
        int offset = marked.IndexOf(Cursor, StringComparison.Ordinal);
        string before = marked[..offset];
        int line = before.Split('\n').Length - 1;
        return (marked.Remove(offset, 1), new TextPosition(line, before.Length - (before.LastIndexOf('\n') + 1)));
    }
}
