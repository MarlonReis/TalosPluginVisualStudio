using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine.Creation;
using TalosStep.Ide.Host.Processes;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Creation;

/// <summary>
/// Creates a test project with <c>dotnet new</c> and the template package of the extension. The command runs in a temporary folder, so
/// this class knows every file that it adds to the folder of the user and can take back only those.
/// </summary>
internal sealed class ProjectCreator(IToolRunner tools, string dotnet, string package)
{
    private const string Template = "talosstep-uitest";

    private readonly Lock gate = new();
    private readonly Dictionary<string, CreatedProject> projects = [];

    /// <summary>The package that is published next to this program.</summary>
    public static string ShippedPackage { get; } = Path.Combine(AppContext.BaseDirectory, "Templates", "TalosStep.Templates.nupkg");

    public async Task<NewProjectResult> CreateAsync(NewProjectRequest request, CancellationToken cancellationToken)
    {
        ImmutableArray<NewProjectProblem> problems = NewProjectRules.Check(request);
        if (problems.Length > 0)
        {
            return new NewProjectResult { Problems = problems };
        }

        StringBuilder output = new();
        string work = Directory.CreateTempSubdirectory("talosstep-new-").FullName;
        CreatedProject created = new();
        try
        {
            string source = Path.Combine(work, "project");

            // A private store keeps the templates of the user as they are.
            string[] store = ["--debug:custom-hive", Path.Combine(work, "store")];
            bool isCreated = await RunAsync(["new", "install", package, .. store]).ConfigureAwait(false)
                && await RunAsync(["new", Template, .. store, "--no-update-check", .. Options(request, source)]).ConfigureAwait(false);
            if (!isCreated)
            {
                return Failure(NewProjectProblem.Template);
            }

            string target = NewProjectRules.FolderOf(request);
            created.CopyFrom(source, target, cancellationToken);
            string project = Path.Combine(target, request.Name + ".csproj");
            lock (gate)
            {
                projects[project] = created;
            }

            return new NewProjectResult
            {
                Problems = [],
                ProjectFile = project,
                FeatureFile = created.Files.FirstOrDefault(file => file.EndsWith(".feature", StringComparison.OrdinalIgnoreCase)),
                Output = output.ToString(),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            created.Remove();
            output.AppendLine(exception.Message);
            return Failure(NewProjectProblem.Disk);
        }
        catch (OperationCanceledException)
        {
            created.Remove();
            throw;
        }
        finally
        {
            RemoveQuietly(work);
        }

        async Task<bool> RunAsync(string[] arguments) =>
            await tools.RunAsync(new ToolCommand(dotnet, arguments, work), line => output.AppendLine(line), cancellationToken).ConfigureAwait(false) == 0;

        NewProjectResult Failure(NewProjectProblem problem) => new() { Problems = [problem], Output = output.ToString() };
    }

    /// <summary>
    /// Takes back a project of this session that could not be added to the solution. Files that changed since then stay.
    /// </summary>
    /// <returns>False when this session did not create the project.</returns>
    public bool Discard(string projectFile)
    {
        CreatedProject? created;
        lock (gate)
        {
            projects.Remove(projectFile, out created);
        }

        created?.Remove();
        return created is not null;
    }

    private static string[] Options(NewProjectRequest request, string folder) =>
    [
        // One argument for each option and its value, so a value that starts with a dash is still a value.
        "--name=" + request.Name,
        "--output=" + folder,
        "--application=" + request.Application,
        "--windowTitle=" + request.WindowTitle,
        Flag("screenshotOnFailure", request.ScreenshotOnFailure),
        Flag("videoOnFailure", request.VideoOnFailure),
        Flag("sampleFeature", request.SampleFeature),
        Flag("lifecycle", request.Lifecycle),
    ];

    private static string Flag(string name, bool value) => $"--{name}={(value ? "true" : "false")}";

    private static void RemoveQuietly(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Another program, such as an antivirus, can hold a temporary file. The system removes it later.
        }
    }

    /// <summary>The files and folders that one creation added, in order.</summary>
    private sealed class CreatedProject
    {
        private readonly List<string> folders = [];
        private readonly List<(string Path, DateTime Written)> files = [];

        public IEnumerable<string> Files => files.Select(file => file.Path);

        public void CopyFrom(string source, string target, CancellationToken cancellationToken)
        {
            Create(target);
            foreach (string folder in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                Create(Path.Combine(target, Path.GetRelativePath(source, folder)));
            }

            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(target, Path.GetRelativePath(source, file));

                // It never replaces a file that appeared meanwhile.
                File.Copy(file, path, overwrite: false);
                files.Add((path, File.GetLastWriteTimeUtc(path)));
            }
        }

        public void Remove()
        {
            try
            {
                foreach ((string path, DateTime written) in files.Where(file => File.GetLastWriteTimeUtc(file.Path) == file.Written))
                {
                    File.Delete(path);
                }

                foreach (string folder in Enumerable.Reverse(folders).Where(folder => !Directory.EnumerateFileSystemEntries(folder).Any()))
                {
                    Directory.Delete(folder);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // What another program holds or removed stays as it is.
            }
        }

        private void Create(string folder)
        {
            // Parent folders that do not exist also belong to this creation.
            Stack<string> missing = new();
            for (string? current = folder; current is not null && !Directory.Exists(current); current = Path.GetDirectoryName(current))
            {
                missing.Push(current);
            }

            foreach (string path in missing)
            {
                Directory.CreateDirectory(path);
                folders.Add(path);
            }
        }
    }
}
