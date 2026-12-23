# TalosStep for Visual Studio

Write, run and investigate end-to-end tests of WPF, WinForms and console applications.

**This is a preview.** It uses some preview APIs of Visual Studio, and details can change.

- **Write.** Colors, completion and validation for `.feature` files, creation of missing steps, and navigation between Gherkin and C#.
- **Run.** A list of all cases, run and debug from the editor, and each step on the screen while it happens.
- **Investigate.** The step that failed with the picture of its moment, and a comparison with the last run that passed.
- **Inspect and record.** Find a selector that matches only one control, or record a test from what you do. Passwords are never recorded.

## Requirements

- Visual Studio 2022 17.14 or later, or Visual Studio 2026
- .NET 10 SDK
- Windows 10 build 19041 or later
- A test project that uses the `TalosStep` packages. The menu **TalosStep > New TalosStep test project...** creates one

## Privacy

The extension sends no telemetry and no data to a server. Everything stays on your computer.

[Guide](https://github.com/MarlonReis/TalosPluginVisualStudio/blob/main/ide/README.md) | [Problems and ideas](https://github.com/MarlonReis/TalosPluginVisualStudio/issues)
