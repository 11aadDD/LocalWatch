# Contributing

## Development prerequisites

- Windows 10 or Windows 11
- .NET Framework 4.6.2 targeting pack
- .NET Framework 4.x `csc.exe`
- WebView2 SDK assemblies for compilation
- WebView2 Runtime for GUI execution

The project intentionally uses the system C# compiler and does not require NuGet for the existing build. Place the WebView2 assemblies expected by `build.cmd` beside the build script, or adapt the local build environment without committing those binaries.

## Build and test

```bat
build.cmd
build.cmd test
```

The test command runs unit assertions, CLI scenarios, catalog fixtures, and the WinForms preview workflow. It does not contact a real course account.

## Change guidelines

- Keep user-visible course actions explicit and cancellable.
- Do not add credentials, cookies, or real course exports to the repository.
- Add regression coverage for state, navigation, cancellation, and report changes.
- Keep release-only files out of source commits.
- Update `README.md`, `SITE.md`, and release notes when behavior changes.
