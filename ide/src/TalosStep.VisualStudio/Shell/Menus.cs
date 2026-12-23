using System;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace TalosStep.VisualStudio.Shell;

internal static class Menus
{
    [VisualStudioContribution]
    public static MenuConfiguration TalosStepMenu => new("%TalosStep.Menu.DisplayName%")
    {
        // guidSHLMainMenu and IDG_VS_MM_TOOLSADDINS, from vsshlids.h: the main menu bar.
        Placements = [CommandPlacement.VsctParent(new Guid("d309f791-903f-11d0-9efc-00a0c911004f"), id: 0x0104, priority: 0x0900)],
        Children =
        [
            MenuChild.Command<OpenCasesCommand>(),
            MenuChild.Command<OpenRunCommand>(),
            MenuChild.Command<OpenEvidenceCommand>(),
            MenuChild.Command<OpenInspectorCommand>(),
            MenuChild.Command<OpenRecorderCommand>(),
            MenuChild.Command<RunHereCommand>(),
            MenuChild.Command<DebugHereCommand>(),
            MenuChild.Command<RunAllCommand>(),
            MenuChild.Command<RunFailedCommand>(),
            MenuChild.Command<StopRunCommand>(),
            MenuChild.Separator,
            MenuChild.Command<NewProjectCommand>(),
            MenuChild.Command<SettingsCommand>(),
            MenuChild.Separator,
            MenuChild.Command<FindUsagesCommand>(),
            MenuChild.Command<GoToGherkinCommand>(),
            MenuChild.Command<RenameSentenceCommand>(),
            MenuChild.Separator,
            MenuChild.Command<RestartCommand>(),
            MenuChild.Separator,
            MenuChild.Command<AboutCommand>(),
        ],
    };

    /// <summary>The TalosStep toolbar. The user turns it on in View > Toolbars.</summary>
    [VisualStudioContribution]
    public static ToolbarConfiguration TalosStepToolbar => new("%TalosStep.Toolbar.DisplayName%")
    {
        Children =
        [
            ToolbarChild.Command<RunHereCommand>(),
            ToolbarChild.Command<DebugHereCommand>(),
            ToolbarChild.Command<RunAllCommand>(),
            ToolbarChild.Command<RunFailedCommand>(),
            ToolbarChild.Command<StopRunCommand>(),
            ToolbarChild.Separator,
            ToolbarChild.Command<OpenCasesCommand>(),
            ToolbarChild.Command<OpenRunCommand>(),
        ],
    };
}
