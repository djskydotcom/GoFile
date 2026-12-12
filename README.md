# GoFile // PROTOTYPE 0001
Fast, task-oriented Windows file navigation for people who work in the filesystem.

## v0.1 architecture
- GoFile.App: WPF UI, dark-mode-first, virtualized list.
- GoFile.Core: filesystem models, abstractions, persistent Stack logic.
- GoFile.Windows: Windows/UNC filesystem implementation and future shell integrations.

## Performance rules
- Never block the UI on filesystem work.
- Navigation is cancellable.
- Enumerate progressively rather than materializing an entire directory first.
- File size is shown; directory size is never recursively calculated automatically.
- No thumbnails/previews/EXIF/checksums in v0.1.
- SMB/UNC paths are handled through Windows rather than implementing SMB.

## Build on Windows
`dotnet restore GoFile.sln && dotnet build GoFile.sln -c Debug`

## Run
`dotnet run --project src/GoFile.App/GoFile.App.csproj`

## Next slice
1. Real Back/Forward/Up/Refresh commands and shortcuts.
2. Breadcrumb path control with lazy sibling-folder menu.
3. Human-readable file sizes + optional Size Heat.
4. Persistent multi-folder Stack UI.
5. Configurable context-menu action engine.
6. Filtering and sorting.
