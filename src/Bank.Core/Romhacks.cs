namespace Rocknixds.Bank;

/// <summary>A romhack recognised by its file's name.</summary>
/// <param name="Name">As its makers write it.</param>
/// <param name="Supported">It keeps the original game's save format, so PKHeX reads it like that game.</param>
public sealed record RomhackInfo(string Name, string Base, bool Supported)
{
    public string Why => Supported
        ? $"{Name} keeps {Base}'s save format."
        : $"{Name} has its own Pokémon format ({Base} hacks built on CFRU or Pokémon-expansion have more species, moves and items than the original game). PKHeX can't read it, so Poketool leaves it alone.";
}

/// <summary>
/// Romhacks known by name. The ones in the original format open in romhack mode on their own (the legality check is
/// relaxed for them); the expanded ones are refused before anything reads their boxes wrong. Any other hack is read by
/// its contents like any save; romhack mode can be turned on for it in the game's menu.
/// </summary>
public static class Romhacks
{
    // matched against the file name with everything but letters and digits removed, lower case; longer names first
    private static readonly (string Key, RomhackInfo Hack)[] Known =
    [
        // the original save format: PKHeX reads them as the game they are made from
        ("renegadeplatinum", new("Renegade Platinum", "Platinum", true)),
        ("sacredgold", new("Sacred Gold", "HeartGold", true)),
        ("stormsilver", new("Storm Silver", "SoulSilver", true)),
        ("blazeblack2", new("Blaze Black 2", "Black 2", true)),
        ("voltwhite2", new("Volt White 2", "White 2", true)),
        ("blazeblack", new("Blaze Black", "Black", true)),
        ("voltwhite", new("Volt White", "White", true)),
        // their own Pokémon format (more species than the game has): unreadable for PKHeX
        ("radicalred", new("Radical Red", "FireRed", false)),
        ("unbound", new("Pokémon Unbound", "FireRed", false)),
        ("inclementemerald", new("Inclement Emerald", "Emerald", false)),
        ("eliteredux", new("Elite Redux", "Emerald", false)),
        ("emeraldimperium", new("Emerald Imperium", "Emerald", false)),
    ];

    public static IEnumerable<RomhackInfo> All => Known.Select(k => k.Hack);

    /// <summary>The known hack a save's file is named after (the ROM's name, as emulators name saves), or null.</summary>
    public static RomhackInfo? Match(string fileTitle)
    {
        var key = new string(fileTitle.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        foreach (var (k, hack) in Known)
        {
            if (key.Contains(k, StringComparison.Ordinal))
                return hack;
        }
        return null;
    }
}
