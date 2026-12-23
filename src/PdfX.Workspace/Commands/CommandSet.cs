namespace PdfX.Workspace.Commands;

/// <summary>
/// Something the reader can do, described once: the palette, the menus, the keyboard, tooltips and the list of
/// shortcuts all come from here.
/// </summary>
/// <param name="Id">Stable name, e.g. <c>"zoom.width"</c>.</param>
/// <param name="Title">What it is called in the interface.</param>
/// <param name="Glyph">Icon (Segoe Fluent Icons).</param>
/// <param name="Run">Does it.</param>
public sealed record Command(string Id, string Title, string Glyph, Action Run)
{
    /// <summary>Key combinations, the first of which is the one shown.</summary>
    public string[] Keys { get; init; } = [];
    /// <summary>Other words it is found by, in every interface language.</summary>
    public string[] Keywords { get; init; } = [];
    /// <summary>Whether it can be done now; always when null.</summary>
    public Func<bool>? When { get; init; }
    /// <summary>What it is one of several of, e.g. "Paper": named with it where it stands alone.</summary>
    public string Group { get; init; } = "";
    /// <summary>Whether it is what is in effect now, for the ones that are a choice or a switch.</summary>
    public Func<bool>? Checked { get; init; }
    /// <summary>Takes the place of whatever else was chosen in its <see cref="Group"/>. Otherwise one with a <see cref="Checked"/> is a switch.</summary>
    public bool IsChoice { get; init; }
    /// <summary>Its keys mean something in a text field as well, which then keeps them.</summary>
    public bool YieldsToText { get; init; }
    /// <summary>Has another way in, such as a field of its own, and would only be in the way in the palette.</summary>
    public bool Unlisted { get; init; }

    /// <summary>Whether it can be done now.</summary>
    public bool IsAvailable => When?.Invoke() ?? true;
    /// <summary>What it is called on its own, e.g. "Paper: Night".</summary>
    public string FullTitle => Group.Length > 0 ? $"{Group}: {Title}" : Title;
    /// <summary>The combination to show, or empty.</summary>
    public string Shortcut => Keys.Length > 0 ? Keys[0] : "";
}

/// <summary>All commands. Two with the same name or the same keys are a mistake, reported when the set is made.</summary>
public sealed class CommandSet
{
    private readonly Dictionary<string, Command> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<Shortcut, Command> _byKeys = [];

    /// <summary>Checks and indexes <paramref name="commands"/>.</summary>
    /// <exception cref="ArgumentException">Two commands share a name or a key combination.</exception>
    public CommandSet(IReadOnlyList<Command> commands)
    {
        All = commands;
        foreach (var command in commands)
        {
            if (!_byId.TryAdd(command.Id, command)) throw new ArgumentException($"There are two commands “{command.Id}”.");
            foreach (string keys in command.Keys)
                if (!_byKeys.TryAdd(Shortcut.Parse(keys), command))
                    throw new ArgumentException($"{keys} is taken by both “{_byKeys[Shortcut.Parse(keys)].Id}” and “{command.Id}”.");
        }
    }

    /// <summary>In the order they were given.</summary>
    public IReadOnlyList<Command> All { get; }

    /// <summary>The command with this name.</summary>
    public Command this[string id] => _byId[id];

    /// <summary>
    /// The command for a key press. With Shift held down and nothing assigned to that, the one without Shift: it takes
    /// Shift to type some keys on some keyboards, "+" for one.
    /// </summary>
    public Command? Find(Shortcut pressed) =>
        _byKeys.TryGetValue(pressed, out var command) ? command
        : pressed.Modifiers.HasFlag(KeyModifiers.Shift) && _byKeys.TryGetValue(pressed with { Modifiers = pressed.Modifiers & ~KeyModifiers.Shift }, out command) ? command
        : null;
}
