using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace TalosStep.Ide.Host.Creation;

/// <summary>Lists the main window of each program, so that the user can pick a title instead of typing it.</summary>
internal static class WindowTitles
{
    /// <summary>Only Windows has titles. Other systems give an empty list.</summary>
    public static IReadOnlyList<string> Read() => Read(Process.GetProcesses(), process => process.MainWindowTitle);

    internal static IReadOnlyList<string> Read(IEnumerable<Process> processes, Func<Process, string> title)
    {
        List<string> titles = [];
        foreach (Process process in processes)
        {
            using (process)
            {
                try
                {
                    titles.Add(title(process));
                }
                catch (InvalidOperationException)
                {
                    // The program ended meanwhile.
                }
            }
        }

        return [.. titles.Where(text => !string.IsNullOrWhiteSpace(text)).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase)];
    }
}
