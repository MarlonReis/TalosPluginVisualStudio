# Performance

Measured on 2026-12-23 on a Mac with an Apple M2 Pro (10 cores) and 16 GB, with macOS and the .NET SDK 10.0.404. The helper processes are the same files that the package contains, but Visual Studio was not there. Nothing here is a number of Windows. Step 46 of the [manual tests](manual-tests.md) repeats the measurements in Visual Studio 2022 and 2026.

| Subject | Goal | Result | Status |
|---|---|---|---|
| Activation of the extension in Visual Studio | 1 s from the menu to the prompt | None | Pending |
| Helper process, from its start to the first answer | 1 s | About 0.1 s each | Verified |
| First analysis of 200 features and 2,000 cases | 5 s | 953 ms with MSBuild evaluation, 159 ms without | Verified |
| Analysis after one change | 200 ms | 136 ms at most | Verified |
| Diagnostics of a file that opens, with the pause before the validation | 500 ms | Median 304 ms, 319 ms at most | Verified |
| Completion | 100 ms | Median 2.5 ms, p95 5.4 ms, 29 ms at most | Verified |
| **Cases** with 2,000 cases: list, filter and groups, without drawing | 200 ms | 40 ms | Verified |
| Drawing of the windows | No visible delay | None | Pending |
| Start of a step until the helper process knows it | 300 ms until the screen | Median 0.4 ms, 26.2 ms at most. The screen is not in it | Pending |
| Memory of the helper processes after one hour of use | It stops growing | One hour on two systems of GitHub: at most 320 and 259 MB on one, 142 and 85 MB on the other after the first ten minutes, both stable (run 51462352464) | Verified outside Visual Studio |
| Memory and time of the inspector and of the picture of a recording | 1 s for a picture | None | Pending |

## One hour of use

`ide-long.yml` ran it on 2026-12-23 on the machines of GitHub, which are slower than the Mac above.

| Subject | First system | Second system |
|---|---|---|
| Rounds of open, edit, completion and cases | 2,139 | 2,093 |
| Start of the two processes | 155 and 149 ms | 269 and 251 ms |
| Completion: median, p95, highest | 1.4, 1.8 and 80 ms | 2.3, 2.8 and 54 ms |
| Diagnostics of a file that opens: median, p95, highest | 381.9, 403.7 and 1,452.7 ms | 405.3, 443.5 and 2,506.9 ms |

The highest opening is above the goal of 500 ms on both systems. The median and the p95 are below it. The summary of the run does not name the systems. The first is most likely Linux and the second Windows, which was not checked.

## Method

- **Project.** 200 generated features with 2,000 cases and one suite. `PerformanceTests` creates a project of this size.
- **Analysis.** `PerformanceTests` fails above the goal, in every run of the tests.
- **One hour.** `PerformanceTests.LongUseKeepsTheMemory` starts the two helper processes and talks to them as Visual Studio does. Each second it opens a feature, adds a scenario, asks for the completion, waits for the diagnostics, and asks the other process for the cases. It reads the resident memory from the system every minute. It takes a few seconds in the normal run and one hour in `.github/workflows/ide-long.yml`, on Linux and Windows. The numbers above come from 832 rounds in 22 minutes on the Mac, with a script that did the same.
- **Steps.** See **Performance of the live view** in [progress.md](progress.md).

The goals are the ones of the requirements when they had one. The others are ours: start, completion, opening, memory and picture.
