using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Shell;

/// <summary>What happened to a project that had to enter the solution.</summary>
internal enum ProjectAddition
{
    Added,
    NoSolution,
    Failed,
}

/// <summary>The parts of Visual Studio that the screens use. A test replaces them.</summary>
internal interface IShell
{
    /// <summary>Shows a message with one button.</summary>
    Task TellAsync(string message, CancellationToken cancellationToken);

    /// <summary>Asks a question. Closing it is the same as <paramref name="no"/>.</summary>
    Task<bool> AskAsync(string message, string yes, string no, CancellationToken cancellationToken);

    /// <summary>Lets the user pick one text, or returns null.</summary>
    Task<string?> ChooseAsync(string message, IReadOnlyList<string> choices, CancellationToken cancellationToken);

    /// <summary>Lets the user pick a program, or returns null.</summary>
    Task<string?> PickProgramAsync(CancellationToken cancellationToken);

    /// <summary>Lets the user pick a folder, or returns null.</summary>
    Task<string?> PickFolderAsync(CancellationToken cancellationToken);

    /// <summary>Opens a file in the text editor. Lines and columns start at 1.</summary>
    Task OpenAsync(string path, int line, int column, CancellationToken cancellationToken);

    Task<ProjectAddition> AddProjectAsync(string projectFile, CancellationToken cancellationToken);

    /// <summary>The project files of the solution that use TalosStep.</summary>
    Task<IReadOnlyList<string>> ListTestProjectsAsync(CancellationToken cancellationToken);

    /// <summary>Changes files in one step, so one undo brings all of them back.</summary>
    Task<bool> ApplyAsync(IReadOnlyList<FileEditInfo> files, CancellationToken cancellationToken);

    /// <summary>Shows a picture in its own window. It goes from memory to memory, never to the disk.</summary>
    Task ShowPictureAsync(string title, string description, byte[] png, CancellationToken cancellationToken);

    /// <summary>Opens the evidence window.</summary>
    Task ShowEvidenceAsync(CancellationToken cancellationToken);

    /// <summary>Opens a folder or a recording in the program that Windows has for it.</summary>
    Task OpenExternalAsync(string path, CancellationToken cancellationToken);

    /// <summary>Puts a text in the clipboard.</summary>
    Task CopyAsync(string text, CancellationToken cancellationToken);

    /// <summary>Explains a failure and offers to restart the helper process.</summary>
    Task ReportAsync(Exception exception, CancellationToken cancellationToken);
}
