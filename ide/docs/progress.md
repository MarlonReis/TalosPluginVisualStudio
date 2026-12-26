# Progress

Last verification: 2026-12-23, macOS (arm64), .NET SDK 10.0.404, `Release`.

`Verified` means that the test ran on the platform in the row. `Pending` means that nobody has checked it yet.

## Requirements of prompt 10

`Q` is `tests/TalosStep.Core.Tests` of the framework.

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| 1. Review of the 15 features | See **Review of the features** | macOS | Gaps fixed and gaps left | Verified by reading, Pending in Visual Studio |
| 2. `ide/production.json` and `TalosStep.Quality modules`. A project outside the manifest fails | `ExtensionGateTests` (Q) | macOS | `module-coverage.json` of the run below | Verified |
| 3. Mutation of the portable modules | `AssemblyCampaignTests` (Q), campaign | macOS | See **Mutation** | Verified on macOS, Linux and Windows |
| 4. Tests in a real Visual Studio | `ide-visual-studio.yml`: installs the package, opens the windows, creates a project and runs cases | Windows, 2022 (17.14.46) and 2026 (18.13.0) | Run 51965953002: 0 failed checks. [manual-tests.md](manual-tests.md) has the steps for a person | Verified for what the workflow does, the rest Pending |
| 5. Performance | `PerformanceTests`, `CasesTests.TwoThousandCasesAreFast` (VS), one hour of use | macOS | [performance.md](performance.md) | Verified outside Visual Studio |
| 5. Activation, drawing and the inspector | Manual test, step 46 | Windows | None | Pending |
| 6. Opening a malicious solution runs nothing of it | `SecurityTests`, `AboutServiceTests.ASolutionCannotChooseTheProgramBehindDotnet` (VS) | macOS | A sample that runs a command in each place that MSBuild offers | Verified |
| 6. Secrets in logs, history, messages, pictures and code | See **Security review** | macOS | Tests of each place, and of a real window on Windows | Verified |
| 7. `ide.yml` | The commands of the portable job | macOS | Run in a copy of both folders as one repository | Verified |
| 3 and 5. The complete campaign, and one hour of use on Linux and Windows | `ide-long.yml` | GitHub | Run 51462352464 for `c7288bd`: the campaign is complete. The hour of use is in [performance.md](performance.md) | Verified |
| 7. The workflow on GitHub, on three systems | `ide.yml` | GitHub | Run 51466940079 for `f96a533`: every job passed | Verified |
| 8. `TalosStep.Quality vsix` | `ExtensionGateTests` (Q) | macOS | Prepared packages with one mistake each | Verified |
| 8. The real package | `PackageTests.VsixHasTheExpectedContent` (VS), the job **Extension package** | Windows | Run 51474275107 for `85a6109`: the check accepts the package | Verified, except the installation |
| 9. One version, and what an old package turns off | `PackageTests.EveryPartHasTheSameVersion`, `LiveModelTests` (VS), `HandshakeTests` | macOS | [versions.md](versions.md) | Verified |
| 10. `ide/README.md`, section in the root | Read against the names of the resources | macOS | The files | Verified |
| 10. Real pictures of the extension | Manual test, step 49 | Windows | None | Pending |
| 11. Marketplace files and manual workflow | `ExtensionGateTests` (Q) | macOS | [publishing.md](publishing.md) | Verified, except the publication |
| Scenario `@IDE-010`: the rehearsal publishes nothing, and a pending check blocks the publishing mode | `ExtensionGateTests` (Q), `release rehearsal` and `release publish` with `release-checks.json` | macOS | Exit codes 0 and 1. The step that publishes needs the second one | Verified |
| Scenario `@IDE-010`: package and reports available | The workflow in rehearsal mode | GitHub | Needs a push and Windows | Pending |
| 12. Criteria for the stable version | None | None | [versions.md](versions.md) | Verified |
| 13. `.\Verify.cmd` | Manual test, step 48 | Windows | The Core tests passed on macOS | Pending |
| The same package in Visual Studio 2022 17.14 and 2026 | [manual-tests.md](manual-tests.md) | Windows | None | Pending |

### Review of the features

Gaps that the review found and fixed:

| Gap | Fix |
|---|---|
| The option that lets MSBuild evaluate projects was one switch for every solution. Turned on for one, it also counted for the next | The option is now a list of folders. Only a project below one of them is evaluated. `SecurityTests.OnlyProjectsBelowATrustedFolderAreEvaluated` |
| **Cases** ignored that option, although its own message sent the user there | The helper process of the panel gets the same folders, and a change counts at the next request |
| The list of cases and the list of usages had no name for a screen reader | Both have one, and a test looks for controls without a name in every window |
| **About TalosStep** ran `dotnet --version` in the solution folder. Since .NET 10, `global.json` can point to an SDK inside the solution, which would then run | The command does not run when `global.json` has `sdk.paths` or cannot be read. The version is then unknown |

Gaps that are left:

| Feature | Gap |
|---|---|
| All | `ide-visual-studio.yml` opens the windows in Visual Studio 2022 and 2026. No person has completed the manual tests, so colors, icons, keyboard and screen reader are Pending |
| 3 | Which CodeLens place works in C# of 17.14 is not known |
| 5 | An "Invalid step argument" is not found while typing |
| 5 | The Visual Studio packages of 17.14 have no documented way to ask if a solution is in a trusted location, so the user writes the folders again in the TalosStep options |
| 6 | The schema of `talosstep.json` must be selected by hand |
| 10, 11 | A project with several target frameworks runs a case in all of them. The user cannot choose one |
| 10 | A change on disk in a closed file changes the counts only at the next request |
| 13 | It is not known if Remote UI shows a picture from a file in 17.14. **Enlarge** is the other way |
| 14 | The evidence has no text that the check found, because the framework does not record it |

### Security review

| Subject | Result |
|---|---|
| Pipes | Random names, `CurrentUserOnly` on both sides, one client |
| Commands | Every process starts with `ProcessStartInfo.ArgumentList`. No text goes through a shell |
| Opening a solution | Nothing of it runs. Evaluation needs a trusted folder, runs no target, and reads no response file |
| Evidence folders | Only files of the manifest, inside the folder, with the right size and signature. Links are refused. **Open in player** opens only `recording.mp4` |
| Temporary files | Private folders with random names. The pictures of the evidence window have a limit of 100 MB and are deleted when it closes |
| Secrets | Tests look for a known secret in the recording and its code, the pipe of events, the output channel, the history and the messages. The picture of a real password field was tested on Windows (`WindowsScreenTests.APasswordNeverLeavesTheApplication`) |
| Telemetry | None. The extension opens no network connection. NuGet does when the user builds |

### Mutation

Measured on a Mac on 2026-12-23, with all changes of the catalog. The last look repeated what was new, had survived or had taken too long, with the final code.

| Module | Changes | Killed | Timeout | Survived | Only on Windows | Invalid | EquivalentSuspected |
|---|---|---|---|---|---|---|---|
| TalosStep.Ide.Engine | 1506 | 1396 | 34 | 0 | 0 | 63 | 13 |
| TalosStep.Ide.Host | 361 | 274 | 67 | 0 | 0 | 17 | 3 |
| TalosStep.Ide.Platform | 18 | 6 | 0 | 0 | 12 | 0 | 0 |
| TalosStep.VisualStudio | 859 | 771 | 54 | 1 | 0 | 33 | 0 |
| TalosStep.VisualStudio.InProc, the contracts that the module above compiles | 6 | 6 | 0 | 0 | 0 | 0 | 0 |
| Total | 2750 | 2453 | 155 | 1 | 12 | 113 | 16 |

- **Score on the Mac.** 2608 of the 2608 changes that it can run and that a test can see. A change that makes the tests wait without an end is a `Timeout` and counts as found.
- **The survivor.** It is in `mutation-equivalents.json` with the reason.
- **Only on Windows.** These 12 changes are in the calls of Windows. The campaign on GitHub has a part that runs there.
- **On GitHub.** All 19 parts on Linux and Windows for `c7288bd` on 2026-12-23: 2620 of 2620, 100%. Killed 2445, Timeout 175, one explained survivor, 113 invalid and 16 without a difference in the assembly. The changes in the inspector after that commit are outside the campaign.
- **`TalosStep.Ide.Protocol`** has only messages, so the catalog has no change for it.
- **Before.** The first campaign found 238 survivors in 2,874 changes and the second one 23 in 2,754. Each one got a test or simpler code. On Windows, a process that a change left open held the assembly, and the campaign ended with an error. The tool now moves such a file away, and `AssemblyCampaignTests.AnAssemblyInUse_IsReplacedAndRestored` proves it.

## Requirements of prompt 09

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| 1. Reader: only listed files, right size and signature, no absolute path, `..` or link. Missing, damaged, newer and interrupted evidence | `EvidenceTests` | macOS | Folders written by the test | Verified |
| 2. Path from the manifest, folder from another computer | `EvidenceModelTests.AFolderOfAnotherComputerCanBeOpened` (VS) | macOS | Test run | Verified |
| 3. Window with steps, picture, timeline and summary | `EvidenceModelTests` (VS) | macOS | The content, without its window | Verified |
| 3. The window itself | Manual test, step 39 | Windows | Only the registration and the XAML | Pending |
| 4. The failing step with its data | `EvidenceServiceTests.TheFailedCheckIsExplainedAndComparedWithTheLastPass` | macOS | Test run | Verified |
| 5. No **Found** field. The expected value only when it is constant | `EvidenceServiceTests` | macOS | Test run | Verified |
| 6. Step to moment, moment to step, closest picture with a notice | `EvidenceModelTests.TheTimelineSelectsTheStepOfItsMoment`, `AStepMovesTheTimelineAndAFastChoiceWins`, `WithoutARecordingTheClosestPictureHasANotice` (VS) | macOS | Test run | Verified |
| 7. Synthetic recording, error of at most one frame | `VideoReaderTests.ThePictureIsTheOneOfThePosition` | Windows | Passed on the Windows of GitHub, see **Tests and coverage** | Verified |
| 7. Pictures in Remote UI, or the in-process window | Manual test, step 39 | Windows | The experiment is written, not done | Pending |
| 8. Private copies with a limit, deleted at the end. The evidence does not change | `EvidenceModelTests.ClosingTheWindowDeletesTheCopies`, `TheCopiesHaveALimitAndOldOnesGoAway` (VS), `EvidenceTests.ACompleteAttemptIsReadAndNothingChanges` | macOS | Hash of each file | Verified |
| 9. Named captures, warnings, lost frames | `EvidenceModelTests.TheFactsNameEveryProblem` (VS) | macOS | Test run | Verified |
| 10. Comparison by origin, operation and order | `EvidenceTests.AnotherFileOperationOrControlIsAnotherStep`, `EvidenceServiceTests` | macOS | Test run | Verified |
| 11. The run that passed has no picture. **Keep evidence for passing runs** | `EvidenceServiceTests`, `CaseRunnerTests.TheRecordingOfAPassCanBeKept`, `RunCenterTests.TheCodeThatDiscardsRecordingsIsNamed` (VS) | macOS | Test run | Verified |
| 12. Marked differences, only between equal sizes | `EvidenceTests.ChangedPixelsAreMarked`, `EvidenceModelTests.TheDifferencesAreMarkedOnlyBetweenEqualSizes` (VS) | macOS | Test run | Verified |
| 13. Version, Git revision, changed feature | `EvidenceTests.TheRevisionComesFromTheFilesOfGit`, `EvidenceServiceTests` | macOS | Test run | Verified |
| 14. Actions. The summary has no path and no value | `EvidenceModelTests.TheActionsUseTheChosenStep` (VS) | macOS | Test run | Verified |
| 15. Cleaning needs a confirmation and deletes only recognized folders | `EvidenceTests.OnlyARecognizedAttemptCanBeDeleted`, `EvidenceModelTests.OnlyWhatTheUserConfirmsIsDeleted` (VS) | macOS | Test run | Verified |
| Works without video, captures or a run that passed | `EvidenceModelTests.WithoutAnyPictureTheStepsStay` (VS), `EvidenceServiceTests.WithoutAPassedRunThereIsNothingToCompare` | macOS | Test run | Verified |
| Scenario `@IDE-009`, outside Visual Studio | `EvidenceModelTests.TheMomentOfTheFailureIsShownFirst` (VS), `EvidenceServiceTests.TheFailedCheckIsExplainedAndComparedWithTheLastPass` | macOS | A prepared attempt and a fake reader of the recording | Verified |
| Scenario `@IDE-009` with `XML-003` | Manual test, step 39 | Windows | None | Pending |

## Requirements of prompt 08

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| Separate process for .NET 10, no reference from `src/` | `InspectorServerTests`, `TalosStep.Quality vsix` | macOS | Test run | Verified |
| The process ends with its parent, and a frozen application ends the call | `InspectorServerTests.TheParentEndsTheServer`, `AFrozenApplicationEndsTheProcessWithAClearError` | macOS | A fake screen | Verified |
| Closing or freezing a real application | `WindowsScreenTests.AFrozenApplicationEndsTheCall`, manual test, step 37 | Windows | Passed on the Windows of GitHub, see **Tests and coverage** | Verified |
| Windows, applications that run as administrator, tree by level | `InspectorModelTests` (VS) | macOS | A fake inspector | Verified |
| The rules of the search are the ones of the framework | `ScreenRecorderTests.ASnapshotFollowsTheRulesOfTheFramework` | macOS | The inspector calls the locator of the framework | Verified |
| The same selector finds the same control in the inspector and in the driver | `WindowsScreenTests.TheDriverFindsTheSameControls` | Windows | Passed on the Windows of GitHub, see **Tests and coverage** | Verified |
| Suggestions and their order | `SelectorAdvisorTests` | macOS | Test run | Verified |
| Inspecting and recording send no input | `InspectorRulesTests.TheInspectorHasNoCallThatSendsInput` (VS), `InspectorServerTests.TheScreenHasNoMethodThatSendsInput` | macOS | The calls in the compiled inspector are listed | Verified |
| A click on a picked control does not reach the application | `WindowsScreenTests.PickingSwallowsTheClick` | Windows | Passed on the Windows of GitHub, see **Tests and coverage** | Verified |
| A password is not in the recording, the code, the log or a file | `RecordingBuilderTests.APasswordIsNeverKept`, `InspectorRulesTests.TheInspectorWritesNoFile` (VS), `InspectorModelTests.ThePictureStaysInMemory` (VS) | macOS | Test run | Verified |
| The same with a real window, its memory and its picture | `WindowsScreenTests.APasswordNeverLeavesTheApplication` | Windows | Passed on the Windows of GitHub, see **Tests and coverage** | Verified |
| Recording: one step for each action, doubts, limit | `RecordingBuilderTests`, `ScreenRecorderTests` | macOS | Prepared events | Verified |
| Generated C# and Gherkin compile, and existing definitions are used again | `TestWriterTests` | macOS | Compiled with the real packages | Verified |
| Code recorded in `PayrollDemo --registration` passes the first time | Manual test, step 38 | Windows | None | Pending |
| Scenario `@IDE-008`, outside Windows | `SelectorAdvisorTests.ARepeatedNameGetsTheNearestPanel`, `InspectorModelTests.APickedButtonSuggestsItsPanelAndTheTestSendsNoInput` (VS) | macOS | Two **Save** buttons, 2 matches, scope **Address**, no input | Verified |
| Scenario `@IDE-008` with the real window | `WindowsScreenTests.TwoSaveButtonsNeedTheirPanel`, manual test, step 35 | Windows | Passed on the Windows of GitHub, see **Tests and coverage** | Verified |
| Outline over the control on several scales and screens | Manual test, step 36 | Windows | None | Pending |

## Requirements of prompt 07

`F` is `tests/TalosStep.Core.Tests` of the framework, `VS` is `tests/TalosStep.VisualStudio.Tests`, and the others are in `tests/TalosStep.Ide.Engine.Tests`.

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| 1. Optional observer, called by `PlanRunner` and the lifecycle | `RunEventsTests`, `RunEventContract` (F) | macOS | Test run | Verified |
| 1. The same contract with `WindowsExecutor` | `RunEventsDesktopTests` (4 tests) | Windows | Only compiled here | Pending |
| 2. An observer that hangs, throws or loses events changes no result | `RunEventsTests` (F) | macOS | Results of `PlanRunner` compared | Verified |
| 3. `TALOSSTEP_EVENTS_PIPE`, one JSON line for each event, no reader | `EventPipeTests` (F) | macOS | Real pipe | Verified |
| 4. A secret in the argument, the selector and the error message never reaches the channel | `EventPipeTests` (F) | macOS | All bytes of the pipe are searched | Verified |
| 5. Five event types, file name of a command only, same constructor of `LifecycleEvent` | `EventPipeTests`, `RunEventsTests` (F) | macOS | Existing tests compile without changes to that constructor | Verified |
| 5. Events of a real application lifecycle | `RunEventsDesktopTests` | Windows | None | Pending |
| 6. The state of a failure is the type name, translated only on the screen | `LiveModelTests.AFailureShowsItsReasonAndTheEvidence` (VS) | macOS | Test run | Verified |
| 7. Quality checks of the framework | `./verify.sh quality` | macOS | 754 passed, 0 failed. Coverage below | Verified |
| 8 to 10. Content of **TalosStep Run** | `LiveModelTests` (VS), `LiveTests.OutlinesHaveTheSentencesAndTheirDefinitions` | macOS | The content, without its window | Verified |
| 8. The window at the bottom, colors, keyboard and screen reader | Manual test, step 32 | Windows | Only the registration and the XML of the XAML | Pending |
| 11. Repeated, late, missing and foreign events, lost channel | `LiveTests` | macOS | Real pipe, evidence files written by the framework | Verified |
| 12. A click opens the line or the definition, **Open evidence** | `LiveModelTests` (VS) | macOS | Test run | Verified |
| 13, 14. Four columns, first failure as cause | `LiveTests.TheFirstFailureIsTheCause`, `LiveModelTests.TheLifecycleHasFourColumns` (VS) | macOS | Prepared events | Verified |
| 15. Eight codes explained | `LiveModelTests.EveryCauseIsExplainedInBothLanguages` (VS) | macOS | English and Portuguese | Verified |
| 16. No button that ends a process | `LiveModelTests.TheLifecycleHasFourColumns` (VS) | macOS | The rows have no command | Verified |
| Events of a real test program started by `CaseRunner` | `RunProcessTests.ARealProjectRunsStopsAndWaitsForADebugger` | macOS | `dotnet test` with a suite of the framework and a session without a desktop | Verified |
| Scenario `@IDE-007`, outside Visual Studio | `LiveTests.ALostChannelIsCompletedFromTheEvidence`, `LiveModelTests.ALostChannelIsSaidAndCompletedLater` (VS), `EventPipeTests` (F) | macOS | Three parts: the reader and its evidence, the panel, and a test that continues without its reader | Verified |
| Scenario `@IDE-007` in Visual Studio | Manual test, step 33 | Windows | None | Pending |
| Start of a step on the screen in 300 ms | See **Performance of the live view** | macOS | Without the last call to Visual Studio and without drawing | Pending |

### Performance of the live view

Mac with Apple M2 Pro. 50 steps of the real `PlanRunner`, through the real pipe.

| Part | Goal | Measured |
|---|---|---|
| Start of a step until the helper process has the new content | 300 ms in total | Median 0.4 ms, largest 26.2 ms |
| Update of the panel content after 500 finished steps | 300 ms in total | 4.1 ms |
| Named pipe to the extension, Remote UI and drawing | 300 ms in total | Pending, needs Windows |

## Requirements of prompt 06

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| Cases without a build, search, filters, totals | `CasesTests` (VS), `AnalysisApiTests.EveryMethodAnswers` | macOS | The content, without its window | Verified |
| Updates keep the selection, the position and the closed groups | `CasesTests.AnUpdateKeepsTheRowsTheSelectionAndTheClosedGroups` (VS) | macOS | The rows stay the same objects | Verified |
| 2,000 cases | `CasesTests.TwoThousandCasesAreFast` (VS) | macOS | The whole test, with load, update and filter, takes 40 ms. Without drawing | Verified |
| The panel with 2,000 cases in Visual Studio | Manual test, step 26 | Windows | None | Pending |
| `ICaseRunner`: success, failure, broken build, code 8, stop, missing or damaged TRX, invalid ID, queue | `CaseRunnerTests`, `RunQueueTests`, `RunHistoryTests` | macOS | Prepared processes and result files | Verified |
| Real run, stop and wait for a debugger | `RunProcessTests.ARealProjectRunsStopsAndWaitsForADebugger` | macOS | Real `dotnet` commands | Verified |
| Stop closes only what the run started | `RunProcessTests.EndClosesOnlyTheTreeOfTheRun` | macOS | Real processes | Verified |
| The same on Windows, with `PlatformProcesses` and `WindowsProcesses` | Manual test, step 28 | Windows | None | Pending |
| History in `.vs/TalosStep/` | `RunHistoryTests` | macOS | Test run | Verified |
| Warning, explanation of breakpoints, no automatic repetition | `RunCenterTests` (VS) | macOS | Fake Visual Studio services | Verified |
| Toolbar, menus, CodeLens and icons in the margin | Manual test, steps 26 and 27 | Windows | Only the registration | Pending |
| Scenario `@IDE-006`, outside Visual Studio | `CaseRunnerTests.RunsOnlyTheCaseThatWasAsked`, `RunHistoryTests.HistoryKeepsTheLastResultsOfEachCase`, `RunProcessTests` | macOS | Test run | Verified |
| Scenario `@IDE-006` with `XML-001` to `XML-005` | Manual test, step 27 | Windows | None | Pending |
| A debug run stops in a definition in 2022 and in 2026 | Manual test, step 29 | Windows | The start and the wait are tested | Pending |
| Closing Visual Studio leaves no process | Manual test, step 28 | Windows | `RunQueueTests.ClosingStopsEverythingFirst` covers the helper process | Pending |

## Requirements of prompt 05

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| Package `TalosStep.MSTest` and its generator | `SuiteCommandTests`, `MsTestAdapterTests` (F) | macOS | Test run | Verified |
| Template `talosstep-uitest`, all combinations | `TalosStep.Build templates` in the framework | macOS | 16 combinations compiled, 0 warnings, run before the changes of prompt 07 | Verified |
| Clean consumer outside the repository | Local feed | macOS | Builds and lists `Case_SAMPLE_001` and `Case_SAMPLE_002`, run before the changes of prompt 07 | Verified |
| Dialog **New TalosStep test project** | `ProjectCreatorTests`, `ScreenTests` (VS) | macOS | The content, without its window | Verified |
| Editor of `talosstep.json`: four origins, constants in code, limits inside and outside | `SettingsTests`, `ScreenTests` (VS) | macOS | Test run | Verified |
| JSON Schema | `SettingsTests.TheSchemaFollowsTheRulesAndIsTheShippedFile` | macOS | Compared with the rules of the framework | Verified |
| Scenario `@IDE-005`, outside Visual Studio | `ProjectCreatorTests.TheShippedTemplateCreatesTheProject`, clean consumer | macOS | Test run | Verified |
| Scenario `@IDE-005` in Visual Studio, and the cases of the WPF option | Manual test, steps 22 to 24 | Windows | None | Pending |

## Requirements of prompt 04

Test classes are in `tests/TalosStep.Ide.Engine.Tests`, except where the row says `VS`, which is `tests/TalosStep.VisualStudio.Tests`.

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| 1. `textDocument/definition`, exact place of `Define`, all candidates of an ambiguous step | `LspEditingTests.DefinitionAndReferencesHaveExactPlaces` | macOS | Real executable | Verified |
| 2. `textDocument/references` | `LspEditingTests.DefinitionAndReferencesHaveExactPlaces` | macOS | Real executable | Verified |
| 2. Usages by feature and case | `NavigationTests`, `NavigationTests` (VS) | macOS | Real helper process. The content of the list, without its window | Verified |
| 2. **Find TalosStep usages** in the C# context menu | `PackageTests.NavigationIsRegistered` (VS) | macOS | Only the registration in `extension.json` | Verified |
| 2. The same command and its window in Visual Studio | Manual test, step 18 | Windows | None | Pending |
| 3. Text of the C# CodeLens | `NavigationTests.TextsShowTheCountAndTheResults` (VS) | macOS | Example of the prompt, in English and Portuguese | Verified |
| 3. The C# editor of 17.14 shows a CodeLens on each `Define` | Manual test, step 17 | Windows | None. The option for the method is ready | Pending |
| 4. Result above each scenario, no buttons | Manual test, step 19 | Windows | The text is tested. Nothing is shown before prompt 06 | Pending |
| 5. `ICaseResults`, empty until prompt 06 | `NavigationTests`, `NavigatorTests` | macOS | Test run | Verified |
| 6. **Generate step definition**, in the registry or in a new file | `StepGeneratorTests`, `LspEditingTests` | macOS | Real executable | Verified |
| 7. Sentence, pattern, table and Doc String | `StepGeneratorTests` | macOS | The result is compiled against `TalosStep.Gherkin` and executed | Verified |
| 8. The body throws `NotImplementedException` | `StepGeneratorTests.GeneratedStepRemovesTheDiagnosticAndFailsWhenItRuns` | macOS | The generated code runs and fails with that exception | Verified |
| 9. Whole file before and after: one line, several lines, comments, static method, field, two registries | `StepGeneratorTests.ChainKeepsItsStyle`, `TwoRegistriesInOneFileAreNotMixed` | macOS | Complete text compared, then compiled | Verified |
| 9. A file that changed is refused | `LspEditingTests.FileThatChangedIsNotEdited` | macOS | Changes in the C# file and in the feature | Verified |
| 9. C# that is not saved counts | `LspEditingTests.OpenSourcesAreUsed`, `EditorServerTests.UnsavedSourcesReachTheServer` (VS) | macOS | Real executable | Verified |
| 10. **Generate all missing steps**, without repeated sentences | `StepGeneratorTests.AllMissingStepsAreWrittenOnce` | macOS | Test run | Verified |
| 10. **Use next free case ID** | `StepGeneratorTests.RepeatedIdGetsTheNextFreeOne`, `LspEditingTests` | macOS | Test run | Verified |
| 11. Rename only when it is safe, files listed first | `NavigationTests`, `NavigatorTests`, `LspEditingTests.RenameShowsTheFilesFirst` | macOS | Real executable | Verified |
| 11. Rename from C# in Visual Studio | Manual test, step 21 | Windows | None | Pending |
| 12. **Go to Gherkin** | Manual test, step 18 | Windows | The search for the steps is tested | Pending |
| Counts equal to `IStepMatcher` in `support/` | `NavigationTests.CountsAreTheOnesOfTheMatcher` | macOS | Features of the repository | Verified |
| One undo restores all files | Manual test, steps 20 and 21 | Windows | The server sends one `workspace/applyEdit`, and the extension one `EditAsync` | Pending |
| Scenario `@IDE-004`, outside Visual Studio | `StepGeneratorTests.GeneratedStepRemovesTheDiagnosticAndFailsWhenItRuns`, `LspEditingTests.MissingStepIsGenerated` | macOS | The diagnostic disappears over the real protocol. The run fails with `NotImplementedException` | Verified |
| Scenario `@IDE-004` in Visual Studio | Manual test, step 20 | Windows | None | Pending |
| `dotnet build TalosStep.slnx` still passes | Public repository, commit `04393f9` | macOS | 0 warnings, 0 errors, with `EnableWindowsTargeting=true` | Verified |
| Existing portable tests still pass | `TalosStep.Core.Tests` | macOS | 707 passed, 0 failed | Verified |
| Existing desktop tests still pass | `TalosStep.Windows.Tests` | Windows | None | Pending |

## Requirements of prompt 03

Test classes are in `tests/TalosStep.Ide.Engine.Tests`, except where the row says `VS`, which is `tests/TalosStep.VisualStudio.Tests`.

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| 1. LSP server over the standard streams, every message | `LspServerTests` | macOS | Real `TalosStep.Ide.Host.dll`, with a client that reads the raw bytes. | Verified |
| 1. Cancellation and malformed requests | `LspServerTests.RequestCanBeCanceled`, `MalformedMessagesDoNotEndTheSession` | macOS | Real executable. The session continues | Verified |
| 1. Nothing but the protocol in the output | `LspClient` fails at any other byte | macOS | Real executable | Verified |
| 2. Client: process, connection, one report for each failure, restart | `EditorServerTests` (VS) | macOS | Real executable, without Visual Studio | Verified |
| 2. `LanguageServerProvider` in Visual Studio | Manual test, steps 9 to 14 | Windows | None | Pending |
| 3. Only projects with TalosStep | `EditorFeaturesTests`, `LspServerTests.FilesOutsideATalosStepProjectAreIgnored` | macOS | Test run | Verified |
| 3. Option that turns the editor off | `EditorServerTests`, `PackageTests` (VS) | macOS | Setting and default in the build output. The switch in the options window is Pending | Verified |
| 3. Another Gherkin extension installed | Manual test, step 15 | Windows | None | Pending |
| 4. Colors, comment, pairs and indentation: rules | `GrammarTests`, `PackageTests.RegisteredGrammarFilesExist` (VS) | macOS | The rules run in a small reader inside the test | Verified |
| 4. Colors in Visual Studio, also with the host stopped | Manual test, steps 9 and 13 | Windows | None | Pending |
| 5. Keywords that fit the cursor, same list as `Dialect` | `CompletionFinderTests` | macOS | Compared with the fields of `Dialect` | Verified |
| 6. Steps by any part of the sentence, own registry first | `CompletionFinderTests` | macOS | Test run | Verified |
| 7. Patterns as fields, or only the literal start | `CompletionFinderTests` | macOS | 7 usual and 12 complex patterns | Verified |
| 8. Tags, table headers and example columns | `CompletionFinderTests` | macOS | Test run | Verified |
| 9. `TSG001` to `TSG009`, positive and negative | `ProblemFinderTests` | macOS | Exact range of each code | Verified |
| 9. No false problem | `FidelityTests.EditorFindsNoProblemInTheRepository` | macOS | The 5 features of `TalosStep.Windows.Tests` | Verified |
| 10. Pause, old results dropped, removal at close | `EditorSessionTests` | macOS | Test run | Verified |
| 10. Error List, double click | Manual test, steps 10 and 11 | Windows | None | Pending |
| 11. Table alignment, idempotent, same cases | `EditorFeaturesTests` | macOS | CRLF, LF, accents, emojis, Doc Strings and all features of the repository | Verified |
| 11. UTF-16 positions | `EditorTextTests`, `ProblemFinderTests` | macOS | Test run | Verified |
| Scenario `@IDE-003`, up to the message for the Error List | `LspServerTests.RepeatedCaseIdIsReportedWithoutABuild` | macOS | Real executable. No `bin` or `obj` was created | Verified |
| Scenario `@IDE-003` in Visual Studio | Manual test, step 10 | Windows | None | Pending |
| `dotnet build TalosStep.slnx` still passes | Public repository, commit `04393f9` | macOS | 0 warnings, 0 errors, with `EnableWindowsTargeting=true` | Verified |
| Existing portable tests still pass | `TalosStep.Core.Tests` | macOS | 707 passed, 0 failed | Verified |
| Existing desktop tests still pass | `TalosStep.Windows.Tests` | Windows | None | Pending |

## Requirements of prompt 02

Test classes are in `tests/TalosStep.Ide.Engine.Tests`.

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| 1. Immutable `FeatureDocument`, no second parser | `FeatureAnalyzerTests` | macOS | Test run | Verified |
| 2. More than one problem, last valid tree | `FeatureAnalyzerTests` | macOS | A syntax error and a repeated ID are both reported | Verified |
| 3. Files through MSBuild, only for a trusted solution | `ProjectLoaderTests` | macOS | Real `dotnet msbuild`. No folder was created | Verified |
| 3. Several target frameworks, `bin` and `obj` ignored | `ProjectLoaderTests`, `BindingIndexTests` | macOS | Test run | Verified |
| 4. Three forms, constants, `Unresolved` | `BindingIndexTests` | macOS | Test run | Verified |
| 5. Separate registries, association by suite class | `BindingIndexTests`, `FidelityTests` | macOS | Test run and the real suites of the repository | Verified |
| 6. `Undefined`, `Ambiguous` and warnings | `StepMatcherTests` | macOS | Test run | Verified |
| 6. Invalid pattern and slow pattern | `StepMatcherTests`, `BindingIndexTests` | macOS | Same exception condition as `Bindings<T>.Bind` | Verified |
| 7. Outlines point to the step and to the row | `StepMatcherTests` | macOS | Test run | Verified |
| 8. Contracts and `api` methods | `AnalysisApiTests` | macOS | Real pipe and JSON messages | Verified |
| 9. Updates, versions, limits, closed projects | `AnalysisWorkspaceTests` | macOS | Test run | Verified |
| 10. Same cases as `FeatureReader.Read` | `FidelityTests` | macOS | The 8 feature files of the repository, 4 of them in `support/` | Verified |
| 10. Same matches as `Bindings<T>.Bind` | `FidelityTests` | macOS | 14 pairs of definition and text | Verified |
| 10. Every step of `support/` has one definition | `FidelityTests` | macOS | `TalosStep.Windows.Tests`, trusted and not trusted | Verified |
| 11. Goals of 5 s and 200 ms | `PerformanceTests` | macOS | See below | Verified |
| Scenario `@IDE-002` | `AnalysisWorkspaceTests.TwoSuitesMayDefineTheSameSentence` | macOS | Test run | Verified |
| `dotnet build TalosStep.slnx` still passes | Public repository, commit `04393f9` | macOS | 0 warnings, 0 errors, with `EnableWindowsTargeting=true` | Verified |
| Existing portable tests still pass | `TalosStep.Core.Tests` | macOS | 707 passed, 0 failed | Verified |
| Existing desktop tests still pass | `TalosStep.Windows.Tests` | Windows | None | Pending |
| The engine on Windows | `TalosStep.Ide.Engine.Tests` | Windows | Run 51474275107: 989 passed, 0 failed | Verified |

### Performance

Generated project: 200 features, 2,000 cases, 500 definitions in 20 registries. Mac with Apple M2 Pro, 10 cores, 16 GB, macOS 26.6.2. A change is timed from the notification to the new matches of one feature, and the table shows the slowest of ten.

| Measurement | Goal | Trusted | Not trusted |
|---|---|---|---|
| First analysis: all features, all definitions, all matches | 5 s | 953 ms, first run of the process | 159 ms, after the trusted run |
| Change in a feature | 200 ms | 1 ms | under 1 ms |
| Change inside a C# method | 200 ms | 24 ms | 19 ms |
| Change of a C# constant | 200 ms | 109 ms | 136 ms |

## Requirements of prompt 01

| Requirement | Test | Platform | Evidence | Status |
|---|---|---|---|---|
| All projects compile, target `vs17_14` | `dotnet build TalosStep.VisualStudio.slnx -c Release` | macOS | 0 warnings, 0 errors | Verified |
| Both processes exchange versions | `HostProcessTests.ExtensionAndHostExchangeVersions` | macOS | Real helper process | Verified |
| Incompatible versions fail with a clear message | `HandshakeTests`, `ApiServerTests`, `HostProcessTests.IncompatibleVersionIsReported` | macOS | Real helper process | Verified |
| A crash of the host is repaired | `HostProcessTests.CrashIsRepairedByTheNextRequest` | macOS | Real helper process | Verified |
| Three restarts in five minutes at most | `HostConnectionTests` | macOS | Simulated clock and process | Verified |
| Cancellation | `HostConnectionTests`, `ApiServerTests`, `LspServerTests`, `DotnetTests` | macOS | Test run | Verified |
| The host ends when the parent ends | `HostProcessTests.HostEndsWhenItsParentEnds` | macOS | Real processes | Verified |
| The host ends when the client disconnects | `ApiServerTests.InitializeReturnsVersionsAndDisconnectEndsServer` | macOS | Test run | Verified |
| Only the process that the extension started ends | `HostProcessTests.StopEndsOnlyTheProcessThatTheExtensionStarted` | macOS | Two real processes | Verified |
| A solution without TalosStep starts no helper process | `AboutServiceTests.SolutionWithoutTalosStepStartsNothing` | macOS | Fake Visual Studio services | Verified |
| A missing .NET 10 runtime is explained | `HostProcessTests.MissingRuntimeIsReported`, `AboutServiceTests` | macOS | Simulated computers | Verified |
| Manifest: identity, `[17.14,)`, `amd64`, `arm64` | `PackageTests.ManifestTargetsBothVersions` | macOS | Source manifest | Verified |
| Merged `extension.json` and `pt-BR` texts | `PackageTests` | macOS | Build output | Verified |
| Content of the generated VSIX | `PackageTests.VsixHasTheExpectedContent` | Windows | Run 51474275107 | Verified |
| The VSIX installs and the menu appears in 2022 17.14 | Manual test, steps 1 to 4 | Windows | Exact version: not recorded | Pending |
| The VSIX installs and the menu appears in 2026 | Manual test, steps 1 to 4 | Windows | Exact version: not recorded | Pending |
| Scenario `@IDE-001` | Manual test, steps 3 to 6 | Windows | None | Pending |
| `Engine` with the real `TalosStep.Core` and `TalosStep.Gherkin` | Build with `TalosStepRoot` | macOS | Built with the public repository, commit `04393f9` | Verified |
| `dotnet build TalosStep.slnx` and the existing tests still pass | Repository checks | macOS | See prompt 02. The desktop tests need Windows | Pending |
| No new dependency in the `src/` packages | `git status` of the clone after the builds | macOS | Nothing outside `ide/` was changed | Verified |

## Tests and coverage

1,349 tests in both test projects of `ide/` that run on the Mac: 1,343 passed, 0 failed, 6 skipped. The skipped ones need Windows.

| Assembly | Lines | Branches | What is missing |
|---|---|---|---|
| `TalosStep.Ide.Engine` | 3746/3746 | 3205/3205 | Nothing |
| `TalosStep.Ide.Host` | 1605/1605 | 745/745 | Nothing |
| `TalosStep.Ide.Protocol` | 85/85 | None | Nothing |
| `TalosStep.VisualStudio` and the shared contracts of `InProc` | 3942/3945 | 1672/1673 | The Windows side of `DotnetCommand` and the exception of `ShellActions` that only Windows gives |
| `TalosStep.Ide.Platform` | 19/53 | 11/26 | The Windows side |

These are the numbers of the Mac. The workflow adds the ones of all systems. Run 51474275107 for `85a6109`: 1,411 tests passed and 0 failed.

| Assembly, all systems | Lines | Branches |
|---|---|---|
| `TalosStep.Ide.Protocol` | 85/85 | None |
| `TalosStep.Ide.Engine` | 3746/3746 | 3205/3205 |
| `TalosStep.Ide.Host` | 1605/1605 | 745/745 |
| `TalosStep.Ide.Platform` | 53/53 | 26/26 |
| `TalosStep.Ide.Inspector` | 603/603 | 254/254 |
| `TalosStep.VisualStudio` | 3915/3915 | 1673/1673 |
| `TalosStep.VisualStudio.InProc` | 247/247 | 67/67 |
| Total | 10254/10254 | 5970/5970 |

GitHub had no macOS machine for that run and marks it as failed for that reason. The sum has Linux and Windows. The suites passed on the Mac before the push, and all three systems passed in run 51466940079.

The mutation campaign covers `Protocol`, `Engine`, `Host`, `Platform`, `VisualStudio` and the shared contracts of `InProc`. The rest of `InProc` and `Inspector` are not in it.

Framework: `TalosStep.Core.Tests`, 788 passed, 0 failed, 0 skipped. The coverage is the one of the last `./verify.sh quality`, in prompt 07, with 754 tests:

| Assembly | Lines | Branches |
|---|---|---|
| `TalosStep.Core` | 162/162 | 87/87 |
| `TalosStep.Gherkin` | 375/375 | 247/247 |
| `TalosStep.MSTest` | 33/33 | 31/31 |

`TalosStep`, `TalosStep.Lifecycle` and `TalosStep.Windows` also changed, and most of their code needs a Windows desktop. Their coverage is **Pending**. Of the new code, `EventPipe`, `SettingFields` and `LifecycleCause` have all their lines covered on macOS. The new lines in `ApplicationLifecycle`, `ProcessLauncher`, `WindowsExecutor` and `WindowsBackend` have never run.

### Code that runs only in Visual Studio

The tests of `TalosStep.VisualStudio` run every class of the layer against a stand-in for Visual Studio (`FakeStudio`). They prove what the code asks for and how it uses the answer. They do not prove that Visual Studio does what the stand-in does, so the manual script checks all of these again:

- the windows (`*.xaml`), menus, icons, colors, shortcuts and CodeLens on the screen
- `TalosStep.VisualStudio.InProc`: the editor margin, the picture window, the bridge for debugging and the settings. `TalosStep.VisualStudio.InProc.Tests` runs them on Windows without Visual Studio
- `TalosStep.Ide.Inspector`: the whole process. `TalosStep.Ide.Inspector.Tests` runs it on a Windows desktop against a real window and a second process

`TalosStep.VisualStudio.InProc` and `TalosStep.Ide.Inspector` are not in the mutation campaign, because each change would need its own desktop session.

## Manual script (Windows)

The steps are in [manual-tests.md](manual-tests.md), with the same numbers.

## Decisions and deviations

- **The inspector uses internal members of the framework.** `TalosStep.Windows` names `TalosStep.Ide.Inspector` in `InternalsVisibleTo`. A copy of the search could give another answer than the test.
- **One more process.** The inspector needs Windows assemblies and can freeze with the application. It has its own process, so ending it does not touch the editor or a run.
- **A picture with a doubt is refused.** When a hidden control cannot be covered, the inspector gives no picture instead of a wrong one.
- **Checks have no panel.** `ShouldDisplay` looks in the whole window in the framework, so the recorder refuses a check with a panel.
- **Pictures of the evidence.** Remote UI cannot get the bytes of a picture, so the window gets the path of a private copy. **Enlarge** opens a WPF window in the in-process part. Step 39 decides if the first way is good enough.
- **The size of the window.** The recording always has the same size. The size of the window comes from the captures.
- **The limit of a step.** The evidence does not have it, so the window shows the one of the current settings and says so.
- **The revision.** It is read from the files of Git, without starting `git`.
- **Mutation tool.** The official campaign of the framework starts one test program for each mutant. For the extension that takes too long, so `TalosStep.Mutation assemblies` keeps the test programs of the campaign small: only the test classes that reach the line run. The operators are the same.
- **Defects of the mutation tool.** The tool changed only the first copy of a source file that two projects compile, and it built a changed module without its text resources. Both gave wrong results, so older campaigns do not count. `.github/patches/mutation-resources.patch` corrects a copy of the tool. The framework repository was not changed.
- **Changes that no test can see.** When a surviving change showed code that had no effect, the code became simpler instead of getting an entry in `mutation-equivalents.json`.
- **A restart keeps the place in the timeline.** After the restart of the inspector, the evidence window showed the start of the video again. A test found it.
- **Publishing without a stored token.** The Marketplace accepts the identity of the GitHub run. It is the way that Microsoft documents now, and there is nothing to leak.
- **Tests as a background job of a shell.** On macOS and Linux, `InterruptLetsTheProgramCleanUp` and `ARealProjectRunsStopsAndWaitsForADebugger` failed twice when the tests were started with `&`, and passed each time in the foreground. The likely reason is that such a shell makes its background jobs ignore the interrupt signal. Run them in the foreground.
- **Framework sources.** Prompts 05 and 07 change the framework. The changes are in the `framework` folder next to `ide/`, a clone of the public repository on the local branch `ide-project-template`. Nothing was committed or pushed.
- **No public packages.** TalosStep is not on a public feed, so a project that the dialog creates needs a local feed until the packages are published.
- **Four more fields in an event.** `row` tells which example row ran, `limitMs` gives the limit that the panel shows, `cause` has the codes that the lifecycle monitor explains, and `dropped` counts lost events.
- **File name and cause in `manifest.json`.** `LifecycleEvent` has two new properties, so the phases of the manifest have them too. The constructor is the same.
- **The observer in the fluent API.** `PlanRunner.Observer` is public. `Talos.Configure()` has no method for it, because only the environment variable needs it.
- **Attempts.** A new attempt of a case starts the panel again. Events of another attempt are ignored.
- **A lost event.** The panel does not guess. A step without its end is **end not known** until the evidence files complete it, and the result always comes from the TRX file.
- **Large runs.** A run with more than 50 cases shows only the cases that already sent something, and the panel keeps the last 100 cases.
- **Arguments.** The reference screen shows `--seed`. The panel shows only file names, as the prompt says.
- **Shortcuts.** They are only suggested, because a fixed shortcut could take one of the user.
- **Schema.** No documented way was found to connect a schema to a file name from a VSIX, so the user selects the file.
- **Several target frameworks.** `dotnet test` runs a case in each one. The panel cannot choose one yet.
- **Metadata of the VSIX.** The compiler merges `extension.json`. It did not see a change of the other project, so an incremental build could ship old commands. The file is now an input of the compiler.
- **CodeLens in C#.** The first choice is a mark of our own on each `Define`. The option **Show the usages above the method** is the second one. Only a test in Visual Studio can tell which one works in 17.14, so the final choice is Pending.
- **No code lens over LSP.** The LSP client of 17.14 does not list `textDocument/codeLens`. The extension makes the ones of feature files too.
- **Edits are commands.** The server makes the edit when the user accepts it, not when it offers it. That is how it can refuse a file that changed.
- **Name of the new file.** `<Feature>Steps.cs`, next to the project file, with a class for the context. The suite class must still call `Bind`.
- **Rename in the feature too.** `F2` on a step uses the same rules as the command in C#.
- **Counts and closed files.** A change on disk in a file that is not open changes the counts at the next edit in the editor, not at once.
- **Loading.** The extension now also loads when a C# or a feature file opens, because it needs their text. It starts no process for a solution without TalosStep.
- **A second process for feature files.** The result above the scenarios comes from the `api` process, so opening a feature starts it as well.
- **Two repositories.** The extension has its own repository, `TalosPluginVisualStudio`. The framework stays in `Talos`. A clone of it in `framework/`, which Git ignores here, gives the sources and the tools. `FRAMEWORK_REF` in the workflows is the commit that the extension needs, on the branch `visual-studio-extension` of `Talos`.
- **TalosStep sources until prompt 04.** The local `TalosStep` folder was not opened, because the user did not answer about it. The code, the tests, `docs/architecture.md` and `docs/naming.md` were read in a temporary clone of the public repository, commit `04393f9`. Changes that exist only in the local folder were not seen.
- **The build needs TalosStep.** Since prompt 02 there is no build without `TalosStepRoot`.
- **Two more methods.** `documents/change` and `projects/close` are not in the list of prompt 02. Without them the engine could not learn about a change or about a closed project.
- **Trust.** MSBuild evaluates only projects below **Folders to evaluate with MSBuild**, which is empty by default.
- **A partial project alone does not lower `Undefined`.** Only the reasons of prompt 02 do: an unresolved, invalid or unreachable definition, or an uncertain association.
- **Conditional definitions.** `Define` inside a branch or a loop may not run. An ambiguity that depends on one is a warning.
- **Not detected.** An "Invalid step argument" only appears when the conversion of the user runs, and the engine does not run it. A registry created in another class and used only through a helper that the suite calls gives an uncertain association.
- **Slow patterns.** After three timeouts of 250 ms, a pattern is not tried again until its text changes, and the affected steps become warnings.
- **Input of `dotnet`.** `DotnetCommand` no longer shares its input stream with the command. A test failed when the input was already closed.
- **Activation.** Visual Studio 17.14 has no rule for "a project references TalosStep". The extension loads when the user opens a TalosStep command, and it checks the references before it starts a process. It does not load by itself when such a solution opens. Prompt 04 changed this for open files, see **Loading**.
- **Extra command.** The menu also has **Restart TalosStep**, so the action is always available.
- **SDK version in About.** It is the .NET SDK that `dotnet --version` reports in the solution folder.
- **Two more transitive packages.** `StreamJsonRpc` 2.26.154 also brings `Nerdbank.MessagePack` and `PolyType`, which the prompt does not list. The versions without them depend on a `MessagePack` with known high severity vulnerabilities.
- **`MessagePack` 2.5.198.** The Visual Studio 17.14 SDK brings it to both extension projects, and it has the same advisories. The first VSIX built on Windows showed that the SDK also puts its libraries, with this one, into the folder `OutOfProc`. Whether Visual Studio uses that copy or its own is Pending.
- **Libraries of the SDK in the package.** `ExtensionFilesOutputGroup` adds every library of the output. They stay, because leaving one out could stop the extension and that needs Visual Studio to check. `dependencies.json` lists them, and `PackageTests.EveryAssemblyOfTheExtensionIsRegistered` compares the list with the build.
- **Slow patterns in the editor.** A step whose pattern reached its time limit has the code `TSG003`, with its own message.
- **`TSG009`.** It covers only definitions inside the project folder, and only when every feature of the project is valid. While a feature is invalid, the last result stays.
- **IDs made from file names.** A scenario without an ID gets one from the file name. When that name has a space, the case has `TSG006`, because `AttemptId.Validate` refuses it.
- **Changes in C#.** The server receives only feature files from the editor. Since prompt 04 the extension sends the open C# files over a second pipe. Without it, a change counts when the file is saved.
- **Files outside the project folder.** A linked feature that is not below any project that uses TalosStep only gets colors. Referenced projects outside the folder are read, but not watched.
- **Start of the server.** Visual Studio starts it for any `.feature` file, also in a solution without TalosStep. There it gives no answer.
- **Turning the editor off.** The server stops, but Visual Studio still knows the document type `talosstep-gherkin`. Whether the other extension then owns the file is Pending.
- **Settings.** They are declared in the in-process project, because the 17.14 build refuses them in the other one (`EXTJSON0002`).
- **Icon and license.** The icon is `icon.png` of the InProc project, and the license is the MIT text in the root of this repository. The owner chose both on 2026-12-23. Creating the VSIX fails with a message when the license is missing.
- **Screens.** No reference images came with the prompt, so `docs/screens/` does not exist.

## Features

The prompts give the number and the name of each feature. The evidence is the run of **Tests and coverage**.

| Number | Feature | Prompt | Tests on macOS | Outside Visual Studio | Steps of the manual tests | In Visual Studio 2022 and 2026 |
|---|---|---|---|---|---|---|
| 1 | Project template | 05 | `ProjectCreatorTests`, `ScreenTests` (VS) | Verified | 22 to 24 | Pending |
| 2 | Completion and colors | 03 | `CompletionFinderTests`, `LspServerTests`, `GrammarTests` | Verified | 9 to 14 | Pending |
| 3 | Navigation | 04 | `NavigationTests`, `NavigatorTests`, `LspEditingTests` | Verified | 15 to 21 | Pending |
| 4 | Generation of steps | 04 | `StepGeneratorTests`, `LspEditingTests` | Verified | 15 to 21 | Pending |
| 5 | Validation while typing | 03 | `ProblemFinderTests`, `EditorSessionTests` | Verified | 9 to 14 | Pending |
| 6 | Settings editor | 05 | `SettingsTests`, `ScreenTests` (VS) | Verified | 22 to 24 | Pending |
| 7 | Screen inspector | 08 | `InspectorServerTests`, `InspectorModelTests` (VS). `WindowsScreenTests` | Verified | 35 to 37 | Pending |
| 8 | Selector test | 08 | `SelectorAdvisorTests`, `InspectorModelTests` (VS). `WindowsScreenTests` | Verified | 35 | Pending |
| 9 | Test recorder | 08 | `RecordingBuilderTests`, `ScreenRecorderTests`, `TestWriterTests`. `WindowsScreenTests` | Verified | 38 | Pending |
| 10 | Case explorer | 06 | `CasesTests` (VS), `AnalysisApiTests` | Verified | 26 | Pending |
| 11 | Run and debug | 06 | `CaseRunnerTests`, `RunQueueTests`, `RunProcessTests`, `RunCenterTests` (VS) | Verified | 27 to 31 | Pending |
| 12 | Live run | 07 | `LiveTests`, `LiveModelTests` (VS), `EventPipeTests` (F) | Verified | 32 to 34 | Pending |
| 13 | Video with the steps | 09 | `EvidenceModelTests` (VS). `VideoReaderTests` | Verified | 39 to 42 | Pending |
| 14 | Comparison with the last run that passed | 09 | `EvidenceServiceTests`, `EvidenceTests`, `EvidenceModelTests` (VS) | Verified | 39 to 41 | Pending |
| 15 | Lifecycle monitor | 07 | `LiveModelTests` (VS), `RunEventsTests` (F) | Verified | 32 | Pending |
