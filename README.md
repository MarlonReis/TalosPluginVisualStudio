# TalosStep for Visual Studio

The extension of [TalosStep](https://github.com/MarlonReis/Talos) for Visual Studio 2022 (17.14 or later) and Visual Studio 2026. It is a preview that is not published yet.

- [Guide of the extension](ide/README.md)
- [Architecture](ide/docs/architecture.md)
- [Progress and what is pending](ide/docs/progress.md)

## Build

The extension uses the sources and the tools of the framework, from a clone in `framework/`:

```bash
git clone --branch visual-studio-extension https://github.com/MarlonReis/Talos framework
cd ide
dotnet build TalosStep.VisualStudio.slnx -c Release
```

The commit that the workflows use is `FRAMEWORK_REF` in `.github/workflows`. The VSIX is only created on Windows.
