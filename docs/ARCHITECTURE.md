# Architecture

## Application layers

- `src/Workspace*.cs` builds the WinForms shell, navigation, controls, tray behavior, and page state.
- `src/Wizard*.cs` handles login, online course discovery, local course import, review, and result pages.
- `src/Online.cs` owns authenticated WebView2 sessions used to read course lists and pages.
- `src/SiteCatalog.cs` parses local or public course catalogs into chapters, cards, and counts.
- `src/SiteRun.cs` schedules video work through the `IPlayer` abstraction.
- `src/SiteBrowser.cs` adapts WebView2 media pages to `IPlayer`.
- `src/RunReport.cs` writes stable JSON summaries.
- `tests/` contains unit, parser, CLI, and cancellation coverage.
- `tools/Preview.cs` runs GUI regression checks with temporary local fixtures and injected players.

## Data boundaries

Login and course pages stay inside the WebView2 profile. Local catalog mode reads only the selected directory. Course caches and summaries are written under the user LocalWatch data directory.

## Testing boundary

The GUI preview uses `PlayerFactory` and temporary fixtures so tests do not require a real account, network access, or a course platform session.
