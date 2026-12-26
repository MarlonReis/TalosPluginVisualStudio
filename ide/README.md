# TalosStep for Visual Studio

Write, run and investigate [TalosStep](https://github.com/MarlonReis/Talos) tests without leaving Visual Studio. One package works in Visual Studio 2022 (17.14 or later) and in Visual Studio 2026.

> **Status: 0.1.1, preview.** Automated tests install the extension in Visual Studio 2022 and 2026, open its windows and run sample cases, but nobody has completed the manual tests. What they do not cover is **Pending**. See [progress](docs/progress.md) for each item and [manual tests](docs/manual-tests.md) for the steps.

![One click above a scenario opens the application, runs each step and shows the result](docs/images/recordings/run.gif)

The recordings of this guide show the extension in Visual Studio 2026, with a small example application. Waiting time was shortened.

## Requirements

| You need | For |
|---|---|
| Visual Studio 2022 17.14 or later, or Visual Studio 2026, on x64 or Arm64 | Everything |
| .NET 10 SDK | The engine, and building and running your tests |
| .NET 10 Desktop Runtime. The SDK for Windows has it | Screen inspector and test recorder |
| Windows 10 build 19041 or later, with an unlocked desktop | Running tests, inspecting and recording |
| Windows media components | The video of the evidence. The rest works without them |

## 1. Install

Open **Extensions > Manage Extensions**, search for **TalosStep** and choose **Install**. Close Visual Studio to finish. The extension is also in the [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=TalosStep.TalosStep).

Then open a solution and choose **TalosStep > About TalosStep**. It shows the versions of the extension, of Visual Studio, of the SDK and of the helper process.

To use the code of this repository instead, build the package on Windows, in the `ide` folder:

```powershell
dotnet build TalosStep.VisualStudio.slnx -c Release
```

Close Visual Studio and open the `.vsix` file in `src/TalosStep.VisualStudio.InProc/bin/Release`.

To disable or remove it, use **Extensions > Manage Extensions**.

## 2. Create a project

1. Choose **TalosStep > New TalosStep test project...**, or search for **TalosStep** in **Create a new project**.
2. Give the name, the folder and the application to test.
3. Accept the options and create it. The project has a feature file, its step definitions and a `talosstep.json`.

![A new test project is created from a dialog](docs/images/recordings/create.gif)

The new project uses the `TalosStep*` packages, which come from [NuGet](https://www.nuget.org/packages?q=TalosStep).

**TalosStep > Settings** edits `talosstep.json` and says where each value comes from: the file, the code, an environment variable or the default.

## 3. Write

Open a `.feature` file.

- Type to see sentences that already have a definition. The colors separate keywords, arguments and tags.
- A wavy line shows a problem while you type, such as a step without a definition. The light bulb creates the missing definition.
- **Go to definition** (F12) goes from a step to its C# code. In C#, **Go to Gherkin** and **Find TalosStep usages** go back.
- **Rename TalosStep sentence...** changes the definition and every step that uses it.

![A missing step is created with the light bulb](docs/images/recordings/write.gif)

Two options are in **Tools > Options > TalosStep**. **Use the TalosStep editor for feature files** can be turned off when another extension edits these files. **Folders to evaluate with MSBuild** is empty at first. For the projects below these folders, TalosStep also finds linked files, but evaluating a project can run code from it. Add only folders that you trust.

## 4. Run

1. Choose **TalosStep > Cases** to see every case, also before the first build. Search by name, ID or tag.
2. Run or debug a case from the list, from the margin of the feature or from the line above the scenario.
3. **TalosStep > Run** shows each step while it happens, and the start and the end of the application.

![The Run window with the steps of a case and the processes of its lifecycle](docs/images/recordings/run.png)

Do not use the mouse and the keyboard during a run, because the tests use them. **Stop the run** gives the test time to clean up, and then ends only what the run started.

## 5. Investigate a failure

Choose **Open evidence** in the run panel, or **TalosStep > Evidence** and **Open evidence folder** for a folder that came from another computer or from CI.

- The step that failed is already selected, with its sentence, selector, limit and duration.
- The timeline shows the picture of each moment. When there is no picture of that moment, the closest one has a notice.
- **Last run that passed** compares the steps, the times and the pictures. Recordings are normally kept only for failures. Turn on **Keep evidence for passing runs** to have both.
- **Copy summary** gives a text for a bug report. It has the sentences of your feature, so read it before you send it.
- **Clean up** lists old evidence and deletes only what you choose.

![The Evidence window with the step that failed next to the last run that passed](docs/images/recordings/evidence.png)

The original evidence never changes.

## 6. Inspect and record

**TalosStep > Screen inspector** finds the selector of a control:

1. Start the application, choose **Refresh list** and choose its window.
2. Choose **Pick on screen** and click a control. The application does not receive the click.
3. Read how many controls the selector finds. When it finds more than one, take one of the suggestions, such as the panel that contains it.
4. **Insert into test** writes the command at the cursor.

![The inspector finds the selector of a button and inserts it into the test](docs/images/recordings/inspect.gif)

**TalosStep > Test recorder** writes a test from what you do:

1. Choose the window and **Record**. Only that window and its dialogs are observed.
2. Use the application, and add at least one check with **Add check**.
3. **Generate preview** shows the C# or the Gherkin. Existing definitions are used again.
4. **Insert** adds the code. One undo removes it.

Typed text is recorded only when you ask for it, one field at a time. A password is never recorded.

## Known limits

- The first version is a preview. It uses APIs that Microsoft marks as preview: the language server client, CodeLens and the output window.
- The inspector cannot read an application that runs as administrator.
- Tests run one at a time, because they use the real mouse and keyboard.
- When a project has several target frameworks, a case runs in each of them.
- The live view needs `TalosStep*` packages with events. See [versions](docs/versions.md).
- TalosStep does not record what a failed check found, so the evidence shows only what was expected.
- Shortcuts are only suggested. Choose yours in **Tools > Options > Keyboard**.

## One server for all tests

`BeforeLaunch` and `AfterExit` run for every case. To start a server once before all tests and stop it once after them, use `[AssemblyInitialize]` and `[AssemblyCleanup]` of MSTest in a `[TestClass]` of the test project. MSTest calls the cleanup also when a test fails. Do not wait for the end of a script that stays open: wait until the server answers. Each **Run** in **Cases** is a new test process, so it starts and stops the server again.

## Troubleshooting

| What you see | What to do |
|---|---|
| A message that TalosStep needs the .NET 10 runtime | Install the .NET 10 SDK and choose **TalosStep > Restart TalosStep** |
| The helper process stopped | The next command starts it again. After three failures in five minutes, choose **Restart TalosStep**. The output channel **TalosStep** has the reason |
| The colors appear, but a step has no definition | Look at the project in **Cases**. A reference that is only known after an evaluation needs its folder in **Folders to evaluate with MSBuild** |
| Another extension also changes the feature files | Turn one of them off. In TalosStep: **Use the TalosStep editor for feature files** |
| No case runs, or the result is missing | Build the project first and read the build output. A missing result file is never shown as a success |
| The case failed before anything started | A file of the attempt is missing or has a type that TalosStep does not run. `BeforeLaunch` and `AfterExit` accept `.exe` files. Run a `.bat` file with `.Run(@"C:\Windows\System32\cmd.exe", "/d", "/c", @"cd /d C:\Folder && call Script.bat")` |
| **This test sent no live data** | Update the `TalosStep*` packages of the test project |
| The evidence has no video | Look at the notice in the window. Older runs may have only the picture of the failure |
| The inspector does not list a window | It may be minimized or run as administrator. Start the application without administrator rights |
| A window says **Unregistered tool window** | Visual Studio asked a part of the extension that had already ended. Close the window, restart Visual Studio and open it again from the **TalosStep** menu |
| **The application does not answer** in the inspector | The application did not answer in 45 seconds. Wait until its window is ready, choose **Restart inspector** and read the controls again |
| A selector finds more than one control | Use the panel that contains the control, or give it an `AutomationId` in the application |

## Features

| | Feature | Where | Status outside Visual Studio | Status in Visual Studio |
|---|---|---|---|---|
| 1 | Project template | **New TalosStep test project...** | Verified | Pending |
| 2 | Completion and colors | `.feature` editor | Verified | Pending |
| 3 | Navigation | F12, **Go to Gherkin**, **Find TalosStep usages** | Verified | Pending |
| 4 | Generation of steps | Light bulb | Verified | Pending |
| 5 | Validation while typing | `.feature` editor, Error List | Verified | Pending |
| 6 | Settings editor | **Settings** | Verified | Pending |
| 7 | Screen inspector | **Screen inspector** | Rules verified, reading of real windows Pending | Pending |
| 8 | Selector test | **Screen inspector** | Rules verified, reading of real windows Pending | Pending |
| 9 | Test recorder | **Test recorder** | Rules verified, reading of real windows Pending | Pending |
| 10 | Case explorer | **Cases** | Verified | Pending |
| 11 | Run and debug | **Cases**, margin, editor | Verified on macOS | Pending |
| 12 | Live run | **Run** | Verified | Pending |
| 13 | Video with the steps | **Evidence** | Timeline verified, reading of the video Pending | Pending |
| 14 | Comparison with the last run that passed | **Evidence** | Verified | Pending |
| 15 | Lifecycle monitor | **Run** | Verified | Pending |

## More

[Architecture](docs/architecture.md), [versions](docs/versions.md), [performance](docs/performance.md), [publishing](docs/publishing.md), [manual tests](docs/manual-tests.md) and [progress](docs/progress.md).
