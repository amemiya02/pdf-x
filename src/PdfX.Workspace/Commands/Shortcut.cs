namespace PdfX.Workspace.Commands;

/// <summary>Keys held down together with another one.</summary>
[Flags]
public enum KeyModifiers
{
    /// <summary>None.</summary>
    None = 0,
    /// <summary>Ctrl.</summary>
    Ctrl = 1,
    /// <summary>Shift.</summary>
    Shift = 2,
    /// <summary>Alt.</summary>
    Alt = 4,
}

/// <summary>
/// A key combination, written the way it is shown: <c>"Ctrl+Shift+T"</c>, <c>"Alt+←"</c>, <c>"F11"</c>. The one text is
/// what menus print and what the keyboard is compared with, so the two cannot differ.
/// </summary>
/// <param name="Modifiers">Keys held down.</param>
/// <param name="Key">Windows virtual key code.</param>
public readonly record struct Shortcut(KeyModifiers Modifiers, int Key)
{
    private static readonly Dictionary<string, int> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tab"] = 9, ["Enter"] = 13, ["Esc"] = 27, ["PageUp"] = 33, ["PageDown"] = 34, ["Delete"] = 46,
        ["←"] = 37, ["↑"] = 38, ["→"] = 39, ["↓"] = 40,
        ["="] = 187, ["+"] = 187, [","] = 188, ["-"] = 189, ["−"] = 189, ["["] = 219, ["\\"] = 220, ["]"] = 221,
        ["Num+"] = 107, ["Num-"] = 109,
    };

    /// <summary>Reads a combination. Throws <see cref="FormatException"/> for a key it does not know: shortcuts are written in code.</summary>
    public static Shortcut Parse(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        var modifiers = KeyModifiers.None;
        string rest = text;
        while (true)
        {
            if (Take("Ctrl+", KeyModifiers.Ctrl) || Take("Shift+", KeyModifiers.Shift) || Take("Alt+", KeyModifiers.Alt)) continue;
            return new(modifiers, KeyOf(rest) ?? throw new FormatException($"“{text}” is not a shortcut."));
        }

        bool Take(string prefix, KeyModifiers modifier)
        {
            if (!rest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if ((modifiers & modifier) != 0) throw new FormatException($"“{text}” names a key twice.");
            modifiers |= modifier;
            rest = rest[prefix.Length..];
            return true;
        }
    }

    private static int? KeyOf(string name)
    {
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])) return char.ToUpperInvariant(name[0]);
        if (name.Length == 4 && name.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && char.IsAsciiDigit(name[3])) return 96 + (name[3] - '0');
        if (name.Length is 2 or 3 && name[0] is 'F' or 'f' && int.TryParse(name.AsSpan(1), out int f) && f is >= 1 and <= 24) return 111 + f;
        return Names.TryGetValue(name, out int key) ? key : null;
    }
}
