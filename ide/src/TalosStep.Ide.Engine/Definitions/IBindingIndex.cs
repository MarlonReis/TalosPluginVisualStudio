using System.Collections.Generic;
using System.Threading;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>The step definitions of one project.</summary>
public interface IBindingIndex
{
    /// <summary>The result of the last update.</summary>
    BindingSnapshot Current { get; }

    /// <summary>
    /// Parses only the changed files and replaces <see cref="Current"/>. When it is canceled, <see cref="Current"/> stays as it was and
    /// the same changes can be sent again.
    /// </summary>
    BindingSnapshot Update(IReadOnlyCollection<SourceChange> changes, CancellationToken cancellationToken);
}

/// <summary>The new text of one C# file, or null when the file does not exist any more.</summary>
public sealed record SourceChange(string Path, string? Text);
