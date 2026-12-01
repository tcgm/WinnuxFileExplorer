using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using FileSurfer.Core.Models;
using FileSurfer.Core.Views;
using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// Represents an object that can present its own UI.
/// </summary>
public interface IDisplayable
{
    /// <summary>
    /// Opens or shows the underlying visual representation.
    /// </summary>
    public void Show();
}

/// <summary>
/// The result of measuring a folder (or file) for the General tab.
/// </summary>
/// <param name="Bytes">Total size of the files.</param>
/// <param name="BytesOnDisk">Space the files take on disk (allocated blocks), if known.</param>
/// <param name="Files">Number of files.</param>
/// <param name="Folders">Number of folders (not counting the measured folder itself).</param>
public sealed record SizeMeasurement(long Bytes, long? BytesOnDisk, int Files, int Folders);

/// <summary>
/// The view model of <see cref="PropertiesWindow"/>, laid out like Explorer's property sheet:
/// a General tab (type, location, size, dates) and a Permissions tab (Linux's counterpart of the
/// Security tab) whose rwx check boxes can be edited when <see cref="ApplyPermissions"/> is set.
/// </summary>
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global")]
public sealed class PropertiesWindowViewModel : ReactiveObject, IDisplayable
{
    private UnixPermissions _savedPermissions;
    private UnixPermissions _permissions;

    /// <summary>
    /// Gets the file-system entry view model displayed by the properties window.
    /// </summary>
    public FileSystemEntryViewModel EntryVm { get; }

    /// <summary>
    /// Gets the folder containing the entry.
    /// </summary>
    public string Location => Path.GetDirectoryName(EntryVm.PathToEntry.TrimEnd('/', '\\')) ?? EntryVm.PathToEntry;

    /// <summary>
    /// Gets or sets the size text ("1.2 MB (1,234,567 bytes)"); updated by <see cref="Measure"/>.
    /// </summary>
    public required string Size
    {
        get => _size;
        set => this.RaiseAndSetIfChanged(ref _size, value);
    }
    private string _size = string.Empty;

    /// <summary>
    /// Gets the "Size on disk" text, empty when unknown.
    /// </summary>
    public string SizeOnDisk
    {
        get => _sizeOnDisk;
        private set => this.RaiseAndSetIfChanged(ref _sizeOnDisk, value);
    }
    private string _sizeOnDisk = string.Empty;

    /// <summary>
    /// Gets the folder's "Contains" text ("12 Files, 3 Folders"), empty for files.
    /// </summary>
    public string Contains
    {
        get => _contains;
        private set => this.RaiseAndSetIfChanged(ref _contains, value);
    }
    private string _contains = string.Empty;

    /// <summary>
    /// Gets or sets the (recursive) measurement to run in the background when the window opens.
    /// </summary>
    public Func<CancellationToken, SizeMeasurement>? Measure { get; init; }

    /// <summary>
    /// Gets the header of the tab to open on ("Permissions"), or <see langword="null"/> for General.
    /// </summary>
    public string? InitialTab { get; init; }

    /// <summary>
    /// Gets the name of the app that opens the file, if known.
    /// </summary>
    public string? OpensWith
    {
        get => _opensWith;
        set
        {
            this.RaiseAndSetIfChanged(ref _opensWith, value);
            this.RaisePropertyChanged(nameof(ShowOpensWith));
        }
    }
    private string? _opensWith;

    /// <summary>
    /// Explorer's "Change..." next to "Opens with": lets the user pick the type's default app
    /// (a dialog owned by the given window), then updates <see cref="OpensWith"/>. Null hides
    /// the button.
    /// </summary>
    public Action<PropertiesWindowViewModel, Avalonia.Controls.Window>? ChangeOpensWith { get; init; }

    public bool CanChangeOpensWith => ChangeOpensWith is not null;

    public bool ShowOpensWith => !string.IsNullOrEmpty(OpensWith) || CanChangeOpensWith;

    public string? DateCreatedStr { get; private set; }

    public required DateTime DateCreated
    {
        init => DateCreatedStr = GetDateString(value);
    }

    public string? DateAccessedStr { get; private set; }

    public required DateTime DateAccessed
    {
        init => DateAccessedStr = GetDateString(value);
    }

    public string? DateModifiedStr { get; private set; }

    public required DateTime DateModified
    {
        init => DateModifiedStr = GetDateString(value);
    }

    /// <summary>
    /// Gets the owner (and group) string.
    /// </summary>
    public required string Owner { get; init; }

    /// <summary>
    /// Gets or sets how changed permissions are written; <see langword="null"/> makes the
    /// Permissions tab read-only.
    /// </summary>
    public Func<UnixPermissions, IResult>? ApplyPermissions { get; init; }

    /// <summary>
    /// Gets why the permissions can't be changed (shown on the Permissions tab), if they can't.
    /// </summary>
    public string? ReadOnlyReason { get; init; }

    public bool CanEditPermissions => ApplyPermissions is not null;

    /// <summary>
    /// Gets whether the permissions were changed and not yet applied.
    /// </summary>
    public bool IsDirty => _permissions != _savedPermissions || NameChanged || GroupChanged || _applyToContents;

    /// <summary>
    /// Applies the permissions to the folder and everything in it (smart X). Null hides the
    /// "Apply to enclosed files and folders" option.
    /// </summary>
    public Func<UnixPermissions, IResult>? ApplyPermissionsToContents { get; init; }

    public bool CanApplyToContents => ApplyPermissionsToContents is not null;

    /// <summary>
    /// Gets or sets whether Apply also changes the folder's contents.
    /// </summary>
    public bool ApplyToContents
    {
        get => _applyToContents;
        set
        {
            this.RaiseAndSetIfChanged(ref _applyToContents, value);
            this.RaisePropertyChanged(nameof(IsDirty));
        }
    }
    private bool _applyToContents;

    /// <summary>
    /// The groups the item can be given (the user's own; Permissions tab). Null hides the
    /// group chooser.
    /// </summary>
    public IReadOnlyList<string>? Groups { get; init; }

    /// <summary>
    /// Changes the item's group (Apply / OK). Null makes the group read-only.
    /// </summary>
    public Func<string, IResult>? ApplyGroup { get; init; }

    public bool CanChangeGroup => ApplyGroup is not null && Groups is { Count: > 0 };

    /// <summary>
    /// Gets or sets the group chosen in the Permissions tab.
    /// </summary>
    public string? Group
    {
        get => _group ?? SavedGroup;
        set
        {
            this.RaiseAndSetIfChanged(ref _group, value);
            this.RaisePropertyChanged(nameof(IsDirty));
        }
    }
    private string? _group;

    /// <summary>
    /// Gets or sets the item's current group.
    /// </summary>
    public string? SavedGroup { get; set; }

    private bool GroupChanged => CanChangeGroup && _group is not null && _group != SavedGroup;

    /// <summary>
    /// Renames the item (the name box at the top of General, applied with OK / Apply as in
    /// Explorer). Null makes the name read-only.
    /// </summary>
    public Func<string, IResult>? Rename { get; init; }

    public bool CanRename => Rename is not null && Multiple is null;

    /// <summary>
    /// Gets or sets the text of the name box.
    /// </summary>
    public string NameText
    {
        get => _nameText ?? Header;
        set
        {
            this.RaiseAndSetIfChanged(ref _nameText, value);
            this.RaisePropertyChanged(nameof(IsDirty));
        }
    }
    private string? _nameText;
    private string? _savedName;

    private bool NameChanged => CanRename && _nameText is not null && _nameText != (_savedName ?? EntryVm.Name);

    /// <summary>
    /// Gets why the last rename failed, shown under the name box.
    /// </summary>
    public string? NameErrorText
    {
        get => _nameErrorText;
        private set => this.RaiseAndSetIfChanged(ref _nameErrorText, value);
    }
    private string? _nameErrorText;

    /// <summary>
    /// Gets the current permissions in symbolic and octal form ("rwxr-xr-x (755)").
    /// </summary>
    public string PermissionsText => $"{_permissions} ({_permissions.Octal})";

    /// <summary>
    /// Gets the label of the execute column: "Execute" for files, "Open" for folders (on a
    /// folder the x bit means entering it).
    /// </summary>
    public string ExecuteLabel => EntryVm.IsDirectory ? "Open" : "Execute";

    /// <summary>
    /// Gets the label of the write column.
    /// </summary>
    public string WriteLabel => EntryVm.IsDirectory ? "Change contents" : "Write";

    /// <summary>
    /// Gets the last error from applying permissions, if any.
    /// </summary>
    public string? ErrorText
    {
        get => _errorText;
        private set => this.RaiseAndSetIfChanged(ref _errorText, value);
    }
    private string? _errorText;

    // Check boxes, (who, what) = (owner/group/others, read/write/execute).
    public bool OwnerRead { get => Get(0, 0); set => Set(0, 0, value); }
    public bool OwnerWrite { get => Get(0, 1); set => Set(0, 1, value); }
    public bool OwnerExecute { get => Get(0, 2); set => Set(0, 2, value); }
    public bool GroupRead { get => Get(1, 0); set => Set(1, 0, value); }
    public bool GroupWrite { get => Get(1, 1); set => Set(1, 1, value); }
    public bool GroupExecute { get => Get(1, 2); set => Set(1, 2, value); }
    public bool OthersRead { get => Get(2, 0); set => Set(2, 0, value); }
    public bool OthersWrite { get => Get(2, 1); set => Set(2, 1, value); }
    public bool OthersExecute { get => Get(2, 2); set => Set(2, 2, value); }

    /// <summary>
    /// Creates the view model.
    /// </summary>
    /// <param name="entry">The entry shown.</param>
    /// <param name="permissions">Its permissions in <c>rwxrwxrwx</c> form.</param>
    /// <summary>
    /// Gets the drive this sheet describes, when it is a drive's root: the General tab then
    /// shows used / free space and capacity instead of a folder's size.
    /// </summary>
    public DriveSpace? Drive
    {
        get => _drive;
        init
        {
            _drive = value;
            if (value is null)
                return;
            DriveUsed = FormatSize(value.Used);
            DriveFree = FormatSize(value.Free);
            DriveCapacity = FormatSize(value.Capacity);
            DriveUsedSlice = string.IsNullOrEmpty(value.UsedSlice(PieSize)) ? null : Avalonia.Media.Geometry.Parse(value.UsedSlice(PieSize));
        }
    }
    private readonly DriveSpace? _drive;

    public const double PieSize = 120;

    public bool IsDrive => Drive is not null;

    public bool IsNotDrive => Drive is null;

    public string? DriveUsed { get; private set; }

    public string? DriveFree { get; private set; }

    public string? DriveCapacity { get; private set; }

    public Avalonia.Media.Geometry? DriveUsedSlice { get; private set; }

    /// <summary>
    /// Gets the description of several items when the sheet is for a multi-selection.
    /// </summary>
    public MultiSelection? Multiple { get; init; }

    /// <summary>
    /// Reads the Details tab (media metadata) in the background; null hides the tab.
    /// </summary>
    public Func<CancellationToken, IReadOnlyList<MediaDetails.Property>>? ReadDetails { get; init; }

    /// <summary>
    /// Gets the Details tab's rows once read.
    /// </summary>
    public IReadOnlyList<MediaDetails.Property> Details
    {
        get => _details;
        private set => this.RaiseAndSetIfChanged(ref _details, value);
    }
    private IReadOnlyList<MediaDetails.Property> _details = [];

    public bool HasDetails => Details.Count > 0;

    /// <summary>
    /// Fills <see cref="Details"/> off the UI thread.
    /// </summary>
    public async Task LoadDetailsAsync(CancellationToken ct)
    {
        if (ReadDetails is null)
            return;
        try
        {
            IReadOnlyList<MediaDetails.Property> rows = await Task.Run(() => ReadDetails(ct), ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Details = rows;
                this.RaisePropertyChanged(nameof(HasDetails));
            });
        }
        catch (OperationCanceledException) { }
    }

    public bool IsMultiple => Multiple is not null;

    public bool IsSingle => Multiple is null;

    /// <summary>
    /// Gets the name box text: the item's name, or "3 files, 1 folder".
    /// </summary>
    public string Header => Multiple?.Header ?? EntryVm.Name;

    public string TypeText => Multiple?.Type ?? EntryVm.Type;

    public string LocationText => Multiple?.Location ?? Location;

    public string WindowTitle => $"{Multiple?.Title ?? EntryVm.Name} Properties";

    public PropertiesWindowViewModel(FileSystemEntryViewModel entry, string permissions)
    {
        EntryVm = entry;
        _permissions = _savedPermissions = UnixPermissions.Parse(permissions);
    }

    private bool Get(int who, int what) => _permissions.Has(who, what);

    private void Set(int who, int what, bool value)
    {
        if (!CanEditPermissions || _permissions.Has(who, what) == value)
            return;

        _permissions = _permissions.With(who, what, value);
        this.RaisePropertyChanged(
            (who, what) switch
            {
                (0, 0) => nameof(OwnerRead),
                (0, 1) => nameof(OwnerWrite),
                (0, 2) => nameof(OwnerExecute),
                (1, 0) => nameof(GroupRead),
                (1, 1) => nameof(GroupWrite),
                (1, 2) => nameof(GroupExecute),
                (2, 0) => nameof(OthersRead),
                (2, 1) => nameof(OthersWrite),
                _ => nameof(OthersExecute),
            }
        );
        this.RaisePropertyChanged(nameof(IsDirty));
        this.RaisePropertyChanged(nameof(PermissionsText));
    }

    /// <summary>
    /// Writes changed permissions (Apply / OK). Returns <see langword="false"/> and shows the
    /// error when that fails.
    /// </summary>
    public bool Apply()
    {
        if (_applyToContents && ApplyPermissionsToContents is not null)
        {
            IResult result = ApplyPermissionsToContents(_permissions);
            if (!result.IsOk)
            {
                ErrorText = string.Join(Environment.NewLine, result.Errors);
                return false;
            }
            _savedPermissions = _permissions;
            _applyToContents = false;
            this.RaisePropertyChanged(nameof(ApplyToContents));
            ErrorText = null;
        }
        else if (_permissions != _savedPermissions && ApplyPermissions is not null)
        {
            IResult result = ApplyPermissions(_permissions);
            if (!result.IsOk)
            {
                ErrorText = string.Join(Environment.NewLine, result.Errors);
                return false;
            }
            _savedPermissions = _permissions;
            ErrorText = null;
        }

        if (GroupChanged && ApplyGroup is not null && _group is { } newGroup)
        {
            IResult grouped = ApplyGroup(newGroup);
            if (!grouped.IsOk)
            {
                ErrorText = string.Join(Environment.NewLine, grouped.Errors);
                return false;
            }
            SavedGroup = newGroup;
        }

        if (NameChanged && Rename is not null)
        {
            string newName = NameText.Trim();
            IResult renamed = Rename(newName);
            if (!renamed.IsOk)
            {
                NameErrorText = string.Join(Environment.NewLine, renamed.Errors);
                this.RaisePropertyChanged(nameof(IsDirty));
                return false;
            }
            _savedName = newName;
            _nameText = newName;
            NameErrorText = null;
            this.RaisePropertyChanged(nameof(NameText));
        }

        this.RaisePropertyChanged(nameof(IsDirty));
        return true;
    }

    /// <summary>
    /// Runs <see cref="Measure"/> in the background and fills in Size, Size on disk and Contains.
    /// </summary>
    public async Task MeasureAsync(CancellationToken ct)
    {
        if (Measure is null)
            return;

        try
        {
            SizeMeasurement m = await Task.Run(() => Measure(ct), ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Size = FormatSize(m.Bytes);
                SizeOnDisk = m.BytesOnDisk is { } onDisk ? FormatSize(onDisk) : string.Empty;
                if (EntryVm.IsDirectory || IsMultiple)
                    Contains = $"{m.Files:N0} Files, {m.Folders:N0} Folders";
            });
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Formats a size like Explorer's property sheet: "1.17 MB (1,234,567 bytes)".
    /// </summary>
    public static string FormatSize(long bytes)
    {
        string exact = bytes.ToString("N0", CultureInfo.CurrentCulture);
        if (bytes < 1024)
            return $"{exact} bytes";

        string[] units = ["KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = -1;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        string rounded = value >= 100 ? $"{value:0}" : value >= 10 ? $"{value:0.#}" : $"{value:0.##}";
        return $"{rounded} {units[unit]} ({exact} bytes)";
    }

    private static string GetDateString(DateTime date)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        DateTimeFormatInfo format = culture.DateTimeFormat;
        return date.ToString($"{format.LongDatePattern}, {format.LongTimePattern}", culture);
    }

    public void Show()
    {
        PropertiesWindow window = new() { DataContext = this };
        window.Show();
    }
}
