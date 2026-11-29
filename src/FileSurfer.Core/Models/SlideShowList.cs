using System;
using System.Collections.Generic;
using System.Linq;

namespace FileSurfer.Core.Models;

/// <summary>
/// The pictures a slide show plays and where it is, as in Explorer's Picture Tools › Slide show:
/// several selected pictures play on their own; one (or none) selected plays every picture in
/// the folder, starting at the selected one.
/// </summary>
public sealed class SlideShowList
{
    private readonly IReadOnlyList<string> _ordered;
    private IReadOnlyList<string> _order;

    /// <summary>
    /// Gets the index of the current picture in <see cref="Pictures"/>.
    /// </summary>
    public int Index { get; private set; }

    /// <summary>
    /// Gets the pictures in play order.
    /// </summary>
    public IReadOnlyList<string> Pictures => _order;

    /// <summary>
    /// Gets or sets whether the show starts over after the last picture.
    /// </summary>
    public bool Loop { get; set; } = true;

    /// <summary>
    /// Gets whether the pictures play in a random order.
    /// </summary>
    public bool Shuffled { get; private set; }

    public string Current => _order[Index];

    private SlideShowList(IReadOnlyList<string> pictures, int start)
    {
        _ordered = pictures;
        _order = pictures;
        Index = start;
    }

    /// <summary>
    /// Builds the list from the folder's pictures (in display order) and the selected items;
    /// null when there's nothing to show.
    /// </summary>
    public static SlideShowList? Create(IReadOnlyList<string> folderPictures, IReadOnlyList<string> selectedPictures)
    {
        if (selectedPictures.Count > 1)
            return new SlideShowList(selectedPictures.ToArray(), 0);
        if (folderPictures.Count == 0)
            return selectedPictures.Count == 1 ? new SlideShowList([selectedPictures[0]], 0) : null;

        int start = selectedPictures.Count == 1
            ? Math.Max(0, IndexOf(folderPictures, selectedPictures[0]))
            : 0;
        return new SlideShowList(folderPictures.ToArray(), start);
    }

    private static int IndexOf(IReadOnlyList<string> list, string item)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i] == item)
                return i;
        return -1;
    }

    /// <summary>
    /// Moves to the next picture; false at the end when not looping.
    /// </summary>
    public bool Next()
    {
        if (Index + 1 < _order.Count)
            Index++;
        else if (Loop)
            Index = 0;
        else
            return false;
        return true;
    }

    /// <summary>
    /// Moves to the previous picture; false at the start when not looping.
    /// </summary>
    public bool Back()
    {
        if (Index > 0)
            Index--;
        else if (Loop)
            Index = _order.Count - 1;
        else
            return false;
        return true;
    }

    /// <summary>
    /// Turns shuffling on or off, keeping the current picture on screen.
    /// </summary>
    public void Shuffle(bool on, Random? random = null)
    {
        string current = Current;
        Shuffled = on;
        if (on)
        {
            List<string> rest = _ordered.Where(p => p != current).ToList();
            random ??= Random.Shared;
            for (int i = rest.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (rest[i], rest[j]) = (rest[j], rest[i]);
            }
            _order = [current, .. rest];
            Index = 0;
        }
        else
        {
            _order = _ordered;
            Index = Math.Max(0, IndexOf(_ordered, current));
        }
    }
}
