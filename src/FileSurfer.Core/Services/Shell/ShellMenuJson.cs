using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// The entries other programs add to a file's right-click menu, for other programs (the Start
/// menu shows them as Explorer does): one line of JSON,
/// <c>[{"title":"7-Zip","icon":"7zip","children":[...]},{"separator":true},...]</c>.
/// An entry is named by the titles leading to it (<c>["7-Zip","Extract Here"]</c>), which stay
/// the same from one run to the next where positions might not.
/// </summary>
public static class ShellMenuJson
{
    public static string Serialize(IReadOnlyList<ShellMenuItem> items)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
            WriteItems(writer, items);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteItems(Utf8JsonWriter writer, IReadOnlyList<ShellMenuItem> items)
    {
        writer.WriteStartArray();
        foreach (ShellMenuItem item in items)
        {
            writer.WriteStartObject();
            if (item.IsSeparator)
                writer.WriteBoolean("separator", true);
            else
            {
                writer.WriteString("title", item.Title);
                if (item.Icon is { } icon)
                    writer.WriteString("icon", icon);
                if (item.Children is { } children)
                {
                    writer.WritePropertyName("children");
                    WriteItems(writer, children);
                }
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    /// <summary>
    /// Reads an entry's name: a JSON array of titles. Null if it isn't one.
    /// </summary>
    public static IReadOnlyList<string>? ParsePath(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json) is { Length: > 0 } path ? path : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The command named by <paramref name="path"/>, or null.
    /// </summary>
    public static ShellMenuItem? Find(IReadOnlyList<ShellMenuItem> items, IReadOnlyList<string> path)
    {
        IReadOnlyList<ShellMenuItem>? level = items;
        for (int i = 0; i < path.Count && level is not null; i++)
        {
            ShellMenuItem? item = level.FirstOrDefault(it => !it.IsSeparator && string.Equals(it.Title, path[i], StringComparison.Ordinal));
            if (item is null)
                return null;
            if (i == path.Count - 1)
                return item.Invoke is null ? null : item;
            level = item.Children;
        }
        return null;
    }
}
