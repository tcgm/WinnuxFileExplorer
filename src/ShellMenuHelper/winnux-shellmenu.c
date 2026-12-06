/*
 * winnux-shellmenu: lists and runs the right-click entries that shell extensions add
 * (7-Zip's "7-Zip >" submenu, TortoiseSVN, Notepad++'s "Edit with Notepad++"...), for Winnux
 * Explorer on Windows and, under Wine, on Linux.
 *
 * Each context menu handler registered for the items is loaded the way Explorer loads it
 * (HKCR\<class>\shellex\ContextMenuHandlers for the item's extension, ProgID, perceived type,
 * "*", AllFilesystemObjects; Directory / Folder for folders; Directory\Background for the
 * folder background), initialised with the items, and asked for its menu. Windows' own
 * handlers whose entries Winnux shows itself (Open with, Send to, sharing...) are skipped.
 *
 * Explorer commands (IExplorerCommand: a verb's ExplorerCommandHandler, or an app package's
 * windows.fileExplorerContextMenus entry, as Notepad++ and Photos register theirs) are named by
 * the caller with -c, since finding them means reading package manifests; they are asked for
 * their title, state and subcommands the way Explorer asks.
 *
 * Usage:
 *   winnux-shellmenu list [options] <folder> [item...]
 *   winnux-shellmenu invoke <handler> <command> [options] <folder> [item...]
 *   winnux-shellmenu execute <clsid> <verb> [options] <folder> [item...]
 *     -x          extended verbs (Shift held)
 *     -c <clsid>  an Explorer command to show (repeatable)
 *     folder      the open folder; with no items, the folder background's menu
 *   "execute" runs a verb's DelegateExecute object (IExecuteCommand) with the items.
 *
 * "list" prints one UTF-8 line per entry, in menu order:
 *   <depth>\t<handler>\t<command>\t<kind>\t<text>
 * kind: "c" command, "s" submenu (its entries follow at depth + 1), "-" separator,
 * "d" disabled command. <handler> and <command> are what "invoke" takes; Explorer commands
 * are handlers 1000 and up, in -c order.
 *
 * Build: x86_64-w64-mingw32-gcc -O2 -municode -o winnux-shellmenu.exe winnux-shellmenu.c \
 *          -lole32 -loleaut32 -lshell32 -lshlwapi -luuid -luser32 -ladvapi32
 */
#define COBJMACROS

#include <windows.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <stdio.h>
#include <wchar.h>
#include <io.h>
#include <fcntl.h>

#define MAX_HANDLERS 64
#define FIRST_ID 1
#define LAST_ID 0x7FFF

/* Windows' own handlers: Winnux has these entries itself, or they don't apply. */
static const wchar_t *SKIPPED[] = {
    L"{09799AFB-AD67-11D1-ABCD-00C04FC30936}", /* Open With */
    L"{A470F8CF-A1E8-4F65-8335-227475AA5C46}", /* Encryption (Open With EncryptionMenu) */
    L"{F81E9010-6EA4-11CE-A7FF-00AA003CA9F6}", /* Sharing (Give access to) */
    L"{E2BF9676-5F8F-435C-97EB-11607A5BEDF7}", /* Modern sharing (Share) */
    L"{474C98EE-CF3D-41F5-80E3-4AAB0AB04301}", /* Offline Files */
    L"{E61BF828-5E63-4287-BEF1-60B1A4FDE0E3}", /* Work Folders */
    L"{596AB062-B4D2-4215-9F74-E9109B0A8153}", /* Restore previous versions */
    L"{3DAD6C5D-2167-4CAE-9914-F99E41C12CFA}", /* Include in library */
    L"{470C0EBD-5D73-4D58-9CED-E91E22E23282}", /* Pin to Start */
    L"{A2A9545D-A0C2-42B4-9708-A0B2BADD77C8}", /* Start menu pin */
    L"{90AA3A4E-1CBA-4233-B8BB-535773D48449}", /* Taskbar pin */
    L"{7BA4C740-9E81-11CF-99D3-00AA004AE837}", /* Send To */
    L"{F3D06E7C-1E45-4A26-847E-F9FCDEE59BE0}", /* Copy as path */
    L"{D969A300-E7FF-11D0-A93B-00A0C90F2719}", /* New (background) */
    L"{5250E46F-BB09-D602-5891-F476DC89B700}", /* Pin to Quick access (some builds) */
    NULL,
};

typedef struct {
    CLSID clsid;
    wchar_t classKey[512];
} Handler;

static Handler handlers[MAX_HANDLERS];
static int handlerCount;

/* WINNUX_SHELLMENU_DEBUG=1 reports each step on stderr. */
static BOOL debug;
#define TRACE(...) do { if (debug) { fwprintf(stderr, __VA_ARGS__); fflush(stderr); } } while (0)

static void out(const wchar_t *text)
{
    int n = WideCharToMultiByte(CP_UTF8, 0, text, -1, NULL, 0, NULL, NULL);
    if (n <= 1)
        return;
    char *buf = (char *)HeapAlloc(GetProcessHeap(), 0, n);
    WideCharToMultiByte(CP_UTF8, 0, text, -1, buf, n, NULL, NULL);
    fwrite(buf, 1, n - 1, stdout);
    HeapFree(GetProcessHeap(), 0, buf);
}

static BOOL skipped(const wchar_t *clsid)
{
    for (int i = 0; SKIPPED[i]; i++)
        if (lstrcmpiW(SKIPPED[i], clsid) == 0)
            return TRUE;
    return FALSE;
}

/* Adds the context menu handlers registered under HKCR\<classKey>\shellex\ContextMenuHandlers. */
static void add_handlers(const wchar_t *classKey)
{
    wchar_t path[700];
    HKEY key;
    swprintf(path, 700, L"%ls\\shellex\\ContextMenuHandlers", classKey);
    if (RegOpenKeyExW(HKEY_CLASSES_ROOT, path, 0, KEY_READ, &key) != ERROR_SUCCESS)
        return;
    for (DWORD i = 0; handlerCount < MAX_HANDLERS; i++)
    {
        wchar_t name[260], value[260];
        DWORD nameLen = 260, valueLen = sizeof(value);
        if (RegEnumKeyExW(key, i, name, &nameLen, NULL, NULL, NULL, NULL) != ERROR_SUCCESS)
            break;
        /* The handler's CLSID is the subkey's default value, or the subkey's own name. */
        const wchar_t *clsidText = name;
        if (RegGetValueW(key, name, NULL, RRF_RT_REG_SZ, NULL, value, &valueLen) == ERROR_SUCCESS && value[0] == L'{')
            clsidText = value;
        if (clsidText[0] != L'{' || skipped(clsidText))
            continue;
        CLSID clsid;
        if (FAILED(CLSIDFromString(clsidText, &clsid)))
            continue;
        BOOL seen = FALSE;
        for (int h = 0; h < handlerCount; h++)
            if (IsEqualCLSID(&handlers[h].clsid, &clsid))
                seen = TRUE;
        if (seen)
            continue;
        TRACE(L"handler %d: %ls (%ls) from %ls\n", handlerCount, name, clsidText, classKey);
        handlers[handlerCount].clsid = clsid;
        lstrcpynW(handlers[handlerCount].classKey, classKey, 512);
        handlerCount++;
    }
    RegCloseKey(key);
}

static BOOL is_directory(const wchar_t *path)
{
    DWORD attributes = GetFileAttributesW(path);
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY);
}

/* Explorer's order of class keys for the item (the first selected item decides). */
static void find_handlers(const wchar_t *item, BOOL background)
{
    if (background)
    {
        add_handlers(L"Directory\\Background");
        return;
    }
    if (is_directory(item))
    {
        add_handlers(L"Directory");
        add_handlers(L"Folder");
        add_handlers(L"AllFilesystemObjects");
        return;
    }
    const wchar_t *ext = PathFindExtensionW(item);
    if (ext && *ext)
    {
        wchar_t progId[260], perceived[260], key[600];
        DWORD len = sizeof(progId);
        if (RegGetValueW(HKEY_CLASSES_ROOT, ext, NULL, RRF_RT_REG_SZ, NULL, progId, &len) == ERROR_SUCCESS && progId[0])
            add_handlers(progId);
        swprintf(key, 600, L"SystemFileAssociations\\%ls", ext);
        add_handlers(key);
        len = sizeof(perceived);
        if (RegGetValueW(HKEY_CLASSES_ROOT, ext, L"PerceivedType", RRF_RT_REG_SZ, NULL, perceived, &len) == ERROR_SUCCESS && perceived[0])
        {
            swprintf(key, 600, L"SystemFileAssociations\\%ls", perceived);
            add_handlers(key);
        }
        add_handlers(ext);
    }
    add_handlers(L"*");
    add_handlers(L"AllFilesystemObjects");
}

/* The selection as a data object, from the items' folder. */
static IDataObject *data_object(wchar_t **items, int count, LPITEMIDLIST *folderPidl)
{
    IShellFolder *parent = NULL;
    LPCITEMIDLIST child = NULL;
    LPITEMIDLIST first = NULL;
    HRESULT hr = SHParseDisplayName(items[0], NULL, &first, 0, NULL);
    if (FAILED(hr))
    {
        TRACE(L"SHParseDisplayName(%ls) failed: 0x%08lx\n", items[0], (unsigned long)hr);
        return NULL;
    }
    hr = SHBindToParent(first, &IID_IShellFolder, (void **)&parent, &child);
    if (FAILED(hr))
    {
        TRACE(L"SHBindToParent failed: 0x%08lx\n", (unsigned long)hr);
        CoTaskMemFree(first);
        return NULL;
    }
    LPCITEMIDLIST *children = (LPCITEMIDLIST *)CoTaskMemAlloc(sizeof(LPCITEMIDLIST) * count);
    LPITEMIDLIST *owned = (LPITEMIDLIST *)CoTaskMemAlloc(sizeof(LPITEMIDLIST) * count);
    int n = 0;
    for (int i = 0; i < count; i++)
    {
        LPITEMIDLIST pidl = NULL;
        if (SUCCEEDED(SHParseDisplayName(items[i], NULL, &pidl, 0, NULL)))
        {
            owned[n] = pidl;
            children[n] = ILFindLastID(pidl);
            n++;
        }
    }
    IDataObject *dataObject = NULL;
    if (n > 0)
    {
        hr = IShellFolder_GetUIObjectOf(parent, NULL, n, children, &IID_IDataObject, NULL, (void **)&dataObject);
        TRACE(L"data object for %d item(s): 0x%08lx\n", n, (unsigned long)hr);
    }
    for (int i = 0; i < n; i++)
        CoTaskMemFree(owned[i]);
    CoTaskMemFree(owned);
    CoTaskMemFree((void *)children);
    IShellFolder_Release(parent);
    if (folderPidl)
    {
        ILRemoveLastID(first);
        *folderPidl = first;
    }
    else
        CoTaskMemFree(first);
    return dataObject;
}

/* Loads one handler and fills a menu with its entries; NULL if it can't. */
static IContextMenu *load_handler(Handler *handler, LPCITEMIDLIST folder, IDataObject *dataObject, UINT flags, HMENU menu)
{
    IShellExtInit *init = NULL;
    IContextMenu *contextMenu = NULL;
    HRESULT hr = CoCreateInstance(&handler->clsid, NULL, CLSCTX_INPROC_SERVER, &IID_IShellExtInit, (void **)&init);
    if (FAILED(hr))
    {
        TRACE(L"  CoCreateInstance failed: 0x%08lx\n", (unsigned long)hr);
        return NULL;
    }
    HKEY progKey = NULL;
    RegOpenKeyExW(HKEY_CLASSES_ROOT, handler->classKey, 0, KEY_READ, &progKey);
    hr = IShellExtInit_Initialize(init, folder, dataObject, progKey);
    TRACE(L"  Initialize: 0x%08lx\n", (unsigned long)hr);
    if (progKey)
        RegCloseKey(progKey);
    if (SUCCEEDED(hr))
        hr = IShellExtInit_QueryInterface(init, &IID_IContextMenu, (void **)&contextMenu);
    IShellExtInit_Release(init);
    if (FAILED(hr) || !contextMenu)
        return NULL;
    hr = IContextMenu_QueryContextMenu(contextMenu, menu, 0, FIRST_ID, LAST_ID, flags);
    TRACE(L"  QueryContextMenu: 0x%08lx, %d entries\n", (unsigned long)hr, GetMenuItemCount(menu));
    if (FAILED(hr))
    {
        IContextMenu_Release(contextMenu);
        return NULL;
    }
    return contextMenu;
}

/* Prints a menu's entries (submenus after their entry, one level deeper). */
static void print_menu(HMENU menu, IContextMenu *contextMenu, int handler, int depth)
{
    IContextMenu2 *menu2 = NULL;
    IContextMenu_QueryInterface(contextMenu, &IID_IContextMenu2, (void **)&menu2);
    int count = GetMenuItemCount(menu);
    for (int i = 0; i < count; i++)
    {
        wchar_t text[512] = L"";
        MENUITEMINFOW info = {sizeof(info)};
        info.fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID | MIIM_SUBMENU | MIIM_STRING;
        info.dwTypeData = text;
        info.cch = 511;
        if (!GetMenuItemInfoW(menu, i, TRUE, &info))
            continue;
        if (info.fType & MFT_SEPARATOR)
        {
            wchar_t line[64];
            swprintf(line, 64, L"%d\t%d\t0\t-\t\n", depth, handler);
            out(line);
            continue;
        }
        /* "Rename\tF2": the part after a tab is a shortcut hint. */
        wchar_t *tab = wcschr(text, L'\t');
        if (tab)
            *tab = 0;
        for (wchar_t *c = text; *c; c++)
            if (*c == L'\n' || *c == L'\r')
                *c = L' ';
        if (!text[0])
            continue; /* owner-drawn entries have no text to show */
        const wchar_t *kind = info.hSubMenu ? L"s" : (info.fState & MFS_DISABLED) ? L"d" : L"c";
        wchar_t line[700];
        swprintf(line, 700, L"%d\t%d\t%u\t%ls\t%ls\n", depth, handler, info.hSubMenu ? 0 : info.wID - FIRST_ID, kind, text);
        out(line);
        if (info.hSubMenu)
        {
            /* Some handlers fill their submenus only when they're about to open. */
            if (menu2)
                IContextMenu2_HandleMenuMsg(menu2, WM_INITMENUPOPUP, (WPARAM)info.hSubMenu, i);
            print_menu(info.hSubMenu, contextMenu, handler, depth + 1);
        }
    }
    if (menu2)
        IContextMenu2_Release(menu2);
}

static int count_thread_windows(void)
{
    int count = 0;
    HWND window = NULL;
    while ((window = FindWindowExW(NULL, window, NULL, NULL)) != NULL)
    {
        DWORD pid = 0;
        GetWindowThreadProcessId(window, &pid);
        if (pid == GetCurrentProcessId() && IsWindowVisible(window))
            count++;
    }
    return count;
}

/* Keeps the handler's work going: messages are pumped while it has windows open, and for a
   few seconds in case it opens one. */
static void pump_messages(void)
{
    DWORD start = GetTickCount();
    for (;;)
    {
        MSG msg;
        while (PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        if (GetTickCount() - start > 3000 && count_thread_windows() == 0)
            break;
        MsgWaitForMultipleObjects(0, NULL, FALSE, 100, QS_ALLINPUT);
    }
}

/* ---- Explorer commands (IExplorerCommand) ---------------------------------------------- */

#define COMMAND_BASE 1000

static CLSID commands[MAX_HANDLERS];
static int commandCount;
static int commandCounter;

static void print_line(int depth, int handler, int command, const wchar_t *kind, wchar_t *text)
{
    for (wchar_t *c = text; *c; c++)
        if (*c == L'\t' || *c == L'\n' || *c == L'\r')
            *c = L' ';
    wchar_t line[700];
    swprintf(line, 700, L"%d\t%d\t%d\t%ls\t%ls\n", depth, handler, command, kind, text);
    out(line);
}

/* The selection, or for the background the folder, as a shell item array. */
static IShellItemArray *item_array(IDataObject *dataObject, LPCITEMIDLIST folderPidl)
{
    IShellItemArray *array = NULL;
    if (dataObject)
        SHCreateShellItemArrayFromDataObject(dataObject, &IID_IShellItemArray, (void **)&array);
    else
    {
        IShellItem *item = NULL;
        if (SUCCEEDED(SHCreateItemFromIDList(folderPidl, &IID_IShellItem, (void **)&item)))
        {
            SHCreateShellItemArrayFromShellItem(item, &IID_IShellItemArray, (void **)&array);
            IShellItem_Release(item);
        }
    }
    TRACE(L"shell item array: %p\n", (void *)array);
    return array;
}

/* Walks a command and its subcommands in menu order, numbering the commands: prints them, or
   (wanted >= 0) runs that one. */
static void walk_command(IExplorerCommand *command, IShellItemArray *array, int handler, int depth, int wanted, BOOL *ran)
{
    EXPCMDFLAGS flags = 0;
    IExplorerCommand_GetFlags(command, &flags);
    if (flags & ECF_ISSEPARATOR)
    {
        static wchar_t none[1];
        if (wanted < 0)
            print_line(depth, handler, 0, L"-", none);
        return;
    }
    EXPCMDSTATE state = ECS_ENABLED;
    HRESULT hr = IExplorerCommand_GetState(command, array, FALSE, &state);
    if (hr == E_PENDING)
        hr = IExplorerCommand_GetState(command, array, TRUE, &state);
    if (FAILED(hr))
        state = ECS_ENABLED; /* many commands don't implement it */
    if (state & ECS_HIDDEN)
        return;
    LPWSTR title = NULL;
    IExplorerCommand_GetTitle(command, array, &title);
    TRACE(L"  command \"%ls\": flags 0x%x, state 0x%x\n", title ? title : L"", (unsigned)flags, (unsigned)state);
    BOOL sub = (flags & ECF_HASSUBCOMMANDS) != 0;
    int id = sub ? 0 : commandCounter++;
    if (wanted < 0 && title && *title)
        print_line(depth, handler, id, sub ? L"s" : (state & ECS_DISABLED) ? L"d" : L"c", title);
    if (!sub && wanted == id && !*ran)
    {
        hr = IExplorerCommand_Invoke(command, array, NULL);
        TRACE(L"  Invoke: 0x%08lx\n", (unsigned long)hr);
        *ran = TRUE;
    }
    if (sub)
    {
        IEnumExplorerCommand *children = NULL;
        if (SUCCEEDED(IExplorerCommand_EnumSubCommands(command, &children)) && children)
        {
            IExplorerCommand *child = NULL;
            ULONG fetched = 0;
            while (IEnumExplorerCommand_Next(children, 1, &child, &fetched) == S_OK && fetched == 1)
            {
                walk_command(child, array, handler, depth + 1, wanted, ran);
                IExplorerCommand_Release(child);
            }
            IEnumExplorerCommand_Release(children);
        }
    }
    if (title)
        CoTaskMemFree(title);
}

/* Lists the -c commands, or runs one of them. */
static int run_commands(IShellItemArray *array, int wantedHandler, int wantedCommand)
{
    int result = 0;
    for (int k = 0; k < commandCount; k++)
    {
        if (wantedHandler >= 0 && wantedHandler != COMMAND_BASE + k)
            continue;
        IExplorerCommand *command = NULL;
        /* Packaged apps' commands may live in another process (a COM surrogate). */
        HRESULT hr = CoCreateInstance(&commands[k], NULL, CLSCTX_ALL, &IID_IExplorerCommand, (void **)&command);
        TRACE(L"Explorer command %d: 0x%08lx\n", COMMAND_BASE + k, (unsigned long)hr);
        if (FAILED(hr))
            continue;
        commandCounter = 0;
        BOOL ran = FALSE;
        walk_command(command, array, COMMAND_BASE + k, 0, wantedHandler >= 0 ? wantedCommand : -1, &ran);
        if (wantedHandler >= 0)
        {
            if (!ran)
                result = 1;
            pump_messages();
        }
        IExplorerCommand_Release(command);
    }
    return result;
}

/* A verb's DelegateExecute object, given the items, run as Explorer runs it. */
static int execute_delegate(const CLSID *clsid, const wchar_t *verb, IShellItemArray *array, const wchar_t *folder)
{
    IExecuteCommand *execute = NULL;
    HRESULT hr = CoCreateInstance(clsid, NULL, CLSCTX_ALL, &IID_IExecuteCommand, (void **)&execute);
    TRACE(L"DelegateExecute: 0x%08lx\n", (unsigned long)hr);
    if (FAILED(hr))
        return 1;
    IInitializeCommand *init = NULL;
    if (SUCCEEDED(IExecuteCommand_QueryInterface(execute, &IID_IInitializeCommand, (void **)&init)))
    {
        IInitializeCommand_Initialize(init, verb, NULL);
        IInitializeCommand_Release(init);
    }
    IObjectWithSelection *selection = NULL;
    if (array && SUCCEEDED(IExecuteCommand_QueryInterface(execute, &IID_IObjectWithSelection, (void **)&selection)))
    {
        IObjectWithSelection_SetSelection(selection, array);
        IObjectWithSelection_Release(selection);
    }
    IExecuteCommand_SetDirectory(execute, folder);
    IExecuteCommand_SetShowWindow(execute, SW_SHOWNORMAL);
    hr = IExecuteCommand_Execute(execute);
    TRACE(L"Execute: 0x%08lx\n", (unsigned long)hr);
    pump_messages();
    IExecuteCommand_Release(execute);
    return FAILED(hr) ? 1 : 0;
}

int wmain(int argc, wchar_t **argv)
{
    if (argc < 3)
    {
        fwprintf(stderr, L"usage: winnux-shellmenu list|invoke|execute ...\n");
        return 2;
    }
    debug = GetEnvironmentVariableW(L"WINNUX_SHELLMENU_DEBUG", NULL, 0) > 0;
    BOOL invoke = lstrcmpW(argv[1], L"invoke") == 0;
    BOOL execute = lstrcmpW(argv[1], L"execute") == 0;
    int arg = 2, wantedHandler = -1;
    UINT wantedCommand = 0;
    CLSID delegateClsid;
    const wchar_t *delegateVerb = NULL;
    if (invoke || execute)
    {
        if (argc < 5)
            return 2;
        if (invoke)
        {
            wantedHandler = _wtoi(argv[2]);
            wantedCommand = (UINT)_wtoi(argv[3]);
        }
        else if (FAILED(CLSIDFromString(argv[2], &delegateClsid)))
            return 2;
        delegateVerb = argv[3];
        arg = 4;
    }
    UINT flags = CMF_NORMAL;
    for (;;)
    {
        if (arg < argc && lstrcmpW(argv[arg], L"-x") == 0)
        {
            flags |= CMF_EXTENDEDVERBS;
            arg++;
        }
        else if (arg + 1 < argc && lstrcmpW(argv[arg], L"-c") == 0)
        {
            if (commandCount < MAX_HANDLERS && SUCCEEDED(CLSIDFromString(argv[arg + 1], &commands[commandCount])))
                commandCount++;
            arg += 2;
        }
        else
            break;
    }
    if (arg >= argc)
        return 2;
    wchar_t *folder = argv[arg++];
    wchar_t **items = argv + arg;
    int itemCount = argc - arg;
    BOOL background = itemCount == 0;

    _setmode(_fileno(stdout), _O_BINARY);
    if (FAILED(OleInitialize(NULL)))
        return 1;

    LPITEMIDLIST folderPidl = NULL;
    IDataObject *dataObject = NULL;
    if (background)
        SHParseDisplayName(folder, NULL, &folderPidl, 0, NULL);
    else
        dataObject = data_object(items, itemCount, &folderPidl);
    if (!folderPidl || (!background && !dataObject))
    {
        TRACE(L"no folder or selection: folder %p, data object %p\n", (void *)folderPidl, (void *)dataObject);
        return 1;
    }

    int result = 0;
    if (execute || commandCount > 0)
    {
        IShellItemArray *array = item_array(dataObject, folderPidl);
        if (execute)
            result = execute_delegate(&delegateClsid, delegateVerb, array, folder);
        else if (!invoke || wantedHandler >= COMMAND_BASE)
            result = run_commands(array, invoke ? wantedHandler : -1, (int)wantedCommand);
        if (array)
            IShellItemArray_Release(array);
    }

    if (!execute && !(invoke && wantedHandler >= COMMAND_BASE))
        find_handlers(background ? folder : items[0], background);

    for (int h = 0; h < handlerCount; h++)
    {
        if (invoke && h != wantedHandler)
            continue;
        TRACE(L"loading handler %d\n", h);
        HMENU menu = CreatePopupMenu();
        IContextMenu *contextMenu = load_handler(&handlers[h], folderPidl, dataObject, flags, menu);
        if (contextMenu)
        {
            if (invoke)
            {
                CMINVOKECOMMANDINFOEX info = {sizeof(info)};
                info.fMask = CMIC_MASK_UNICODE | CMIC_MASK_ASYNCOK;
                info.lpVerb = MAKEINTRESOURCEA(wantedCommand);
                info.lpVerbW = MAKEINTRESOURCEW(wantedCommand);
                info.lpDirectoryW = folder;
                info.nShow = SW_SHOWNORMAL;
                if (FAILED(IContextMenu_InvokeCommand(contextMenu, (CMINVOKECOMMANDINFO *)&info)))
                    result = 1;
                pump_messages();
            }
            else
                print_menu(menu, contextMenu, h, 0);
            IContextMenu_Release(contextMenu);
        }
        DestroyMenu(menu);
    }

    if (dataObject)
        IDataObject_Release(dataObject);
    CoTaskMemFree(folderPidl);
    fflush(stdout);
    OleUninitialize();
    return result;
}
