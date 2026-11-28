using PKHeX.Core;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Rocknixds.Bank;

/// <summary>A save as Poketool reads it: the copy the game itself loads, and what PKHeX's checksums say about it.</summary>
internal sealed class SaveRead(SaveFile sav, byte[] original, byte[] view)
{
    public SaveFile Sav { get; } = sav;

    /// <summary>The file's bytes.</summary>
    public byte[] Original { get; } = original;

    /// <summary>What PKHeX was given: the file, with a damaged newest copy hidden so that PKHeX reads the intact one.</summary>
    public byte[] View { get; } = view;

    public List<string> Warnings { get; } = [];

    /// <summary>Why the save can't be opened (a romhack with its own Pokémon format), or null.</summary>
    public string? Unsupported { get; set; }

    /// <summary>Box slots (box, slot) that hold something PKHeX can't read: never overwritten or moved.</summary>
    public HashSet<(int Box, int Slot)> BadSlots { get; } = [];

    /// <summary>A party Pokémon PKHeX can't read: the party is left as it is.</summary>
    public bool BadParty { get; set; }

    /// <summary>The known romhack the file is named after, or null.</summary>
    public RomhackInfo? Hack { get; set; }

    /// <summary>Treated as a romhack: the player's choice, or a known hack's name.</summary>
    public bool Romhack { get; set; }
}

/// <summary>
/// Reads saves so that the ones the games load open here too: romhacks and emulator saves whose checksums PKHeX doesn't
/// accept, and saves whose newest copy was cut off while it was written (Gen 3 and 4 keep two copies; the game then loads
/// the older one, and so does Poketool). Writing changes only what Poketool changed (<see cref="Merge"/>).
/// </summary>
internal static class SaveReader
{
    private const int G3Sector = 0x1000, G3SectorUsed = 0xF80, G3Slot = 0xE000, G3Raw = 0x20000;
    private const int G4Partition = 0x40000, G4Raw = 0x80000;

    public static SaveRead? Read(string path, BankConfig? cfg) => Read(File.ReadAllBytes(path), path, cfg);

    public static SaveRead? Read(byte[] original, string path, BankConfig? cfg)
    {
        var view = original.ToArray();
        if (!SaveUtil.TryGetSaveFile(view.ToArray(), out var sav, path) || sav is null)
            return null;
        var notes = new List<string>();
        if (!sav.Metadata.HasHeader && PreferIntactCopy(sav, view, notes))
        {
            if (!SaveUtil.TryGetSaveFile(view.ToArray(), out var intact, path) || intact is null)
                return null;
            sav = intact;
        }
        if (sav is SAV3 && cfg?.BaseGameFor(path) is { } baseGame && ReadAs(sav, baseGame) is { } other)
            sav = other;

        var read = new SaveRead(sav, original, view);
        read.Warnings.AddRange(notes);
        if (!sav.ChecksumsValid)
        {
            read.Warnings.Add(MergesWrites(sav)
                ? "Some of the save's checksums don't match (a romhack's own data, or a save cut off). The game loads it, so Poketool opens it and changes only what you change."
                : "Some of the save's checksums don't match (a romhack's own data, or a damaged save). Poketool opens it, and writing a change fixes these checksums; a backup is made first.");
        }
        read.Hack = Romhacks.Match(System.IO.Path.GetFileNameWithoutExtension(path));
        read.Romhack = cfg?.RomhackFor(path, read.Hack is { Supported: true }) ?? read.Hack is { Supported: true };
        FindUnreadable(read);
        return read;
    }

    /// <summary>The saves whose blocks carry their own checksums, so untouched blocks can be written back as they were.
    /// Gen 5's blocks have a table of every block's checksum, so a write there sets all of them, as PKHeX does.</summary>
    public static bool MergesWrites(SaveFile sav) => sav is SAV3 or SAV4;

    /// <summary>
    /// The bytes to write: the file as it was, with only the bytes that <paramref name="edited"/> changes compared to
    /// <paramref name="noop"/> (PKHeX's writing of the unchanged save). PKHeX's own fixes to blocks that weren't changed
    /// (a romhack's data in a sector PKHeX thinks holds a checksum, a damaged copy the game doesn't load) are left out.
    /// </summary>
    public static byte[] Merge(byte[] original, byte[] noop, byte[] edited)
    {
        if (original.Length != edited.Length || noop.Length != edited.Length)
            return edited;
        var final = original.ToArray();
        for (int i = 0; i < final.Length; i++)
        {
            if (edited[i] != noop[i])
                final[i] = edited[i];
        }
        return final;
    }

    private static SaveFile? ReadAs(SaveFile sav, string baseGame)
    {
        var raw = sav.Data.ToArray();
        SaveFile? other = baseGame switch
        {
            "RS" when sav is not SAV3RS => new SAV3RS(raw),
            "E" when sav is not SAV3E => new SAV3E(raw),
            "FRLG" when sav is not SAV3FRLG => new SAV3FRLG(raw),
            _ => null,
        };
        if (other is not null)
            sav.Metadata.ShareExtraInfo(other.Metadata); // a header or footer the file had stays
        return other;
    }

    // ---- the copy the game loads ----

    /// <summary>
    /// Gen 3 and 4 write every save to the older of two copies, so a cut-off write leaves the newer copy damaged. The games
    /// then load the other copy; PKHeX picks the newer by its counter alone. Hides the damaged copy in <paramref name="view"/>
    /// when the other one is intact. True when it did.
    /// </summary>
    private static bool PreferIntactCopy(SaveFile sav, byte[] view, List<string> notes)
    {
        bool changed = false;
        switch (sav)
        {
            case SAV3 when view.Length >= G3Raw:
            {
                int pick = Gen3Pick(view);
                int other = 1 - pick;
                if (!Gen3SlotValid(view, pick) && SAV3.IsAllMainSectorsPresent(view, other, out _) && Gen3SlotValid(view, other))
                {
                    for (int i = 0; i < 14; i++)
                        WriteUInt16LittleEndian(view.AsSpan(pick * G3Slot + i * G3Sector + 0xFF4), 0xFFFF); // no sector ids: not a save copy
                    changed = true;
                }
                break;
            }
            case SAV4 when view.Length >= G4Raw:
            {
                foreach (var (start, len, footer) in Gen4Blocks(sav))
                {
                    int counters = start + len - 0x14; // where PKHeX reads the save counters
                    int pick = SAV4BlockDetection.CompareFooters(view, counters, counters + G4Partition);
                    int other = 1 - pick;
                    if (!Gen4BlockValid(view, pick * G4Partition + start, len, footer) && Gen4BlockValid(view, other * G4Partition + start, len, footer))
                    {
                        view.AsSpan(pick * G4Partition + counters, 8).Fill(0xFF); // "never written": PKHeX takes the other
                        changed = true;
                    }
                }
                break;
            }
        }
        if (changed)
            notes.Add("The newest copy of this save is damaged (a save cut off?). Poketool opened the older, intact copy: the one the game loads.");
        return changed;
    }

    private static int Gen3Pick(byte[] data)
    {
        bool v0 = SAV3.IsAllMainSectorsPresent(data, 0, out var s0);
        bool v1 = SAV3.IsAllMainSectorsPresent(data, 1, out var s1);
        if (!v0)
            return v1 ? 1 : 0;
        if (!v1)
            return 0;
        return SAV3BlockDetection.CompareFooters(data, s0, s1);
    }

    private static bool Gen3SlotValid(byte[] data, int slot)
    {
        if (!SAV3.IsAllMainSectorsPresent(data, slot, out _))
            return false;
        for (int i = 0; i < 14; i++)
        {
            var sector = data.AsSpan(slot * G3Slot + i * G3Sector, G3Sector);
            if (Checksums.CheckSum32(sector[..G3SectorUsed], 0) != ReadUInt16LittleEndian(sector[0xFF6..]))
                return false;
        }
        return true;
    }

    /// <summary>(start, length, footer size) of the general and the storage block, as PKHeX's SAV4 lays them out.</summary>
    private static (int Start, int Length, int Footer)[] Gen4Blocks(SaveFile sav) => sav switch
    {
        SAV4HGSS => [(0, SAV4HGSS.GeneralSize, 0x10), (SAV4HGSS.GeneralSize + 0xD8, 0x12310, 0x10)],
        SAV4Pt => [(0, SAV4Pt.GeneralSize, 0x14), (SAV4Pt.GeneralSize, 0x121E4, 0x14)],
        SAV4DP => [(0, SAV4DP.GeneralSize, 0x14), (SAV4DP.GeneralSize, 0x121E0, 0x14)],
        _ => [],
    };

    private static bool Gen4BlockValid(byte[] data, int offset, int len, int footer)
    {
        var block = data.AsSpan(offset, len);
        return Checksums.CRC16_CCITT(block[..^footer]) == ReadUInt16LittleEndian(block[^2..]);
    }

    // ---- slots PKHeX can't read ----

    /// <summary>The internal species numbers of Gen 3: 1-251, the unused 252-276, 277-411 for Hoenn, 412 for an egg.</summary>
    private const int Gen3LastInternal = 412;

    /// <summary>
    /// Marks slots holding data that isn't a Pokémon PKHeX can read (a romhack's expanded species list, a damaged slot),
    /// so they are never overwritten. A save full of them is a romhack with its own Pokémon format: not opened at all.
    /// </summary>
    private static void FindUnreadable(SaveRead read)
    {
        var sav = read.Sav;
        if (read.Hack is { Supported: false } known)
            read.Unsupported = known.Why;
        if (sav.Generation is < 3 or > 5)
            return;
        bool expanded = false;
        for (int b = 0; b < sav.BoxCount; b++)
        {
            for (int s = 0; s < sav.BoxSlotCount; s++)
            {
                if (Check(() => sav.GetBoxSlotAtIndex(b, s)))
                    read.BadSlots.Add((b, s));
            }
        }
        if (sav.HasParty)
        {
            for (int i = 0; i < Math.Min(sav.PartyCount, 6); i++)
            {
                if (Check(() => sav.GetPartySlotAtIndex(i)))
                    read.BadParty = true;
            }
        }
        int bad = read.BadSlots.Count + (read.BadParty ? 1 : 0);
        if (read.Unsupported is null && (expanded || bad >= 3))
        {
            read.Unsupported = expanded
                ? "This save is from a romhack with more Pokémon than the original game (Radical Red, Unbound and other CFRU or Pokémon-expansion hacks). PKHeX can't read those, so Poketool leaves it alone."
                : $"{bad} of this save's Pokémon slots can't be read: a romhack with its own Pokémon format, or a badly damaged save. Poketool leaves it alone.";
        }
        else if (bad > 0)
        {
            read.Warnings.Add(bad == 1
                ? "One slot holds a Pokémon Poketool can't read (a damaged one, or a romhack's own). It is locked, so nothing overwrites it."
                : $"{bad} slots hold Pokémon Poketool can't read (damaged ones, or a romhack's own). They are locked, so nothing overwrites them.");
        }

        bool Check(Func<PKM> get)
        {
            PKM pk;
            try
            {
                pk = get();
            }
            catch (Exception)
            {
                return true;
            }
            if (pk.Species == 0)
            {
                // empty, as the game sees it too, except in Gen 3: a species number past the game's list (which PKHeX
                // reads as none), or a bad egg (data that doesn't match its checksum)
                if (pk is not PK3 p3 || p3.PID == 0)
                    return false;
                if (p3.ChecksumValid && p3.SpeciesInternal > Gen3LastInternal)
                    expanded = true;
                return !p3.ChecksumValid || p3.SpeciesInternal > Gen3LastInternal;
            }
            if (!pk.ChecksumValid)
                return true;
            if (pk is PK3 { SpeciesInternal: > Gen3LastInternal })
            {
                expanded = true;
                return true;
            }
            return pk.Species > sav.MaxSpeciesID;
        }
    }
}
