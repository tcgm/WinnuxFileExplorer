# Winnux Explorer — Roadmap

Fork of [FileSurfer](https://github.com/JANECEA/FileSurfer) (C# / Avalonia UI).

## Goal

**Full parity with Windows 10 File Explorer, with Linux as the priority platform.**

- The reference is **Windows 10**, not Windows 11. The Win10 ribbon, navigation tree, Quick Access, This PC, view modes, panes and dialogs are the target.
- Useful **Windows 11 features may be backported**: they are restyled to fit the Win10 look, made optional where sensible, and must never replace a Win10 behavior. Win11's visual redesign (command bar, condensed context menu, Mica) is out of scope.
- On Linux, "parity" means freedesktop-native equivalents of what Explorer gets from the Windows shell: udisks/gio for drives, the Trash and Thumbnail specs, shared-mime-info, `.desktop`/`mimeapps.list`, XDG user dirs, `org.freedesktop.FileManager1`.

**Status key:** **Done** · **Partial** (works, but incomplete or differs from Win10) · **Stub** (the UI exists but does nothing useful) · **Missing**.
Where Linux and Windows differ, both are given as *Linux / Windows*.

_Audited against the code on 2026-11-28 (v2.2.0). File references point at the main code involved; line numbers drift._

---

## 0. Fix first — data loss and correctness bugs

These come before any new features.

| Bug | Where |
|---|---|
| ~~**Undo of Copy permanently deletes the destination.**~~ **Fixed:** copy and move now refuse an entry whose name already exists at the destination, so undo only removes what the operation created. Undo of move also refuses to overwrite a new entry at the original location. | `Core/Services/FileOperations/Undoable/UndoableFileOperations.cs` (`CopyFilesTo.UndoAction`) |
| ~~**Folder rename and new-folder names are validated with `GetInvalidPathChars`**, so a name like `../x` or `sub/x` *moves* the folder.~~ **Fixed:** files and folders now share one check (`IPathTools.IsValidEntryName`: no separators, not `.`/`..`), on Linux, Windows and SFTP. SFTP previously had no check at all. | `LinuxFileIOHandler.IsValidDirName`, `WindowsFileIOHandler` |
| ~~**A failed stream write deletes the destination**, even when the file already existed before the write.~~ **Fixed:** stream writes create new files only and clean up only files they created. Overwriting is now opt-in (`overwrite: true`), used only by SFTP sync. | `LinuxFileIOHandler.WriteFileStreamAsync`, `WindowsFileIOHandler` |
| ~~**Permanent delete has no confirmation.** This covers Shift+Del, the context-menu "Delete", and plain Delete on SFTP (rebound to permanent delete).~~ **Fixed:** every permanent delete now asks first, worded like Windows 10 ("Delete File" / "Delete Folder" / "Delete Multiple Items"). Moving to the trash doesn't ask, matching Win10's default. An optional "Display delete confirmation" setting for trash is still to do. | `MWVMCommandImpl.cs`, `MainWindow.axaml.cs` |
| ~~**Escape *confirmed* the Yes/No dialog**, so Esc on the SSH "fingerprint changed" prompt trusted the new host key.~~ **Fixed:** Esc and Enter both answer No; confirming takes a click on Yes. (Win10 lets Enter confirm a delete; that's a small deliberate difference.) | `Views/Dialogs/ConfirmationDialogWindow.axaml.cs` |
| ~~**No conflict handling.** Linux fails with a raw error, or merges a folder half-way. Windows and SFTP likely overwrite silently.~~ **Fixed:** local paste, drag and drop, Copy to and Move to ask Explorer's **Replace or Skip Files** (with both files compared) and **Confirm Folder Replace** (merge), with "Do this for all conflicts" and Cancel. A replaced file goes to the Recycle Bin first; where that isn't possible, it asks before replacing permanently. Every step is journaled, so Undo restores the replaced files and splits merged folders again. A file never replaces a folder or the reverse. SFTP and cross-filesystem paste still skip conflicting entries with an error. | `LinuxFileIOHandler`, `WindowsFileIOHandler` (VB `FileSystem`, `UIOption.OnlyErrorDialogs`), `SftpFileIoHandler` |
| ~~**Linux trash restore can restore the wrong item**: it picks an index from `trash-list`, but `trash-restore` lists by path prefix in its own order.~~ **Fixed:** restore now reads the freedesktop trash directly (home trash plus per-volume `.Trash-$uid` / `.Trash/$uid`) and restores the newest matching entry. It refuses to overwrite anything at the original path. Trashing is native too now (see §3). | `LinuxBinInteraction.cs` |
| ~~**Windows bin restore matches the verb text "ESTORE"**, so it breaks on localized Windows.~~ **Fixed:** it invokes the canonical `undelete` verb and restores the most recently deleted match. Verified once against the real Recycle Bin on Windows 10. | `WindowsBinInteraction.cs` |
| ~~**Linux `Directory.Move` fails across mount points**, so moving a folder to a USB drive fails.~~ **Fixed** (the cross-device path isn't tested on real drives yet): it falls back to copying, then deletes the source only after a full copy, and removes a partial copy on failure. | `LinuxFileIOHandler.cs` |
| ~~**Double-clicking a file with the executable bit set runs it** instead of opening it (.NET ShellExecute). Every file on NTFS/exFAT mounts is +x.~~ **Fixed:** files always open through `xdg-open`. Real programs (+x and an ELF or `#!` header) first ask **Run / Open**, like Dolphin and Nautilus; Esc cancels and Enter picks Open. Windows is unchanged (.exe runs, as in Explorer). Not yet tested on a real Linux desktop. | `LinuxShellHandler.cs` |
| ~~**The Flatpak doesn't start on Wayland**: `--socket=fallback-x11` with `wayland` gives an X11-only app no display.~~ **Fixed:** the manifest now requests `--socket=x11` (not yet verified with a real Flatpak build). The sandbox still lacks its tools (§3 Packaging). | `packaging/flatpak/*.yml` |
| ~~More than one CLI argument (e.g. `%F` with two folders) makes the app exit silently with code 1.~~ **Fixed:** startup takes the first existing folder, opens the containing folder for a file path, and accepts `file://` URIs. Selecting the item and opening one window per path still need FileManager1 and multi-window support. | `App.axaml.cs` |
| ~~The paste order checks bitmap → text → files, so files copied from Nautilus/Dolphin (which also offer text) may paste as "New Text File.txt".~~ **Fixed:** files on the clipboard take priority; image and text paste only apply when no files are present. | `ClipboardManager.cs` |
| ~~Search follows symlinked directories with no visited set, so a symlink cycle makes it loop forever.~~ **Fixed:** local search lists symlinked folders but doesn't descend into them; a 64-level depth cap covers SFTP. | `SearchManager.cs` |
| ~~`RunProcess` reads stdout to the end before stderr, so a child process with a lot of stderr can deadlock it.~~ **Fixed** on Linux and Windows: stderr is drained concurrently. | `LinuxShellHandler.cs` |
| ~~Concurrent pastes share clipboard state with no lock.~~ **Fixed:** each paste works from a snapshot taken under a lock, and a finished cut only clears the clipboard if nothing newer replaced it. Pastes still run concurrently. | `MainWindowViewModel.cs` |
| ~~The labeled swap partition appears in the sidebar as `[SWAP]`.~~ **Fixed** along with the drive parsing: `lsblk -J` nests partitions under `children`, which the old code never read. Partitions, whole-disk USB sticks, LUKS/LVM/RAID and optical media are now found; swap, `/boot`, `/efi` and snap loops are skipped. Not yet run against a real `lsblk`. | `LinuxFileInfoProvider.cs` |
| ~~While a search runs, "Searching..." appears as a clickable breadcrumb segment.~~ **Fixed** (not yet checked on screen): the breadcrumb keeps the searched folder's segments and adds one status segment, which returns to the folder when clicked. Cancelling a search restores the path. | `MainWindowViewModel.cs` / `SearchManager.cs` |
| ~~The details pane keeps showing the old item after the selection is cleared.~~ **Fixed** (not yet checked on screen): it shows "N items" with nothing selected and "N items selected" for several, as Explorer does. | `MainWindow.axaml.cs` |
| Smaller UI bugs. **Fixed:** New › Text Document now creates "New Text Document.txt". Paste shortcut links the clipboard's files into the current folder. Ribbon Pin to Quick access and Copy path act on the selection (Copy path quotes each path). The ribbon can switch back (chevron, Ctrl+F1). The Email body is escaped once, and Linux attaches the files via `xdg-email`. Copy names go "(2)", "(3)" like Win10. **Ctrl+N** now opens a new window (see Windows and keyboard). | various |

---

## 1. Windows 10 parity

### Ribbon

| Feature | Status | Notes |
|---|---|---|
| Home › Clipboard | Done | Pin to Quick access, Copy, Cut, Paste, Copy path and Paste shortcut all work. |
| Home › Organize | Partial | Rename edits the name in place. Move to and Copy to still open a text dialog with recent locations, not Win10's dropdown with "Choose location…". There is no Delete dropdown (Recycle / Permanently delete / Show recycle confirmation). |
| Home › New | Partial | New folder, and New item lists Folder, Text Document and the platform's templates. Easy access only offers Add to Quick access. |
| Home › Open | Partial | Open, Edit (notepad) and Properties work. "History" is just Undo. |
| Home › Select | Done | Select all, select none, invert. |
| Share tab | Done | Every button now does what it says, and failures are reported. Email attaches files (xdg-email on Linux; mailto lists the paths elsewhere). Zip. Print uses the shell print verb on Windows and CUPS `lp` on Linux, with a clear message when CUPS is missing. Advanced security opens the Security page on Windows and the Permissions tab of Properties on Linux. *Windows only*: Burn to disc (opens the burn staging folder), Fax (Windows Fax and Scan) and Share with / Remove access (the Sharing page). These are hidden on Linux, which has no counterpart. Still to do: Samba usershares for "Share with" on Linux. |
| View › Panes | Partial | The toggles work, but their state isn't saved. The details pane is a bottom strip, not a right-hand pane. |
| View › Current view | Partial | Sort by and Group by (Name / Date / Type / Size / None) work. Add columns and Size all columns to fit still run an empty method. |
| View › Show/hide | Partial | Check boxes, extensions and hidden items work. Hide selected is a stub. |
| File menu | Partial | Has Open new window (Ctrl+N), Apply this view to all folders, Open terminal here, Options and Close. Missing: frequent places, Help, Delete history. |
| Contextual tabs (Drive / Picture / Manage / Search / Compressed Folder Tools) | Partial | **Search Tools › Search** opens with a search: Open file location (goes to the result's folder with it selected) and Close search. **Compressed Folder Tools › Extract** appears when archives are selected: Extract To (Desktop, Downloads, Documents, Music, Pictures, Videos) and Extract all. **Drive Tools › Manage** appears at a drive's root or for a drive selected in This PC: Eject (or Unmount). **Recycle Bin Tools › Manage** (see §1.3). A contextual tab that stops applying falls back to Home, and every tab keeps the ribbon's height. **Picture Tools › Manage** appears when pictures are selected. Rotate left / right is undoable: JPEGs are rotated losslessly by updating the EXIF Orientation tag (a minimal EXIF block is added if there is none), PNGs are re-encoded losslessly, and other formats are refused rather than degraded. Set as background works on Windows (`SystemParametersInfo`) and on Linux for GNOME, KDE, XFCE, MATE and Cinnamon (not checked on a real desktop). Linux thumbnails now honour EXIF orientation. Search Tools also has **Refine** (Date modified, Kind and Size menus), which puts Explorer's query tokens in the search box (`datemodified:"this week"`, `kind:picture`, `size:large`, plus `type:.pdf`). Name words must all appear, in any order. **Slide show** plays the selected pictures, or with one selected every picture in the folder from that one on. It runs full screen on black, upright per EXIF, and advances every 5 s. Click, arrows, Space or Page Up/Down step through it and Esc leaves. The right-click menu has Play, Pause, Shuffle, Loop, Slow / Medium / Fast speed, Next, Back and Exit. Checked under Xvfb. **Drive Tools › Manage** has Optimize, Cleanup and Format, which hand the drive to the system's own tools; Winnux never erases a drive itself. On Windows they open Optimize Drives (dfrgui), Disk Cleanup (`cleanmgr /d X`) and Windows' Format dialog (`SHFormatDrive`). On Linux, Optimize and Format open GNOME Disks on the drive's block device (Format goes straight to its Format Volume dialog), or KDE Partition Manager. Cleanup opens a disk usage analyzer (Disk Usage Analyzer, Filelight or QDirStat) on the drive. Buttons whose tool isn't installed are hidden. Checked under Xvfb with stand-in tools; the Windows dialogs were not opened. Still to do: Protect (BitLocker), AutoPlay, and Burn / Erase for optical drives. |
| Minimize ribbon (Ctrl+F1) | Partial | Ctrl+F1, the chevron and the Quick Access Toolbar menu toggle the ribbon, and the choice is saved. "Minimized" is the compact toolbar, not Win10's collapsed ribbon (tab names only, opening when a tab is clicked, double-click a tab to toggle). |
| Quick Access Toolbar | Done | Small buttons at the start of the tab row (the native title bar can't host them): Explorer's Undo, Redo, Delete, Properties, New folder and Rename, with Properties and New folder on by default. The ▾ menu ticks commands on and off, offers "Show below the Ribbon" and "Minimize the Ribbon", and the choices are saved in settings. |

### Address bar and search

| Feature | Status | Notes |
|---|---|---|
| Breadcrumbs | Partial | Segments are clickable. UNC paths split badly on Windows. |
| Chevron (›) subfolder dropdowns | Done | Every segment, the last included, is followed by a chevron that lists that folder's subfolders (local or SFTP); picking one navigates. Checked on the Linux build under Xvfb. |
| Click-to-edit text mode | Done | |
| Autocomplete / F4 history dropdown | Missing | |
| Back / Forward / Up / Refresh | Done | Mouse X1/X2 buttons also work. |
| Recent-locations ▾ dropdown | Partial | History is only reachable by right-clicking Back or Forward. |
| Search current folder + subfolders | Partial | Recursive, streamed and cancellable. Every name word must match, in any order, plus `datemodified:` / `kind:` / `size:` / `type:` filters. It starts on Enter instead of as you type, and there's no content search. |
| Search filters (kind / date / size), content search, Search Tools tab | Partial | The Search Tools tab has Refine › Date modified / Kind / Size, Open file location and Close search (see Contextual tabs). Missing: content search, the Location group (This PC / Current folder / All subfolders), Recent searches, Advanced options, Save search, and the Type and Other properties menus. |
| Search index | Missing | No Windows Search; no locate, tracker or baloo. |

### Navigation pane and landing pages

| Feature | Status | Notes |
|---|---|---|
| Expandable folder tree | Partial | Special folders and drives are trees: expanding loads subfolders lazily, and a node gets an expander only if it has subfolders. Clicking the expander doesn't navigate. Checked on the Linux build under Xvfb. Still to do: one Explorer-style tree (Quick access / This PC / Network roots), expandable Quick Access, auto-expand to the open folder. |
| Quick Access: pinned items | Done | |
| Quick Access: frequent folders + recent files | Partial | Frequent folders done: visits to local folders are ranked by count decayed by recency (`FrequentFolderHistory`, saved in `frequent-folders.json`). The top 8 that aren't pinned appear under the pins, with Pin to Quick access / Remove from Quick access, plus Explorer's "Show frequently used folders" option. Checked on the Linux build. Still to do: recent files (needs the Quick Access landing page), a pin glyph to tell pinned from frequent, and "Clear history". |
| This PC node and landing page (folders + drives with capacity bars) | Partial | "This PC" in the navigation pane (or typed in the address bar) opens a virtual folder (`ThisPcFileSystem`) listing the user folders and mounted drives; opening one goes to the real folder. Commands that write into the current folder are disabled there. Checked on the Linux build. Still to do: "Folders" / "Devices and drives" groups, tiles with capacity bars, Up from a drive root going to This PC, and "Open File Explorer to: This PC". |
| Network node | Missing | See §3. |
| Libraries | Missing | Optional. Win10 hides them by default. |
| Recycle Bin as a folder (restore, empty, Original location / Date deleted columns) | Partial | "Recycle Bin" in the navigation pane (or typed) opens a virtual folder (`RecycleBinFileSystem`) listing the trash on all drives, with the deletion time in the date column. A contextual **Manage** tab offers Empty Recycle Bin / Restore all items / Restore the selected items, and items have a Restore context menu entry. Delete inside the bin deletes permanently, after confirmation. Renaming, moving and creating there are refused, so the trash can't be corrupted. Checked on the Linux build (restore and empty verified on disk). Still to do: Original location column (needs the column chooser), restoring through undo history. |
| "Open File Explorer to: Quick Access / This PC" | Partial | Options are last location or a typed path. |
| Expand to open folder / show all folders | Missing | |
| Context menus on drives and special folders | Partial | Drives have Open, Eject / Unmount, Format… and Properties (see Drive menu). The Special Folders tree and the This PC / Recycle Bin entries have no menu (Open in new window, Pin, Properties, Empty Recycle Bin). |

### File view

| Feature | Status | Notes |
|---|---|---|
| Extra large, Large and Medium icons, List, Details | Done | There's also an extra "Huge" size. |
| Small icons, Tiles, Content | Done | Small icons: 16 px icons flowing in rows. Tiles: 48 px icon with name / type / size. Content: one row per item with the date and size on the right. Each is saved like the other modes. Checked on the Linux build. |
| Ctrl+mouse wheel / Ctrl+Shift+1..8 to change view | Done | Ctrl+Shift+1..8 pick Extra large / Large / Medium / Small icons / List / Details / Tiles / Content, and Ctrl+wheel steps through the views from Content up to Huge. Checked on the Linux build. |
| Click a column header to sort (with arrow) | Done | Clicking Name / Modified / Type / Size sorts by it; clicking again reverses. The arrow follows the active column (it also used to go stale in the Sort menu). Checked on the Linux build. |
| Resizable and reorderable columns | Partial | Dragging a header's right edge resizes that column for the header and every row (`DetailsColumnWidths`, 50 px minimum). Name is now a fixed, resizable width as in Explorer. Checked on the Linux build. Still to do: reordering, remembering widths (per folder), and double-click to auto-size. |
| Column chooser (right-click header, "More...") | Partial | Right-clicking a column header shows or hides Date modified / Type / Size (Name is always shown). Checked on the Linux build. Still to do: more columns (Date created, Original location in the Recycle Bin, dimensions…), the "More..." dialog, and remembering the choice. |
| Type column shows a friendly description ("PNG image") | Done | Linux uses shared-mime-info descriptions, Windows uses `SHGetFileInfo`. |
| Sort by name / date / type / size | Done | The sort is global, not per folder. |
| Group by with collapsible headers | Done | View › Group by Name / Date modified / Type / Size / (None), using Explorer's buckets (A - H…, Today / Yesterday / Last week…, File folder / PNG File…, Tiny / Small / Medium…). Header rows span the full width, show a count, and collapse when clicked. Headers can't be selected (Shift-click ranges, Ctrl+A, drag-select). The grouping is saved. Checked on the Linux build. |
| Per-folder view settings, "Apply to folders" | Done | Each folder remembers its view mode, sort and grouping (`FolderViewStore`, saved in `folder-views.json`, 2000 most recent folders). Other folders use the defaults, which start as your current view, and File › "Apply this view to all folders" resets them. Explorer's "Remember each folder's view settings" option can turn it off. Checked on the Linux build. Known limit: two open windows share one current view/sort setting. |
| Preview pane | Partial | Previews images, GIF, video (LibVLC) and text. No PDF/Office, no Alt+P. |
| Details pane | Partial | Shows the selected item, or "N items selected". Missing: total size or date range for several items, editable metadata, Alt+Shift+P. It is still a bottom strip. |
| Item check boxes, file name extensions, hidden items | Done | |
| Hide selected items | Stub | Linux: `.hidden` file. Windows: hidden attribute. |
| Status bar (item count, selection count and size, view buttons) | Done | |
| Ctrl/Shift click, select all/none/invert | Done | |
| Rubber-band (marquee) selection | Done | Dragging from empty space draws a selection rectangle and selects the items it touches; Ctrl adds to the existing selection. Checked on the Linux build. Still to do: auto-scroll while dragging past the edge. |
| Type-ahead (typing jumps to a matching item) | Done | Typing selects, scrolls to and focuses the first item whose name starts with what was typed in the last second; repeating one letter cycles through its matches. Checked on the Linux build. |
| In-place rename (F2 edits the label, Tab moves to the next item) | Done | F2 opens an editor over the item's name with the base name selected. Enter or clicking away commits, Esc cancels, and Tab / Shift+Tab commit and continue with the next / previous item. With extensions hidden, only the base name is edited. A multi-selection still batch-renames. The bottom bar remains only as a fallback. Checked on the Linux build. |

### Context menus

| Feature | Status | Notes |
|---|---|---|
| File/folder menu basics (Open, Cut, Copy, Delete, Rename, Properties, Create shortcut) | Done | |
| Open with ▸ | Partial | *Linux*: "Open with..." shows Explorer's "How do you want to open this file?" dialog with the apps registered for the file's type (default first), "More apps" and "Always use this app", which sets the default in `mimeapps.list` via `xdg-mime`. Checked on the Linux build (launch and default verified). *Windows*: native dialog. Still to do: app icons, and the Win10 submenu listing apps directly. |
| Open in new window | Missing | Multi-window exists (Ctrl+N); only the context-menu item is missing. |
| Send to ▸ (Compressed folder, Desktop, Documents, removable drives) | Done | The file context menu has Send to ▸ Compressed (zipped) folder, Desktop (create shortcut), Mail recipient (attaches the files on Linux via `xdg-email`), Documents, and each mounted removable drive (copy). Checked on the Linux build. Still to do: the user's own SendTo folder entries. |
| Pin to Quick access | Done | |
| Background menu: New ▸, View ▸, Sort by ▸, Group by ▸, Refresh, Undo, Properties | Done | In Explorer's order: View ▸ (the eight views), Sort by ▸ (Name / Date modified / Type / Size, Ascending / Descending), Group by ▸ (… / (None)), Refresh (F5), Paste, Paste shortcut, Undo (Ctrl+Z), New ▸, Add to Quick access, Copy path and Properties (the open folder's). The current choices are checked. Checked under Xvfb. Git and SFTP entries follow as before. Group by has no Ascending / Descending, and there's no "Customize this folder". |
| New ▸ templates | Done | The ribbon's New item and a new background "New ▸" submenu list Folder, Text Document, then the platform's templates. *Linux*: files in the XDG Templates folder. *Windows*: the registry's ShellNew entries (Office documents, Compressed (zipped) Folder, Rich Text…). New items open in rename mode, and creating from a template can be undone. Checked on the Linux build. |
| Drive menu (Open, Eject, Format…, Properties) | Done | The navigation pane's drive menu has Open, Eject or Unmount, Format... (the system's format tool; not for network locations) and Properties. Only drive nodes get Format and Properties, not the folders under them. *Linux*: a drive's Properties (from this menu, This PC or a mount point) shows Explorer's drive page: Type, File system, Used space, Free space and Capacity, with the pie. It reads the file system and never adds up every file. Windows shows its own drive sheet. |
| Shift+right-click extended entries (Copy as path, Open terminal here) | Partial | Copy as path is always in the item menu (Ctrl+Shift+C). Missing: Open terminal here in the context menus, and Shift-only extended items. |

### File operations and dialogs

| Feature | Status | Notes |
|---|---|---|
| Background copy/move without blocking the UI | Done | |
| Progress dialog: bytes, speed, time left, speed graph, pause, More/Fewer details | Done | Copy, cross-volume move and duplicate report bytes. Pause and Cancel work mid-file; a cancelled copy leaves no partial file. Windows copies through CopyFileEx, which keeps alternate data streams such as the Mark of the Web. Linux copies keep permissions and timestamps and recreate symlinks as links. Still to do: SFTP and other cross-filesystem copies show only item counts, and each operation gets its own window rather than one combined window. |
| One combined window for several operations | Missing | Each operation opens its own window. |
| Replace / Skip / Compare conflict dialog, "Do this for all" | Partial | See §0. Done for local copies and moves; the old file goes to the Recycle Bin (a deliberate difference from Win10, so Undo can restore it). Missing: Win10's "Let me decide for each file" list (several conflicts side by side, with thumbnails), and conflicts on SFTP or across file systems. |
| Folder merge confirmation | Done | "This destination already contains a folder named X" → Merge / Skip / Cancel, with "Do this for all conflicts". A moved folder whose contents all went across is removed; anything skipped stays behind in it. |
| "- Copy" naming when pasting into the same folder | Done | "x - Copy.ext", then "x - Copy (2).ext", as in Win10. |
| Delete to trash / permanent delete | Partial | Permanent delete always asks first. Items that can't be trashed are offered a (elevated, if needed) permanent delete. Missing: the "Display delete confirmation" setting for the Recycle Bin, and a general "too big for the Recycle Bin" prompt. What Windows does with items too large for the bin is unverified. |
| Undo/redo | Partial | Copy, move, rename, trash, new and flatten are undoable. Cross-filesystem paste, shortcut, archive create/extract and clipboard image paste are not. |
| Batch rename ("name (1)", "name (2)") | Partial | Gives every item the typed extension instead of keeping each file's own. Refuses mixed file/folder selections. |
| Extension-change warning | Missing | |
| "File in use" Try again / Skip / Cancel | Missing | *Linux: Missing / Windows: likely native.* |
| Access denied → elevate and retry | Done | New folder, rename, delete, copy, move, paste and drop retry with administrator rights after asking: pkexec with fixed coreutils commands on Linux, UAC on Windows. The pkexec and UAC prompts haven't been run for real. |
| Long paths | Partial | *Windows*: no `longPathAware` in the manifest, and SHFileOperation is limited to MAX_PATH. |
| Create shortcut | Partial | *Linux*: symlink named "- link", no numbering if the name exists. *Windows*: a .lnk, matching Win10. |
| Compressed folders: create | Done | ZIP, 7z, TAR, TAR.GZ and TAR.BZ2, keeping empty folders (Zip button and Send to › Compressed folder). tar.xz and tar.zst can't be written (SharpCompress). |
| Compressed folders: Extract all… with a destination dialog | Done | "Extract all..." asks for a destination (default `./<name>/`; Browse...; "Show extracted files when complete" opens a new window). Extracting into an existing folder merges into it but never replaces a file: conflicting entries are skipped and reported. A failure only removes a folder the extraction created. Reading supports zip, 7z, rar, tar and gz/bz2/xz/zst. |
| Browse into a zip as a folder | Missing | |
| Properties: General tab | Done | *Linux*: Explorer-style sheet with General and Permissions tabs and OK / Cancel / Apply. Shows type, "Opens with" (from the default app), location, recursive size, size on disk and "Contains", all measured in the background and stopped when the window closes, plus dates. Still to do: a "Change..." button next to "Opens with", and renaming from the name box. *Windows*: native sheet. |
| Properties: multi-selection, drive properties (pie chart) | Partial | Drives: Linux shows used / free / capacity with the pie, Windows its own drive sheet. Missing: Properties for several selected items (only the first is shown). |
| Properties: Security / Permissions editing | Partial | *Linux*: Permissions tab with Read / Write / Execute check boxes for Owner, Group and Others, shown as rwx and octal. Editable for the owner or root; Apply changes only the rwx bits and keeps setuid, setgid and sticky. Still to do: changing the owner or group, and applying to the folder's contents. SFTP items are read-only. |
| Properties: Details tab (media metadata) | Missing | *Linux*. Native on Windows. |
| Drag & drop: in-app, to/from other apps, onto the nav pane | Partial | Dragging the selection onto a folder in the list, the list background, or a folder/drive in the navigation pane moves (same volume) or copies (other volume). Ctrl forces copy, Shift forces move. Drops are undoable and never overwrite. Pressing a selected item keeps a multi-selection for dragging. Drags carry standard file items, so other apps can receive them and drops from other apps are accepted. Checked in-app on the Linux build (move into a folder, onto the nav pane, multi-selection). Not yet tested: dragging to/from other apps (Avalonia's X11 support for that is uncertain), and Windows. |
| Right-drag menu (Copy here / Move here / Create shortcut here), Shift/Ctrl modifiers | Done | Right-dragging items from the file list ends in "Copy here / Move here / Create shortcuts here / Cancel", with the default action in bold. Ctrl copies, Shift moves, and Alt or Ctrl+Shift creates shortcuts. Still to do: right-drags from other apps get the default action, because Avalonia doesn't report which mouse button an external drag used. |
| Clipboard interop with other file managers | Partial | Cut and Copy publish the intent alongside the files: `x-special/gnome-copied-files` (GNOME, Xfce, Cinnamon, MATE), `application/x-kde-cutselection` (KDE) and `Preferred DropEffect` (Windows). Pasting files another app cut moves them. Covered by unit tests only: the app's clipboard can't be read under Xvfb, so nothing has been tried against Nautilus, Dolphin or Explorer yet. |
| Paste image/text from the clipboard as a file | Done | A FileSurfer extra. |

### Windows and keyboard

| Feature | Status | Notes |
|---|---|---|
| Multiple windows (Ctrl+N, Open in new window) | Partial | Ctrl+N and File › Open new window open another window in the same process. Windows share Quick Access, SFTP connections, the clipboard and the file system services (`AppSession`), and the app exits when the last window closes. The option "Launch folder windows in a separate process" (as in Explorer) starts a new process instead. Launching the app again hands its path to the running process over a per-user named pipe, which opens a window (checked with two processes on Windows 10). Still to do: a context-menu "Open in new window", and `org.freedesktop.FileManager1` on top of the handoff. |
| Remember window size, position and pane state | Done | Closing a window saves its position, size, maximized state and the navigation / preview / details panes (`windowPlacement` in settings.json); the next window opens the same way. A placement from a monitor that is no longer connected is not restored, and a window opened while another is open is offset by 30 px, as Explorer cascades. Restoring was checked under Xvfb; saving on close has not been seen on screen (Xvfb has no window manager to close through). The panes are remembered globally, not per folder. |
| Shortcuts present | Done | Ctrl+Shift+N, F2, Ctrl+F, F5, Alt+←/→/↑, Del, Shift+Del, Ctrl+Z/Y, Ctrl+A. |
| Shortcuts missing | Partial | Added: Alt+D / Ctrl+L / F4 (address bar), F3 / Ctrl+E (search box), F5 (refresh), F6 / Shift+F6 (address bar → navigation pane → file list), F11 (full screen), Backspace (back, when not typing), Alt+Enter (Properties), Alt+P (preview pane), Alt+Shift+P (details pane). Checked under Xvfb. Missing: Ctrl+Shift+E (expand to the open folder, which needs that feature first), and F4 doesn't drop down the address history. |
| Duplicate hotkey bindings | Check | Hotkeys are declared on both the ribbon and the compact-toolbar buttons. Check that they don't double-fire. |

---

## 2. Windows 11 backports

These are restyled to fit the Win10 UI and optional where sensible.

| Feature | Status | Notes |
|---|---|---|
| Tabs (strip under the ribbon), drag a tab out to a new window, Duplicate tab, Open in new tab | Partial | Off by default: Options › "Show folder tabs (from Windows 11)". The strip sits between the ribbon and the address bar, in Windows 10 colours. Each tab keeps its own back/forward history. Supports Ctrl+T (a new tab on the current folder), Ctrl+W (closes the tab, or the window on the last one, which is Windows 10's Ctrl+W), Ctrl+Tab / Ctrl+Shift+Tab, middle-click to close, "+" and "Open in new tab" on folders. Turning tabs off keeps only the current tab. Still to do: dragging a tab out to a new window, reordering tabs, restoring tabs at startup, and keeping background tabs live (switching reloads the folder). |
| Copy as path in the normal context menu (multi-select, quoted) | Done | The item context menu's "Copy as path", the ribbon's Copy path and Ctrl+Shift+C all copy every selected path, quoted, one per line (the current folder when nothing is selected). Not checked in the Linux harness, whose Xvfb display has no working clipboard (even a plain text box can't copy there). |
| Create 7z / tar.* archives | Done | "Compress to ▸" in the item context menu (Windows 11's submenu) creates ZIP, 7z (LZMA2), TAR, TAR.GZ or TAR.BZ2. A streaming writer adds one file at a time, with byte progress, pause and cancel; empty folders are kept, and a failed or cancelled archive is removed. Round-trip tests extract every format with our own reader. SharpCompress can't write tar.xz or tar.zst, so those are read-only. The Zip button and "Send to › Compressed (zipped) folder" use the same writer, which also stops them from opening every file of a large tree at once. |
| Gallery (photos across picture folders) | Missing | Low priority. |

---

## 3. Linux platform integration

| Area | Linux | Windows | Notes |
|---|---|---|---|
| **Drives and devices** | Partial | Partial | *Linux*: udisks2 over D-Bus (`UDisks2VolumeManager`, via the Tmds.DBus.Protocol package Avalonia already ships). Lists mounted volumes and unmounted removable media; hotplug and mount changes update the sidebar live. Clicking an unmounted volume mounts it, and the drive context menu has Eject (unmount, then eject or power off) and Unmount. Falls back to `lsblk` if the system bus or udisks2 is unavailable. **Not yet run on a real Linux desktop.** Still to do: unlocking LUKS volumes, removable/optical icons. **This PC** (both platforms) now shows drives the way Explorer does: drive icon, "Local Disk" or "Removable Disk", and in Tiles (This PC's default view) a capacity bar with "X GB free of Y GB", red past 90%. Free space is measured in the background. *Windows*: drives without media are hidden, no capacity display, no eject. |
| **Network** | Partial | Partial | *Linux*: network locations the desktop mounted through GVfs (`$XDG_RUNTIME_DIR/gvfs`: SMB shares, SFTP, FTP, WebDAV, AFP, NFS, phones (MTP) and cameras) appear in the drives list and This PC as "Network location", named as GNOME names them ("media on nas", "ana on box"), and update live as they come and go. *Windows*: mapped network drives and removable drives are labelled "Network location" and "Removable Disk". The built-in SFTP client is unchanged. *Mounting from the app*: typing smb://, sftp://, ftp://, dav(s)://, afp:// or nfs:// in the address bar (or This PC › Computer › Connect to server) mounts it through GVfs (`gio mount`) and opens the folder. When the server wants a login, an "Enter network credentials" dialog (user, domain, password, "The user name or password is incorrect" on retry) answers gio's prompts through its standard input; credentials are never put on a command line or stored. This PC's ribbon shows Computer in place of Home and Share, with Properties and, on Windows, Map network drive / Disconnect network drive (Windows' own dialogs). Checked under Xvfb with a stand-in gio. Still to do: browsing the network neighbourhood (network://, server discovery), and a separate "Network locations" group in This PC. |
| **Special folders** | Partial | Partial | Downloads now comes from `XDG_DOWNLOAD_DIR` in `user-dirs.dirs` on Linux and from `FOLDERID_Downloads` on Windows, so moved or localized folders work (`KnownFolders`). The other folders already came from .NET, which reads `user-dirs.dirs`. Still to do: localized display names (Explorer shows "Downloads" even for a renamed folder). |
| **File watching** | Done | Done | Local folders use `FileSystemWatcher` (inotify / ReadDirectoryChangesW), debounced 300 ms, so edits inside files refresh too. Change-triggered reloads keep unchanged entries' view models, so their icons and thumbnails aren't regenerated. The timer now polls only SFTP, or a local folder whose watcher failed (e.g. inotify limit); it retries the watcher on each tick. Still to do: patching single entries instead of re-listing the folder. |
| **Thumbnails** | Partial | Done | *Linux*: uses the shared freedesktop cache (`$XDG_CACHE_HOME/thumbnails/{normal,large,…}/MD5(URI).png`). Entries are accepted only when `Thumb::URI` and `Thumb::MTime` match, and ours are written there at 128 px (atomically, mode 0600, tagged) so other apps reuse them and vice versa. Large images are decoded straight to thumbnail width. At most two ffmpeg processes run at a time, seeking before decoding. Loads are cancelled on navigation by `IconLoadScheduler`. Still to do: `/usr/share/thumbnailers` (PDF/SVG/HEIC/RAW) and the `fail/` directory. *Windows*: `IShellItemImageFactory` on one serial thread, extension allowlist, no cancellation. |
| **Icons** | Partial | Partial | *Linux*: the theme comes from KDE's `kdeglobals`, GTK's `settings.ini` (XFCE, MATE, Cinnamon…) or gsettings (GNOME). Lookup follows the theme's `Inherits` chain from `index.theme`, then hicolor, then generic icons (`image-x-generic`, `package-x-generic`…). **Fixed:** icon directories only qualified if they held a `text-plain` icon, which current Adwaita doesn't ship, so GNOME showed generic icons for every file. Every `mimetypes` directory now qualifies, and an SVG that can't be rendered falls through to a PNG. Still to do: folder and drive icons are bundled PNGs, SVG is rendered by spawning `resvg`, not HiDPI-aware. *Windows*: 32 px icons upscaled (blurry). |
| **MIME / type names** | Partial | Done | The Type column shows real type names instead of "PNG File", and folders read "File folder" as in Explorer. *Linux*: extension → MIME type (globs) → shared-mime-info description ("PNG image", "7-zip archive"), localized via `LANGUAGE`/`LC_ALL`/`LC_MESSAGES`/`LANG` and cached per type. *Windows*: the shell's type name (`SHGetFileInfo`, by extension only), cached. Files whose extension isn't in globs are sniffed by shared-mime-info's magic rules (`xdg-mime`), cached per file until it changes. MimeDetective, with its `PersonalNonCommercial` definitions licence, has been removed. Still to do (Linux): globs is still the hardcoded `/usr/share/mime/globs`. |
| **Default apps / Open with** | Partial | Done | *Linux*: `DesktopAppDatabase` parses `.desktop` files and `mimeapps.list` (spec precedence, added/removed associations), and `DesktopExec` expands Exec field codes and launches with an argument list (no shell). Defaults are set via `xdg-mime default`. Still to do: app icons, Terminal=true apps, and using it for plain double-click (still `xdg-open`). |
| **Trash** | Done | Done | Linux: trashing and restoring are both native, following the freedesktop.org Trash spec (`FreedesktopTrashWriter`, `FreedesktopTrash`), so trash-cli is no longer needed. Items go to the home trash when on its device. Otherwise they go to the volume's `.Trash/$uid` (only if `.Trash` is a real sticky directory) or `.Trash-$uid`, with a relative `Path`, and are never copied across filesystems. The info file is created exclusively before the rename, and removed if the rename fails. Checked in the Linux harness with trash-cli uninstalled, including a file on a separate tmpfs. The Recycle Bin view reads the same directories. |
| **Terminal** | Done | Done | *Linux*: `TerminalDetection` picks `$TERMINAL` first, then the desktop's own terminal (GNOME: Ptyxis › Console › GNOME Terminal; KDE: Konsole; XFCE, MATE, LXQt, Cinnamon, COSMIC...), then `xdg-terminal-exec`, then a list that includes foot, kitty, wezterm, terminator, x-terminal-emulator and xterm. Terminals without a folder option start with the folder as their working directory. The elevated (pkexec) launch keeps `WAYLAND_DISPLAY` and `XDG_RUNTIME_DIR`. *Windows*: Windows Terminal (`wt.exe -d`) is the default when installed, else PowerShell. Detection runs when the defaults are created; an existing setting is kept. |
| **Elevation for file operations** | Done | Done | Explorer's "You'll need to provide administrator permission": when new folder, rename, delete, move to trash (as a permanent delete), paste, drag and drop or Send to fails with access denied, the app asks and retries with administrator rights. Only a fixed set of operations can run elevated: delete, create folder, rename, copy, move. *Linux*: `pkexec` runs absolute-path coreutils (`rm`, `mkdir`, `mv -n`, `cp -a -n`) with an argument list, no shell and `--` before paths; the command lines are tested against the real coreutils. *Windows*: the app starts itself elevated through UAC in a helper mode that performs one operation, read from a file it accepts only if its SHA-256 matches. Elevated operations never overwrite and aren't added to undo. Not exercised end to end here: pkexec needs a polkit daemon (absent in test containers), and a UAC prompt wasn't triggered on this machine. |
| **Desktop integration** | Done | Partial | The .desktop file registers `inode/directory`. Launches are single-instance, and file paths and `file://` URIs are accepted. *Linux*: `org.freedesktop.FileManager1` on the session bus (ShowFolders, ShowItems, ShowItemProperties), so a browser's "Show in folder" opens a window with the file selected. The name is claimed only when Winnux is the default file manager, and never taken from another owner. The Flatpak now uses `--own-name`. Checked with `dbus-send` in the harness. *Windows*: no counterpart yet (Explorer's "Show in folder" is shell-registered). |
| **Theme** | Partial | Partial | Options › Theme: System (default for new installs), Light or Dark. System uses `ThemeVariant.Default`, which follows the desktop's light/dark preference (the freedesktop color-scheme portal on Linux, the app mode on Windows), including live changes. Settings files from before this keep the look chosen with "Use Dark Mode". Still to do: the system accent colour. |
| **Performance on large folders** | Partial | Moderate | Icon/thumbnail loads now go through `IconLoadScheduler` (2–6 at a time; queued loads are cancelled on navigation, a full rebuild or a search), and change-triggered reloads keep unchanged entries. Folder loads now replace the list in one step (`BulkObservableCollection.ReplaceAll`, a single Reset): a 20,000-entry folder went from about 2.4 s of UI-thread work to 40–200 ms in the Linux harness. Still to do: viewport-aware loading. Startup does synchronous icon-theme scans and process spawns on the UI thread. Needs a bounded, viewport-aware loader and batched adds. |

### Packaging

| Issue | Notes |
|---|---|
| Flatpak doesn't start on Wayland | See §0. Use `--socket=x11`. |
| Flatpak is missing its tools | resvg, ffmpeg, xdg-mime, git and host terminals aren't in the runtime. There's no `flatpak-spawn --host` and no `--talk-name=org.freedesktop.Flatpak`. |
| ~~Flatpak FileManager1 permission~~ | **Fixed:** now `--own-name=org.freedesktop.FileManager1`. |
| ~~Flatpak runtime~~ | **Fixed:** now 25.08, supported until about August 2027. The build image no longer depends on a prebuilt runtime image (those stop at the end-of-life 24.08); it installs flatpak-builder, elfutils and the SVG pixbuf loader on Debian and the runtime from Flathub. Checked: the bundle builds, installs, reports runtime 25.08 and starts. |
| Flatpak install paths | The package installer writes to `~/.var/app/...`, where the host can't see it. |
| ~~deb/rpm/pacman dependencies~~ | **Fixed:** declared per package type. Required: ICU, OpenSSL, X11/ICE/SM, fontconfig, xdg-utils, shared-mime-info (Debian ICU/OpenSSL with versioned alternatives). Recommended/optional: ffmpeg, resvg, pkexec/polkit, udisks2, gvfs. Checked by installing in clean Debian 12, Ubuntu 24.04, Fedora and Arch containers, and launching on Debian with only the required ones. |
| ~~Package-installer `.desktop` files~~ | **Fixed:** `Exec=` is quoted per the Desktop Entry spec (`DesktopEntryWriter`). Patching a bundled entry replaces only the program, keeping arguments and `%U`/`%F` (actions and `TryExec=` too), and generated entries get `%F`. The round-trip tests also exposed that our own `.desktop` parser skipped the spec's string unescaping (`\`, `\s`…), so "Open with" could mangle such Exec lines. That is fixed too. |

**Direction:** replace shell-outs with in-process implementations wherever practical: native Trash spec, Svg.Skia instead of resvg, shared-mime-info parsing instead of xdg-mime, udisks2 over D-Bus instead of lsblk. Each one removes a runtime dependency and makes the Flatpak work.

---

## 4. Beyond Explorer (inherited extras — keep)

Git integration · SFTP browsing and directory sync · batch rename · undo/redo · paste image/text as file · flatten folder · package installer (Linux archives).

---

## Suggested order

1. **§0 data-loss bugs**: undo-copy, folder-name validation, stream-write cleanup, delete confirmation, a conflict dialog, executable-bit open, Flatpak on Wayland.
2. **Foundations that later features need:** inotify watching, a bounded thumbnail/icon loader, multi-window (needed before tabs), and udisks2 drives.
3. **Core Win10 navigation:** the folder tree in the nav pane, This PC, Quick Access with frequent/recent items, chevron breadcrumbs, a Recycle Bin view (native Trash spec).
4. **File view:** column-header sort and resize, column chooser, real Small icons, Tiles and Content views, group by, per-folder views, rubber-band selection, type-ahead, in-place rename.
5. **Operations:** drag & drop, a full progress dialog, Open with (Linux), Send to, New › templates, a Linux Properties dialog with permissions, an Extract-all dialog.
6. **Ribbon completion:** fix or remove the Share tab stubs, contextual tabs, Quick Access Toolbar, minimize the ribbon.
7. **Win11 backports:** tabs, Copy as path, 7z/tar creation.
