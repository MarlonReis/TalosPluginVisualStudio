using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Creation;

/// <summary>Checks the answers of the new project dialog before any file is written.</summary>
public static class NewProjectRules
{
    private const int LongestName = 100;

    /// <summary>Every part must also be a C# name, because the name becomes the namespace.</summary>
    private static readonly Regex _name = new(@"\A[\p{L}_][\p{L}\p{Nd}_-]*(\.[\p{L}_][\p{L}\p{Nd}_-]*)*\z", RegexOptions.CultureInvariant);

    private static readonly Regex _device = new(@"\A(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|\z)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static ImmutableArray<NewProjectProblem> Check(NewProjectRequest request)
    {
        bool isNameValid = request.Name.Length <= LongestName && _name.IsMatch(request.Name) && !_device.IsMatch(request.Name);
        bool isFolderValid = Path.IsPathFullyQualified(request.Folder) && !File.Exists(request.Folder);
        TalosStep.Settings settings = new() { Application = request.Application, MainWindow = request.WindowTitle };
        List<NewProjectProblem> problems = [];
        Add(!isNameValid, NewProjectProblem.Name);
        Add(!isFolderValid, NewProjectProblem.Folder);
        Add(isNameValid && isFolderValid && IsInUse(FolderOf(request)), NewProjectProblem.FolderInUse);
        Add(!SettingFields.Application.Accepts(settings), NewProjectProblem.Application);
        Add(!SettingFields.MainWindow.Accepts(settings), NewProjectProblem.WindowTitle);
        return [.. problems];

        void Add(bool isWrong, NewProjectProblem problem)
        {
            if (isWrong)
            {
                problems.Add(problem);
            }
        }
    }

    /// <summary>The folder that the project gets.</summary>
    public static string FolderOf(NewProjectRequest request) => Path.Combine(request.Folder, request.Name);

    private static bool IsInUse(string path) => File.Exists(path) || (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any());
}
