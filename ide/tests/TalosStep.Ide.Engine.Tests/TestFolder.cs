using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>A temporary folder that a test deletes at the end.</summary>
internal sealed class TestFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("talosstep-ide-").FullName;

    /// <summary>The TalosStep repository that the tests were built against.</summary>
    public static string Repository { get; } = typeof(TestFolder).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "TalosStepRoot").Value!;

    /// <summary>The option that trusts every folder.</summary>
    public static string Everything { get; } = string.Join(';', Environment.GetLogicalDrives());

    /// <summary>The folder of the project that makes the VSIX.</summary>
    public static string InProc { get; } = typeof(TestFolder).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "InProcFolder").Value!;

    public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public string Write(string relative, string text)
    {
        string path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
