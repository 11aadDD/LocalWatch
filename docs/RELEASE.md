# Release checklist

1. Update `src\Version.cs`.
2. Update the output version in `tools\Package.ps1`.
3. Run `build.cmd test`.
4. Verify that no user data, logs, course exports, or private handoff notes are in the release tree.
5. Prepare the WebView2 runtime and notice files according to `THIRD_PARTY_NOTICES.md`.
6. Run `tools\Package.ps1` with the WiX toolset (produces the MSI and portable ZIP).
7. Run `tools\Bundle.ps1` with WiX 3.14 to wrap the MSI into `LocalWatch-<version>-Setup.exe`. The bundle downloads/installs the WebView2 Evergreen Runtime silently only when no runtime is detected, then installs the MSI. Pass the Evergreen bootstrapper from https://developer.microsoft.com/microsoft-edge/webview2/ (or let the script download it).
8. Publish the Setup.exe bundle, MSI, portable ZIP, SHA-256 file, `QuickStart.html`, and `Author.html` as GitHub Release assets.
9. Sign Windows binaries when a signing certificate is available.
