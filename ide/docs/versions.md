# Versions

The extension, its helper processes and their protocol have one version, in `Version` of `ide/Directory.Build.props`. `PackageTests.EveryPartHasTheSameVersion` compares it with the manifest and with `ProtocolInfo.Version`. A helper process of another version is refused with a message to reinstall the extension. This can only happen after a damaged installation, because all of them come in the same package.

## Accepted packages

The version of the extension does not have to be the one of the `TalosStep*` packages. The extension looks at what the packages can do.

| `TalosStep*` packages of the test project | Editor, navigation, cases | Run and debug | Live run and lifecycle | Evidence |
|---|---|---|---|---|
| With run events and `TalosStep.MSTest` (0.2.0) | Yes | Yes | Yes | Yes |
| Before run events | Yes | Yes | No. The panel shows only the result and asks for an update of the packages | Yes |
| Newer, with another version of the evidence format | Yes | Yes | Unknown events are ignored | A message asks for an update of the extension |

An old package turns off only the feature that needs the new one.

The combinations were tested with prepared events and files. A project with the packages of NuGet.org is step 47 of the [manual tests](manual-tests.md), **Pending**.

## Order of publication

1. The `TalosStep*` packages with the changes of prompts 05 (`TalosStep.MSTest` and the template) and 07 (run events).
2. The extension.

The dialog **New TalosStep test project** creates references to those packages. `packages-published` in `release-checks.json` blocks the extension until they are on NuGet.org.

Checked on 2026-12-23: NuGet.org has `TalosStep`, `.Core`, `.Gherkin`, `.Lifecycle` and `.Windows` 0.1.0, all from before the changes. `TalosStep.MSTest` is not there, so a new project from the dialog fails to restore with `NU1101`. A published version cannot be replaced, so the packages with the changes are 0.2.0, which is not published yet. The extension carries the template of that version.

## From preview to stable

The first version is a preview. It becomes stable when all of this is true:

- Every check in `release-checks.json` is **Passed** in Visual Studio 2022 17.14 and 2026.
- The preview APIs that it uses are stable, or worked without a change in three minor versions of Visual Studio in a row. They are the language server client, CodeLens, the text tagger and the output window.
- The goals of [performance](performance.md) are met on Windows.
- No known defect loses work, runs code from a solution that is not trusted or shows a secret.
- The package was in the Marketplace as a preview for at least 30 days, without an open defect of that kind.

The largest risk is an update of Visual Studio 2026 that changes a preview API. The editor would stop, and **Use the TalosStep editor for feature files** turns it off without removing the extension.
