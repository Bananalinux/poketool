using PKHeX.Core;

namespace Rocknixds.Bank;

/// <summary>A game save found on the card.</summary>
public sealed record SaveEntry(
    string Path,
    GameVersion Version,
    byte Generation,
    string Trainer,
    string TrainerId,
    string PlayTime,
    int BoxCount,
    int Pokemon,
    DateTime Modified)
{
    /// <summary>The game, as its box says it ("HeartGold", "FireRed").</summary>
    public string GameName => Names.Game(Version);

    /// <summary>The file's name without its extension: usually the ROM's ("Pokemon - HeartGold Version (USA)").</summary>
    public string FileTitle => System.IO.Path.GetFileNameWithoutExtension(Path);

    public string Folder => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path) ?? "") ?? "";

    /// <summary>Treated as a romhack: the legality check is relaxed for Pokémon going into it.</summary>
    public bool Romhack { get; init; }

    /// <summary>The known hack the file is named after ("Renegade Platinum"), or null.</summary>
    public string? HackName { get; init; }

    /// <summary>Why this save can't be opened (a romhack with its own Pokémon format), or null.</summary>
    public string? Unsupported { get; init; }
}

/// <summary>Finds game saves under the configured folders.</summary>
public static class SaveScanner
{
    // what emulators on ROCKNIX write: DraStic .dsv (next to the ROM), melonDS/mGBA/gpSP .sav, RetroArch .srm,
    // VBA .sa1/.sa2, and .fla/.dat from a few GBA cores. PKHeX recognises the game from the contents, not the name.
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".dsv", ".sav", ".srm", ".sa1", ".sa2", ".fla", ".dat", ".sav1" };

    public static List<SaveEntry> Scan(BankConfig cfg, Action<string>? log = null)
    {
        var found = new List<SaveEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var skip = new HashSet<string>(cfg.SkipFolders, StringComparer.OrdinalIgnoreCase);
        var dataFolder = Path.GetFullPath(cfg.DataFolder).TrimEnd('/');
        foreach (var root in cfg.SaveFolders)
        {
            if (Directory.Exists(root))
                Walk(root, 0);
        }
        found.Sort((a, b) => b.Modified.CompareTo(a.Modified));
        return found;

        void Walk(string dir, int depth)
        {
            IEnumerable<string> files, dirs;
            try
            {
                files = Directory.EnumerateFiles(dir);
                dirs = Directory.EnumerateDirectories(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (var f in files)
            {
                if (!Extensions.Contains(Path.GetExtension(f)))
                    continue;
                var full = Path.GetFullPath(f);
                if (!seen.Add(full))
                    continue;
                var entry = TryRead(full, log, cfg);
                if (entry is not null)
                    found.Add(entry);
            }

            if (depth >= 4)
                return;
            foreach (var d in dirs)
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith('.') || skip.Contains(name))
                    continue;
                if (Path.GetFullPath(d).TrimEnd('/') == dataFolder)
                    continue; // our own backups are saves too
                Walk(d, depth + 1);
            }
        }
    }

    public static SaveEntry? TryRead(string path, Action<string>? log = null, BankConfig? cfg = null)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || !SaveUtil.IsSizeValid(info.Length))
                return null;
            var read = SaveReader.Read(path, cfg);
            if (read is null || !read.Sav.HasBox)
                return null;
            return Describe(path, read, info.LastWriteTimeUtc);
        }
        catch (Exception ex)
        {
            log?.Invoke($"skipped {path}: {ex.Message}");
            return null;
        }
    }

    internal static SaveEntry Describe(string path, SaveRead read, DateTime modified) => Describe(path, read.Sav, modified) with
    {
        Romhack = read.Romhack,
        HackName = read.Hack?.Name,
        Unsupported = read.Unsupported,
    };

    internal static SaveEntry Describe(string path, SaveFile sav, DateTime modified)
    {
        int count = 0;
        for (int b = 0; b < sav.BoxCount; b++)
        {
            for (int s = 0; s < sav.BoxSlotCount; s++)
            {
                try
                {
                    if (sav.GetBoxSlotAtIndex(b, s).Species != 0)
                        count++;
                }
                catch (Exception)
                {
                    // a corrupt slot doesn't make the save unusable
                }
            }
        }
        return new SaveEntry(path, sav.Version, sav.Generation, sav.OT, Names.TrainerId(sav), sav.PlayTimeString.Replace('ː', ':'),
            sav.BoxCount, count, modified);
    }
}

/// <summary>
/// One game save, opened for moving Pokémon in and out of its boxes. Every change is written to the card straight away
/// (<see cref="Commit"/>), after one backup of the file as it was before this session touched it.
/// </summary>
public sealed class SaveSession
{
    private readonly BankConfig _cfg;
    private DateTime _mtime;
    private long _size;
    private bool _backedUp;

    public SaveFile Sav { get; private set; }
    public string Path { get; }
    public SaveEntry Entry { get; private set; }

    /// <summary>The file as this session last read or wrote it, and PKHeX's writing of it unchanged: a write keeps every
    /// byte that the session's changes don't change (<see cref="SaveReader.Merge"/>).</summary>
    private byte[] _original, _noop;

    /// <summary>What the player should know about this save before changing it (checksums that don't match, a damaged
    /// newest copy). Empty for a save in good order.</summary>
    public IReadOnlyList<string> Warnings { get; private set; } = [];

    private SaveRead _read;

    private SaveSession(BankConfig cfg, string path, SaveRead read)
    {
        _cfg = cfg;
        Path = path;
        Sav = read.Sav;
        _read = read;
        (_original, _noop) = (read.Original, Noop(read));
        Warnings = read.Warnings;
        var info = new FileInfo(path);
        _mtime = info.LastWriteTimeUtc;
        _size = info.Length;
        Entry = Describe();
    }

    /// <summary>Opens a save. Checksums that don't match are no reason to refuse it: romhacks keep their own data where
    /// PKHeX expects a checksum, and the games load such saves. Only a file PKHeX can't read at all is refused.</summary>
    public static SaveSession Open(BankConfig cfg, string path)
    {
        var read = SaveReader.Read(path, cfg)
            ?? throw new BankException($"{System.IO.Path.GetFileName(path)} isn't a save PKHeX can read.");
        if (!read.Sav.HasBox)
            throw new BankException($"{Names.Game(read.Sav.Version)} saves have no PC boxes.");
        if (read.Unsupported is { } why)
            throw new BankException(why);
        return new SaveSession(cfg, path, read);
    }

    /// <summary>PKHeX's writing of the save as it was read (from a fresh read, so the session's own copy stays untouched).</summary>
    private byte[] Noop(SaveRead read)
    {
        var again = SaveReader.Read(read.Original, Path, _cfg) ?? throw new BankException($"{System.IO.Path.GetFileName(Path)} can't be read again.");
        return again.Sav.Write().ToArray();
    }

    /// <summary>Treated as a romhack (<see cref="BankConfig.RomhackSaves"/>): Pokémon going into it aren't held to the
    /// original game's legality check.</summary>
    public bool Romhack
    {
        get => _read.Romhack;
        set
        {
            _read.Romhack = value;
            _cfg.SetRomhack(Path, value);
            Entry = Entry with { Romhack = value };
        }
    }

    /// <summary>The known romhack the file is named after, or null.</summary>
    public RomhackInfo? Hack => _read.Hack;

    private SaveEntry Describe() => SaveScanner.Describe(Path, Sav, _mtime) with
    {
        Romhack = _read.Romhack,
        HackName = _read.Hack?.Name,
    };

    /// <summary>The slot holds data PKHeX can't read as a Pokémon (a damaged one, a romhack's own): left alone.</summary>
    public bool IsUnreadable(int box, int slot) => _read.BadSlots.Contains((box, slot));

    /// <summary>A party Pokémon can't be read, so the party (written whole) can't be changed.</summary>
    public bool HasUnreadableParty => _read.BadParty;

    public int BoxCount => Sav.BoxCount;
    public int SlotsPerBox => Sav.BoxSlotCount;

    public string BoxName(int box)
    {
        try
        {
            if (Sav is IBoxDetailNameRead n)
            {
                var name = n.GetBoxName(box).Trim();
                // an unwritten name block reads as question marks or control characters
                if (name.Length > 0 && name.Any(char.IsLetterOrDigit) && !name.Any(char.IsControl))
                    return name;
            }
        }
        catch (Exception)
        {
            // unnamed
        }
        return $"Box {box + 1}";
    }

    public PKM? Get(int box, int slot)
    {
        var pk = Sav.GetBoxSlotAtIndex(box, slot);
        return pk.Species == 0 ? null : pk;
    }

    /// <summary>The slot can't be changed: the game's battle box, a team in use and the like.</summary>
    public bool IsLocked(int box, int slot) => Sav.IsBoxSlotLocked(box, slot) || Sav.IsBoxSlotOverwriteProtected(box, slot) || IsUnreadable(box, slot);

    public const int PartySize = 6;

    public bool HasParty => Sav.HasParty;

    /// <summary>The Pokémon in the party; the game keeps them in its first slots, with no gaps.</summary>
    public int PartyCount => Sav.HasParty ? Math.Clamp(Sav.PartyCount, 0, PartySize) : 0;

    public PKM? GetParty(int index)
    {
        if ((uint)index >= PartyCount)
            return null;
        var pk = Sav.GetPartySlotAtIndex(index);
        return pk.Species == 0 ? null : pk;
    }

    /// <summary>
    /// Writes the whole party (already in this game's format), first slot first, and empties the slots after it: the
    /// party count the game reads is the list's length. Pokémon from a box get the stats a party Pokémon carries.
    /// </summary>
    internal void SetParty(IReadOnlyList<PKM> party)
    {
        if (party.Count is 0 or > PartySize)
            throw new InvalidOperationException($"a party of {party.Count}");
        var list = new List<PKM>(party.Count);
        foreach (var pk in party)
        {
            if (pk.GetType() != Sav.PKMType)
                throw new InvalidOperationException($"{pk.GetType().Name} into a {Sav.PKMType.Name} save");
            var copy = pk.Clone();
            if (copy.Stat_HPMax == 0 || copy.Stat_Level != copy.CurrentLevel)
                copy.ResetPartyStats(); // fresh from a box (or edited): stats for its level, full HP
            list.Add(copy);
        }
        Sav.PartyData = list;
    }

    public IReadOnlyList<PKM> Party
    {
        get
        {
            var list = new List<PKM>();
            if (!Sav.HasParty)
                return list;
            for (int i = 0; i < Sav.PartyCount; i++)
            {
                var pk = Sav.GetPartySlotAtIndex(i);
                if (pk.Species != 0)
                    list.Add(pk);
            }
            return list;
        }
    }

    /// <summary>Puts <paramref name="pk"/> (already in this game's format) in a slot, as if it had been traded in.</summary>
    internal void Set(int box, int slot, PKM pk)
    {
        if (pk.GetType() != Sav.PKMType)
            throw new InvalidOperationException($"{pk.GetType().Name} into a {Sav.PKMType.Name} save");
        Sav.SetBoxSlotAtIndex(pk, box, slot);
    }

    internal void Clear(int box, int slot) => Sav.SetBoxSlotAtIndex(Sav.BlankPKM, box, slot, EntityImportSettings.None);

    /// <summary>True when something else (the game) wrote the file since it was opened.</summary>
    public bool ChangedOnDisk
    {
        get
        {
            var info = new FileInfo(Path);
            return !info.Exists || info.LastWriteTimeUtc != _mtime || info.Length != _size;
        }
    }

    /// <summary>Writes the save to the card: footer and all (DraStic's .dsv footer stays), checksums fixed.</summary>
    public void Commit()
    {
        if (ChangedOnDisk)
            throw new BankException($"{System.IO.Path.GetFileName(Path)} changed on the card since it was opened. Open it again.");
        if (!_backedUp)
        {
            Backup();
            _backedUp = true;
        }
        var edited = Sav.Write().ToArray();
        var data = SaveReader.MergesWrites(Sav) ? SaveReader.Merge(_original, _noop, edited) : edited;
        var check = Verify(data, edited);
        FileUtil.WriteAtomic(Path, data);
        (_original, _noop) = (data, check.Sav.Write().ToArray());
        var info = new FileInfo(Path);
        _mtime = info.LastWriteTimeUtc;
        _size = info.Length;
        Entry = Describe();
    }

    /// <summary>Reads <paramref name="data"/> the way the next open will, and refuses to write it unless every box slot and
    /// the party read back as in PKHeX's own writing of the save (<paramref name="edited"/>).</summary>
    private SaveRead Verify(byte[] data, byte[] edited)
    {
        var name = System.IO.Path.GetFileName(Path);
        var back = SaveReader.Read(data, Path, _cfg);
        var want = ReferenceEquals(data, edited) ? back : SaveReader.Read(edited, Path, _cfg);
        bool same = back is not null && want is not null && back.Sav.GetType() == want.Sav.GetType() && back.Sav.PartyCount == want.Sav.PartyCount;
        for (int b = 0; same && b < want!.Sav.BoxCount; b++)
        {
            for (int s = 0; same && s < want.Sav.BoxSlotCount; s++)
                same = back!.Sav.GetBoxSlotAtIndex(b, s).Data.SequenceEqual(want.Sav.GetBoxSlotAtIndex(b, s).Data);
        }
        for (int i = 0; same && want!.Sav.HasParty && i < want.Sav.PartyCount; i++)
            same = back!.Sav.GetPartySlotAtIndex(i).Data.SequenceEqual(want.Sav.GetPartySlotAtIndex(i).Data);
        if (!same)
            throw new BankException($"{name} couldn't be written so that it reads back the same. Nothing on the card was changed.");
        return back!;
    }

    /// <summary>Throws away changes that weren't written: reads the file again.</summary>
    public void Reload()
    {
        var read = SaveReader.Read(Path, _cfg) ?? throw new BankException($"{System.IO.Path.GetFileName(Path)} can't be read any more.");
        Sav = read.Sav;
        _read = read;
        (_original, _noop) = (read.Original, Noop(read));
        Warnings = read.Warnings;
        var info = new FileInfo(Path);
        _mtime = info.LastWriteTimeUtc;
        _size = info.Length;
        Entry = Describe();
    }

    private void Backup()
    {
        var dir = System.IO.Path.Combine(_cfg.BackupFolder, FileUtil.Sanitize(System.IO.Path.GetFileName(Path)));
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var dest = System.IO.Path.Combine(dir, stamp + System.IO.Path.GetExtension(Path));
        for (int i = 2; File.Exists(dest); i++)
            dest = System.IO.Path.Combine(dir, $"{stamp}-{i}{System.IO.Path.GetExtension(Path)}");
        File.Copy(Path, dest);
        var old = new DirectoryInfo(dir).GetFiles().OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(_cfg.BackupsPerSave);
        foreach (var f in old)
        {
            try { f.Delete(); } catch (IOException) { /* next time */ }
        }
    }
}

public sealed class BankException(string message) : Exception(message);
