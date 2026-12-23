# TalosStep extension for Visual Studio

One VSIX supports Visual Studio 2022 17.14 and Visual Studio 2026 (18.x). It uses only APIs that exist in 17.14.

```text
devenv.exe
  TalosStep.VisualStudio.InProc   .NET Framework   services that only exist inside devenv.exe, colors, settings
        | brokered service
extension host of Visual Studio
  TalosStep.VisualStudio          vs17_14          menu, prompts, output channel, supervisor, editor client, code information
        | JSON-RPC over a named pipe ("api"), LSP over the standard streams ("lsp")
  TalosStep.Ide.Host              net10.0          modes "lsp" and "api"
        |
  TalosStep.Ide.Engine            net10.0          logic, without Visual Studio and without Windows
        | project reference
  TalosStep.Gherkin, TalosStep.Core
```

`TalosStep.Ide.Protocol` (`net8.0`) holds the messages shared by the extension and the helper process.

`TalosStep.Ide.Platform` (`net10.0`) has the calls that are different on each system: the list of processes, the request to stop one, and the group of processes of a run. Each system runs only its own side, so its coverage and its mutation score need the results of more than one system.

## Process limits

| Limit | Rule |
|---|---|
| devenv.exe | Never loads a `net10.0` assembly. It only offers `IVisualStudioInfoService`, which returns the release version. |
| Extension host | Runs on .NET 8 or later. It has no engine code. It starts and ends the helper process. |
| Helper process | Started with `dotnet TalosStep.Ide.Host.dll <mode>`. Logs go to the error stream. |
| `src/` packages | Never reference anything in `ide/` or in Visual Studio. |

## Helper process

- **Start.** `IHostConnection` starts the process on the first request for a solution that references TalosStep. Before that, `dotnet --list-runtimes` must report `Microsoft.NETCore.App 10.x`.
- **Pipe.** The name has 128 random bits. Both sides use `CurrentUserOnly`.
- **Handshake.** `initialize` carries the protocol version and the solution folder. Another version fails with code `-32050` and a message that tells the user to reinstall the extension.
- **Restart.** After a crash, the next request starts a new process. The limit is three restarts in five minutes. Then the connection stays stopped until the user chooses **Restart TalosStep**.
- **End.** The process ends when the pipe closes, when the parent process ends, or after 30 seconds without a client. The extension closes the pipe and waits two seconds. Then it ends the process through the handle that it got when it started it, so it can never end another process.

## Analysis engine

`TalosStep.Ide.Engine` answers questions about feature files and step definitions. It never compiles, loads or runs the user's project.

```text
.feature --> FeatureAnalyzer --> FeatureDocument --+
             reader of TalosStep.Gherkin           +--> StepMatcher --> one result for each step
.cs      --> BindingIndex    --> registries -------+
             symbols and constants of Roslyn
```

| Contract | Role |
|---|---|
| `IFeatureAnalyzer` | Turns one text into an immutable `FeatureDocument`: tree, last valid tree, cases and problems |
| `ICaseCatalog` | Lists cases and finds IDs that repeat in different files |
| `IBindingIndex` | Holds the registries of each target framework and updates them after a change |
| `IStepMatcher` | Applies the rule of the framework: exactly one definition |
| `IProjectLoader` | Finds the files of a project |

### Methods of the `api` mode

| Method | Request | Answer |
|---|---|---|
| `initialize` | `InitializeRequest`. `TrustedFolders` is optional and empty by default | `InitializeResult` |
| `features/list` | `ProjectRequest` | Features, cases, problems and repeated IDs |
| `features/analyze` | `FeatureRequest`, with the text of the editor or without it | Cases and problems of one feature |
| `bindings/list` | `ProjectRequest` | Registries and definitions of each target framework |
| `steps/match` | `FeatureRequest` | The definition of each step, or the reason why it has none |
| `documents/change` | `ChangeDocumentsRequest` | Notes that files changed in the editor or on disk |
| `projects/close` | `ProjectRequest` | Releases the memory of a project |
| `usages/list` | `FileRequest`, a C# file | Its definitions, each with the cases and steps that use it |
| `results/list` | `FileRequest`, a feature file | The last result of the cases that ran. From the history of the runs |
| `settings/read`, `settings/save` | A `talosstep.json` file | Values with their origin, or the reason for the refusal |
| `projects/create`, `projects/discard` | The answers of the dialog | The new files, or the problems |
| `cases/list` | The projects | All cases, without a build |
| `runs/start`, `runs/stop`, `runs/changes` | Cases or a place in a feature. `runs/changes` waits for the next change | State, output, results and live steps |
| `windows/list` | None | Titles of open windows, for the dialog |
| `sentences/rename` | `RenameSentenceRequest` | The edits of all files, or the reason for the refusal |

For the methods with a `ProjectRequest`, the client must send `documents/change` for every change, also for the ones on disk. The methods with a `FileRequest` and `sentences/rename` find the project of the file and watch its folder by themselves (`Navigator`). The version of a path must grow during the whole session.

### More than one problem

The framework stops at the first error. Only for a file that it refuses, `FeatureRecovery` blanks the refused lines, keeps every position and asks the framework again. Then it validates and expands each scenario alone. A problem that a missing line can cause is not reported, and the cases of a damaged scenario are not listed. There is no second parser.

### Files of a project

| Solution | Source of the files | `IsPartial` |
|---|---|---|
| Trusted | `dotnet msbuild -getItem`, without a target, for each target framework. It writes nothing. Package assemblies come from `project.assets.json` | False |
| Not trusted, or MSBuild failed | `.cs` and `.feature` files below the project folder, without `bin`, `obj`, hidden folders and links | True |

Referenced projects are read too when they use TalosStep. The base libraries and `TalosStep.Gherkin` always come from the helper process, so a project that was never restored can be analyzed.

### Registries

Each `new Bindings<T>()` is a registry. The engine follows variables, fields, properties, factory methods and methods that receive or return a registry. The class `<File>FeatureTests` tells which registry a feature uses: the one on which it calls `Bind` or `Resolve`, or else the only one that it names. Without one clear answer, all registries are used and every problem is a warning.

### Changes

A change is only noted when it arrives. The next request applies all of them at once and reads the newest text, so an old analysis cannot replace a newer one. A change inside a method makes the engine read that file again. A change of a declaration or a constant makes it read all relevant files again, but parse only the changed one.

Limits: 8 projects, 10,000 C# files for each project and 4 MB for each file.

## Feature file editor

```text
Visual Studio editor --> TextMate grammar and typing rules   (InProc project, no process)
        | LSP client of Visual Studio
GherkinLanguageServer --> EditorServer --> dotnet TalosStep.Ide.Host.dll lsp [--trusted-folders <list>] [--pipe <name>]
                                             LspServer --> EditorSession --> TalosStep.Ide.Engine/Editor
```

- **Colors** come from `Grammars/gherkin.tmLanguage`, which a `.pkgdef` file registers. They work before the server starts and after it stops.
- **`Engine/Editor`** has all the rules: `ProblemFinder`, `UnusedDefinitions`, `CompletionFinder`, `HoverFinder`, `SymbolFinder` and `TableFormatter`. They use positions in UTF-16 units and lines that end only at CR and LF, as the editor does. The framework also ends a line at other characters, such as U+2028, and `EditorText` converts between both.
- **`LspServer`** only translates messages. The output stream carries nothing but the protocol. Logs go to the error stream and never have text of the user. An exception reaches the client as a type name.
- **`EditorSession`** holds the open files. It validates 300 ms after the last change, and at once after a save. A newer validation makes an older one stop, so an old result is never sent.
- **Projects.** `ProjectLocator` finds the nearest project above the file that references TalosStep, by reading XML and without MSBuild. Files of other projects get no answer. The server watches the folder of each open project, so changes of other programs count too. The text in an editor wins over the one on disk.
- **End.** Closing a file removes its diagnostics. Closing the last feature of a project also removes the ones in C# files, stops the watcher and releases the memory.
- **Failure.** `EditorServer` reports a crash once, with the action **Restart TalosStep**. The editor and the colors keep working.

### Messages of the `lsp` mode

`initialize`, `initialized`, `shutdown`, `exit`, `textDocument/didOpen`, `didChange` (full text), `didSave`, `didClose`, `completion`, `completionItem/resolve`, `hover`, `documentSymbol`, `formatting`, `definition`, `references`, `codeAction`, `prepareRename`, `rename`, `workspace/executeCommand`, `publishDiagnostics` and `$/cancelRequest`.

A message that is not JSON gets the error `-32700`, wrong parameters get `-32602`, and the session continues.

The server sends `workspace/applyEdit`, `window/showMessage` and `window/showMessageRequest`.

### Diagnostics

| Code | Meaning | Severity |
|---|---|---|
| `TSG001` | The reader of the framework refuses the text | Error |
| `TSG002` | The language is not `en` | Error |
| `TSG003` | No definition for the step, or its pattern reached the time limit | Error. Warning when the engine could not read every definition |
| `TSG004` | More than one definition, with all places | Error. Warning when a definition is conditional or the association is uncertain |
| `TSG005` | Case ID blank or repeated, in the file or in the project | Error |
| `TSG006` | Case ID that cannot be a folder name, by `AttemptId.Validate` | Error |
| `TSG007` | Placeholder without a column in the examples | Error |
| `TSG008` | Two files or IDs that give the same class or method | Error |
| `TSG009` | Definition that no step uses, shown in the C# file | Information |

## Navigation and step generation

```text
.feature: F12, Shift+F12, light bulb, F2 --> LSP --> EditingTarget --> StepGenerator, CaseIdSuggester, SentenceRenamer, UsageFinder
.cs:      CodeLens, context menu --> NavigationService --> "api" process --> Navigator --> UsageFinder, SentenceRenamer
.cs text that is not saved --> OpenDocuments --> both processes
```

- **Usages.** `UsageFinder` asks `IStepMatcher`, so a count is always what the framework would run. Each row of an outline is one case.
- **Results.** `ICaseResults` gives the last result of a case. `NoCaseResults` has none, so only the count is shown. Prompt 06 replaces it in `ApiServer`.
- **Unsaved C#.** Visual Studio sends only feature files to a server for feature files. The extension sends the open C# files over a second named pipe, which accepts only `documents/change`. Without it, the server uses the files on disk.
- **Edits.** A code action carries a command and not an edit. It holds a hash of the feature and of the target file. When the user accepts it, the server analyzes the newest texts and makes the edit again. Another hash, path or missing step refuses it with "Try again". Otherwise the server sends one `workspace/applyEdit`.
- **Generated code.** `StepGenerator` finds the end of the `Define` chain with Roslyn and inserts text there, so nothing else in the file moves. The body throws `NotImplementedException`. When the project may not have implicit usings, the names are complete, such as `global::System.NotImplementedException`.
- **Rename.** It is refused for a pattern, a sentence that is not a literal, an uncertain association, an ambiguous step, a step made from a placeholder, an invalid feature, and a new sentence that another definition accepts. The files are listed before anything changes.

### Code information (CodeLens)

| Place | How | Fallback |
|---|---|---|
| Each `Define` in C# | `DefinitionTagger` marks the call with its own kind, and `DefinitionLensProvider` adds the count | The option **Show the usages above the method** uses the method that Visual Studio already marks, with the total. The tooltip has each definition |
| Each scenario | `ScenarioTagger` marks the scenarios. The LSP client of 17.14 does not support `textDocument/codeLens` | None |

The first choice follows the prompt, and the 17.14 API compiles with it. Whether its C# editor also shows them is Pending, so the second one is ready behind the option.

**Run and Debug.** `ScenarioLens` adds both buttons above each scenario. `ScenarioTagger` marks every scenario, also without a result.

### Preview APIs

| API | Used in | Risk |
|---|---|---|
| `VSEXTPREVIEW_LSP` | `GherkinLanguageServer.cs` | Microsoft can change or remove it. The 18.x contract must be checked at each update. Only this file depends on it, and the server itself is standard LSP. |
| `VSEXTPREVIEW_SETTINGS` | `EditorSettings.cs`, `EditorSettingDefinitions.cs` | When the settings cannot be read, the editor stays on and projects are not trusted. |
| `VSEXTPREVIEW_OUTPUTWINDOW` | `OutputLog.cs` | Without it, only the log is lost. |
| `VSEXTPREVIEW_CODELENS`, `VSEXTPREVIEW_TAGGERS` | `DefinitionLens.cs`, `LensTagger.cs`, `ScenarioLens.cs` | Without them the counts are lost. The commands of the context menu do not use them. The tagger base class of current samples has other method names than the one of 17.14, so the 18.x contract must be checked. |

## Runs

```text
TalosStep Cases, margin, CodeLens, menu --> RunCenter --> runs/start --> RunQueue --> CaseRunner --> dotnet build, dotnet test
TalosStep Run <-- LiveModel <-- RunCenter <-- runs/changes <-- RunBoard <-- LiveSession <-- named pipe <-- test program
                                                                              ^-- manifest.json, steps.jsonl
```

- **One at a time.** The tests use the real mouse and keyboard, so `RunQueue` never runs two at once. Nothing is repeated by itself.
- **Command.** `CaseRunner` starts `dotnet` with `ProcessStartInfo.ArgumentList`. The results come from the TRX file. A missing or damaged file is never a success.
- **History.** The last results are in `.vs/TalosStep/`.
- **Stop.** The test program first gets time for its own cleanup. Then the helper process ends only the processes that the run started, by ID and start time.
- **Debug.** The test program waits, and the in-process part attaches the debugger. The limits of `talosstep.json` are raised with environment variables. Limits written in C# cannot be raised, so the user sees where they are.

Suggested shortcuts, which the extension does not assign: `Ctrl+Alt+T, C` for **Cases**, `Ctrl+Alt+T, R` for the run of the case at the cursor, `Ctrl+Alt+T, D` for its debug run and `Ctrl+Alt+T, S` for **Stop**.

### Live view

`LiveSession` creates a pipe with a random name for each run and gives the name to the test program in `TALOSSTEP_EVENTS_PIPE`. The messages are in `docs/architecture.md` of the framework. They have no sentence and no argument, so `CaseOutline` reads the sentences from the feature file and connects them by the line.

| Rule | Reason |
|---|---|
| Events are sorted by `sequence`. A repeated one is ignored | The order of arrival proves nothing |
| Another attempt replaces the old one. A late event of the old one is ignored | A result must belong to one attempt |
| After a lost connection or a gap, the evidence files of the same attempt replace the events | They are the complete record |
| The TRX file decides the result | The live view only explains it |
| `LiveModel` moves the clock of the running step by itself, ten times in a second | No message is needed for it |
| The panel cannot end a process | A process ID can belong to another program by then |

## Inspector and recorder

```text
TalosStep Inspector, TalosStep Recorder --> InspectorService --> named pipe --> TalosStep.Ide.Inspector (net10.0-windows)
                                                                                 UI Automation, read only
                                                                                 locator of TalosStep.Windows
```

- **Own process.** It needs Windows assemblies, and an application that freezes can freeze it. The supervisor and the pipe are the same as the ones of the other helper process. A call that takes too long ends the process, and the user can start it again.
- **Read only.** It never sends the mouse, the keyboard or a UI Automation pattern to the application. A test lists the calls of the compiled assembly. While the user picks a control, a hook takes the click, so the application does not get it.
- **Same answer as the test.** It finds controls with the locator of the framework, which allows it with `InternalsVisibleTo`.
- **Portable part.** `Engine/Inspection` and `Engine/Recorder` have the rules for suggestions, steps and code. They get snapshots and events, so they are tested without Windows.
- **Values.** Typed text stays in the inspector until the user includes it, one field at a time. A password is never read. A picture stays in memory, and a control that must be hidden is covered first.

## Evidence

```text
TalosStep Evidence --> EvidenceModel --> EvidenceService --> evidence/read, evidence/compare --> EvidenceReader, RunHistory
                            |--> inspector: picture of a moment of recording.mp4
                            '--> FrameStore: private copies in %LOCALAPPDATA%\TalosStep\frames
```

- **Reader.** It accepts only the files that `manifest.json` lists, inside the folder, with the right size and signature. It opens them for reading and lets other programs delete them.
- **Comparison.** Steps are aligned by origin, operation, control and order. The number of a step alone proves nothing.
- **Pictures.** The inspector reads one frame at a time with the media functions of Windows. The window shows a private copy. All copies together have at most 100 MB and go away when the window closes.
- **Cleaning.** It deletes only the files that a recognized manifest lists, after the user confirms.

The first use in Visual Studio must show if Remote UI draws a picture from a file fast enough. The other way is ready: the in-process part opens it in a WPF window.

## Decisions

| Decision | Reason |
|---|---|
| A crash is repaired by the next request, not in the background | An idle solution never starts processes in a loop. |
| The extension resolves the absolute path of `dotnet` and ignores relative entries of `PATH` | Windows also searches the current folder, which could hold a program stored next to the user's solution. |
| The host uses `StreamJsonRpc` 2.26.154, and the extension uses the version that Visual Studio 17.14 brings | The two processes share only the JSON format. Version 2.22.23 brings `MessagePack` 2.5.192, which has known high severity vulnerabilities. |
| `SolutionCloseWatcher` uses `ProjectQueryableSpace` | `WorkspacesExtensibility.QueryableSpaceChanged` does not exist in 17.14. |
| The output channel uses an API marked as preview in 17.14 (`VSEXTPREVIEW_OUTPUTWINDOW`) | It is the only out-of-process API for the output window. Current 18.x samples use the same calls. |
| `LoadedWhen` is not set | 17.14 has no rule for "a project references TalosStep". Visual Studio loads the extension when the user opens a TalosStep command. The extension then reads the references before it starts a process. |
| `DotnetTargetVersions` is `net8.0;net10.0` | The extension host of Visual Studio 2026 can use a newer runtime than the one of 17.14. |
| `.feature` files have their own document type, `talosstep-gherkin` | The language server API needs one. Another Gherkin extension can claim the same file name, so **Use the TalosStep editor for feature files** in the options turns the server off. |
| The settings are declared in the in-process project | The 17.14 build fails when a dependent extension declares settings (`EXTJSON0002`). |
| The trusted folders are a command-line argument of the server | `InitializationOptions` has a `Newtonsoft.Json` type, which this project does not use directly. |

## Build

```text
dotnet build TalosStep.VisualStudio.slnx -c Release
dotnet test --solution TalosStep.VisualStudio.slnx -c Release
```

Run both in `ide/`. The framework is a clone of its own repository in `framework/`, next to `ide/`. For another place, add `-p:TalosStepRoot=<framework folder>`. The build finds `src/TalosStep.Core`, `src/TalosStep.Gherkin` and `docs/assets/icon.png` there. The license is the `LICENSE` file in the root of this repository. `TalosStepRoot` can also be an environment variable. Without that folder the build fails with a message, because the engine uses the reader of the framework.

macOS and Linux compile every project and run the tests. Only Windows creates the VSIX, because `VsixUtil.exe` is a Windows program.
