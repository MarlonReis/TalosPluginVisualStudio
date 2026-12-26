# Publishing the extension

The workflow **Release the Visual Studio extension** (`.github/workflows/ci.yml`) starts only by hand.

| Mode | What it does |
|---|---|
| `rehearsal`, the default | Builds, tests and checks the package, keeps it with the reports, and lists what blocks a release. It publishes nothing |
| `publish-preview` | Publishes a package that is marked as a preview, also with pending checks. It lists them, and the store page must say that the manual tests are not complete |
| `publish` | Does the same as the rehearsal, and stops when a check is not **Passed** for these sources. Then it waits for the approval of the environment `marketplace` and publishes |

## Sign-in, once

No token is stored. GitHub proves the identity of the run, and the Marketplace gives it a token for a short time. Microsoft calls this [trusted publishing](https://learn.microsoft.com/visualstudio/extensibility/walkthrough-publishing-a-visual-studio-extension-via-command-line).

1. Sign in to the [Marketplace publisher page](https://marketplace.visualstudio.com/manage) and create the publisher. Its identifier must be the one in `ide/marketplace/publish.json`, now `TalosStep`. Change the file when that name is taken.
2. In the publisher, add a trusted publishing policy for this repository, and the workflow `ci.yml`. When the page also asks for an environment, it is `marketplace`.
3. Optional: in GitHub, open **Settings > Environments** and create `marketplace`. Add required reviewers and allow only the branch `main`.

Never write a token in a file, in a workflow, in an issue or in a chat. The workflow asks the Marketplace for a credential that lasts some minutes, and gives it to the publisher tool of Microsoft. The version of the tool is fixed in `ci.yml`, because 18.12 and 18.13 do not publish. Change it only after another project published with the new one.

If the Marketplace does not accept the policy, publish by hand on the publisher page with the package that the workflow kept.

A policy that expired before its first use can be opened again for 48 hours on the same page.

## Before each release

1. Change `Version` in `ide/Directory.Build.props`, in the manifest and in `ProtocolInfo.Version`. A test compares them.
2. Write the new section in `ide/marketplace/release-notes.md`.
3. Do the [manual tests](manual-tests.md) with the package of the rehearsal, and update `release-checks.json`.
4. Run the rehearsal again and read the list of checks. It must be empty.
5. Run the workflow with `publish`, from `main`.

The Marketplace replaces a version that already exists, so never publish the same version twice.
