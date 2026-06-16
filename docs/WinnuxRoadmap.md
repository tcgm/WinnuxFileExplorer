# WinnuxFileExplorer — Roadmap

Based on a fork of [FileSurfer](https://github.com/JANECEA/FileSurfer) (C# / Avalonia UI).

## Already Implemented (inherited from FileSurfer)

| Feature | Notes |
|---|---|
| Navigation bar | Back / forward / up buttons with history dropdowns, plain text path box, search bar |
| Sidebar | Quick Access (user-managed), Special Folders (Downloads, Pictures, etc.), System Drives, SFTP connections |
| File operations | Create, cut / copy / paste, rename, delete, trash, archive / extract, flatten folder |
| Undo / redo | Covers most file operations |
| List view + icon view | Toggle in status bar |
| Sorting | By name / date / type / size, reversible, via dropdown menu |
| Git integration | Branch switching, pull, push, stage / unstage, commit, stash |
| Properties window | Per-file metadata dialog |
| Settings window | Dark / light theme, auto-refresh interval, hidden files, etc. |
| Keyboard shortcuts | Full set matching Windows Explorer conventions |
| SFTP connections | Connect, browse, and sync remote directories |
| Clipboard image paste | Paste images from system clipboard into current directory |

## Gap Analysis — Missing vs. Windows 10 File Explorer

### High priority (biggest UX impact)

| Feature | Description |
|---|---|
| **Breadcrumb address bar** | Clickable path segments (`This PC > Users > Name > Documents`) that let you jump to any ancestor. Currently a plain text box. |
| **"This PC" virtual root** | Aggregate view showing drives and user folders (Desktop, Documents, Downloads, Pictures, Music, Videos) as a landing page. |
| **Thumbnail generation** | Preview thumbnails for images (and ideally videos, PDFs) instead of generic file icons. |
| **Details pane** | Right-side panel showing file metadata — name, type, size, dates, dimensions for images, tags, etc. |

### Medium priority

| Feature | Description |
|---|---|
| **Preview pane** | Inline file preview embedded in the main window (images, text files, PDFs). |
| **Click column headers to sort** | Clicking Name / Modified / Type / Size column headers to sort, with an arrow indicating direction. Currently requires a dropdown. |
| **Tab support** | Multiple tabs in a single window, each with independent navigation history. |

### Lower priority / stretch goals

| Feature | Description |
|---|---|
| **File grouping** | Group directory contents by type, date modified, size, etc. with collapsible group headers. |
| **Libraries** | Virtual folders that aggregate multiple real paths (e.g., "Music" spanning several drives). |
| **Branding / rename** | Replace FileSurfer name, icon, and window title with WinnuxFileExplorer identity. |
