#pragma warning disable VSEXTPREVIEW_SETTINGS // The settings API is a preview in 17.14. docs/architecture.md records the risk.
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Settings;

namespace TalosStep.VisualStudio.InProc;

/// <summary>
/// The options of the editor. They are declared here because the 17.14 build cannot merge the settings of the other component. That one
/// reads them by the identifiers in <c>EditorOptions</c>.
/// </summary>
internal static class EditorSettingDefinitions
{
    [VisualStudioContribution]
    internal static SettingCategory Category { get; } = new("talosStep", "%TalosStep.Settings.DisplayName%");

    [VisualStudioContribution]
    internal static Setting.Boolean EditorEnabled { get; } =
        new("editorEnabled", "%TalosStep.Settings.Editor.DisplayName%", Category, defaultValue: true)
        {
            Description = "%TalosStep.Settings.Editor.Description%",
        };

    [VisualStudioContribution]
    internal static Setting.String TrustedFolders { get; } =
        new("trustedFolders", "%TalosStep.Settings.Trust.DisplayName%", Category, defaultValue: "")
        {
            Description = "%TalosStep.Settings.Trust.Description%",
        };

    [VisualStudioContribution]
    internal static Setting.Boolean LensOnMethod { get; } =
        new("lensOnMethod", "%TalosStep.Settings.Lens.DisplayName%", Category, defaultValue: false)
        {
            Description = "%TalosStep.Settings.Lens.Description%",
        };

    [VisualStudioContribution]
    internal static Setting.Boolean WarnBeforeRun { get; } =
        new("warnBeforeRun", "%TalosStep.Settings.RunWarning.DisplayName%", Category, defaultValue: true)
        {
            Description = "%TalosStep.Settings.RunWarning.Description%",
        };

    [VisualStudioContribution]
    internal static Setting.Boolean ExplainBreakpoints { get; } =
        new("explainBreakpoints", "%TalosStep.Settings.Breakpoints.DisplayName%", Category, defaultValue: true)
        {
            Description = "%TalosStep.Settings.Breakpoints.Description%",
        };

    [VisualStudioContribution]
    internal static Setting.Boolean KeepPassingVideo { get; } =
        new("keepPassingVideo", "%TalosStep.Settings.KeepVideo.DisplayName%", Category, defaultValue: false)
        {
            Description = "%TalosStep.Settings.KeepVideo.Description%",
        };
}
