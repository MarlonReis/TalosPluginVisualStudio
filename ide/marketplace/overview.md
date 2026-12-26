# TalosStep: end-to-end tests for Windows applications

**Write what a person does. Watch it happen in your real application. See exactly where it broke.**

TalosStep opens your WPF, Windows Forms or console program, uses it as a person would and checks the result, all from inside Visual Studio.

![One click above a scenario opens the application, runs each step and shows the result](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/recordings/run.gif)

*Every recording on this page shows TalosStep at work in Visual Studio 2026, with a small example application. Waiting time was shortened.*

**Free and open source · Visual Studio 2022 and 2026 · x64 and Arm64 · No telemetry**

## A test that everybody can read

```gherkin
@ORDER-001
Scenario: Save an order
  Given the application is open
  When I fill "#Customer" with "Ana"
  And I fill "#Quantity" with "3"
  And I click "#Save"
  Then I see "Order saved"
```

This is the whole test. The sentences are ready in every new project, and you add your own in C#. Do you prefer only C#? That works too:

```csharp
await Talos.Window("Orders")
    .Fill("#Customer", "Ana")
    .Fill("#Quantity", "3")
    .Click("#Save")
    .ShouldDisplay("Order saved")
    .RunAsync();
```

## Why you will like it

| | |
|---|---|
| **Run** | Run or debug a scenario from the text above it, and follow each step while it happens |
| **Investigate** | See the step that failed, a picture of its moment and the last run that passed, side by side |
| **Write** | Get colors, suggestions and errors while you type. The light bulb creates the steps that are missing |
| **Inspect** | Click a button of your application and get the selector that finds only that button |
| **Record** | Use your application and get the first version of a test. Passwords are never recorded |
| **Set up** | Create a test project from one dialog, and edit its settings without touching JSON |

## See what broke, not only that it broke

![A case fails, and the evidence shows the step, the time limit and the picture of the application](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/recordings/investigate.gif)

A red test is only the start of the work. The **Evidence** window opens at the step that failed. It says how long the step waited, shows the application at that moment and compares it with the last run that passed. Edit boxes are covered in the pictures, so what a person typed does not leak.

From there, one click takes you to the step, to its code or to a new run.

## Write with help at every step

![Suggestions appear while a scenario is written, and the light bulb creates a missing step](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/recordings/write.gif)

- The sentences that your project knows appear while you type.
- A sentence without code gets a wavy line before you run anything.
- **Generate step definition** writes the C# for you. Until you fill it in, the step fails, so an incomplete test never passes.
- **F12** goes from a step to its code, and **Go to Gherkin** goes back.

## Run one case or all of them

![Run all starts every case of the list and the results appear one by one](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/recordings/cases.gif)

**TalosStep Cases** lists every test, also before the first build. Search by ID, title or tag, filter by result, and run again only what failed.

## Find any control with a click

![A click on a button of the application gives its selector](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/recordings/inspect.gif)

Choose **Pick on screen** and click a control. Your application comes to the front and does not receive the click. TalosStep suggests the selectors that find only that control, tests them and inserts the command into your code.

---

# Get started in five minutes

**You need**

- Visual Studio 2022 (17.14 or later) or Visual Studio 2026
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Windows 10 build 19041 or later, with the desktop unlocked while the tests run
- A Windows application to test: WPF, Windows Forms or console

### 1. Install

1. Open **Extensions > Manage Extensions**, search for **TalosStep** and choose **Install**.
2. Close Visual Studio, so that the installation can finish, and open it again.
3. Open a solution and choose **TalosStep > About TalosStep** to see the versions that were found.

### 2. Create a test project

![A new test project is created from a dialog](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/recordings/create.gif)

1. Choose **TalosStep > New TalosStep test project...**, or search for **TalosStep** in **Create a new project**.
2. Give the project a name and a folder.
3. Choose the program (`.exe`) of your application and write the title of its main window. If it is open, choose it in **Open windows**.
4. Keep **Add a sample feature** selected and choose **Create**.

### 3. Run your first test

1. Choose **TalosStep > Cases** and then **Run** next to **SAMPLE-001**.
2. Leave the mouse and the keyboard alone until the run ends, because the test uses them.
3. Read the result in the list. Follow the steps in **TalosStep > Run**.

The sample opens your application and takes a picture of its window. If it passes, everything is ready.

### 4. Write your own test

1. Open the `.feature` file in the folder **Features** and write a scenario, like the one at the top of this page.
2. Do you not know the name of a control? Choose **TalosStep > Screen inspector**, your window and **Pick on screen**.
3. Give each scenario its own ID, such as `@ORDER-001`. The results and the evidence use it.

### 5. Record a test instead

1. Choose **TalosStep > Test recorder**, the window of your application and **Record**.
2. Use the application as a person would. Only that window and its dialogs are observed.
3. Choose **Add check** to say what must be on the screen at the end.
4. Choose **Generate preview**, read the test and choose **Insert**. One undo removes it.

### 6. When a test fails

1. Choose **Open evidence** in the Run window.
2. Move on the timeline to see the application at each moment.
3. Fix the problem and choose **Run again**.

To always have a run to compare with, turn on **Keep evidence for passing runs** in **Tools > Options > TalosStep**.

## Questions and problems

| What you see | What to do |
|---|---|
| A message about the .NET 10 runtime | Install the .NET 10 SDK and choose **TalosStep > Restart TalosStep** |
| Your application is not in the list of windows | Restore its window. Start it without administrator rights |
| A selector finds more than one control | Use one of the suggestions, or give the control an `AutomationId` |
| Another extension also changes `.feature` files | Turn off **Use the TalosStep editor for feature files** in **Tools > Options > TalosStep** |

The [complete guide](https://github.com/MarlonReis/TalosPluginVisualStudio/blob/main/ide/README.md) has every feature. The [TalosStep framework](https://github.com/MarlonReis/Talos) has every command that a test can use.

## Your data stays with you

The extension sends no telemetry and no data to a server. Typed text is recorded only when you ask for it, and a password never.

## This is a preview

**The manual tests are not complete.** Automated tests install the extension in Visual Studio 2022 and 2026, open its windows and run sample cases, but nobody has completed the manual tests. It also uses some preview APIs of Visual Studio, so details can change. Try it on a copy of your project first.

Something is missing or wrong? Tell us in the [issues on GitHub](https://github.com/MarlonReis/TalosPluginVisualStudio/issues). Each report makes the next version better.
