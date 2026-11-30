namespace PdfX.Workspace.Vim;

/// <summary>Non-character keys understood by <see cref="VimKeyMachine"/>.</summary>
public enum VimNamedKey
{
    /// <summary>The key is a character (<see cref="VimKey.Char"/>).</summary>
    None,
    /// <summary>Esc.</summary>
    Escape,
    /// <summary>Enter.</summary>
    Enter,
    /// <summary>Backspace.</summary>
    Backspace,
    /// <summary>Tab (treated like Ctrl+I).</summary>
    Tab,
    /// <summary>Left arrow (only Alt+Left is mapped).</summary>
    Left,
    /// <summary>Right arrow (only Alt+Right is mapped).</summary>
    Right,
}

/// <summary>Modifier flags.</summary>
[Flags]
public enum VimModifiers
{
    /// <summary>No modifier.</summary>
    None = 0,
    /// <summary>Ctrl.</summary>
    Ctrl = 1,
    /// <summary>Shift (informational for characters: 'G' is already uppercase).</summary>
    Shift = 2,
    /// <summary>Alt.</summary>
    Alt = 4,
}

/// <summary>
/// A logical key press. For characters the shell passes the layout-translated character
/// (e.g. 'G' for Shift+g, '+' for Shift+=); for Ctrl combos pass the letter (case is ignored).
/// </summary>
/// <param name="Char">Character, or '\0' for a named key.</param>
/// <param name="Named">Named key, or <see cref="VimNamedKey.None"/>.</param>
/// <param name="Modifiers">Modifiers held.</param>
public readonly record struct VimKey(char Char, VimNamedKey Named = VimNamedKey.None, VimModifiers Modifiers = VimModifiers.None)
{
    /// <summary>Plain character.</summary>
    public static VimKey Of(char c) => new(c);
    /// <summary>Ctrl + letter.</summary>
    public static VimKey Ctrl(char c) => new(char.ToLowerInvariant(c), VimNamedKey.None, VimModifiers.Ctrl);
    /// <summary>Esc.</summary>
    public static VimKey Escape => new('\0', VimNamedKey.Escape);
    /// <summary>Enter.</summary>
    public static VimKey Enter => new('\0', VimNamedKey.Enter);
    /// <summary>Backspace.</summary>
    public static VimKey Backspace => new('\0', VimNamedKey.Backspace);
    /// <summary>Named key with modifiers.</summary>
    public static VimKey Key(VimNamedKey key, VimModifiers modifiers = VimModifiers.None) => new('\0', key, modifiers);

    /// <summary>Has Ctrl.</summary>
    public bool HasCtrl => (Modifiers & VimModifiers.Ctrl) != 0;
    /// <summary>Has Alt.</summary>
    public bool HasAlt => (Modifiers & VimModifiers.Alt) != 0;
}
