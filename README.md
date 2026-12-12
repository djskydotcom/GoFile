# GoFile // PROTOTYPE 0005

Fast, task-oriented Windows file navigation for people who work in the filesystem.

GoFile is a focused Windows file manager built around quick navigation, lightweight file operations, and a persistent working Stack.

The goal is not to recreate every feature of Windows Explorer. GoFile is intentionally compact: move through the filesystem quickly, find what you need, collect files from different locations, and act on them without turning the interface into a full desktop suite.

## Current prototype

PROTOTYPE 0005 // rev.30

rev.30 represents the current working prototype and includes the core navigation, file-operation, filtering, sorting, and Stack workflows.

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
- `F5` — Refresh
- `Alt+Left` — Back
- `Alt+Right` — Forward
- `Alt+Up` — Up
- `Ctrl+L` — Edit path
- `Space` — Add selection to Stack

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