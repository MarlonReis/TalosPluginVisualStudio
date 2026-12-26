using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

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

    /// <summary>True when a process that a script started has ended, or ends in a moment.</summary>
    public static bool HasEnded(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.WaitForExit(5000);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    /// <summary>Windows keeps the folder of an ended process for a moment, so this tries for five seconds before it fails.</summary>
    public void Dispose()
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (IOException) when (clock.Elapsed < TimeSpan.FromSeconds(5))
            {
                Thread.Sleep(50);
            }
        }
    }
}
