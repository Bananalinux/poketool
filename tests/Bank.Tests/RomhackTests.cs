using PKHeX.Core;
using Xunit;

namespace Rocknixds.Bank.Tests;

/// <summary>
/// Romhacks: the ones that keep the game's save format open like the game they're made from, with the legality check
/// relaxed for that save only; the ones with their own Pokémon format (CFRU, Pokémon-expansion) are recognised and left
/// alone. The saves are made from scratch here, shaped the way such hacks write them.
/// </summary>
public class RomhackTests
{
    private static PKM Mon(SaveFile sav, Species s, GameVersion from) =>
        EntityConverter.ConvertToType(Fixtures.Make(s, from), sav.PKMType, out _)!;

    private static SaveFile Parse(byte[] data) => SaveUtil.GetSaveFile(data.ToArray()) ?? throw new InvalidOperationException("not a save");

    private static (Mover Mover, BankConfig Cfg, Fixtures.TempDir Tmp, string Path) Setup(byte[] save, string name)
    {
        var tmp = new Fixtures.TempDir();
        var cfg = tmp.Config();
        var path = tmp.Write("roms/" + name, save);
        return (new Mover(cfg, BankStore.Open(cfg), new History(cfg.HistoryPath)), cfg, tmp, path);
    }

    /// <summary>A Snivy with a move it can't learn: what a hack's changed learnsets look like to PKHeX.</summary>
    private static PKM HackedSnivy()
    {
        var pk = Fixtures.Make(Species.Snivy, GameVersion.B2);
        pk.SetMove(0, (ushort)Move.HydroPump);
        pk.RefreshChecksum();
        Assert.False(Legality.Check(pk).Valid);
        return pk;
    }

    /// <summary>A FireRed save as CFRU (Radical Red, Unbound) writes it: a species number past FireRed's list in a box.</summary>
    private static byte[] ExpandedSpeciesSave()
    {
        var sav = Parse(Fixtures.Gen3(GameVersion.FR));
        var pk = (PK3)Mon(sav, Species.Bulbasaur, GameVersion.FR);
        pk.SpeciesInternal = 900; // a Gen 4+ species in CFRU's numbering
        pk.RefreshChecksum();
        sav.SetBoxSlotAtIndex(pk, 0, 0, EntityImportSettings.None);
        sav.SetBoxSlotAtIndex(Mon(sav, Species.Pikachu, GameVersion.FR), 0, 1, EntityImportSettings.None);
        var data = sav.Write().ToArray();
        Assert.True(((PK3)Parse(data).GetBoxSlotAtIndex(0, 0)).SpeciesInternal > 412);
        return data;
    }

    /// <summary>Flips a byte in the encrypted data of the Gen 3 Pokémon with <paramref name="pid"/>, as a damaged slot
    /// has it, and gives the sector a matching checksum again (the save is fine, the Pokémon isn't).</summary>
    private static byte[] BreakInFile(byte[] data, uint pid)
    {
        var key = BitConverter.GetBytes(pid);
        int at = data.AsSpan(0, 0xE000).IndexOf(key); // the active slot (0, in these fixtures)
        Assert.True(at >= 0);
        data[at + 0x30] ^= 0xFF;
        return Parse(data).Write().ToArray(); // PKHeX copies the slot as it is, and sets the sector's checksum
    }

    [Fact]
    public void AnExpandedHackSaveIsListedButNeverOpened()
    {
        var data = ExpandedSpeciesSave();
        var (_, cfg, tmp, path) = Setup(data, "gba/My hack.sav"); // a name that says nothing
        using var _t = tmp;

        var entry = Assert.Single(SaveScanner.Scan(cfg));
        Assert.Contains("more Pokémon than the original game", entry.Unsupported);
        var ex = Assert.Throws<BankException>(() => SaveSession.Open(cfg, path));
        Assert.Contains("Radical Red", ex.Message);
        Assert.Equal(data, File.ReadAllBytes(path));
    }

    [Fact]
    public void AKnownExpandedHackIsRecognisedByItsName()
    {
        var (_, cfg, tmp, path) = Setup(Fixtures.Gen3(GameVersion.FR), "gba/Pokemon Radical Red v4.1.srm");
        using var _t = tmp;
        Assert.Contains("Radical Red", SaveScanner.TryRead(path, cfg: cfg)!.Unsupported);
        Assert.Throws<BankException>(() => SaveSession.Open(cfg, path));
    }

    [Fact]
    public void AKnownHackInTheGamesFormatOpensInRomhackMode()
    {
        var (_, cfg, tmp, path) = Setup(Fixtures.WithDeSmuMEFooter(Fixtures.Gen4(GameVersion.Pt)), "nds/Pokemon Renegade Platinum.dsv");
        using var _t = tmp;
        var entry = SaveScanner.TryRead(path, cfg: cfg)!;
        Assert.Null(entry.Unsupported);
        Assert.True(entry.Romhack);
        Assert.Equal("Renegade Platinum", entry.HackName);
        Assert.True(SaveSession.Open(cfg, path).Romhack);

        cfg.SetRomhack(path, false); // the player's choice wins
        Assert.False(SaveSession.Open(cfg, path).Romhack);
        Assert.False(SaveScanner.TryRead(path, cfg: cfg)!.Romhack);
    }

    [Fact]
    public void RomhackModeRelaxesTheCheckForThatSaveOnly()
    {
        var (mover, cfg, tmp, hackPath) = Setup(Fixtures.Gen5(GameVersion.B2), "nds/Blaze Black 2 Redux.sav");
        using var _t = tmp;
        var vanillaPath = tmp.Write("roms/nds/Black 2.sav", Fixtures.Gen5(GameVersion.B2));
        cfg.BlockIllegalIntoSaves = true;
        mover.Bank.Put(0, 0, HackedSnivy());

        mover.Save = SaveSession.Open(cfg, hackPath);
        Assert.True(mover.Save.Romhack);
        var r = mover.Move(Slot.InBank(0, 0), Slot.InSave(0, 0));
        Assert.True(r.Done, r.Message); // no question, no refusal: the hack's learnsets aren't the game's
        Assert.Empty(r.Warnings);
        r = mover.Move(Slot.InSave(0, 0), Slot.InBank(0, 0)); // out of the hack, into the bank
        Assert.True(r.Done, r.Message);

        mover.Save = SaveSession.Open(cfg, vanillaPath); // the original game still gets the check
        Assert.False(mover.Save.Romhack);
        r = mover.Move(Slot.InBank(0, 0), Slot.InSave(0, 0), confirmed: true);
        Assert.NotNull(r.Blocked);
        Assert.Null(mover.Save.Get(0, 0));
    }

    [Fact]
    public void RomhackModeIsASettingPerSave()
    {
        var (mover, cfg, tmp, path) = Setup(Fixtures.Gen5(GameVersion.B2), "nds/B2.sav");
        using var _t = tmp;
        Assert.False(SaveSession.Open(cfg, path).Romhack);
        cfg.SetRomhack(path, true);
        cfg.Save();
        var loaded = BankConfig.Load(cfg.ConfigPath);
        Assert.True(SaveSession.Open(loaded, path).Romhack);
        Assert.True(SaveScanner.TryRead(path, cfg: loaded)!.Romhack);

        mover.Save = SaveSession.Open(cfg, path);
        mover.Bank.Put(0, 0, HackedSnivy());
        cfg.BlockIllegalIntoSaves = true;
        Assert.True(mover.Move(Slot.InBank(0, 0), Slot.InSave(0, 0)).Done);
    }

    [Fact]
    public void ASlotPoketoolCantReadIsLocked()
    {
        var sav = Parse(Fixtures.Gen3(GameVersion.FR));
        var bad = Mon(sav, Species.Pikachu, GameVersion.FR);
        sav.SetBoxSlotAtIndex(bad, 0, 3, EntityImportSettings.None);
        sav.SetBoxSlotAtIndex(Mon(sav, Species.Eevee, GameVersion.FR), 0, 4, EntityImportSettings.None);
        var data = BreakInFile(sav.Write().ToArray(), bad.PID); // a bad egg
        Assert.False(Parse(data).GetBoxSlotAtIndex(0, 3).ChecksumValid);
        var (mover, cfg, tmp, path) = Setup(data, "gba/FR.sav");
        using var _t = tmp;

        mover.Save = SaveSession.Open(cfg, path);
        Assert.Contains("can't read", Assert.Single(mover.Save.Warnings));
        Assert.True(mover.Save.IsLocked(0, 3));
        Assert.False(mover.Save.IsLocked(0, 4));
        mover.Bank.Put(0, 0, Fixtures.Make(Species.Bulbasaur, GameVersion.FR));
        var r = mover.Move(Slot.InBank(0, 0), Slot.InSave(0, 3));
        Assert.NotNull(r.Blocked);
        Assert.Contains("can't read", r.Blocked);
        Assert.Equal(data, File.ReadAllBytes(path)); // nothing written
        Assert.True(mover.Move(Slot.InSave(0, 4), Slot.InBank(0, 1)).Done); // the rest works as before
    }

    [Fact]
    public void APartyWithAPokemonPoketoolCantReadIsLeftAsItIs()
    {
        var sav = Parse(Fixtures.Gen3(GameVersion.FR));
        var good = Mon(sav, Species.Pikachu, GameVersion.FR);
        good.ResetPartyStats();
        var bad = Mon(sav, Species.Eevee, GameVersion.FR);
        bad.ResetPartyStats();
        sav.PartyData = [good, bad];
        var data = BreakInFile(sav.Write().ToArray(), bad.PID);
        Assert.False(Parse(data).GetPartySlotAtIndex(1).ChecksumValid);
        var (mover, cfg, tmp, path) = Setup(data, "gba/FR.sav");
        using var _t = tmp;

        mover.Save = SaveSession.Open(cfg, path);
        mover.Bank.Put(0, 0, Fixtures.Make(Species.Bulbasaur, GameVersion.FR));
        var r = mover.Move(Slot.InBank(0, 0), Slot.InParty(2));
        Assert.NotNull(r.Blocked);
        Assert.Equal(data, File.ReadAllBytes(path));
    }

    [Fact]
    public void TheGameAGbaHackIsBasedOnCanBeChosen()
    {
        var (_, cfg, tmp, path) = Setup(Fixtures.Gen3(GameVersion.R), "gba/hack.sav");
        using var _t = tmp;
        Assert.IsType<SAV3RS>(SaveSession.Open(cfg, path).Sav); // PKHeX's guess from the data
        cfg.SetBaseGame(path, "FRLG");
        var session = SaveSession.Open(cfg, path);
        Assert.IsType<SAV3FRLG>(session.Sav);
        Assert.True(SaveScanner.TryRead(path, cfg: cfg)!.Version is GameVersion.FR or GameVersion.LG or GameVersion.FRLG);
        session.Set(0, 0, Mon(session.Sav, Species.Bulbasaur, GameVersion.FR));
        session.Commit();
        Assert.Equal((ushort)Species.Bulbasaur, SaveSession.Open(cfg, path).Get(0, 0)!.Species);
        cfg.SetBaseGame(path, null);
        Assert.IsType<SAV3RS>(SaveSession.Open(cfg, path).Sav);
    }
}
