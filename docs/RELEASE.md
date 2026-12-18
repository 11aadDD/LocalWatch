# Release checklist

1. Update `src\Version.cs`.
2. Update the output version in `tools\Package.ps1`.
3. Run `build.cmd test`.
4. Verify that no user data, logs, course exports, or private handoff notes are in the release tree.
5. Prepare the WebView2 runtime and notice files according to `THIRD_PARTY_NOTICES.md`.
6. Run `tools\Package.ps1` with the WiX toolset.
7. Publish the MSI, portable ZIP, SHA-256 file, `QuickStart.html`, and `Author.html` as GitHub Release assets.
8. Sign Windows binaries when a signing certificate is available.
