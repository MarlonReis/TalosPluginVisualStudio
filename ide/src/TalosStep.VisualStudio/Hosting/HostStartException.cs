using System;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>The helper process ended or stopped answering while it was starting. A new attempt can work.</summary>
internal sealed class HostStartException(string message, Exception? inner = null) : Exception(message, inner);
