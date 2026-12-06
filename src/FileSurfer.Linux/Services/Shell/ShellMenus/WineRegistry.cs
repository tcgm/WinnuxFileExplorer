using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// The file classes of a Wine prefix (<c>HKEY_CLASSES_ROOT</c>), read from the text registry
/// files Wine keeps in the prefix: <c>system.reg</c> (HKLM\Software\Classes) with
/// <c>user.reg</c> (HKCU\Software\Classes) over it, as Windows merges them. Only string values are
/// kept; key and value names are case-insensitive.
/// </summary>
public sealed class WineRegistry : IClassesRegistry
{
    private const string ClassesPrefix = @"Software\Classes\";

    private readonly Dictionary<string, Dictionary<string, string>> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _children = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Reads a prefix's classes; missing files count as empty.
    /// </summary>
    public static WineRegistry Load(string prefix)
    {
        WineRegistry registry = new();
        foreach (string file in new[] { "system.reg", "user.reg" })
        {
            try
            {
                string path = Path.Combine(prefix, file);
                if (File.Exists(path))
                    using (StreamReader reader = File.OpenText(path))
                        registry.Add(reader);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable file adds nothing.
            }
        }
        return registry;
    }

    /// <summary>
    /// The prefix is 32-bit only (<c>#arch=win32</c>), so its programs need 32-bit helpers.
    /// </summary>
    public bool Is32Bit { get; private set; }

    /// <summary>
    /// Adds one registry file's classes (a later file overrides values of an earlier one).
    /// </summary>
    public void Add(TextReader reader)
    {
        Dictionary<string, string>? values = null;
        string? pending = null;
        while (reader.ReadLine() is { } raw)
        {
            if (raw.StartsWith("#arch=", StringComparison.Ordinal))
                Is32Bit = raw.Trim() == "#arch=win32";
            // A value may continue on the next line after a trailing backslash (hex data).
            string line = pending is null ? raw : pending + raw.TrimStart();
            pending = null;
            if (line.EndsWith('\\') && !line.StartsWith('['))
            {
                pending = line[..^1];
                continue;
            }
            if (line.StartsWith('['))
            {
                values = null;
                int end = line.LastIndexOf(']');
                if (end <= 1)
                    continue;
                string key = Unescape(line[1..end]);
                if (!key.StartsWith(ClassesPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                string classKey = key[ClassesPrefix.Length..];
                if (!_keys.TryGetValue(classKey, out values))
                {
                    _keys[classKey] = values = new(StringComparer.OrdinalIgnoreCase);
                    AddChild(classKey);
                }
                continue;
            }
            if (values is null || line.Length == 0 || line[0] is ';' or '#')
                continue;
            if (ParseValue(line) is ({ } name, { } value))
                values[name] = value;
        }
    }

    private void AddChild(string key)
    {
        int slash = key.LastIndexOf('\\');
        string parent = slash < 0 ? "" : key[..slash];
        string child = slash < 0 ? key : key[(slash + 1)..];
        if (!_children.TryGetValue(parent, out List<string>? list))
            _children[parent] = list = new();
        list.Add(child); // called once per key: when the key is first seen
        // Intermediate keys may have no section of their own.
        if (slash >= 0 && !_keys.ContainsKey(parent))
        {
            _keys[parent] = new(StringComparer.OrdinalIgnoreCase);
            AddChild(parent);
        }
    }

    /// <summary>
    /// A string value of a class key ("" for the default value); null when absent.
    /// </summary>
    public string? Value(string key, string name = "") =>
        _keys.TryGetValue(key, out Dictionary<string, string>? values) && values.TryGetValue(name, out string? value) ? value : null;

    public bool HasKey(string key) => _keys.ContainsKey(key);

    /// <summary>
    /// The subkeys' names, in file order.
    /// </summary>
    public IReadOnlyList<string> Subkeys(string key) => _children.TryGetValue(key, out List<string>? list) ? list : [];

    // "name"="text", @="text", "name"=str(2):"text" (expandable); other types are skipped.
    private static (string?, string?) ParseValue(string line)
    {
        string name;
        int rest;
        if (line.StartsWith('@'))
        {
            name = "";
            rest = 1;
        }
        else if (line.StartsWith('"') && ReadQuoted(line, 0) is ({ } quoted, int end))
        {
            name = quoted;
            rest = end;
        }
        else
            return (null, null);

        if (rest >= line.Length || line[rest] != '=')
            return (null, null);
        string data = line[(rest + 1)..];
        if (data.StartsWith("str(2):", StringComparison.Ordinal))
            data = data["str(2):".Length..];
        if (data.StartsWith('"') && ReadQuoted(data, 0) is ({ } value, _))
            return (name, value);
        return (null, null);
    }

    // A "..." string with Wine's escapes (\\, \", \n, \t, \xHHHH); returns the text and the index
    // after the closing quote.
    private static (string?, int) ReadQuoted(string s, int start)
    {
        StringBuilder sb = new();
        for (int i = start + 1; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"')
                return (sb.ToString(), i + 1);
            if (c != '\\' || i + 1 >= s.Length)
            {
                sb.Append(c);
                continue;
            }
            char e = s[++i];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case '0': sb.Append('\0'); break;
                case 'x':
                    int n = 0, digits = 0;
                    while (digits < 4 && i + 1 < s.Length && Uri.IsHexDigit(s[i + 1]))
                    {
                        n = n * 16 + Convert.ToInt32(s[++i].ToString(), 16);
                        digits++;
                    }
                    sb.Append((char)n);
                    break;
                default: sb.Append(e); break;
            }
        }
        return (null, s.Length);
    }

    // Key names in section headers escape backslashes and non-ASCII the same way.
    private static string Unescape(string key) => ReadQuoted("\"" + key.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"", 0).Item1 ?? key;
}
