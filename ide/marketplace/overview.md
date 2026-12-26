# TalosStep for Visual Studio

Test your Windows applications from start to finish without leaving Visual Studio. Write what a person does in plain sentences (Gherkin) or in C#, run it on the real application, and see the exact moment when something went wrong.

![A test runs and each step appears while it happens](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/run.gif)

*The animations on this page are illustrations made from the layout and the texts of the extension. They are not recordings of Visual Studio.*

> **Preview. The manual tests are not complete.** Automated tests install the extension in Visual Studio 2022 and 2026, open its windows and run sample cases, but nobody has completed the manual tests. Try it on a copy of your project first, and tell us what fails in the [issues on GitHub](https://github.com/MarlonReis/TalosPluginVisualStudio/issues).

## What you can do

| | |
|---|---|
| **Write** | Colors, suggestions and errors while you type, and missing steps created for you |
| **Run and debug** | All cases in one list. Run one, some or all of them |
| **Investigate** | The step that failed, the picture of its moment and a comparison with the last run that passed |
| **Inspect** | The right selector for each button and field of your application |
| **Record** | A first version of a test from what you do. Passwords are never recorded |
| **Set up** | A new test project from one dialog, and an editor for its settings |

## Before you start

- Visual Studio 2022 (17.14 or later) or Visual Studio 2026, on x64 or Arm64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Windows 10, build 19041 or later
- A Windows application to test: WPF, Windows Forms or console

## Step by step

### 1. Install the extension

1. In Visual Studio, open **Extensions > Manage Extensions** and search for **TalosStep**.
2. Choose **Install** and close Visual Studio, so that the installation can finish.
3. Open Visual Studio again, open a solution and choose **TalosStep > About TalosStep**. The window shows the versions that were found.

### 2. Create a test project

![A new test project is created from a dialog](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/create.gif)

1. Choose **TalosStep > New TalosStep test project...**, or search for **TalosStep** in **Create a new project**.
2. Give the project a name and a folder.
3. Choose the program (`.exe`) of your application and write the title of its main window.
4. Keep **Add a sample feature** selected and choose **Create**.

The new project has a sample test that opens your application and takes a picture of its window.

### 3. Run your first test

1. Choose **TalosStep > Cases**. The list shows every test, also before the first build.
2. Choose **Run** next to **SAMPLE-001**.
3. Do not use the mouse and the keyboard until the run ends, because the test uses them.
4. Follow each step in **TalosStep > Run**, and read the result in the list.

### 4. Write your own test

![A missing step is created with the light bulb](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/write.gif)

1. Open the `.feature` file in the folder **Features**.
2. Write a scenario. The sentences that already exist appear while you type:

   ```gherkin
   @REG-001
   Scenario: Save a new address
     When I fill "#Street" with "Main Street"
     And I click "#Save"
     Then I see "Saved"
   ```

3. A wavy line shows a sentence that has no code yet. Open the light bulb and choose **Generate step definition**.
4. Write in C# what the step does. Until then the step fails, so an incomplete test never passes.

Press **F12** on a step to go to its code. In the code, **Go to Gherkin** goes back.

### 5. Find the name of a button or a field

![The inspector finds the selector of a button and inserts it into the test](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/inspect.gif)

1. Open your application and choose **TalosStep > Screen inspector**.
2. Choose the window of the application, and then **Pick on screen**.
3. Click the button or the field. Your application does not receive this click.
4. Choose **Use** next to a suggestion, and **Test selector** to confirm that it finds only one control.
5. Put the cursor in a C# test and choose **Insert into test**.

### 6. Record a test

1. Choose **TalosStep > Test recorder**, the window of your application and **Record**.
2. Use the application as a person would. Only that window and its dialogs are observed.
3. Choose **Add check** to say what must be on the screen at the end.
4. Choose **Generate preview**, read the test and choose **Insert**. One undo removes it.

### 7. Find out why a test failed

![The step that failed next to the last run that passed](https://raw.githubusercontent.com/MarlonReis/TalosPluginVisualStudio/main/ide/docs/images/investigate.gif)

1. After a failure, choose **Open evidence** in the run window. The step that failed is already selected.
2. Move on the timeline to see the application in each moment.
3. Look at **Last run that passed**. To always have one, turn on **Keep evidence for passing runs** in **Tools > Options > TalosStep**.
4. Choose **Go to step** or **Go to definition**, fix the problem and choose **Run again**.

## If something does not work

| What you see | What to do |
|---|---|
| A message about the .NET 10 runtime | Install the .NET 10 SDK and choose **TalosStep > Restart TalosStep** |
| Your application is not in the list of windows | Restore its window. Start it without administrator rights |
| A selector finds more than one control | Use one of the suggestions, or give the control an `AutomationId` |
| Another extension also changes `.feature` files | Turn off **Use the TalosStep editor for feature files** in **Tools > Options > TalosStep** |

The [complete guide](https://github.com/MarlonReis/TalosPluginVisualStudio/blob/main/ide/README.md) has every feature and more solutions.

## Your data stays with you

The extension sends no telemetry and no data to a server. Typed text is recorded only when you ask for it, and a password never.

## This is a preview

It uses some preview APIs of Visual Studio, and details can change. Tell us what is missing or wrong in the [issues on GitHub](https://github.com/MarlonReis/TalosPluginVisualStudio/issues).
