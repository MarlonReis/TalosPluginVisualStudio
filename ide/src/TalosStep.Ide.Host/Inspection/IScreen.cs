using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Inspection;

/// <summary>
/// The screen of the user. It has no method that sends input to an application. Every method except <see cref="PickAsync"/> runs on the
/// thread of <see cref="IScreenWorker"/>.
/// </summary>
internal interface IScreen
{
    IReadOnlyList<ScreenWindow> ListWindows();

    ScreenChildrenResult ListChildren(string window, string? parent);

    /// <summary>Returns null when the control does not exist any more.</summary>
    ControlDetail? Read(string window, string control);

    /// <summary>Searches with the code of the framework.</summary>
    SelectorResult Find(string window, string selector, IReadOnlyList<ScreenScope> scopes);

    void Highlight(string window, IReadOnlyList<string> controls);

    /// <summary>Returns null when a private field cannot be covered with certainty.</summary>
    byte[]? TakePicture(PictureRequest request);

    /// <summary>Reads the value for a check that the user asked for. Returns null for a password.</summary>
    string? ReadValue(string window, string control);

    /// <summary>Shows a notice on the window and reports what happens in it until the result is disposed. It can be disposed twice.</summary>
    IDisposable Record(string window, ScreenRecorder recorder);

    /// <summary>Waits until the user chooses a control, or presses Esc.</summary>
    Task<string?> PickAsync(string window, CancellationToken cancellationToken);
}

/// <summary>Runs calls to UI Automation one at a time on their own thread.</summary>
internal interface IScreenWorker
{
    Task<T> InvokeAsync<T>(Func<T> action, CancellationToken cancellationToken);
}
