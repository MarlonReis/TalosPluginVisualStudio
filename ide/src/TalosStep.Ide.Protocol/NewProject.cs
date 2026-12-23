using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TalosStep.Ide.Protocol;

/// <summary>The answers of the user in the new project dialog.</summary>
public sealed class NewProjectRequest
{
    public required string Name { get; init; }

    /// <summary>Absolute path of the folder that will hold the folder of the project.</summary>
    public required string Folder { get; init; }

    /// <summary>Absolute path of the <c>.exe</c> file to test.</summary>
    public required string Application { get; init; }

    public required string WindowTitle { get; init; }

    public bool ScreenshotOnFailure { get; init; }

    public bool VideoOnFailure { get; init; }

    public bool SampleFeature { get; init; }

    public bool Lifecycle { get; init; }
}

/// <summary>Why a project was not created.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NewProjectProblem>))]
public enum NewProjectProblem
{
    /// <summary>The name cannot be used for a folder and a namespace.</summary>
    Name,

    /// <summary>The folder is not an absolute path.</summary>
    Folder,

    /// <summary>The folder of the project already has something in it.</summary>
    FolderInUse,

    /// <summary>The application is not an existing <c>.exe</c> file with an absolute path.</summary>
    Application,
    WindowTitle,

    /// <summary>The template did not create the project. The output says why.</summary>
    Template,

    /// <summary>The files could not be written.</summary>
    Disk,
}

/// <summary>The new project, or the reasons why there is none.</summary>
public sealed class NewProjectResult
{
    public required IReadOnlyList<NewProjectProblem> Problems { get; init; }

    public string? ProjectFile { get; init; }

    /// <summary>The sample feature, or null when the user did not ask for it.</summary>
    public string? FeatureFile { get; init; }

    /// <summary>What the template command wrote. It is only for the user, never for a log.</summary>
    public string Output { get; init; } = string.Empty;
}

/// <summary>The titles of the open windows.</summary>
public sealed class WindowListResult
{
    public required IReadOnlyList<string> Titles { get; init; }
}

/// <summary>A request without data.</summary>
public sealed class EmptyRequest;
