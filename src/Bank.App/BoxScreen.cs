using PKHeX.Core;
using Rocknixds.Bank.Trade;

namespace Rocknixds.Bank.App;

/// <summary>
/// The main screen, laid out like Pokémon Bank: the open game's box on the left of the bottom screen, the bank's on
/// the right, the Pokémon under the cursor in full on the top screen. A picks a Pokémon up and puts it down (moving it,
/// converting it, checking it); touch does the same with a tap or a drag. In a trade, A offers the Pokémon instead.
/// The game's party is a page of the left side, before its first box (L, or the Party button): its six slots take and
/// give Pokémon as the boxes do. Y (or Options) has the rest: edit, duplicate, create, release, export, import.
/// </summary>
public sealed class BoxScreen(App app) : Screen(app)
{
    private sealed class Pane(Area area)
    {
        public Area Area { get; } = area;
        public int Box;
        public int BoxCount;
        public int SlotCount = 30;
        public string Name = "";
        public readonly PKM?[] Slots = new PKM?[30];
        public readonly string?[] Keys = new string?[30];
        public readonly bool[] Locked = new bool[30];
        public int Count => Slots.Count(s => s is not null);

        /// <summary>The game's party is shown instead of a box.</summary>
        public bool Party => Area == Area.Save && Box == PartyPage;
    }

    private const int PartyPage = -1;

    private const float GridY = 48, Cell = 50, PaneW = 308, PaneY = 6, PaneH = 298;
    private static readonly float[] PaneX = [6, 326];

    private readonly Pane _game = new(Area.Save);
    private readonly Pane _bank = new(Area.Bank);
    private int _pane = 1, _col, _row;
    // what A picked up; Copy: a duplicate to put down (the original stays)
    private (Slot From, PKM Pk, bool Copy)? _held;
    private bool _report;
    private int _reportScroll;
    private bool _dragging;
    private float _dragX, _dragY;
    private int _touchDownCell = -1, _touchDownPane = -1;
    private readonly List<(RectF R, Action A)> _touch = [];

    public int BankBox => _bank.Box;

    // choosing a Pokémon for something else (a lobby's listing): A picks, B cancels
    private (string Prompt, Action<Slot, PKM> Picked)? _pick;

    /// <summary>Lets the player choose a Pokémon from the boxes, then calls <paramref name="picked"/>.</summary>
    public void StartPick(string prompt, Action<Slot, PKM> picked)
    {
        _held = null;
        _report = false;
        _pick = (prompt, picked);
    }

    private Pane[] Panes => [_game, _bank];
    private Pane Cur => Panes[_pane];
    private bool Trading => App.Trade is not null;
    private TradeSession? Session => App.Trade?.Session;

    public override void Enter() => Refresh();

    public void Refresh()
    {
        Load(_bank);
        Load(_game);
        if (_held is { } h)
        {
            // what's held must still be where it was picked up (a trade or another screen may have changed that)
            var now = App.Mover.Read(h.From);
            if (now is null || PkmIO.Hash(now) != PkmIO.Hash(h.Pk))
                _held = null;
        }
    }

    private int FirstPage(Pane pane) => pane.Area == Area.Save && App.Mover.Save is { HasParty: true } ? PartyPage : 0;

    private void Load(Pane pane)
    {
        if (pane.Area == Area.Bank)
        {
            pane.BoxCount = App.Bank.BoxCount;
            pane.SlotCount = BankStore.SlotsPerBox;
        }
        else
        {
            var save = App.Mover.Save;
            pane.BoxCount = save?.BoxCount ?? 0;
            pane.SlotCount = save?.SlotsPerBox ?? 30;
        }
        pane.Box = pane.BoxCount == 0 ? 0 : Math.Clamp(pane.Box, FirstPage(pane), pane.BoxCount - 1);
        if (pane.Party)
            pane.SlotCount = SaveSession.PartySize;
        pane.Name = pane.BoxCount == 0 ? "" : pane.Party ? "队伍" : pane.Area == Area.Bank ? App.Bank.BoxName(pane.Box) : App.Mover.Save!.BoxName(pane.Box);
        for (int i = 0; i < 30; i++)
        {
            PKM? pk = null;
            bool locked = false;
            if (pane.BoxCount > 0 && i < pane.SlotCount)
            {
                try
                {
                    var slot = SlotOf(pane, i);
                    pk = App.Mover.Read(slot);
                    locked = App.Mover.IsLocked(slot);
                }
                catch (Exception ex)
                {
                    App.Log($"slot {i}: {ex.Message}");
                }
            }
            pane.Slots[i] = pk;
            pane.Keys[i] = pk is null ? null : pk.GetType().Name + PkmIO.Hash(pk);
            pane.Locked[i] = locked;
        }
    }

    private static Slot SlotOf(Pane pane, int index) => pane.Party ? Slot.InParty(index) : new(pane.Area, pane.Box, index);

    private PKM? UnderCursor => _row >= 0 ? Cur.Slots[_row * 6 + _col] : null;

    // ---- input ----

    public override void Handle(InputEvent e)
    {
        if (e.Kind is InputKind.TouchDown or InputKind.TouchMove or InputKind.TouchUp)
        {
            Touch(e);
            return;
        }
        if (e.Kind == InputKind.Quit)
        {
            App.QuitRequested = true;
            return;
        }
        if (_report)
        {
            if (e.Is(Btn.Up)) _reportScroll = Math.Max(0, _reportScroll - 1);
            else if (e.Is(Btn.Down)) _reportScroll++;
            else if (e.Pressed(Btn.B) || e.Pressed(Btn.X)) _report = false;
            return;
        }
        if (e.Is(Btn.Left)) Move(-1, 0);
        else if (e.Is(Btn.Right)) Move(1, 0);
        else if (e.Is(Btn.Up)) Move(0, -1);
        else if (e.Is(Btn.Down)) Move(0, 1);
        else if (e.Is(Btn.L)) ChangeBox(Cur, -1);
        else if (e.Is(Btn.R)) ChangeBox(Cur, 1);
        else if (e.Pressed(Btn.A)) Activate(_pane, _row < 0 ? -1 : _row * 6 + _col);
        else if (e.Pressed(Btn.B)) Back();
        else if (e.Pressed(Btn.X)) ToggleReport();
        else if (e.Pressed(Btn.Y)) Options();
        else if (e.Pressed(Btn.Select)) SelectButton();
        else if (e.Pressed(Btn.Start)) StartButton();
        else if (e.Pressed(Btn.Menu)) MainMenu.Show(App);
    }

    private void Move(int dx, int dy)
    {
        if (dx != 0)
        {
            int col = _pane * 6 + _col + dx;
            if (_row < 0)
            {
                // on a box name: left/right turn the box
                ChangeBox(Cur, dx);
                return;
            }
            col = Math.Clamp(col, 0, 11);
            _pane = col / 6;
            _col = col % 6;
        }
        if (dy != 0)
            _row = Math.Clamp(_row + dy, -1, 4);
        if (Cur.Party)
            _row = Math.Min(_row, 0); // the party is one row
        _reportScroll = 0;
    }

    private void ChangeBox(Pane pane, int d)
    {
        if (pane.BoxCount == 0)
            return;
        // the game's side turns through its party, then its boxes
        int first = FirstPage(pane), pages = pane.BoxCount - first;
        pane.Box = first + ((pane.Box - first + d) % pages + pages) % pages;
        Load(pane);
    }

    /// <summary>The game's side shows its party, or goes back to the box it showed before.</summary>
    private void ToggleParty()
    {
        if (App.Mover.Save is not { HasParty: true })
        {
            App.ShowToast(App.Mover.Save is null ? "请先打开一个游戏存档。" : "此游戏存档没有队伍。", true);
            return;
        }
        if (_game.Party)
            _game.Box = _lastGameBox;
        else
        {
            _lastGameBox = Math.Max(0, _game.Box);
            _game.Box = PartyPage;
        }
        _pane = 0;
        _row = Math.Max(0, _row);
        Load(_game);
    }

    private int _lastGameBox;

    private void Back()
    {
        if (_pick is not null)
        {
            _pick = null;
            App.ShowToast("已取消。");
        }
        else if (_held is not null)
            _held = null;
        else if (Trading && Session!.Mine is not null && Session.CanChangeOffer)
            Session.Withdraw();
    }

    private void ToggleReport()
    {
        if (Trading)
        {
            // in a trade the top screen is the two offers, and X is "Their report" whatever the cursor is on. With the
            // cursor on one of your own Pokémon it used to switch on that Pokémon's report instead, which the trade's
            // top screen never draws: nothing showed, and START and A did nothing until X or B was pressed again.
            if (App.Trade!.Session.Theirs is not null || App.Trade.ShowPartnerReport)
            {
                App.Trade.ShowPartnerReport = !App.Trade.ShowPartnerReport;
                _report = App.Trade.ShowPartnerReport;
                _reportScroll = 0;
            }
            return;
        }
        if ((_held?.Pk ?? UnderCursor) is null)
            return;
        _report = !_report;
        _reportScroll = 0;
    }

    private void SelectButton()
    {
        if (Trading)
        {
            LeaveTrade();
            return;
        }
        App.Push(new SavePickerScreen(App));
    }

    private void StartButton()
    {
        if (!Trading)
        {
            MainMenu.Show(App);
            return;
        }
        var s = Session!;
        if (s.IAccepted)
        {
            s.Unaccept();
            return;
        }
        if (s.Mine is null || s.Theirs is null)
        {
            App.ShowToast(s.Mine is null ? "请先提供宝可梦：按 A 选择。" : $"等待 {s.PartnerName} 提供宝可梦。");
            return;
        }
        if (s.AcceptWait > TimeSpan.Zero)
        {
            App.ShowToast($"{s.PartnerName} 刚刚更改了宝可梦：请确认后再同意。", true);
            return;
        }
        if (App.Trade?.JoinedLobby is { } joined && !joined.Advertises(s.Theirs.Pk))
        {
            // the host signed a listing for something else: a bait and switch, or a host that moved on; either way, say so
            App.Confirm("与大厅展示不符",
                $"{s.PartnerName} 的大厅展示的是 {joined.OfferName} Lv.{joined.Level}{(joined.Shiny ? " (异色)" : "")}，但实际提供的是 {s.Theirs.Summary.Title} Lv.{s.Theirs.Summary.Level}。仍要接受 {s.Theirs.Summary.Title} 吗？",
                "仍要接受", () => AcceptChecked(s));
            return;
        }
        AcceptChecked(s);
    }

    private void AcceptChecked(TradeSession s)
    {
        if (s.Theirs is null)
            return;
        var v = s.Theirs.Verdict;
        if (v is null)
        {
            App.ShowToast("正在检查对方的宝可梦...");
            return;
        }
        if (!v.Valid)
        {
            if (App.Cfg.BlockIllegalTrades)
            {
                App.Message("未接受", $"{s.Theirs.Summary.Title} 未通过合法性检查（{v.Headline}）。设置中已禁止交换不合法的宝可梦。");
                return;
            }
            App.Confirm("接受不合法的宝可梦？", $"{s.Theirs.Summary.Title} 未通过合法性检查：{v.Headline}", "仍要接受", () => TryAccept(s));
            return;
        }
        TryAccept(s);
    }

    private void TryAccept(TradeSession s)
    {
        if (!s.Accept())
            App.ShowToast($"未接受：{s.PartnerName} 更改了宝可梦，请确认后再次同意。", true);
    }

    private void LeaveTrade() => App.Confirm("离开交换？", $"将断开与 {Session!.PartnerName} 的连接，未完成的交换不会生效。",
        "离开", () => Session?.Leave("对方离开了交换。"));

    private void Activate(int paneIndex, int index)
    {
        _pane = paneIndex;
        var pane = Panes[paneIndex];
        if (pane.Area == Area.Save && pane.BoxCount == 0)
        {
            if (!Trading)
                App.Push(new SavePickerScreen(App));
            return;
        }
        if (index < 0)
            return;
        _row = index / 6;
        _col = index % 6;
        if (index >= pane.SlotCount)
        {
            App.ShowToast(pane.Party ? "队伍共有 6 个位置（第一行）。" : "此游戏的箱子容量较小，该位置不存在。");
            return;
        }
        var slot = SlotOf(pane, index);
        var pk = pane.Slots[index];
        if (_pick is { } pick)
        {
            if (pk is null)
                return;
            if (pane.Locked[index])
            {
                App.ShowToast("游戏已锁定该位置。", true);
                return;
            }
            _pick = null;
            pick.Picked(slot, pk);
            return;
        }
        if (Trading)
        {
            Offer(slot, pk);
            return;
        }
        if (_held is null)
        {
            if (pk is null)
                return;
            if (pane.Locked[index])
            {
                App.ShowToast("游戏已锁定该位置（对战箱或使用中的队伍）。", true);
                return;
            }
            _held = (slot, pk, false);
            return;
        }
        var from = _held.Value.From;
        if (from == slot)
        {
            _held = null;
            return;
        }
        if (pane.Locked[index])
        {
            App.ShowToast("游戏已锁定该位置。", true);
            return;
        }
        if (_held.Value.Copy)
            DoCopy(from, slot, false);
        else
            DoMove(from, slot, false);
    }

    private void DoCopy(Slot from, Slot to, bool confirmed)
    {
        App.Run("正在复制...", () => App.Mover.Copy(from, to, confirmed), r =>
        {
            if (r.Done)
            {
                _held = null;
                Refresh();
                App.ShowToast(r.Message);
            }
            else if (r.NeedsConfirm)
            {
                App.Confirm("这只宝可梦不合法", string.Join("\n", r.Warnings) + "\n\n仍要复制到存档中吗？", "仍要复制",
                    () => DoCopy(from, to, true));
            }
            else if (r.Blocked is not null)
            {
                App.ShowToast(r.Blocked, true);
            }
        }, ex =>
        {
            Refresh();
            App.Message("复制失败", ex.Message);
        });
    }

    /// <summary>A copy of the Pokémon in <paramref name="from"/> in the next free slot of the same place.</summary>
    private void Duplicate(Slot from)
    {
        var to = App.Mover.NextFree(from);
        if (to is null)
        {
            App.ShowToast(from.Area == Area.Party ? "队伍已满，请手动选择复制位置。" : "没有空位，请手动选择复制位置。", true);
            return;
        }
        DoCopy(from, to.Value, false);
    }

    private void DoMove(Slot from, Slot to, bool confirmed)
    {
        App.Run("正在移动...", () => App.Mover.Move(from, to, confirmed), r =>
        {
            if (r.Done)
            {
                _held = null;
                Refresh();
                App.ShowToast(r.Message);
            }
            else if (r.NeedsConfirm)
            {
                App.Confirm("这只宝可梦不合法", string.Join("\n", r.Warnings) + "\n\n仍要放入存档中吗？", "仍要移动",
                    () => DoMove(from, to, true));
            }
            else if (r.Blocked is not null)
            {
                App.Message("无法移动", r.Blocked);
            }
        }, ex =>
        {
            Refresh();
            App.Message("移动失败", ex.Message);
        });
    }

    private void Offer(Slot slot, PKM? pk)
    {
        var s = Session!;
        if (!s.CanChangeOffer)
            return;
        if (pk is null)
            return;
        if (App.Mover.IsLocked(slot))
        {
            App.ShowToast("游戏已锁定该位置。", true);
            return;
        }
        if (App.Mover.CantEmpty(slot) is { } why)
        {
            App.ShowToast(why, true);
            return;
        }
        s.Offer(pk, (slot, slot.InGame ? App.Mover.Save : null));
        App.ShowToast(s.Theirs is null
            ? $"已提供 {MonSummary.From(pk).Title}。等 {s.PartnerName} 提供后按 START 同意。"
            : $"已提供 {MonSummary.From(pk).Title}。按 START 同意交换。");
    }

    private void Options()
    {
        var pk = _held?.Pk ?? UnderCursor;
        var choices = new List<DialogChoice>();
        int index = _row * 6 + _col;
        bool onSlot = _row >= 0 && index < Cur.SlotCount && !(Cur.Area == Area.Save && Cur.BoxCount == 0);
        var slot = SlotOf(Cur, Math.Max(0, index));
        if (Trading && UnderCursor is { } u)
            choices.Add(new("提供这只宝可梦", () => Offer(slot, u), Session!.CanChangeOffer));
        if (Trading)
        {
            if (pk is not null)
                choices.Add(new("合法性报告", () => { _report = true; _reportScroll = 0; }));
            choices.Add(new("离开交换", LeaveTrade));
        }
        else if (_pick is not null)
        {
            choices.Add(new("取消选择", Back));
        }
        else if (_held is not null)
        {
            choices.Add(new("合法性报告", () => { _report = true; _reportScroll = 0; }));
            choices.Add(new(_held.Value.Copy ? "取消复制" : "放回原位", () => _held = null));
        }
        else if (onSlot && UnderCursor is { } mon && !Cur.Locked[index])
        {
            choices.Add(new("编辑", () => App.Push(new MonEditorScreen(App, slot, mon, false))));
            choices.Add(new("复制到下一个空位", () => Duplicate(slot)));
            choices.Add(new("复制到指定位置", () =>
            {
                _held = (slot, mon, true);
                App.ShowToast("请选择要复制到的空位（按 A 或点击），按 B 取消。");
            }));
            choices.Add(new("合法性报告", () => { _report = true; _reportScroll = 0; }));
            choices.Add(new("导出副本（export 文件夹）", () => Export(mon)));
            choices.Add(new("放生", () => Release(slot, mon), App.Mover.CantEmpty(slot) is null));
        }
        else if (onSlot && UnderCursor is null)
        {
            choices.Add(new("在此新建宝可梦", () => Create(slot)));
            choices.Add(new("导入文件到此位置（import 文件夹）", () => ImportInto(slot)));
        }
        else if (onSlot && UnderCursor is not null)
        {
            choices.Add(new("合法性报告", () => { _report = true; _reportScroll = 0; }));
        }
        if (!Trading && _pick is null && _held is null && Cur.BoxCount > 0 && !Cur.Party)
            choices.Add(new("箱子设置：名称与壁纸", () => BoxOptions(Cur)));
        if (!Trading && App.Mover.Save is { HasParty: true })
            choices.Add(new(_game.Party ? "查看游戏箱子" : "查看游戏队伍", ToggleParty));
        choices.Add(new("关闭", () => { }));
        App.Menu(pk is null ? "选项" : MonSummary.From(pk).Title, choices, choices.Count - 1);
    }

    private void BoxOptions(Pane pane)
    {
        if (pane.Area == Area.Bank)
        {
            App.Push(new KeyboardScreen(App, "箱子名称", KeyboardScreen.Kind.Text, _bank.Name, 16, name =>
            {
                App.Bank.RenameBox(_bank.Box, name);
                Load(_bank);
            }));
            return;
        }
        if (App.Mover.Save!.Sav is not (IBoxDetailName or IBoxDetailWallpaper))
        {
            App.ShowToast("此游戏的箱子不支持修改名称或壁纸。", true);
            return;
        }
        App.Push(new SaveBoxScreen(App, pane.Box));
    }

    private void Export(PKM pk)
    {
        try
        {
            var path = App.Bank.ExportPokemon(pk);
            App.ShowToast($"已导出 {Path.GetFileName(path)} 到 export 文件夹。");
        }
        catch (Exception ex)
        {
            App.ShowToast(ex.Message, true);
        }
    }

    private void Release(Slot slot, PKM pk) =>
        App.Confirm($"放生 {MonSummary.From(pk).Title}？", "放生后无法恢复（存档备份和 history.log 会保留记录）。", "放生", () =>
            App.Run("正在放生...", () =>
            {
                App.Mover.Remove(slot, "RELEASE");
                return 0;
            }, _ =>
            {
                Refresh();
                App.ShowToast($"已放生 {MonSummary.From(pk).Title}。");
            }, ex => App.Message("放生失败", ex.Message)));

    /// <summary>A new Pokémon for an empty slot: its species (and for the bank, its game), then the editor.</summary>
    private void Create(Slot slot)
    {
        if (slot.InGame)
        {
            var sav = App.Mover.Save!.Sav;
            ChooseSpecies(sav, sav.Version, sav, slot);
            return;
        }
        // the bank keeps any format: which game's Pokémon is it?
        var games = new List<(int Value, string Text)>();
        if (App.Mover.Save is { } open)
            games.Add(((int)open.Sav.Version, $"{Names.Game(open.Sav.Version)}（当前存档及训练家）"));
        foreach (var v in new[] { GameVersion.RD, GameVersion.BU, GameVersion.YW, GameVersion.GD, GameVersion.SI, GameVersion.C, GameVersion.R, GameVersion.S,
                     GameVersion.E, GameVersion.FR, GameVersion.LG, GameVersion.D, GameVersion.P, GameVersion.Pt, GameVersion.HG, GameVersion.SS,
                     GameVersion.B, GameVersion.W, GameVersion.B2, GameVersion.W2 })
        {
            if (games.All(g => g.Value != (int)v))
                games.Add(((int)v, Names.Game(v)));
        }
        App.Push(new PickerScreen(App, "选择所属游戏版本", games, games[0].Value, value =>
        {
            var v = (GameVersion)value;
            if (App.Mover.Save is { } s && s.Sav.Version == v)
            {
                ChooseSpecies(s.Sav, v, s.Sav, slot);
                return;
            }
            var blank = BlankSaveFile.Get(v, TrainerName(), (LanguageID)Math.Max(1, App.Mover.Save?.Sav.Language ?? (int)LanguageID.English));
            blank.TID16 = (ushort)Random.Shared.Next(65536);
            blank.SID16 = (ushort)Random.Shared.Next(65536);
            ChooseSpecies(blank, v, blank, slot);
        }));
    }

    private string TrainerName()
    {
        var name = App.Mover.Save?.Sav.OT ?? App.Cfg.EffectiveTrainerName;
        return name.Length > 7 ? name[..7] : name;
    }

    private void ChooseSpecies(SaveFile sav, GameVersion version, ITrainerInfo trainer, Slot slot)
    {
        var src = EditSources.For(sav);
        App.Push(new PickerScreen(App, $"新建 {Names.Game(version)} 宝可梦", EditSources.List(src.Species), 1, species =>
        {
            App.Run($"正在生成 {Names.Species((ushort)species)}...", () =>
            {
                var pk = MonEdit.Create((ushort)species, sav.PKMType, version, trainer, out var note);
                return (pk, note);
            }, r => App.Push(new MonEditorScreen(App, slot, r.pk, true, r.note)));
        }, (c, s) =>
        {
            var p = c.P;
            c.Panel(170, 70, 300, 230, false);
            c.Mon((ushort)s, 0, 2, false, false, 180, 80, 280, 200, maxScale: 3);
            c.Text($"#{s:000}  {Names.Species((ushort)s)}", 320, 316, 26, p.Ink, Align.Center, bold: true, maxW: 600);
        }));
    }

    /// <summary>A .pk file from the import folder into this empty slot (converted for the game, as a move would be).</summary>
    private void ImportInto(Slot slot)
    {
        var folder = App.Cfg.ImportFolder;
        List<string> files;
        try
        {
            files = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder).Where(f => Path.GetExtension(f).StartsWith(".pk", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(f) is ".ck3" or ".xk3" or ".bk4")
                    .OrderBy(f => f, StringComparer.Ordinal).ToList()
                : [];
        }
        catch (IOException ex)
        {
            App.ShowToast(ex.Message, true);
            return;
        }
        if (files.Count == 0)
        {
            App.Message("没有可导入的文件", $"请将 PKHeX 文件（.pk1 至 .pk9）放入 {folder}，然后再试。");
            return;
        }
        App.Push(new PickerScreen(App, "选择要导入的文件", files.Select((f, i) => (i, Path.GetFileName(f))).ToList(), 0, i =>
        {
            var file = files[i];
            PKM? pk = null;
            try
            {
                pk = PkmIO.FromFileBytes(File.ReadAllBytes(file), Path.GetExtension(file));
            }
            catch (IOException)
            {
                // reported below
            }
            if (pk is null)
            {
                App.Message("不是宝可梦文件", $"PKHeX 无法读取 {Path.GetFileName(file)}。");
                return;
            }
            var check = App.Mover.Check(pk, slot.Area);
            if (!check.Ok)
            {
                App.Message("无法导入到此处", check.Blocked!);
                return;
            }
            void Place() => App.Run("正在导入...", () =>
            {
                App.Mover.Replace(slot, check.Result!, "IMPORT");
                var done = Path.Combine(folder, "done");
                Directory.CreateDirectory(done);
                var dest = Path.Combine(done, Path.GetFileName(file));
                File.Move(file, File.Exists(dest) ? Path.Combine(done, $"{Path.GetFileNameWithoutExtension(file)}-{DateTime.Now:yyyyMMddHHmmss}{Path.GetExtension(file)}") : dest);
                return 0;
            }, _ =>
            {
                Refresh();
                App.ShowToast($"已导入 {MonSummary.From(check.Result!).Title}{(check.Note is null ? "。" : "：" + check.Note)}");
            }, ex => App.Message("导入失败", ex.Message));
            if (check.Warnings.Count > 0)
                App.Confirm("这只宝可梦不合法", string.Join("\n", check.Warnings) + "\n\n仍要放入存档中吗？", "仍要导入", Place);
            else
                Place();
        }));
    }

    // ---- touch ----

    private (int Pane, int Index)? CellAt(float x, float y)
    {
        for (int p = 0; p < 2; p++)
        {
            float gx = PaneX[p] + 4;
            if (x < gx || x >= gx + 6 * Cell || y < GridY || y >= GridY + 5 * Cell)
                continue;
            int col = (int)((x - gx) / Cell), row = (int)((y - GridY) / Cell);
            return (p, row * 6 + col);
        }
        return null;
    }

    private void Touch(InputEvent e)
    {
        var cell = CellAt(e.X, e.Y);
        switch (e.Kind)
        {
            case InputKind.TouchDown:
                _report = false;
                foreach (var (r, a) in _touch)
                {
                    if (r.Contains(e.X, e.Y))
                    {
                        a();
                        return;
                    }
                }
                if (cell is { } c)
                {
                    _pane = c.Pane;
                    _row = c.Index / 6;
                    _col = c.Index % 6;
                    _touchDownPane = c.Pane;
                    _touchDownCell = c.Index;
                    var pane = Panes[c.Pane];
                    // press on a Pokémon with nothing held: pick it up and follow the finger
                    if (!Trading && _pick is null && _held is null && c.Index < pane.SlotCount && pane.Slots[c.Index] is { } pk && !pane.Locked[c.Index])
                    {
                        _held = (SlotOf(pane, c.Index), pk, false);
                        _dragging = true;
                        _dragX = e.X;
                        _dragY = e.Y;
                    }
                }
                else if (e.Y < GridY)
                {
                    // the box name bar: arrows at its ends turn the box
                    for (int p = 0; p < 2; p++)
                    {
                        if (e.X >= PaneX[p] && e.X < PaneX[p] + PaneW)
                        {
                            _pane = p;
                            _row = -1;
                            if (e.X < PaneX[p] + 50) ChangeBox(Panes[p], -1);
                            else if (e.X > PaneX[p] + PaneW - 50) ChangeBox(Panes[p], 1);
                            else if (p == 0 && !Trading) App.Push(new SavePickerScreen(App));
                        }
                    }
                }
                else if (_game.BoxCount == 0 && e.X < PaneX[0] + PaneW && e.Y < PaneY + PaneH && !Trading)
                {
                    App.Push(new SavePickerScreen(App));
                }
                break;

            case InputKind.TouchMove when _dragging:
                _dragX = e.X;
                _dragY = e.Y;
                if (cell is { } m)
                {
                    _pane = m.Pane;
                    _row = m.Index / 6;
                    _col = m.Index % 6;
                }
                break;

            case InputKind.TouchUp:
                if (_dragging)
                {
                    _dragging = false;
                    if (cell is { } d && (d.Pane != _touchDownPane || d.Index != _touchDownCell))
                        Activate(d.Pane, d.Index); // dropped somewhere else: move there
                    // released where it was picked up: keep holding it, a tap elsewhere puts it down
                }
                else if (cell is { } t && t.Pane == _touchDownPane && t.Index == _touchDownCell)
                {
                    Activate(t.Pane, t.Index);
                }
                _touchDownCell = _touchDownPane = -1;
                break;
        }
    }

    // ---- drawing ----

    public override bool Animating => _held is not null || _dragging || Trading;

    public override void DrawTop(Canvas c)
    {
        if (Trading)
        {
            DrawTradeTop(c);
            return;
        }
        Views.Header(c, App, "Poketool");
        var pk = _held?.Pk ?? UnderCursor;
        if (_report && pk is not null)
        {
            DrawReport(c, pk, App.VerdictFor(pk));
            return;
        }
        if (pk is not null)
        {
            string where = _held is { } h ? "已拿起：来自 " + App.Mover.Where(h.From) : App.Mover.Where(SlotOf(Cur, _row * 6 + _col));
            Views.MonDetails(c, App, pk, App.VerdictFor(pk), where);
            return;
        }
        if (Cur.Area == Area.Save && App.Mover.Save is { } save)
        {
            Views.SaveDetails(c, App, save.Entry, save.Party);
            return;
        }
        if (Cur.Area == Area.Save)
        {
            DrawNoSave(c);
            return;
        }
        DrawBankOverview(c);
    }

    private void DrawReport(Canvas c, PKM pk, LegalityVerdict? v) => _reportScroll = Views.Report(c, pk, v, _reportScroll);

    private void DrawNoSave(Canvas c)
    {
        var p = c.P;
        c.Text("未打开存档", 320, 150, 30, p.Ink, Align.Center, bold: true);
        var hint = !App.SavesScanned ? "正在搜索游戏存档..." : App.Saves.Count == 0
            ? "未找到游戏存档。搜索目录：" + string.Join("、", App.Cfg.SaveFolders) + "。"
            : $"找到 {App.Saves.Count} 个游戏存档。按 SELECT（或点击左侧箱子）打开。";
        c.Paragraph(hint, 80, 200, 480, 18, p.Muted);
        c.Paragraph("移动宝可梦前请先关闭游戏：模拟器退出时会覆盖写入自己的存档副本。", 80, 300, 480, 15, p.Muted);
    }

    private void DrawBankOverview(Canvas c)
    {
        var p = c.P;
        c.Panel(16, 52, 608, 416, false, 0);
        c.Text("银行", 36, 72, 30, p.Ink, bold: true);
        int total = App.Bank.Count;
        c.Text($"共 {total} 只宝可梦，{App.Bank.BoxCount} 个箱子（每箱 30 格）", 36, 114, 18, p.Ink);
        var byFormat = App.Bank.All().GroupBy(x => x.Pk.Extension.ToUpperInvariant()).OrderBy(g => g.Key).ToList();
        float x = 36;
        foreach (var g in byFormat)
            x += c.Tag($"{g.Key}  {g.Count()}", x, 148, p.Accent) + 8;
        c.Text($"当前箱子：{_bank.Name}，{_bank.Count}/30", 36, 186, 17, p.Muted);
        c.Paragraph("宝可梦会保留原世代格式，仅在移入更新世代的游戏时转换：第三世代到第四世代按伙伴公园规则，第四世代到第五世代按宝可传送规则，无法逆向传回旧世代。",
            36, 226, 568, 15, p.Muted);
        c.Paragraph($"文件目录：{App.Cfg.BankFolder}。将 PKHeX 文件（.pk3、.pk4...）放入 {App.Cfg.ImportFolder} 即可导入。",
            36, 330, 568, 15, p.Muted);
        c.Text("合法性检查由 PKHeX " + typeof(PKM).Assembly.GetName().Version?.ToString(3) + " 提供", 36, 430, 13, p.Muted);
    }

    private void DrawTradeTop(Canvas c)
    {
        var s = Session!;
        var p = c.P;
        Views.Header(c, App, $"正在与 {s.PartnerName} 交换", $"ID {s.PartnerId} · {App.Trainers.Describe(s.PartnerKey, s.PartnerName)}");
        if (App.Trade!.ShowPartnerReport && s.Theirs is not null)
        {
            DrawReport(c, s.Theirs.Pk, s.Theirs.Verdict);
            return;
        }
        string? partnerCheck = s.Mine?.PartnerSaysValid is { } ok ? $"{s.PartnerName} 的检查：{(ok ? "合法" : s.Mine.PartnerHeadline)}" : null;
        var lobbyLine = LobbyLine(s);
        float cardH = lobbyLine is null ? 366 : 340;
        Views.OfferCard(c, 16, 52, 296, cardH, "你提供", s.Mine, s.Mine is null ? null : App.VerdictFor(s.Mine.Pk), s.IAccepted,
            partnerCheck, s.Mine?.PartnerSaysValid ?? true);
        Views.OfferCard(c, 328, 52, 296, cardH, $"{s.PartnerName} 提供", s.Theirs, s.Theirs?.Verdict, s.TheyAccepted, null, true);
        if (lobbyLine is { } ll)
            c.Text(ll.Text, 320, 398, 15, ll.Ok ? p.Good : p.Warn, Align.Center, bold: true, maxW: 600);
        string status = s.Phase == TradePhase.Exchanging ? "正在交换..."
            : s.Mine is null ? "按 A 选择要提供的宝可梦。"
            : s.Theirs is null ? $"等待 {s.PartnerName} 提供宝可梦。"
            : s.IAccepted && s.TheyAccepted ? "双方已同意，正在交换..."
            : s.IAccepted ? $"等待 {s.PartnerName} 同意。"
            : s.AcceptWait > TimeSpan.Zero ? $"{s.PartnerName} 更改了宝可梦，请确认后再同意。"
            : s.TheyAccepted ? $"{s.PartnerName} 已同意。按 START 同意交换。"
            : "按 START 同意本次交换。";
        c.Fill(16, 428, 608, 40, p.Chip);
        c.Text(status, 320, 437, 18, p.Ink, Align.Center, bold: true, maxW: 590);
    }

    /// <summary>The lobby's terms against the offers on the table: what was asked for, what was listed.</summary>
    private (string Text, bool Ok)? LobbyLine(TradeSession s)
    {
        var t = App.Trade!;
        if (t.HostLobby is { } host)
        {
            if (host.Want == 0)
                return ("你的大厅接受任意宝可梦。", true);
            var want = Names.Species(host.Want);
            if (s.Theirs is null)
                return ($"你的大厅求购 {want}。", true);
            return s.Theirs.Pk.Species == host.Want && !s.Theirs.Pk.IsEgg
                ? ($"对方提供的正是你想要的 {want}。", true)
                : ($"你想要 {want}，但对方提供的是 {s.Theirs.Summary.Title}。", false);
        }
        if (t.JoinedLobby is { } joined)
        {
            if (s.Theirs is not null && !joined.Advertises(s.Theirs.Pk))
                return ($"与大厅展示不符：大厅展示的是 {joined.OfferName} Lv.{joined.Level}{(joined.Shiny ? " (异色)" : "")}。", false);
            if (joined.Want == 0)
                return ("此大厅接受任意宝可梦。", true);
            if (s.Mine is null)
                return ($"此大厅想要 {joined.WantName}：你拥有的已用绿框标出。", true);
            return joined.Wants(s.Mine.Pk)
                ? ($"你提供的正是大厅想要的 {joined.WantName}。", true)
                : ($"此大厅想要 {joined.WantName}，而不是 {s.Mine.Summary.Title}。", false);
        }
        return null;
    }

    public override void DrawBottom(Canvas c)
    {
        var p = c.P;
        _touch.Clear();
        for (int i = 0; i < 2; i++)
            DrawPane(c, i);
        DrawTray(c);

        if (_held is { } h)
        {
            // the held Pokémon floats over the cursor (or the finger)
            float hx, hy;
            if (_dragging)
            {
                hx = _dragX - 28;
                hy = _dragY - 40;
            }
            else
            {
                var (cx, cy) = CellPos(_pane, Math.Max(0, _row), _col);
                float bob = MathF.Sin(App.Now / 180f) * 2;
                hx = cx;
                hy = cy - 22 + bob;
            }
            c.Fill(hx + 10, hy + 50, 36, 5, p.Shade);
            c.Mon(h.Pk, hx, hy, Cell + 6, Cell + 6, 1);
        }
    }

    private (float X, float Y) CellPos(int pane, int row, int col) => (PaneX[pane] + 4 + col * Cell, GridY + row * Cell);

    private void DrawPane(Canvas c, int i)
    {
        var p = c.P;
        var pane = Panes[i];
        float x = PaneX[i];
        bool focusedPane = _pane == i;
        c.Box(x, PaneY, PaneW, PaneH, p.Body, focusedPane ? p.Line : p.Rule);
        // the box name bar
        bool headerFocus = focusedPane && _row < 0;
        c.Fill(x + 2, PaneY + 2, PaneW - 4, 36, headerFocus ? p.Edge.WithAlpha(60) : p.Band);
        if (pane.BoxCount > 0)
        {
            c.Icon(Icons.Left, x + 14, PaneY + 13, 2, p.Muted);
            c.Icon(Icons.Right, x + PaneW - 22, PaneY + 13, 2, p.Muted);
            string title = pane.Area == Area.Bank ? pane.Name : $"{App.Mover.Save!.Entry.GameName}: {pane.Name}";
            if (pane.Party)
                title = $"{App.Mover.Save!.Entry.GameName}: 队伍";
            c.Text(title, x + PaneW / 2, PaneY + 7, 16, p.Ink, Align.Center, bold: true, maxW: PaneW - 80);
            c.Text($"{pane.Count}/{pane.SlotCount}", x + PaneW / 2, PaneY + 25, 11, p.Muted, Align.Center);
        }
        else
        {
            c.Text(pane.Area == Area.Save ? "未打开存档" : "银行", x + PaneW / 2, PaneY + 10, 16, p.Muted, Align.Center, bold: true);
        }

        if (pane.Area == Area.Save && pane.BoxCount == 0)
        {
            c.Paragraph(Trading ? "离开交换后才能打开存档。" : "点击此处或按 SELECT 打开游戏存档。",
                x + 24, GridY + 80, PaneW - 48, 17, p.Muted);
            if (focusedPane && _row >= 0)
                c.Frame(x + 2, GridY - 4, PaneW - 4, 5 * Cell + 6, p.Edge, 2);
            return;
        }

        if (pane.Party)
        {
            // the party is the top row: the rest of the page says so, and how to get to the boxes
            c.Paragraph($"游戏当前队伍：{pane.Count}/6。放入的宝可梦会排在队尾；队伍中至少需保留一只非蛋宝可梦。按 L/R（或点“箱子”）切换到箱子。",
                x + 24, GridY + Cell + 40, PaneW - 48, 15, p.Muted);
        }
        var offered = Session?.Mine?.Source is ValueTuple<Slot, SaveSession?> src ? src.Item1 : (Slot?)null;
        for (int idx = 0; idx < 30; idx++)
        {
            int row = idx / 6, col = idx % 6;
            var (cx, cy) = CellPos(i, row, col);
            bool cursor = focusedPane && _row == row && _col == col;
            if (idx >= pane.SlotCount && pane.Party)
            {
                if (cursor)
                    c.Frame(cx, cy, Cell, Cell, p.Rule, 2);
                continue;
            }
            if (idx >= pane.SlotCount)
            {
                c.Fill(cx + 2, cy + 2, Cell - 4, Cell - 4, p.Low.WithAlpha(90));
                continue;
            }
            c.Fill(cx + 1, cy + 1, Cell - 2, Cell - 2, p.Chip);
            var pk = pane.Slots[idx];
            var slot = SlotOf(pane, idx);
            bool isHeldSource = _held is { } h && h.From == slot;
            if (pk is not null)
            {
                c.Mon(pk, cx + 2, cy + 2, Cell - 4, Cell - 4, 1, isHeldSource ? (byte)60 : (byte)255);
                if (pk.IsShiny)
                    c.Icon(Icons.Star, cx + 3, cy + 3, 1, Color.Hex(0xffc93c));
                var v = App.VerdictFor(pk, pane.Keys[idx]);
                if (v is { Analysed: true, Valid: false })
                {
                    c.Fill(cx + Cell - 13, cy + 3, 10, 10, p.Bad);
                    c.Icon(Icons.Warn, cx + Cell - 10, cy + 5, 1, Color.Hex(0xffffff));
                }
                if (offered == slot)
                    c.Tag("T", cx + 2, cy + Cell - 20, p.Accent, 10, filled: true);
                else if (App.Trade?.JoinedLobby is { Want: > 0 } joined && joined.Wants(pk))
                    c.Frame(cx + 2, cy + 2, Cell - 4, Cell - 4, p.Good, 2); // what the lobby's host wants
            }
            if (pane.Locked[idx])
                c.Icon(Icons.Lock, cx + Cell - 9, cy + Cell - 11, 1, p.Muted);
            if (cursor)
            {
                var col2 = _held is not null ? p.Red : p.Edge;
                c.Frame(cx, cy, Cell, Cell, col2, 3);
            }
        }
    }

    private void DrawTray(Canvas c)
    {
        var p = c.P;
        // the message line
        float y = 310;
        c.Box(4, y, 632, 44, p.Chip, p.Rule, 2);
        string msg;
        Color col = p.Ink;
        if (App.Toast is { } t)
        {
            msg = t;
            col = App.ToastIsError ? p.Bad : p.Ink;
        }
        else if (Trading)
        {
            var s = Session!;
            msg = s.Log.Count > 0 ? s.Log[^1] : $"已连接到 {s.PartnerName}。";
        }
        else if (_pick is { } pick)
        {
            msg = pick.Prompt;
            col = p.Accent;
        }
        else if (_held is { } h)
        {
            msg = h.Copy
                ? $"正在复制 {MonSummary.From(h.Pk).Title}：请放入空位。"
                : $"已拿起 {MonSummary.From(h.Pk).Title}：放入空位，或放到另一只宝可梦上交换位置。";
        }
        else
        {
            msg = App.Mover.Save is null ? "打开游戏存档以在存档与银行间移动宝可梦。"
                : _game.Party && _pane == 0 ? "当前为队伍：按 A（或点击）拿起宝可梦，移入箱子或银行。"
                : "按 A（或点击）拿起并移动宝可梦。按 Y 编辑、复制等。";
        }
        c.Text(msg, 16, y + 13, 16, col, maxW: 608);

        // buttons for touch
        y = 362;
        int count = Trading ? 4 : 5;
        float gap = 9, bw = (632 - gap * (count - 1)) / count;
        string[] labels;
        Action[] actions;
        if (Trading)
        {
            var s = Session!;
            labels = [s.IAccepted ? "取消同意" : "同意", "撤回", "对方报告", "离开"];
            actions = [StartButton, () => { if (s.Mine is not null) s.Withdraw(); }, () => { if (s.Theirs is not null) { App.Trade!.ShowPartnerReport = !App.Trade.ShowPartnerReport; _report = App.Trade.ShowPartnerReport; } }, LeaveTrade];
        }
        else
        {
            labels = ["存档", _game.Party ? "箱子" : "队伍", "选项", "交换", "菜单"];
            actions = [() => App.Push(new SavePickerScreen(App)), ToggleParty, Options, () => App.Push(new TradeMenuScreen(App)), () => MainMenu.Show(App)];
        }
        for (int i = 0; i < count; i++)
        {
            var r = c.Button(labels[i], 4 + i * (bw + gap), y, bw, 46, false, size: 17);
            _touch.Add((r, actions[i]));
        }

        // the buttons' meaning
        y = 424;
        float x = 8;
        if (Trading)
        {
            x += c.Hint("A", "提供", x, y);
            x += c.Hint("START", Session!.IAccepted ? "取消同意" : "同意", x, y);
            x += c.Hint("X", "对方报告", x, y);
            c.Hint("SELECT", "离开", x, y);
        }
        else if (_pick is not null)
        {
            x += c.Hint("A", "选择", x, y);
            x += c.Hint("B", "取消", x, y);
            c.Hint("L/R", "箱子", x, y);
        }
        else
        {
            x += c.Hint("A", _held is null ? "拿起" : _held.Value.Copy ? "放置副本" : "放下", x, y);
            x += c.Hint("B", "取消", x, y);
            x += c.Hint("L/R", "箱子/队伍", x, y);
            x += c.Hint("X", "报告", x, y);
            x += c.Hint("Y", "选项", x, y);
            c.Hint("SELECT", "存档", x, y);
        }
        if (App.PendingChecks > 0)
            c.Text($"检查中 {App.PendingChecks}...", 632, 456, 12, p.Muted, Align.Right);
    }
}
