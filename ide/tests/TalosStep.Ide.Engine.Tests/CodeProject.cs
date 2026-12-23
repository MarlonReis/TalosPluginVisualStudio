using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Workspace;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>A project whose C# must compile. The code is compiled against the real packages and can run a case.</summary>
internal sealed class CodeProject : IDisposable
{
    private static readonly MetadataReference[] _references =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)),
    ];

    private readonly EditorProject project = new();
    private readonly AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();
    private readonly List<string> sources = [];

    public CodeProject() => File.Delete(project.Folder.PathOf("P/AppSteps.cs"));

    public string ProjectFile => project.ProjectFile;

    public string PathOf(string name) => project.Folder.PathOf("P/" + name);

    public string Write(string name, string text)
    {
        string path = project.Write(name, text);
        if (name.EndsWith(".cs", StringComparison.Ordinal) && !sources.Contains(path))
        {
            sources.Add(path);
        }

        workspace.Refresh(path);
        return path;
    }

    public async Task<ProjectSnapshot> ReadAsync(CancellationToken cancellationToken) => await workspace.ReadAsync(ProjectFile, cancellationToken);

    /// <summary>Writes the change on disk, as an editor does after the user accepts it, and returns the whole new text.</summary>
    public string Apply(FileChange change)
    {
        string text = Edit(change);
        Write(Path.GetRelativePath(project.Folder.PathOf("P"), change.Path), text);
        return text;
    }

    public static string Edit(FileChange change)
    {
        string original = change.Original ?? string.Empty;
        string text = original;
        foreach (TextChange item in change.Changes.Reverse())
        {
            text = text[..EditorProject.OffsetOf(original, item.Range.Start)] + item.NewText + text[EditorProject.OffsetOf(original, item.Range.End)..];
        }

        return text;
    }

    /// <summary>Compiles every C# file. Warnings count, because many projects treat them as errors.</summary>
    public Assembly Compile()
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Generated" + Guid.NewGuid().ToString("N"),
            sources.Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path)),
            _references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using MemoryStream stream = new();
        string[] problems = [.. compilation.Emit(stream).Diagnostics.Where(item => item.Severity >= DiagnosticSeverity.Warning).Select(item => item.ToString())];
        Assert.AreEqual(string.Empty, string.Join('\n', problems));
        return Assembly.Load(stream.ToArray());
    }

    /// <summary>Runs one case with the registry that a static method returns.</summary>
    public static Task RunAsync<T>(Assembly assembly, string type, string feature, string caseId)
        where T : new() => RunAsync((Bindings<T>)assembly.GetType(type, throwOnError: true)!.GetMethod("Create")!.Invoke(null, null)!, new T(), feature, caseId);

    /// <summary>Runs one case when the context is a type of the generated code.</summary>
    public static Task RunAsync(Assembly assembly, string type, string context, string feature, string caseId)
    {
        object registry = assembly.GetType(type, throwOnError: true)!.GetMethod("Create")!.Invoke(null, null)!;
        Type world = assembly.GetType(context, throwOnError: true)!;
        return (Task)typeof(CodeProject).GetMethod(nameof(RunCaseAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(world).Invoke(null, [registry, Activator.CreateInstance(world), feature, caseId])!;
    }

    public void Dispose() => project.Dispose();

    private static Task RunCaseAsync<T>(Bindings<T> registry, T world, string feature, string caseId) => RunAsync(registry, world, feature, caseId);

    private static Task RunAsync<T>(Bindings<T> registry, T world, string feature, string caseId) =>
        registry.Bind(FeatureReader.Read(feature).Single(item => item.Id == caseId)).RunAsync(world, CancellationToken.None);
}
