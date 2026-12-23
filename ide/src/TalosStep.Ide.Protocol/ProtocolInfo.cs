namespace TalosStep.Ide.Protocol;

/// <summary>Constants shared by the extension and the helper process.</summary>
public static class ProtocolInfo
{
    /// <summary>
    /// The version of the extension. Both programs come in the same package, so there is one version for the extension and for the messages.
    /// A test compares it with <c>Directory.Build.props</c> and with the manifest of the package.
    /// </summary>
    public const string Version = "0.1.0";

    public const string InitializeMethod = "initialize";
    public const string ListFeaturesMethod = "features/list";
    public const string AnalyzeFeatureMethod = "features/analyze";
    public const string ListBindingsMethod = "bindings/list";
    public const string MatchStepsMethod = "steps/match";
    public const string ChangeDocumentsMethod = "documents/change";
    public const string CloseProjectMethod = "projects/close";
    public const string ListUsagesMethod = "usages/list";
    public const string ListResultsMethod = "results/list";
    public const string RenameSentenceMethod = "sentences/rename";

    /// <summary>Explains the values of a settings file.</summary>
    public const string ReadSettingsMethod = "settings/read";

    /// <summary>Changes some values of a settings file.</summary>
    public const string SaveSettingsMethod = "settings/save";

    /// <summary>Creates a test project.</summary>
    public const string CreateProjectMethod = "projects/create";

    /// <summary>Removes a project that this session created and that could not be added to the solution.</summary>
    public const string DiscardProjectMethod = "projects/discard";

    /// <summary>Lists the cases of a project with their last results.</summary>
    public const string ListCasesMethod = "cases/list";

    /// <summary>The start of the name of each method about runs.</summary>
    public const string RunMethods = "runs/";

    /// <summary>Puts a run in the queue.</summary>
    public const string StartRunMethod = "runs/start";

    /// <summary>Stops a run, or takes it out of the queue.</summary>
    public const string StopRunMethod = "runs/stop";

    /// <summary>Waits for a change in the runs.</summary>
    public const string RunChangesMethod = "runs/changes";

    /// <summary>Lists the titles of the open windows.</summary>
    public const string ListWindowsMethod = "windows/list";

    /// <summary>Lists the AutomationIds that the suites mask.</summary>
    public const string ListMasksMethod = "masks/list";

    /// <summary>Writes the code of a recording.</summary>
    public const string WriteTestMethod = "tests/write";

    /// <summary>Makes the edits for the code that the user accepted.</summary>
    public const string InsertTestMethod = "tests/insert";

    /// <summary>Makes the edit for one command at the cursor.</summary>
    public const string InsertCommandMethod = "commands/insert";

    /// <summary>Reads the evidence of one attempt.</summary>
    public const string ReadEvidenceMethod = "evidence/read";

    /// <summary>Compares one attempt with the last one that passed.</summary>
    public const string CompareEvidenceMethod = "evidence/compare";

    /// <summary>Lists the evidence that can be deleted.</summary>
    public const string ListEvidenceMethod = "evidence/list";

    /// <summary>Deletes the evidence that the user confirmed.</summary>
    public const string DeleteEvidenceMethod = "evidence/delete";

    // The inspector process answers the methods below.
    public const string ScreenWindowsMethod = "screen/windows";
    public const string ScreenChildrenMethod = "screen/children";
    public const string InspectMethod = "screen/inspect";
    public const string TestSelectorMethod = "screen/test";
    public const string HighlightMethod = "screen/highlight";

    /// <summary>Waits until the user chooses a control on the screen.</summary>
    public const string PickMethod = "screen/pick";
    public const string PictureMethod = "screen/picture";

    /// <summary>Takes one picture out of a recording.</summary>
    public const string FrameMethod = "video/frame";

    /// <summary>Marks what changed between two pictures.</summary>
    public const string DifferenceMethod = "video/difference";
    public const string StartRecordingMethod = "recording/start";
    public const string ReadRecordingMethod = "recording/read";
    public const string StopRecordingMethod = "recording/stop";
    public const string AddCheckMethod = "recording/check";

    /// <summary>Returns the text of one step, because the user asked for it.</summary>
    public const string IncludeValueMethod = "recording/value";

    public const string ApiMode = "api";
    public const string LspMode = "lsp";

    /// <summary>Option of the <c>lsp</c> mode: the folders whose projects MSBuild may evaluate, as in <see cref="InitializeRequest.TrustedFolders"/>.</summary>
    public const string TrustOption = "--trusted-folders";

    public const string PipeOption = "--pipe";
    public const string ParentProcessOption = "--parent-pid";
}
