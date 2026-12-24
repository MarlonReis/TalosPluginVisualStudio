# TalosStep for Visual Studio

TalosStep brings your UI tests for Windows applications into Visual Studio. Write scenarios in Gherkin, connect each sentence to C# code and follow the run from the editor.

## Features

- **Gherkin editor:** syntax colors, completion, table formatting and errors as you type.
- **Navigation:** go from a step to its C# definition and see where each definition is used.
- **Step generation:** create missing step definitions from the editor.
- **Run and debug:** find, filter, run and debug test cases in one panel.
- **Failure analysis:** compare a run with the last one that passed.
- **Screen inspector:** find selectors for the controls of your application.
- **Test recorder:** record your actions as a starting point for a test. Passwords are never recorded.
- **Project wizard:** create a test project and edit `talosstep.json` in its own editor.

## Requirements

- Visual Studio 2022 (17.14 or later) or Visual Studio 2026, on x64 or Arm64
- .NET 10 SDK
- Windows 10, build 19041 or later
- A test project that uses the `TalosStep` packages

## Before you run tests

Tests use the real mouse and keyboard. Keep the desktop unlocked and do not use the computer during a run.

## Privacy

The extension sends no telemetry and no data to a server. Everything stays on your computer.

## Preview

This is a preview version. It uses some preview APIs of Visual Studio, and details can change. Please report problems on [GitHub](https://github.com/MarlonReis/TalosPluginVisualStudio/issues). The [guide](https://github.com/MarlonReis/TalosPluginVisualStudio/blob/main/ide/README.md) explains each feature.
