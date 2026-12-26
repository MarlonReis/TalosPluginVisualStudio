<img src="ide/docs/images/logo.png" alt="TalosStep logo" width="120">

# TalosStep for Visual Studio

Write, run and investigate [TalosStep](https://github.com/MarlonReis/Talos) tests of Windows applications without leaving Visual Studio.

[![Tests](https://github.com/MarlonReis/TalosPluginVisualStudio/actions/workflows/ide.yml/badge.svg?branch=main)](https://github.com/MarlonReis/TalosPluginVisualStudio/actions/workflows/ide.yml)
[![Results](https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2FMarlonReis%2FTalosPluginVisualStudio%2Fbadges%2Ftests.json)](https://github.com/MarlonReis/TalosPluginVisualStudio/actions/workflows/ide.yml)
[![Coverage](https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2FMarlonReis%2FTalosPluginVisualStudio%2Fbadges%2Fcoverage.json)](#quality)
[![Mutation score](https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2FMarlonReis%2FTalosPluginVisualStudio%2Fbadges%2Fmutation.json)](#quality)

[![Version](https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2FMarlonReis%2FTalosPluginVisualStudio%2Fbadges%2Fversion.json)](ide/marketplace/release-notes.md)
[![Marketplace](https://img.shields.io/badge/Marketplace-preview-5c2d91)](https://marketplace.visualstudio.com/items?itemName=TalosStep.TalosStep)
[![Visual Studio](https://img.shields.io/badge/Visual%20Studio-2022%20(17.14%2B)%20%7C%202026-5c2d91)](#requirements)
[![.NET](https://img.shields.io/badge/.NET-10-512bd4)](#requirements)
[![License](https://img.shields.io/badge/license-MIT-blue)](#license)

> **Preview.** Automated tests install the extension in Visual Studio 2022 and 2026, open its windows and run sample cases, but nobody has completed the manual tests. [Progress](ide/docs/progress.md) says what is verified and what is pending.

![One click above a scenario opens the application, runs each step and shows the result](ide/docs/images/recordings/run.gif)

The recordings on this page show the extension in Visual Studio 2026, with a small example application. Waiting time was shortened.

**Contents:** [What it does](#what-it-does) · [Requirements](#requirements) · [Install](#install) · [How to use](#how-to-use) · [Settings](#settings) · [Privacy and safety](#privacy-and-safety) · [Build and test](#build-and-test) · [Quality](#quality) · [Documentation](#documentation) · [License](#license)

## What it does

TalosStep is a framework for end-to-end tests of WPF, Windows Forms and console applications. The tests are C# or Gherkin. This extension brings them into the editor.

| | |
|---|---|
| **Write** | Colors, completion and validation for `.feature` files. The light bulb creates the missing steps. Navigation and renaming work between Gherkin and C# |
| **Run** | A list of all cases, also before the first build. Run or debug from the list, from the margin or from the line above a scenario. Each step appears while it happens |
| **Investigate** | The step that failed is already selected, with the picture of its moment and a comparison with the last run that passed |
| **Inspect and record** | Find a selector that matches only one control, or record a test from what you do. A password is never recorded |
| **Configure** | A template for a new test project, and an editor for `talosstep.json` that says where each value comes from |

## Requirements

- Visual Studio 2022 17.14 or later, or Visual Studio 2026, on x64 or Arm64. The same package is for both
- .NET 10 SDK
- Windows 10 build 19041 or later, with an unlocked desktop to run tests
- A test project that uses the `TalosStep` packages. The extension can create one

## Install

In Visual Studio, open **Extensions > Manage Extensions**, search for **TalosStep** and choose **Install**. Close Visual Studio to finish. The extension is also in the [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=TalosStep.TalosStep).

Then open a solution and choose **TalosStep > About TalosStep** to see that everything was found.

To use the code of this repository instead, build the package on Windows:

```powershell
git clone https://github.com/MarlonReis/TalosPluginVisualStudio
cd TalosPluginVisualStudio
git clone --branch visual-studio-extension https://github.com/MarlonReis/Talos framework
cd ide
dotnet build TalosStep.VisualStudio.slnx -c Release
```

Close Visual Studio and open the `.vsix` file in `ide/src/TalosStep.VisualStudio.InProc/bin/Release`.

## How to use

### 1. Create a project

Choose **TalosStep > New TalosStep test project...** (or search for **TalosStep** in **Create a new project**), and give the name, the folder and the application to test. The new project has a feature file, its step definitions and a `talosstep.json`.

![A new test project is created from a dialog](ide/docs/images/recordings/create.gif)

### 2. Write a test

Write the scenario in a `.feature` file:

```gherkin
Feature: Address

  @REG-001 @smoke
  Scenario: Save a new address
    Given the registration of "Ana" is open
    When I fill the street with "Main Street"
    Then the address is saved
```

![Suggestions appear while a scenario is written, and the light bulb creates a missing step](ide/docs/images/recordings/write.gif)

A step without a definition has a wavy line. Its light bulb creates the C# method. **F12** goes from the step to its definition, and **Go to Gherkin** goes back.

### 3. Run it

Choose **Run** above the scenario, or open **TalosStep > Cases**. The **Run** window shows each command, how much of its limit it used, and the processes that started before and after the application.

![Run all starts every case of the list and the results appear one by one](ide/docs/images/recordings/cases.gif)

The tests use the real mouse and keyboard, so do not touch them during a run.

### 4. Investigate a failure

Choose **Open evidence**. The window compares the run with the last one that passed, step by step and picture by picture. **Go to step** and **Go to definition** open the code, and **Copy summary** gives a text for a bug report.

![A case fails, and the evidence shows the step, the time limit and the picture of the application](ide/docs/images/recordings/investigate.gif)

### 5. Find a selector or record a test

- **TalosStep > Screen inspector**: choose the window, then **Pick on screen**. The window says how many controls the selector finds and suggests a better one.
- **TalosStep > Test recorder**: choose the window, then **Record**. Use the application, add a check, and the recorder writes the C# or the Gherkin.

![A click on a button of the application gives its selector](ide/docs/images/recordings/inspect.gif)

The [complete guide](ide/README.md) has every command, the known limits and the solutions of common problems.

## Settings

In **Tools > Options > TalosStep**:

| Setting | What it does |
|---|---|
| **Use the TalosStep editor for feature files** | Turn it off when another extension edits these files |
| **Folders to evaluate with MSBuild** | Empty at first. An evaluation can run code of a project, so add only folders that you trust |
| **Show the usages above the method** | One total above the method instead of one count above each definition |
| **Warn before a run** | Reminds you not to use the mouse and the keyboard |
| **Explain breakpoints in definitions** | Explains when a definition runs, before a debug run |
| **Keep evidence for passing runs** | Keeps the recording of runs that pass, to compare them later |

The settings of the tests are in `talosstep.json`. **TalosStep > Settings** edits that file.

The extension is in English and in Brazilian Portuguese. It follows the language of Visual Studio.

## Privacy and safety

- No telemetry, and no data goes to a server.
- The log never has typed values, secrets or texts from the screen.
- Projects are only evaluated by MSBuild in the folders that you chose.
- The work happens in helper processes. When one fails, Visual Studio stays open and a message offers the restart.

## Build and test

The tests of the engine run on Windows, macOS and Linux. The package is only created on Windows.

```bash
git clone --branch visual-studio-extension https://github.com/MarlonReis/Talos framework
cd ide
dotnet build TalosStep.VisualStudio.slnx -c Release
dotnet tests/TalosStep.Ide.Engine.Tests/bin/Release/net10.0/TalosStep.Ide.Engine.Tests.dll
dotnet tests/TalosStep.VisualStudio.Tests/bin/Release/net8.0-windows8.0/TalosStep.VisualStudio.Tests.dll
```

The commit of the framework that the workflows use is `FRAMEWORK_REF` in [`.github/workflows`](.github/workflows).

| Folder | Content |
|---|---|
| `ide/src/TalosStep.Ide.Protocol` | The messages between the extension and its helpers |
| `ide/src/TalosStep.Ide.Engine` | The rules: Gherkin, C#, runs, evidence and recorder |
| `ide/src/TalosStep.Ide.Host` | The helper process and its language server |
| `ide/src/TalosStep.Ide.Platform` | The calls that are different on each system |
| `ide/src/TalosStep.Ide.Inspector` | The helper process that reads the screen |
| `ide/src/TalosStep.VisualStudio` | The commands and windows, outside the process of Visual Studio |
| `ide/src/TalosStep.VisualStudio.InProc` | The small part that must run inside Visual Studio, and the package |

## Quality

- **Coverage** adds the lines and the branches of all seven modules, from the runs on Linux and Windows. The workflow fails when `Protocol`, `Engine` or `Host` has less than 100%. "Partial" means that a module had no report in the last run.
- **Mutation score** is the share of small changes in the code that make a test fail. It covers `Protocol`, `Engine`, `Host`, `Platform` and `TalosStep.VisualStudio`. The two modules that need the Windows desktop or the process of Visual Studio, `Inspector` and `InProc`, are not in the campaign. A change that no test can see needs a written reason in [`mutation-equivalents.json`](ide/mutation-equivalents.json).
- What only happens inside Visual Studio has [steps to check by hand](ide/docs/manual-tests.md).

## Documentation

[Guide](ide/README.md) · [Architecture](ide/docs/architecture.md) · [Versions](ide/docs/versions.md) · [Performance](ide/docs/performance.md) · [Manual tests](ide/docs/manual-tests.md) · [Publishing](ide/docs/publishing.md) · [Progress](ide/docs/progress.md) · [Release notes](ide/marketplace/release-notes.md)

Problems and ideas are welcome in the [issues](https://github.com/MarlonReis/TalosPluginVisualStudio/issues).

## License

[MIT](LICENSE.txt)
