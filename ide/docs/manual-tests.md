# Manual tests

These steps need Windows and Visual Studio. Do all of them in **Visual Studio 2022 17.14** and in **Visual Studio 2026**, with the same package and with fictional data only.

Nobody has completed them yet. Every one is **Pending**. The workflow `ide-visual-studio.yml` does part of them by itself in both versions, and that does not change this table.

## Record

| Item | Visual Studio 2022 | Visual Studio 2026 |
|---|---|---|
| Exact version (Help, About) | | |
| Windows version and scale | | |
| SHA-256 of the package | | |
| Sources (`source-id`, see below) | | |
| Person and date | | |

Write **Passed**, **Failed** or **Not possible** in the columns of each step, with the date. Then change the check of the area in `release-checks.json`: a check has a status, the exact version, the date and the identity of the sources. Get that identity in the root of the repository:

```powershell
dotnet run --project framework/tools/TalosStep.Quality -c Release -- source-id ide/src framework/src
```

A change in the sources makes every check pending again.

## Areas

| Area | What it covers | Steps |
|---|---|---|
| Installation | Install, update, disable and remove. A solution with and without TalosStep | 1, 2, 3, 4, 5, 6, 7, 43 |
| Editing | Colors, completion, errors, navigation and generation, also with another Gherkin extension | 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 24 |
| Running | Run, stop, debug, evidence, and close Visual Studio during a run | 22, 23, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 39, 40, 41, 42, 47 |
| Screens | Light, dark and high contrast, 100% to 200% scale, English and Portuguese | 8, 26, 32, 35, 36, 40 |
| Access | Everything with the keyboard, and the right names in the screen reader | 26, 30, 32, 40 |
| Failures | No .NET 10, no media features, a helper process that ends, a folder without permission | 6, 13, 28, 33, 34, 37, 38, 44, 45 |

## Steps

Each step says what to do and what must happen.

| Step | Do, and expect | 2022: result and date | 2026: result and date |
|---|---|---|---|
| 1 | In `ide/`, run `dotnet build TalosStep.VisualStudio.slnx -c Release ` with the framework in `framework/`. Then run the tests: `VsixHasTheExpectedContent` must pass. | | |
| 2 | Install the VSIX from `src/TalosStep.VisualStudio.InProc/bin/Release/vs17_14/`. Check the name, the icon and the license in the Extension Manager. | | |
| 3 | Open a solution that references TalosStep. The **TalosStep** menu is in the main menu, and no `dotnet` process runs `TalosStep.Ide.Host.dll`. | | |
| 4 | Choose **About TalosStep**. The prompt shows four versions, and the **TalosStep** channel exists in the Output window. | | |
| 5 | Start another `dotnet TalosStep.Ide.Host.dll lsp` in a terminal. Close the solution. Only the process that the extension started ends. | | |
| 6 | Open the solution and **About TalosStep** again. End the helper process in Task Manager. The next **About TalosStep** shows a new process, and Visual Studio keeps working. | | |
| 7 | Open a solution without TalosStep and choose **About TalosStep**. The prompt says that the helper process was not started. | | |
| 8 | Change the language of Visual Studio to Portuguese (Brazil). The menu and the prompt are translated. | | |
| 9 | Open a `.feature` file of a project with TalosStep. Keywords, tags, comments, quoted text, placeholders, tables and Doc Strings have colors before the suggestions work. `Ctrl+K, Ctrl+C` adds `#`, a quote closes itself, and Enter after `Scenario:` indents. | | |
| 10 | In a scenario outline, type `XML-002` twice in the `caseId` column and stop typing. The second one is underlined. The Error List shows `TSG005` with line and column, and no build ran. | | |
| 11 | Double-click the error: the cursor goes to the ID. Close the file: the error disappears. Check where Visual Studio shows `TSG009` when the C# file is not open. | | |
| 12 | After `Given `, press `Ctrl+Space`. Type a part of a sentence. Accept a pattern: the fields work with Tab. Hover a step. Format the document: only the tables change. | | |
| 13 | End the `lsp` process in Task Manager. The colors stay, typing does not freeze, and one message offers **Restart TalosStep**. Accept it: the suggestions come back. | | |
| 14 | In Tools, Options, turn off **Use the TalosStep editor for feature files**. The `lsp` process ends. Turn it on again: a new one starts. Add the folder of the solution to **Folders to evaluate with MSBuild**: the process restarts with `--trusted-folders`. | | |
| 15 | Install another Gherkin extension, such as Reqnroll. Check which one owns `.feature`, and check that the option of step 14 leaves the file to the other one. | | |
| 16 | In a feature, press `F12` on a step: the cursor goes to its `Define`. Do it on an ambiguous step: all candidates appear. Press `Shift+F12`: the steps appear. | | |
| 17 | Open the C# file. Check if a CodeLens such as `used by 5 cases` is above each `Define`, and click it. If it is not there, turn on **Show the usages above the method** in the options, open the file again and check the method. Write the result in `docs/architecture.md`. Type a new line above: the counts stay in place. Change a feature: the counts change after a pause. | | |
| 18 | In the C# file, open the context menu on a `Define`. **Find TalosStep usages** opens the list by feature and case, and a double click opens the step. **Go to Gherkin** goes to the only step, or opens the list. The commands are not in the context menu of other languages. They are also in the **TalosStep** menu. | | |
| 19 | Open a feature: no CodeLens and no empty line is above the scenarios, because there are no results yet. After a run, they show the result. | | |
| 20 | Scenario `@IDE-004`: write `Then the audit log has 1 entry`. Choose **Generate step definition** in the light bulb, first with the C# file closed and then with it open and not saved. The error disappears. `Ctrl+Z` once restores the file. Generate again, run the case with `dotnet test`, and check that it fails with `NotImplementedException`. Repeat with **Generate all missing steps**, with **Use next free case ID**, and in a project without definitions, which creates a file. | | |
| 21 | Rename a sentence with `F2` in the feature and with **Rename TalosStep sentence...** in C#. The list of files appears first. `Ctrl+Z` once must restore all files. Try it on a pattern: a message explains the refusal. | | |
| 22 | Scenario `@IDE-005`: add a local feed with the TalosStep packages. Choose **New TalosStep test project**, fill the name, the application and the window title, and create it. The project enters the solution, the feature opens, `dotnet build` has no warnings, and there is one MSTest case for each scenario. | | |
| 23 | Create a project with the sample WPF application. It compiles, and its cases appear. | | |
| 24 | Open the `talosstep.json` editor. Check the source of each value, a wrong value, **Browse** and saving. Change the file in another editor before saving: a question appears. In a JSON editor, select `Schemas/talosstep.schema.json` from the extension folder. | | |
| 25 | Run `RunEventsDesktopTests` and the coverage of the framework on an interactive desktop. | | |
| 26 | Open **TalosStep Cases** in a solution with 2,000 cases. Search, filter, close groups, and change a feature: the selection and the position stay. Measure the time until the list appears. Repeat with the keyboard only and with Narrator. | | |
| 27 | Scenario `@IDE-006`: with `XML-002`, `XML-003` and `XML-004`, run `XML-003` from the margin. Exactly one test runs, and only its result changes. Run `XML-001` to `XML-005` from the panel and with `dotnet test`: the results are equal. Try the toolbar, the CodeLens and the context menu. | | |
| 28 | Stop a run, and close Visual Studio during another one. In Task Manager, no process of the run is left, and another copy of the application that you opened stays open. | | |
| 29 | Debug a case with a breakpoint in a definition. It stops there in 2022 and in 2026, and the limits of the steps do not end the test. The explanation appears once. | | |
| 30 | Assign the suggested shortcuts of `docs/architecture.md` in Tools, Options, Keyboard. | | |
| 31 | Turn the warning and the explanation off and on again in the options. | | |
| 32 | Run a case with five steps. **TalosStep Run** opens at the bottom without taking the focus. The time of the running step moves. Click a step and a command. Check light, dark and high contrast colors, the keyboard and Narrator. Record the screen and measure the time between the start of a step and its line: the goal is 300 ms. | | |
| 33 | Scenario `@IDE-007`: end the connection after the second step, for example with a test build of the helper process that closes the pipe. The test continues, the panel shows **Live view lost**, and the steps are complete when it ends. | | |
| 34 | Use a suite with commands in **Before**, **After** and **Cleanup**. Make the first command fail, make the application close with code 1, and leave a dialog open at the end. Compare the four columns with `manifest.json`. | | |
| 35 | Scenario `@IDE-008`: run `PayrollDemo.exe --registration`. Open **TalosStep Inspector**, choose the window, choose **Pick on screen** and click **Save** in **Address**. The application receives no click. The test of the selector says that 2 controls match and suggests the scope **Address**. Accept it: 1 control matches. | | |
| 36 | Move over controls at 100%, 150% and 200% scale and on a second screen. The outline is on the control. **Show picture** opens the picture, with a cover over each password field. Try light, dark and high contrast, and Portuguese. | | |
| 37 | Start an application as administrator and choose it: the inspector explains that it needs the same rights and does nothing else. Close the application while it is inspected, and make another one hang: Visual Studio stays usable, and one action restarts the inspector. | | |
| 38 | Record in `PayrollDemo.exe --registration`: fill a field, choose an item, click **Save**. Generate C# and Gherkin and insert them. The project compiles, and the test passes the first time. Record a password: its value is not on the screen, in the output channel, in the temporary folder or in the code. | | |
| 39 | Open **TalosStep Evidence** from a case that failed. Scenario `@IDE-009`: run `XML-003` with a recording and wait for **Rejected**. The failing step is selected, and the picture is the one of its moment. Compare its steps with the last run that passed. This also decides if Remote UI shows a picture from a file: if it does not, use **Enlarge**, write the result in `docs/architecture.md`, and move the picture to the in-process window. | | |
| 40 | Drag the timeline: the step of each moment is selected. Choose a step without a position: the closest picture has a notice. Mark the differences. Choose a run whose window had another size: the notice says it, and nothing is stretched. Use only the keyboard, and then Narrator. | | |
| 41 | Open the evidence folder of another computer with **Open evidence folder**. Choose **Keep evidence for passing runs**, run again and compare. Use **Go to step**, **Go to definition**, **Run again**, **Copy summary** and **Open in player**. | | |
| 42 | Close the evidence window. `%LOCALAPPDATA%\TalosStep\frames` is empty, and the SHA-256 of `recording.mp4` and of the pictures did not change. Choose **Clean up** and delete old evidence: only the listed folders disappear. | | |
| 43 | Update the extension from an older package, disable it, enable it and remove it. After removal, `.feature` files open as text, and no `TalosStep.Ide` process stays. | | |
| 44 | Rename the .NET 10 runtime folder: the message names .NET 10, and the colors still work. On a Windows edition without the media features, run a case with a recording: the evidence opens without video and says why. Remove the write permission of the evidence folder: the run explains it. | | |
| 45 | With another folder in **Folders to evaluate with MSBuild**, open a solution with a `Directory.Build.targets` that writes a file and a `global.json` with `sdk.paths`. Open a feature and **About TalosStep**: the file is not created, and the SDK version is unknown. | | |
| 46 | Measure on this computer: activation (from the menu to the prompt), a `.feature` until its first diagnostic, completion, the panel with 2,000 cases, and the memory of both helper processes after one hour. Write the numbers in `docs/performance.md`. | | |
| 47 | Build a project that uses the last published `TalosStep*` packages. The panel runs the case, and **TalosStep Run** explains that the packages must be updated to see the steps. Everything else works. | | |
| 48 | Run `.\Verify.cmd` in `framework/` on an interactive desktop, and the tests of `tests/TalosStep.Ide.Inspector.Tests`. Every test passes. | | |
| 49 | Take the pictures of the README and of the Marketplace with `PayrollDemo` and the data of its sample. No personal data is on them. | | |
