# GoFile // PROTOTYPE 0005

Fast, task-oriented Windows file navigation for people who work in the filesystem.

GoFile is a focused Windows file manager built around quick navigation, lightweight file operations, and a persistent working Stack.

The goal is not to recreate every feature of Windows Explorer. GoFile is intentionally compact: move through the filesystem quickly, find what you need, collect files from different locations, and act on them without turning the interface into a full desktop suite.

## Current prototype

PROTOTYPE 0005 // rev.35

rev.35 represents the current working prototype and includes the core navigation, file-operation, filtering, sorting, and Stack workflows.

## Architecture

### GoFile.App

WPF desktop UI.

Responsibilities include:

- dark-mode-first interface
- virtualized file lists
- Start and filesystem navigation
- breadcrumbs
- Back / Forward / Up / Refresh
- filtering and sorting
- file selection and context actions
- Stack presentation and sorting
- keyboard shortcuts
- status and operation feedback

### GoFile.Core

Core filesystem models and application logic.

Responsibilities include:

- filesystem entry models
- filesystem abstractions
- Stack membership
- Stack operations
- reusable logic independent of the Windows UI

### GoFile.Windows

Windows-specific filesystem implementation.

Responsibilities include:

- Windows directory enumeration
- local and UNC path handling
- Windows shell integration
- Windows-specific file operations

## Navigation

GoFile uses a virtual `Start` location above the filesystem.

Example:

Start › C: › Users › Anthony › Documents

`Start` displays available drives without pretending to be a physical filesystem path.

Navigation supports:

- Back
- Forward
- Up
- Refresh
- clickable breadcrumbs
- direct path entry
- sibling-folder navigation from breadcrumbs
- local drives
- UNC/network paths

Going Up from a drive root returns to Start.

## File list

The main file view is designed for fast scanning rather than previews.

Columns include:

- Name
- Size
- Type
- Modified
- Created

Folders remain grouped ahead of files while normal column sorting is applied within the listing.

The current location can also be filtered without changing the underlying directory contents.

## File operations

GoFile supports the normal day-to-day filesystem operations:

- Open
- Copy
- Cut
- Paste
- New folder
- Rename
- Delete to Recycle Bin
- Copy full path

Keyboard shortcuts include:

- `Ctrl+C` — Copy
- `Ctrl+X` — Cut
- `Ctrl+V` — Paste
- `F2` — Rename
- `Delete` — Move to Recycle Bin
- `Ctrl+Shift+C` — Copy full path
- `Ctrl+Z` — Undo the most recent supported rename, batch rename, or single-item move
- `F5` — Refresh
- `Alt+Left` — Back
- `Alt+Right` — Forward
- `Alt+Up` — Up
- `Ctrl+L` — Edit path
- `Space` — Add selection to Stack

The file-list context menu can open PowerShell in the current folder. Undo is
limited to the latest rename, batch rename, or single-item move in this session and is offered
only when the filesystem can verify the item's identity before and after the
operation. It will not overwrite an existing item. Cross-volume moves and batch
moves cannot be undone.

### Batch rename

Choose **Batch rename...** in the Stack panel. It uses selected Stack entries,
or the entire Stack when none are selected, in Stack sequence order. It is also
available from the Browser and Stack item context menus. Batch rename currently
supports regular files only; folders, linked/reparse-point files, missing files, inaccessible files, and files whose
identity cannot be verified are reported in the preview and block applying.

Add, reorder, and edit operations while the before-and-after preview updates.
Options include find/replace, prefix/suffix, sequential numbers or letters,
replacing or adjusting the last number, insertion/removal, case changes, spaces,
trimming, regex with capture groups, creation dates, extension changes, wildcards,
conditions, and templates. Each operation has a short description in the window.
Templates support `{name}`, `{ext}` (including the dot), `{counter}`,
`{created:yyyyMMdd}`, and `{parent}`. Numbers follow the original item order;
skipped items can leave gaps. Extensions are preserved unless the extension
operation explicitly changes them.

The preview reports duplicate and existing destinations. Names that would
collide with another item in the batch, including swaps, are blocked rather than
overwritten. GoFile rechecks file identity and destinations before each rename;
partial failures are reported. After confirmation, successful changes update
Stack paths and retain their sequence numbers. Ctrl+Z can undo verified successful
renames in the current session until a subsequent file operation; changed files
or occupied original names are not overwritten and are reported.

### Context-menu targeting

Browser and Stack menus use the same registered-action targeting rules. Right-clicking
an item in the selection targets the whole selection; right-clicking an unselected
item targets only that item without changing the existing selection. Right-clicking
blank space offers folder actions only. The context-menu key and Shift+F10 use the
current selection. Stack actions use Stack selection, never browser selection.
Single-item actions are disabled for multiple targets. Paste uses the folder captured
when the menu opens, independently of the selected items. Moves and Recycle Bin
operations show the affected paths and count before proceeding.

Choose the **gear** in the status bar to show or hide actions and move them up or
down. Adjacent actions with different group names have a separator between them.
These settings affect menus, not keyboard shortcuts. Save applies the choices;
Cancel leaves them unchanged. **Restore defaults** resets the registered menu
actions when saved. Settings are stored in versioned JSON at
`%LOCALAPPDATA%\GoFile\settings.json`. If loading fails, GoFile leaves the file
untouched and disables settings changes for that session.

**New folder...** creates a single folder in the current directory, even when an
item is selected. It will not reuse or overwrite an existing name.

### Custom tools and menu icons

In Settings, turn **Show context-menu icons** on or off. Select **Manage custom
tools...** to add, edit, remove, import, or export tools. Optional Notepad and
Explorer examples can be added there. Choose **Done** and then **Save** in Settings
to apply changes. Tools appear only for supported Browser or Stack targets and
can be reordered or hidden with the other actions.

Each tool uses a full path to an `.exe` and one argument per line. Put `{path}`
on exactly one line for a single target, or `{paths}` for multiple targets; GoFile
passes each path as a separate argument, so do not add quotes; blank lines are
ignored. Select whether the
tool supports files, folders, and multiple targets. Shells, script interpreters,
and script files are not supported. GoFile displays the executable, argument
template, target count, and paths before launching. This is not a sandbox: run
only programs you trust. Imported tools never run automatically; review their
executable paths and arguments first. Tool exports include those local paths and
arguments. Other Settings sections are not yet included.

Paste uses the current Windows clipboard. Folder copy and move operations reject
destinations inside the source folder. To avoid following directory links during
recursive copies, GoFile also rejects folder operations through linked folders
and reports an error if a copied folder contains one.
If Windows cannot move an item across volumes directly, GoFile reports the
failure instead of copying and deleting the source automatically. Copy and
verify it before deleting the original.

## Duplicate names

When copying into a location where the name already exists, GoFile uses compact numeric suffixes:

`report.pdf`
`report-1.pdf`
`report-2.pdf`

Folders follow the same convention:

`Photos`
`Photos-1`
`Photos-2`

This intentionally avoids the longer Windows-style `(1)` naming convention.

## Stack

Stack is GoFile's persistent working collection.
It is saved under `%LOCALAPPDATA%\GoFile\stack.json` and restored at startup.
Missing or offline entries remain in the Stack; GoFile does not contact their
locations during restore. If the saved file cannot be read, it is left unchanged
and saving is disabled for that session.

It is separate from normal clipboard operations:

- Copy / Cut represent immediate clipboard intent.
- Stack represents a working set collected across folders and locations.

Files in the current directory show a narrow blue marker when they belong to Stack. Stack membership is independent of normal row selection.

The Stack workspace supports:

- Add to Stack
- Remove from Stack
- Remove selected Stack entries
- Clear Stack
- Copy Stack paths
- Copy Stack here
- Drag files from GoFile or Explorer onto the Stack button or Stack list
- Double-click an entry, or select it and press Enter, to go to its location

### Stack sequence

Each Stack entry receives an immutable collection sequence number displayed in the `#` column.

Example:

#   Name
1   first-file.txt
2   second-file.dll
3   third-file.log

Removing `#2` does not renumber the remaining entries.

The next item added becomes `#4`.

Clearing Stack resets the sequence.

### Stack sorting

Stack can be sorted by:

- #
- Name
- Size
- Type
- Location

Sorting changes presentation only. It does not change Stack membership or collection sequence.

Sorting `#` ascending restores the original collection order.

## Performance rules

GoFile follows a few deliberate rules:

- Never block the UI on filesystem enumeration.
- Navigation is cancellable.
- Enumerate directories progressively instead of materializing the entire directory before displaying results.
- Display file size directly.
- Never recursively calculate folder size automatically.
- Avoid thumbnails, previews, EXIF scanning, and checksums during normal navigation.
- Let Windows handle SMB/UNC filesystem access rather than implementing SMB directly.
- Keep expensive metadata work out of the normal browsing path.

These rules matter especially when browsing large directories and network locations.

## Design principles

### Fast before fancy

Filesystem navigation should feel immediate. Expensive metadata and visual decoration should not slow down ordinary browsing.

### Selection is temporary

A highlighted row represents the current action scope.

### Stack membership is persistent

The blue Stack marker represents membership in the working collection and remains independent of normal selection.

### Keep focused tools focused

GoFile is not intended to become an all-purpose file-management suite.

If a future feature starts turning GoFile into a fundamentally different tool, it may belong in another focused Go! application instead.

## Build on Windows

```powershell
dotnet restore GoFile.sln
dotnet build GoFile.sln -c Debug



cd P:\Main\mySoft\GoFile
dotnet build GoFile.sln -c Debug

.\src\GoFile.App\bin\Debug\net10.0-windows\win-x64\GoFile.App.exe
```

Run the automated regression tests with:

```powershell
dotnet test .\tests\GoFile.Windows.Tests\GoFile.Windows.Tests.csproj -c Debug
```