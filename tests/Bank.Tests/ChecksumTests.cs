using PKHeX.Core;
using Xunit;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Rocknixds.Bank.Tests;

/// <summary>
/// Saves whose checksums PKHeX doesn't accept: romhacks that keep their own data where the games keep none, emulator saves
/// whose newest copy was cut off, a block written by something else. The games load them; Poketool must open them too,
/// and write back only what it changed.
/// </summary>
public class ChecksumTests
{
    private const int G3Slot = 0xE000, G3Sector = 0x1000, G4Partition = 0x40000;
    private const int PtGeneral = 0xCF2C, PtStorageStart = 0xCF2C, PtStorage = 0x121E4;

    private static PKM Mon(SaveFile sav, Species s, GameVersion from) =>
        EntityConverter.ConvertToType(Fixtures.Make(s, from), sav.PKMType, out _)!;

    private static SaveFile Parse(byte[] data) => SaveUtil.GetSaveFile(data.ToArray()) ?? throw new InvalidOperationException("not a save");

    private static (BankConfig Cfg, Fixtures.TempDir Tmp, string Path) Setup(byte[] save, string name)
    {
        var tmp = new Fixtures.TempDir();
        var cfg = tmp.Config();
        return (cfg, tmp, tmp.Write("roms/" + name, save));
    }

    [Fact]
    public void Gen5SaveWithOneWrongBlockChecksumOpensAndTakesAPokemon()
    {
        var data = Fixtures.Gen5(GameVersion.B2);
        data[0x19400 + 0x10] ^= 0xFF; // a block Poketool doesn't edit, its checksum now wrong
        Assert.False(Parse(data).ChecksumsValid);
        var (cfg, tmp, path) = Setup(data, "nds/B2.sav");
        using var _ = tmp;

        var session = SaveSession.Open(cfg, path);
        Assert.Contains("checksums don't match", Assert.Single(session.Warnings));
        session.Set(0, 0, Mon(session.Sav, Species.Snivy, GameVersion.B2));
        session.Commit();

        Assert.Equal((ushort)Species.Snivy, SaveSession.Open(cfg, path).Get(0, 0)!.Species);
        var backup = Assert.Single(Directory.GetFiles(cfg.BackupFolder, "*", SearchOption.AllDirectories));
        Assert.Equal(data, File.ReadAllBytes(backup)); // the save as it was, before the first write
    }

    [Fact]
    public void Gen3HackDataInAnExtraSectorSurvivesAWrite()
    {
        var data = Fixtures.Gen3(GameVersion.FR);
        var rng = new Random(334);
        rng.NextBytes(data.AsSpan(0x1E000, G3Sector)); // a hack's own data in the e-Reader sector, no checksum of PKHeX's kind
        var hackSector = data.AsSpan(0x1E000, G3Sector).ToArray();
        Assert.Contains("e-Reader", Parse(data).ChecksumInfo);
        var (cfg, tmp, path) = Setup(data, "gba/hack.sav");
        using var _ = tmp;

        var session = SaveSession.Open(cfg, path);
        session.Set(0, 0, Mon(session.Sav, Species.Bulbasaur, GameVersion.FR));
        session.Commit();

        var written = File.ReadAllBytes(path);
        Assert.Equal(hackSector, written.AsSpan(0x1E000, G3Sector).ToArray()); // PKHeX would have put a checksum at 0xFF4
        var reread = Parse(written);
        Assert.DoesNotContain("Sector", reread.ChecksumInfo); // the main sectors it wrote are valid
        Assert.Equal((ushort)Species.Bulbasaur, SaveSession.Open(cfg, path).Get(0, 0)!.Species);
    }

    /// <summary>A FireRed save written twice: the older copy in slot 1 is intact, the newer in slot 0 holds a Pokémon but
    /// was cut off while it was written (one PC sector's data doesn't match its checksum).</summary>
    private static (byte[] Data, byte[] NewerSlot) Gen3WithDamagedNewestSlot()
    {
        var older = Fixtures.Gen3(GameVersion.FR);
        var data = older.ToArray();
        older.AsSpan(0, G3Slot).CopyTo(data.AsSpan(G3Slot)); // slot 1 = the save as it was
        for (int i = 0; i < 14; i++)
            WriteUInt32LittleEndian(data.AsSpan(G3Slot + i * G3Sector + 0xFFC), 1); // older counter
        var sav = Parse(data);
        sav.SetBoxSlotAtIndex(Mon(sav, Species.Charmander, GameVersion.FR), 0, 0);
        var newer = sav.Write().ToArray(); // into slot 0, counter 2
        newer[5 * G3Sector + 0x100] ^= 0x5A; // the cut-off write
        return (newer, newer.AsSpan(0, G3Slot).ToArray());
    }

    [Fact]
    public void Gen3DamagedNewestSlotOpensTheIntactCopyTheGameLoads()
    {
        var (data, damagedSlot) = Gen3WithDamagedNewestSlot();
        Assert.Equal((ushort)Species.Charmander, Parse(data).GetBoxSlotAtIndex(0, 0).Species); // PKHeX picks the damaged one
        var (cfg, tmp, path) = Setup(data, "gba/FR.sav");
        using var _ = tmp;

        var session = SaveSession.Open(cfg, path);
        Assert.Null(session.Get(0, 0)); // the intact older copy: no Charmander yet
        Assert.Contains("older, intact copy", Assert.Single(session.Warnings));
        Assert.Equal("TESTER", session.Sav.OT);
        Assert.IsType<SAV3FRLG>(session.Sav);
        Assert.Equal(0, SaveScanner.TryRead(path)!.Pokemon); // the list shows the copy the game loads, too

        session.Set(0, 1, Mon(session.Sav, Species.Squirtle, GameVersion.FR));
        session.Commit();

        var written = File.ReadAllBytes(path);
        Assert.Equal(damagedSlot, written.AsSpan(0, G3Slot).ToArray()); // left exactly as it was
        var again = SaveSession.Open(cfg, path);
        Assert.Null(again.Get(0, 0));
        Assert.Equal((ushort)Species.Squirtle, again.Get(0, 1)!.Species);
    }

    /// <summary>Platinum written twice: partition 1 holds the older intact save, partition 0 the newer one with a Pokémon in
    /// box 1, and its storage block damaged.</summary>
    private static byte[] PtWithDamagedNewestStorage()
    {
        var older = Fixtures.Gen4(GameVersion.Pt);
        var data = older.ToArray();
        foreach (var (start, len) in new[] { (0, PtGeneral), (PtStorageStart, PtStorage) })
        {
            older.AsSpan(start, len).CopyTo(data.AsSpan(G4Partition + start));
            WriteUInt32LittleEndian(data.AsSpan(G4Partition + start + len - 0x14), 1); // older save count
        }
        var sav = Parse(data);
        sav.SetBoxSlotAtIndex(Mon(sav, Species.Turtwig, GameVersion.Pt), 0, 0);
        var newer = sav.Write().ToArray(); // into partition 0 (save count 2)
        newer[PtStorageStart + 0x200] ^= 0x5A;
        return newer;
    }

    [Fact]
    public void Gen4DamagedNewestBlockOpensTheIntactBackup()
    {
        var data = PtWithDamagedNewestStorage();
        Assert.Equal((ushort)Species.Turtwig, Parse(data).GetBoxSlotAtIndex(0, 0).Species); // PKHeX picks the damaged one
        var damaged = data.AsSpan(PtStorageStart, PtStorage).ToArray();
        var (cfg, tmp, path) = Setup(Fixtures.WithDeSmuMEFooter(data), "nds/Pt.dsv");
        using var _ = tmp;

        var session = SaveSession.Open(cfg, path);
        Assert.Null(session.Get(0, 0)); // the backup the game loads
        Assert.Contains("older, intact copy", Assert.Single(session.Warnings));
        session.Set(0, 1, Mon(session.Sav, Species.Chimchar, GameVersion.Pt));
        session.Commit();

        var written = File.ReadAllBytes(path);
        Assert.Equal(damaged, written.AsSpan(PtStorageStart, PtStorage).ToArray());
        Assert.EndsWith(Fixtures.DeSmuMEFooterTail, System.Text.Encoding.ASCII.GetString(written[^16..]));
        var again = SaveSession.Open(cfg, path);
        Assert.Null(again.Get(0, 0));
        Assert.Equal((ushort)Species.Chimchar, again.Get(0, 1)!.Species);
    }

    [Fact]
    public void Gen4BlockWithAWrongChecksumThatIsNotEditedIsLeftAsItWas()
    {
        var start = Parse(Fixtures.Gen4(GameVersion.Pt));
        start.SetBoxSlotAtIndex(Mon(start, Species.Piplup, GameVersion.Pt), 0, 5); // in the Pokédex already: a new one changes only its box
        var data = start.Write().ToArray();
        data[0x100] ^= 0xFF; // the general block of both copies: no intact copy to fall back on
        data[G4Partition + 0x100] ^= 0xFF;
        Assert.Contains("Small block", Parse(data).ChecksumInfo);
        var general = data.AsSpan(0, PtGeneral).ToArray();
        var (cfg, tmp, path) = Setup(data, "nds/Pt.sav");
        using var _ = tmp;

        var session = SaveSession.Open(cfg, path);
        session.Set(0, 0, Mon(session.Sav, Species.Piplup, GameVersion.Pt)); // a box: the storage block
        session.Commit();

        var written = File.ReadAllBytes(path);
        Assert.Equal(general, written.AsSpan(0, PtGeneral).ToArray()); // checksum and all, as the game had it
        Assert.DoesNotContain("Large block", Parse(written).ChecksumInfo); // the block it changed is valid
        Assert.Equal((ushort)Species.Piplup, SaveSession.Open(cfg, path).Get(0, 0)!.Species);
    }

    [Theory]
    [InlineData(GameVersion.FR)]
    [InlineData(GameVersion.Pt)]
    [InlineData(GameVersion.B2)]
    public void ASaveInGoodOrderHasNoWarningsAndStaysValid(GameVersion v)
    {
        var data = v switch { GameVersion.FR => Fixtures.Gen3(v), GameVersion.Pt => Fixtures.Gen4(v), _ => Fixtures.Gen5(v) };
        var (cfg, tmp, path) = Setup(data, "roms/game.sav");
        using var _ = tmp;
        var session = SaveSession.Open(cfg, path);
        Assert.Empty(session.Warnings);
        session.Set(0, 0, Mon(session.Sav, Species.Pikachu, GameVersion.FR));
        session.Commit();
        Assert.True(Parse(File.ReadAllBytes(path)).ChecksumsValid);
        Assert.Empty(SaveSession.Open(cfg, path).Warnings);
    }

    [Fact]
    public void DataThatIsNoSaveIsStillRefused()
    {
        var junk = new byte[0x80000];
        new Random(7).NextBytes(junk);
        var (cfg, tmp, path) = Setup(junk, "nds/junk.sav");
        using var _ = tmp;
        Assert.Throws<BankException>(() => SaveSession.Open(cfg, path));
        Assert.Null(SaveScanner.TryRead(path));
        Assert.Equal(junk, File.ReadAllBytes(path));
    }
}
