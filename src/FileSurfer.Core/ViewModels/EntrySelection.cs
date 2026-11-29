using System;
using System.Collections;
using System.Collections.ObjectModel;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// The file list's selection: an <see cref="ObservableCollection{T}"/> of entries that silently
/// ignores anything else the list box tries to put in it.
/// </summary>
/// <remarks>
/// With grouping on, the list box also shows group header rows. A Shift-click range or a select-
/// all inside the list box can momentarily select a header; through the non-generic
/// <see cref="IList"/> interface (which the list box uses to sync its selection) headers are
/// dropped here instead of throwing, and the window deselects them.
/// </remarks>
public sealed class EntrySelection : ObservableCollection<FileSystemEntryViewModel>, IList
{
    // An entry is either selected or not: adding it twice would make one selected item count
    // as two (e.g. turning a rename into a batch rename).
    protected override void InsertItem(int index, FileSystemEntryViewModel item)
    {
        if (!Contains(item))
            base.InsertItem(index, item);
    }

    int IList.Add(object? value)
    {
        if (value is not FileSystemEntryViewModel entry)
            return -1;

        Add(entry);
        return Count - 1;
    }

    void IList.Insert(int index, object? value)
    {
        if (value is FileSystemEntryViewModel entry)
            Insert(Math.Clamp(index, 0, Count), entry);
    }

    void IList.Remove(object? value)
    {
        if (value is FileSystemEntryViewModel entry)
            Remove(entry);
    }

    bool IList.Contains(object? value) => value is FileSystemEntryViewModel entry && Contains(entry);

    int IList.IndexOf(object? value) => value is FileSystemEntryViewModel entry ? IndexOf(entry) : -1;

    object? IList.this[int index]
    {
        get => this[index];
        set
        {
            if (value is FileSystemEntryViewModel entry)
                this[index] = entry;
        }
    }

    bool IList.IsFixedSize => false;

    bool IList.IsReadOnly => false;

    void IList.Clear() => Clear();

    void IList.RemoveAt(int index) => RemoveAt(index);

    void ICollection.CopyTo(Array array, int index) => ((ICollection)Items).CopyTo(array, index);

    int ICollection.Count => Count;

    bool ICollection.IsSynchronized => false;

    object ICollection.SyncRoot => this;

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
