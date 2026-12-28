using PKHeX.Core;

namespace Rocknixds.Bank.App;

/// <summary>Small helpers the editors share.</summary>
public static class Ask
{
    public static void Number(App app, string title, long current, long min, long max, Action<long> done) =>
        app.Push(new KeyboardScreen(app, $"{title} ({min}-{max})", KeyboardScreen.Kind.Number, current.ToString(), max.ToString().Length, t =>
        {
            if (long.TryParse(t, out var v))
                done(Math.Clamp(v, min, max));
        }));

    public static void Text(App app, string title, string current, int max, Action<string> done) =>
        app.Push(new KeyboardScreen(app, title, KeyboardScreen.Kind.Text, current, max, done));

    public static int Cycle(int value, int step, int count) => count <= 0 ? 0 : ((value + step) % count + count) % count;

    public static string[] StatNames(byte format) => format <= 2 ? ["HP", "攻击", "防御", "特殊", "特殊", "速度"] : ["HP", "攻击", "防御", "特攻", "特防", "速度"];
}

/// <summary>
/// Edits one Pokémon (or a new one for an empty slot) on a copy: every change shows on the top screen at once, with
/// PKHeX's verdict, and nothing is written until Save. A save is then written as every move is: after the session's
/// backup of the file, and a Pokémon that fails the legality check goes into a game only as the settings allow.
/// </summary>
public sealed class MonEditorScreen : FieldScreen
{
    private readonly Slot _slot;
    private readonly bool _isNew;
    private readonly string _startHash;
    private PKM _pk;
    private bool _report;
    private int _reportScroll;
    private string? _note;

    public MonEditorScreen(App app, Slot slot, PKM pk, bool isNew, string? note = null) : base(app)
    {
        _slot = slot;
        _isNew = isNew;
        _pk = pk.Clone();
        _startHash = PkmIO.Hash(_pk);
        _note = note;
    }

    private bool Changed => _isNew || PkmIO.Hash(_pk) != _startHash;

    private FilteredGameDataSource Src => EditSources.For(App, _pk);

    private static string NameOf(IReadOnlyList<ComboItem> list, int value) => list.FirstOrDefault(i => i.Value == value)?.Text ?? value.ToString();

    private void Pick(string title, IReadOnlyList<ComboItem> list, int current, Action<int> set, bool withNone = false, Action<Canvas, int>? preview = null) =>
        App.Push(new PickerScreen(App, title, EditSources.List(list, withNone), current, set, preview));

    private List<Field>? _fields;
    private PKM? _fieldsPk;
    private int _fieldsKey;

    // the list's shape follows the species (its forms, abilities, genders): built again when that changes
    protected override IReadOnlyList<Field> Fields
    {
        get
        {
            int key = _pk.Species | (_pk.Form << 16);
            if (_fields is null || !ReferenceEquals(_fieldsPk, _pk) || _fieldsKey != key)
            {
                _fields = Build();
                _fieldsPk = _pk;
                _fieldsKey = key;
            }
            return _fields;
        }
    }

    private List<Field> Build()
    {
        {
            var pk = _pk;
            byte fmt = pk.Format;
            var f = new List<Field> { Field.Head(_isNew ? "新建宝可梦" : "宝可梦") };
            f.Add(new("种类", () => Names.Species(pk.Species), () => Pick("种类", Src.Species, pk.Species, s => MonEdit.SetSpecies(pk, (ushort)s),
                preview: (c, s) => SpeciesPreview(c, (ushort)s))));
            var forms = FormConverter.GetFormList(pk.Species, GameInfo.Strings.Types, GameInfo.Strings.forms, GameInfo.GenderSymbolASCII, pk.Context);
            if (forms.Length > 1)
            {
                f.Add(new("形态", () => pk.Form < forms.Length ? forms[pk.Form] : pk.Form.ToString(), null, d =>
                {
                    var form = (byte)Ask.Cycle(pk.Form, Math.Sign(d), forms.Length);
                    if (pk is PK3 && pk.Species == (ushort)Species.Unown)
                        pk.SetPIDUnown3(form);
                    pk.Form = form;
                }));
            }
            f.Add(new("昵称", () => pk.IsNicknamed ? pk.Nickname : $"{pk.Nickname} (无昵称)", () => Ask.Text(App, "昵称", pk.Nickname, pk.MaxStringLengthNickname,
                n => pk.SetNickname(n)), _ => pk.ClearNickname()));
            f.Add(new("等级", () => pk.CurrentLevel.ToString(), () => Ask.Number(App, "等级", pk.CurrentLevel, 1, 100, v => MonEdit.SetLevel(pk, (int)v)),
                d => MonEdit.SetLevel(pk, pk.CurrentLevel + d)));
            f.Add(new("经验值", () => pk.EXP.ToString("N0"), () => Ask.Number(App, "经验值", pk.EXP, 0,
                Experience.GetEXP(100, pk.PersonalInfo.EXPGrowth), v => pk.EXP = (uint)v)));
            if (fmt >= 3)
            {
                f.Add(new("性格", () => GameInfo.Strings.Natures[(int)pk.Nature], () => Pick("性格", Src.Natures, (int)pk.Nature, n => CommonEdits.SetNature(pk, (Nature)n), withNone: true),
                    d => CommonEdits.SetNature(pk, (Nature)Ask.Cycle((int)pk.Nature, Math.Sign(d), 25))));
                var abilities = MonEdit.Abilities(pk);
                f.Add(new("特性", () => GameInfo.Strings.Ability[pk.Ability] + (MonEdit.AbilityIndex(pk) == 2 ? " (隐藏特性)" : ""), null, abilities.Count < 2 ? null : d =>
                {
                    int at = abilities.ToList().FindIndex(a => a.Index == MonEdit.AbilityIndex(pk));
                    MonEdit.SetAbility(pk, abilities[Ask.Cycle(Math.Max(0, at), Math.Sign(d), abilities.Count)].Index);
                }));
            }
            if (fmt >= 2)
                f.Add(new("携带道具", () => pk.HeldItem == 0 ? "无" : NameOf(Src.Items, pk.HeldItem), () => Pick("携带道具", Src.Items, pk.HeldItem, i => pk.HeldItem = i, withNone: true)));
            if (fmt >= 3)
            {
                var genders = MonEdit.Genders(pk);
                f.Add(new("性别", () => pk.Gender switch { 0 => "雄性", 1 => "雌性", _ => "无性别" }, null, genders.Count < 2 ? null : d =>
                    MonEdit.SetGender(pk, genders[Ask.Cycle(genders.ToList().IndexOf(pk.Gender), Math.Sign(d), genders.Count)])));
            }
            f.Add(new("异色", () => pk.IsShiny ? "是" : "否", () => CommonEdits.SetIsShiny(pk, !pk.IsShiny)));
            if (fmt >= 3)
                f.Add(new("精灵球", () => NameOf(Src.Balls, pk.Ball), () => Pick("精灵球", Src.Balls, pk.Ball, b => pk.Ball = (byte)b)));
            if (fmt >= 2)
            {
                f.Add(new("亲密度", () => pk.CurrentFriendship.ToString(), () => Ask.Number(App, "亲密度", pk.CurrentFriendship, 0, 255, v => pk.CurrentFriendship = (byte)v),
                    d => pk.CurrentFriendship = (byte)Math.Clamp(pk.CurrentFriendship + d, 0, 255)));
                f.Add(new("宝可病毒", () => MonEdit.PokerusState(pk) switch { 0 => "未感染", 1 => "感染中", _ => "已免疫" }, null,
                    d => MonEdit.SetPokerus(pk, Ask.Cycle(MonEdit.PokerusState(pk), Math.Sign(d), 3))));
            }

            f.Add(Field.Head("招式（左右键：PP提升）"));
            for (int i = 0; i < 4; i++)
            {
                int m = i;
                f.Add(new($"招式 {m + 1}", () =>
                {
                    var move = MonEdit.GetMove(pk, m);
                    if (move == 0)
                        return "—";
                    int ups = MonEdit.GetPPUps(pk, m);
                    return $"{Names.Move(move)}  PP {pk.GetMovePP(move, ups)}{(ups > 0 ? $" (+{ups})" : "")}";
                }, () => Pick($"招式 {m + 1}", Src.Moves, MonEdit.GetMove(pk, m), v => MonEdit.SetMove(pk, m, (ushort)v), withNone: true),
                    d => MonEdit.SetPPUps(pk, m, MonEdit.GetPPUps(pk, m) + Math.Sign(d))));
            }

            f.Add(Field.Head("初训家"));
            f.Add(new("名字", () => pk.OriginalTrainerName, () => Ask.Text(App, "初训家名字", pk.OriginalTrainerName, pk.MaxStringLengthTrainer, n => pk.OriginalTrainerName = n)));
            if (fmt >= 3)
                f.Add(new("性别", () => pk.OriginalTrainerGender == 0 ? "男" : "女", () => pk.OriginalTrainerGender = (byte)(pk.OriginalTrainerGender ^ 1)));
            f.Add(new("ID", () => pk.TID16.ToString("00000"), () => Ask.Number(App, "训练家 ID", pk.TID16, 0, 65535, v => pk.TID16 = (ushort)v)));
            if (fmt >= 3)
                f.Add(new("表里 ID", () => pk.SID16.ToString("00000"), () => Ask.Number(App, "表里 ID", pk.SID16, 0, 65535, v => pk.SID16 = (ushort)v)));

            var stats = Ask.StatNames(fmt);
            int statCount = fmt <= 2 ? 5 : 6; // Gen 1-2: one Special
            int[] order = fmt <= 2 ? [0, 1, 2, 3, 5] : [0, 1, 2, 3, 4, 5];
            f.Add(Field.Head(fmt <= 2 ? $"个体值 DV (0-{pk.MaxIV})" : $"个体值 (0-{pk.MaxIV})"));
            for (int k = 0; k < statCount; k++)
            {
                int s = order[k];
                f.Add(new(stats[s], () => MonEdit.GetIV(pk, s).ToString(), () => Ask.Number(App, stats[s], MonEdit.GetIV(pk, s), 0, pk.MaxIV, v => MonEdit.SetIV(pk, s, (int)v)),
                    d => MonEdit.SetIV(pk, s, MonEdit.GetIV(pk, s) + d)));
            }
            f.Add(Field.Head(fmt <= 2 ? $"能力经验 (0-{pk.MaxEV})" : $"努力值 (单项 0-{pk.MaxEV})", value: fmt <= 2 ? null : () => $"{pk.EVTotal} / 510"));
            for (int k = 0; k < statCount; k++)
            {
                int s = order[k];
                f.Add(new(stats[s], () => MonEdit.GetEV(pk, s).ToString(), () => Ask.Number(App, stats[s], MonEdit.GetEV(pk, s), 0, pk.MaxEV, v => MonEdit.SetEV(pk, s, (int)v)),
                    d => MonEdit.SetEV(pk, s, MonEdit.GetEV(pk, s) + d * (fmt <= 2 ? 256 : 4))));
            }

            f.Add(Field.Head("快捷操作"));
            f.Add(new("尝试修正为合法", () => "", MakeLegal));
            f.Add(new("全个体值拉满", () => "", () => MonEdit.MaxIVs(pk)));
            f.Add(new("按当前等级设为合法招式", () => "", () => { pk.SetMoveset(false); pk.HealPP(); }));
            if (fmt >= 3)
                f.Add(new("添加所有可用奖章", () => "", () => RibbonApplicator.SetAllValidRibbons(pk)));
            if (fmt >= 3)
                f.Add(new("清除所有奖章", () => "", () => RibbonApplicator.RemoveAllValidRibbons(pk)));
            f.Add(new("亲密度拉满", () => "", () => pk.CurrentFriendship = 255));
            return f;
        }
    }

    private void SpeciesPreview(Canvas c, ushort species)
    {
        var p = c.P;
        c.Panel(170, 70, 300, 230, false);
        c.Mon(species, 0, 2, false, false, 180, 80, 280, 200, maxScale: 3);
        c.Text($"#{species:000}  {Names.Species(species)}", 320, 316, 26, p.Ink, Align.Center, bold: true, maxW: 600);
    }

    private void MakeLegal()
    {
        var copy = _pk.Clone();
        App.Run("正在向 PKHeX 请求合法数据...", () =>
        {
            var changed = MonEdit.TryMakeLegal(copy);
            return (changed, Legality.Check(copy));
        }, r =>
        {
            _pk = copy;
            var (changed, v) = r;
            var what = changed.Count == 0 ? "PKHeX 没有可自动修正的项目。" : "已修改：" + string.Join("、", changed) + "。";
            App.Message(v.Valid ? "已合法" : "仍不合法", v.Valid ? what : $"{what}\n\n剩余问题：{v.Headline}");
        });
    }

    protected override IReadOnlyList<DialogChoice> Actions() =>
    [
        new("尝试修正为合法", MakeLegal),
        new(_report ? "隐藏合法性报告" : "合法性报告 (X)", () => { _report = !_report; _reportScroll = 0; }),
        new("撤销所有修改", () => _pk = App.Mover.Read(_slot)?.Clone() ?? _pk, !_isNew),
    ];

    protected override bool Extra(InputEvent e)
    {
        if (e.Pressed(Btn.X))
        {
            _report = !_report;
            _reportScroll = 0;
            return true;
        }
        if (_report && (e.Is(Btn.L2) || e.Is(Btn.R2)))
        {
            _reportScroll = Math.Max(0, _reportScroll + (e.Btn == Btn.L2 ? -3 : 3));
            return true;
        }
        return false;
    }

    protected override void Save()
    {
        var pk = _pk.Clone();
        pk.ResetPartyStats(); // stats for its level, IVs and EVs (a party Pokémon carries them), full HP
        pk.RefreshChecksum();
        App.Run("正在检查...", () => Legality.Check(pk), v =>
        {
            if (_slot.InGame && v is { Analysed: true, Valid: false })
            {
                if (App.Cfg.BlockIllegalIntoSaves)
                {
                    App.Message("未保存", $"未通过合法性检查（{v.Headline}），且设置中已禁止将不合法宝可梦写入存档。请尝试“尝试修正为合法”，或保留在银行中。");
                    return;
                }
                App.Confirm("这只宝可梦不合法", $"{v.Headline}\n\n仍要保存到存档中吗？", "仍要保存", () => Write(pk));
                return;
            }
            Write(pk);
        });
    }

    private void Write(PKM pk)
    {
        App.Run("正在保存...", () =>
        {
            App.Mover.Replace(_slot, pk, _isNew ? "CREATE" : "EDIT");
            return App.Mover.Where(_slot);
        }, where =>
        {
            App.Pop();
            App.Find<BoxScreen>()?.Refresh();
            App.ShowToast($"{MonSummary.From(pk).Title} 已保存到{(_slot.InGame ? "存档" : "银行")}。");
        }, ex => App.Message("未保存", ex.Message));
    }

    protected override void Cancel()
    {
        if (_report)
        {
            _report = false;
            return;
        }
        if (Changed)
            App.Confirm(_isNew ? "放弃新建吗？" : "放弃修改吗？", _isNew ? "新建的宝可梦尚未保存。" : "宝可梦将保持原样。", _isNew ? "离开" : "放弃", App.Pop, "继续编辑");
        else
            App.Pop();
    }

    public override bool Animating => App.PendingChecks > 0;

    public override void DrawTop(Canvas c)
    {
        var label = Current?.Label ?? "";
        Views.Header(c, App, _isNew ? "新建宝可梦" : "编辑宝可梦", label);
        var v = App.VerdictFor(_pk);
        if (_report)
        {
            _reportScroll = Views.Report(c, _pk, v, _reportScroll, "L2/R2 滚动 · X 关闭");
            return;
        }
        Views.MonDetails(c, App, _pk, v, _note ?? App.Mover.Where(_slot));
    }
}

/// <summary>The trainer: name, IDs, money, play time, badges. Written to the save with Save.</summary>
public sealed class TrainerScreen : FieldScreen
{
    private readonly SaveFile _sav;
    private string _ot;
    private byte _gender;
    private ushort _tid, _sid;
    private uint _money;
    private int _hours, _minutes, _badges;
    private readonly int _badgeCount;

    public TrainerScreen(App app) : base(app)
    {
        _sav = app.Mover.Save!.Sav;
        _ot = _sav.OT;
        _gender = _sav.Gender;
        _tid = _sav.TID16;
        _sid = _sav.SID16;
        _money = _sav.Money;
        _hours = _sav.PlayedHours;
        _minutes = _sav.PlayedMinutes;
        _badgeCount = TrainerEdit.BadgeCount(_sav);
        _badges = TrainerEdit.GetBadges(_sav);
    }

    protected override IReadOnlyList<Field> Fields
    {
        get
        {
            var f = new List<Field>
            {
                Field.Head("训练家"),
                new("名字", () => _ot, () => Ask.Text(App, "训练家名字", _ot, _sav.MaxStringLengthTrainer, n => _ot = n)),
            };
            if (_sav.Generation >= 3)
                f.Add(new("性别", () => _gender == 0 ? "男" : "女", () => _gender = (byte)(_gender ^ 1)));
            f.Add(new("训练家 ID", () => _tid.ToString("00000"), () => Ask.Number(App, "训练家 ID", _tid, 0, 65535, v => _tid = (ushort)v)));
            if (_sav.Generation >= 3)
                f.Add(new("表里 ID", () => _sid.ToString("00000"), () => Ask.Number(App, "表里 ID", _sid, 0, 65535, v => _sid = (ushort)v)));
            f.Add(new("金钱", () => _money.ToString("N0"), () => Ask.Number(App, "金钱", _money, 0, _sav.MaxMoney, v => _money = (uint)v),
                d => _money = (uint)Math.Clamp(_money + d * 1000L, 0, _sav.MaxMoney)));
            f.Add(new("游戏时长（小时）", () => _hours.ToString(), () => Ask.Number(App, "小时", _hours, 0, 999, v => _hours = (int)v), d => _hours = Math.Clamp(_hours + d, 0, 999)));
            f.Add(new("游戏时长（分钟）", () => _minutes.ToString("00"), () => Ask.Number(App, "分钟", _minutes, 0, 59, v => _minutes = (int)v), d => _minutes = Ask.Cycle(_minutes, d, 60)));
            if (_badgeCount > 0)
            {
                f.Add(Field.Head($"徽章 ({System.Numerics.BitOperations.PopCount((uint)_badges)} / {_badgeCount})"));
                f.Add(new("全部徽章", () => "", () => _badges = (1 << _badgeCount) - 1));
                for (int i = 0; i < _badgeCount; i++)
                {
                    int b = i;
                    f.Add(new(TrainerEdit.BadgeName(_sav, b), () => (_badges & (1 << b)) != 0 ? "有" : "无", () => _badges ^= 1 << b));
                }
            }
            return f;
        }
    }

    protected override void Save()
    {
        App.Run("正在保存...", () =>
        {
            App.Mover.EditSave("trainer", s =>
            {
                s.OT = _ot;
                if (s.Generation >= 3)
                {
                    s.Gender = _gender;
                    s.SID16 = _sid;
                }
                s.TID16 = _tid;
                s.Money = _money;
                s.PlayedHours = _hours;
                s.PlayedMinutes = _minutes;
                TrainerEdit.SetBadges(s, _badges);
            });
            return 0;
        }, _ =>
        {
            App.Pop();
            App.ShowToast("训练家信息已保存。");
        }, ex => App.Message("未保存", ex.Message));
    }

    protected override void Cancel() => App.Pop();

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, "训练家", App.Mover.Save!.Entry.GameName);
        var p = c.P;
        c.Panel(16, 52, 608, 416, false, 0);
        Views.GameStripe(c, _sav.Version, 16, 52, 608);
        c.Text(_ot, 36, 76, 34, p.Ink, bold: true, maxW: 560);
        float y = 130;
        Row("ID", _sav.Generation >= 3 ? $"{_tid:00000} / {_sid:00000}" : $"{_tid:00000}");
        Row("金钱", _money.ToString("N0"));
        Row("游戏时长", $"{_hours}:{_minutes:00}");
        if (_badgeCount > 0)
        {
            c.Text("徽章", 36, y, 17, p.Muted);
            for (int i = 0; i < _badgeCount; i++)
            {
                float bx = 170 + (i % 8) * 50, by = y - 4 + (i / 8) * 40;
                bool has = (_badges & (1 << i)) != 0;
                c.Box(bx, by, 34, 30, has ? p.Accent : p.Chip, has ? p.Edge : p.Rule, 2);
                c.Text((i % 8 + 1).ToString(), bx + 17, by + 6, 15, has ? p.Bg : p.Muted, Align.Center, bold: true);
            }
        }
        c.Paragraph("修改训练家 ID 后，游戏会将原有宝可梦视为交换所得：超过一定等级可能不听话。",
            36, 380, 568, 14, p.Muted);

        void Row(string label, string value)
        {
            c.Text(label, 36, y, 17, p.Muted);
            c.Text(value, 170, y, 19, p.Ink, maxW: 430);
            y += 40;
        }
    }
}

/// <summary>The bag, a pocket at a time: counts, items, every item. Written to the save with Save.</summary>
public sealed class BagScreen : FieldScreen
{
    private readonly SaveFile _sav;
    private readonly PlayerBag _bag;
    private readonly string[] _names;
    private int _pouch;

    public BagScreen(App app) : base(app)
    {
        _sav = app.Mover.Save!.Sav;
        _bag = _sav.Inventory;
        _names = GameInfo.Strings.GetItemStrings(_sav.Context, _sav.Version);
    }

    private InventoryPouch Pouch => _bag.Pouches[_pouch];

    private string ItemName(int id) => id < _names.Length && _names[id].Length > 0 ? _names[id] : $"道具 {id}";

    private static string PouchName(InventoryType t) => t switch
    {
        InventoryType.Items => "道具",
        InventoryType.KeyItems => "重要物品",
        InventoryType.TMHMs => "招式学习器",
        InventoryType.Medicine => "回复道具",
        InventoryType.Berries => "树果",
        InventoryType.Balls => "精灵球",
        InventoryType.BattleItems => "对战道具",
        InventoryType.MailItems => "邮件",
        InventoryType.PCItems => "电脑",
        _ => t.ToString(),
    };

    private int Max(int item) => Math.Max(1, _bag.GetMaxCount(Pouch.Type, item));

    protected override IReadOnlyList<Field> Fields
    {
        get
        {
            var pouch = Pouch;
            var held = pouch.Items.Where(i => i.Index != 0).ToList();
            var f = new List<Field>
            {
                Field.Head($"{PouchName(pouch.Type)}   ({_pouch + 1}/{_bag.Pouches.Count}：点击或 L/R 切换口袋)", () => Turn(1)),
            };
            foreach (var item in held)
            {
                var it = item;
                f.Add(new(ItemName(it.Index), () => $"× {it.Count}", () => ItemMenu(it), d => it.Count = Math.Clamp(it.Count + d, 1, Max(it.Index))));
            }
            if (pouch.FindIndexFirstEmptySlot() >= 0)
                f.Add(new("添加道具...", () => "", Add));
            return f;
        }
    }

    private void Turn(int d)
    {
        _pouch = Ask.Cycle(_pouch, d, _bag.Pouches.Count);
        Sel = 1;
        Scroll = 0;
    }

    private List<(int Value, string Text)> Choices(int except = 0)
    {
        var have = Pouch.Items.Where(i => i.Index != 0 && i.Index != except).Select(i => i.Index).ToHashSet();
        var list = new List<(int, string)>();
        foreach (var id in Pouch.GetAllItems())
        {
            if (id != 0 && !have.Contains(id))
                list.Add((id, ItemName(id)));
        }
        return list.OrderBy(i => i.Item2, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void Add() => App.Push(new PickerScreen(App, $"添加到{PouchName(Pouch.Type)}", Choices(), 0, id =>
    {
        int slot = Pouch.FindIndexFirstEmptySlot();
        if (slot < 0)
            return;
        Pouch.Items[slot] = Pouch.GetEmpty(id, 1);
    }));

    private void ItemMenu(InventoryItem it) => App.Menu(ItemName(it.Index),
    [
        new("修改数量...", () => Ask.Number(App, ItemName(it.Index), it.Count, 1, Max(it.Index), v => it.Count = (int)v)),
        new("数量拉满", () => it.Count = Max(it.Index)),
        new("更换道具...", () => App.Push(new PickerScreen(App, "更换为", Choices(it.Index), it.Index, id => it.Index = id))),
        new("丢弃", () => { it.Clear(); Pouch.SortByEmpty(); }),
        new("关闭", () => { }),
    ], 4);

    protected override IReadOnlyList<DialogChoice> Actions() =>
    [
        new("下一个口袋 (R)", () => Turn(1)),
        new("上一个口袋 (L)", () => Turn(-1)),
        new("获取本口袋全部道具", () => Pouch.GiveAllItems(_bag, Pouch.Type == InventoryType.KeyItems ? 1 : Pouch.MaxCount)),
        new("本口袋数量全部拉满", () => { foreach (var i in Pouch.Items.Where(i => i.Index != 0)) i.Count = Max(i.Index); }),
        new("按名称排序", () => Pouch.SortByName(_names, false)),
        new("清空本口袋", () => App.Confirm("清空本口袋？", $"保存后，{PouchName(Pouch.Type)}中的所有道具都会被清空。", "清空", () => Pouch.RemoveAll())),
    ];

    protected override bool Extra(InputEvent e)
    {
        if (e.Is(Btn.L) || e.Is(Btn.R))
        {
            Turn(e.Btn == Btn.L ? -1 : 1);
            return true;
        }
        return false;
    }

    protected override void Save()
    {
        App.Run("正在保存...", () =>
        {
            App.Mover.EditSave("bag", s => _bag.CopyTo(s));
            return 0;
        }, _ =>
        {
            App.Pop();
            App.ShowToast("背包已保存。");
        }, ex => App.Message("未保存", ex.Message));
    }

    protected override void DrawHints(Canvas c, float y)
    {
        float x = 8;
        x += c.Hint("A", "道具", x, y);
        x += c.Hint("←→", "数量", x, y);
        x += c.Hint("L/R", "口袋", x, y);
        x += c.Hint("Y", "操作", x, y);
        x += c.Hint("START", "保存", x, y);
        c.Hint("B", "返回", x, y);
    }

    protected override void Cancel() => App.Confirm("离开背包？", "未保存的修改将会丢失。", "离开", App.Pop, "留下");

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, "背包", App.Mover.Save!.Entry.GameName);
        var p = c.P;
        float x = 16;
        for (int i = 0; i < _bag.Pouches.Count; i++)
        {
            var name = PouchName(_bag.Pouches[i].Type);
            float w = c.Measure(name, 14, true) + 16;
            if (x + w > 624)
                break;
            c.Box(x, 56, w, 26, i == _pouch ? p.Accent : p.Chip, i == _pouch ? p.Edge : p.Rule, 1);
            c.Text(name, x + 8, 61, 14, i == _pouch ? p.Bg : p.Muted, bold: true);
            x += w + 6;
        }
        var pouch = Pouch;
        int used = pouch.Items.Count(i => i.Index != 0);
        c.Text(PouchName(pouch.Type), 32, 110, 30, p.Ink, bold: true);
        c.Text($"已用 {used} / {pouch.Items.Length} 格 · 单项上限 {pouch.MaxCount}", 32, 152, 17, p.Muted);
        if (Current is { IsHeader: false } f && Sel - 1 < used && Sel >= 1)
        {
            c.Text(f.Label, 32, 210, 26, p.Ink, bold: true, maxW: 576);
            c.Text(f.Value?.Invoke() ?? "", 32, 248, 20, p.Accent);
        }
        c.Paragraph("左右键调整数量，A 打开道具菜单，L/R 切换口袋。保存前不会写入存档。", 32, 400, 576, 15, p.Muted);
    }
}

/// <summary>The Pokédex: seen and caught, one species at a time or all at once. Written to the save with Save.</summary>
public sealed class DexScreen : FieldScreen
{
    private readonly SaveFile _sav;
    private readonly bool[] _seen, _caught, _seen0, _caught0;
    private readonly int _max;
    private List<Field>? _fields;

    public DexScreen(App app) : base(app)
    {
        _sav = app.Mover.Save!.Sav;
        _max = _sav.MaxSpeciesID;
        _seen = new bool[_max + 1];
        _caught = new bool[_max + 1];
        for (ushort s = 1; s <= _max; s++)
        {
            _seen[s] = DexEdit.Seen(_sav, s);
            _caught[s] = DexEdit.Caught(_sav, s);
        }
        _seen0 = (bool[])_seen.Clone();
        _caught0 = (bool[])_caught.Clone();
    }

    private int State(int s) => _caught[s] ? 2 : _seen[s] ? 1 : 0;

    private void SetState(int s, int state)
    {
        _seen[s] = state >= 1;
        _caught[s] = state == 2;
    }

    protected override IReadOnlyList<Field> Fields => _fields ??= Build();

    private List<Field> Build()
    {
        var f = new List<Field> { Field.Head($"图鉴（共 {_max} 种）：A 或左右键切换状态") };
        for (int s = 1; s <= _max; s++)
        {
            int sp = s;
            f.Add(new($"{sp:000}  {Names.Species((ushort)sp)}", () => State(sp) switch { 2 => "已捕获", 1 => "已见过", _ => "—" },
                () => SetState(sp, (State(sp) + 1) % 3), d => SetState(sp, Ask.Cycle(State(sp), Math.Sign(d), 3))));
        }
        return f;
    }

    protected override IReadOnlyList<DialogChoice> Actions() =>
    [
        new("全部设为已捕获", () => { for (int s = 1; s <= _max; s++) SetState(s, 2); }),
        new("全部设为已见过", () => { for (int s = 1; s <= _max; s++) if (!_seen[s]) SetState(s, 1); }),
        new("清空图鉴", () => App.Confirm("清空图鉴？", "保存后，所有宝可梦都会标记为未见过。", "清空", () => { for (int s = 1; s <= _max; s++) SetState(s, 0); })),
        new("跳转到编号...", () => Ask.Number(App, "图鉴编号", Math.Max(1, Sel), 1, _max, v => { Sel = (int)v; Scroll = Sel - 1; Fix(1); })),
    ];

    protected override bool Extra(InputEvent e)
    {
        // L/R turn a page: ten species at a time is a lot of pressing in a list of 500
        if (e.Is(Btn.L) || e.Is(Btn.R))
        {
            Sel += e.Btn == Btn.L ? -(Visible - 1) : Visible - 1;
            Fix(e.Btn == Btn.L ? -1 : 1);
            return true;
        }
        return false;
    }

    protected override void Save()
    {
        App.Run("正在保存...", () =>
        {
            App.Mover.EditSave("Pokédex", s =>
            {
                for (int sp = 1; sp <= _max; sp++)
                {
                    if (_seen[sp] != _seen0[sp] || _caught[sp] != _caught0[sp])
                        DexEdit.Set(s, (ushort)sp, _seen[sp], _caught[sp]);
                }
            });
            return 0;
        }, _ =>
        {
            App.Pop();
            App.ShowToast("图鉴已保存。");
        }, ex => App.Message("未保存", ex.Message));
    }

    protected override void Cancel()
    {
        bool changed = !_seen.SequenceEqual(_seen0) || !_caught.SequenceEqual(_caught0);
        if (changed)
            App.Confirm("离开图鉴？", "未保存的修改将会丢失。", "离开", App.Pop, "留下");
        else
            App.Pop();
    }

    protected override void DrawHints(Canvas c, float y)
    {
        float x = 8;
        x += c.Hint("A", "切换", x, y);
        x += c.Hint("L/R", "翻页", x, y);
        x += c.Hint("Y", "批量...", x, y);
        x += c.Hint("START", "保存", x, y);
        c.Hint("B", "返回", x, y);
    }

    public override void DrawTop(Canvas c)
    {
        int seen = _seen.Count(b => b), caught = _caught.Count(b => b);
        Views.Header(c, App, "图鉴", $"见过 {seen} · 捕获 {caught}");
        var p = c.P;
        int s = Math.Clamp(Sel, 1, _max);
        c.Panel(16, 52, 300, 300, false);
        c.Mon((ushort)s, 0, 0, false, false, 26, 62, 280, 280, maxScale: 3, alpha: _seen[s] ? (byte)255 : (byte)70);
        c.Text($"#{s:000}", 340, 70, 22, p.Muted, bold: true);
        c.Text(Names.Species((ushort)s), 340, 100, 30, p.Ink, bold: true, maxW: 280);
        c.Text(State(s) switch { 2 => "已捕获", 1 => "已见过", _ => "未见过" }, 340, 146, 22, State(s) == 2 ? p.Good : State(s) == 1 ? p.Accent : p.Muted);
        c.Fill(340, 200, 280, 14, p.Chip);
        c.Fill(340, 200, 280f * seen / _max, 14, p.Accent.WithAlpha(120));
        c.Fill(340, 200, 280f * caught / _max, 14, p.Good);
        c.Text($"已捕获 {caught * 100 / Math.Max(1, _max)}%，已见过 {seen * 100 / Math.Max(1, _max)}%", 340, 222, 16, p.Muted);
        c.Paragraph("游戏内另行统计图鉴以解锁奖状和全国图鉴；在此标记种类不会自动解锁全国图鉴。",
            16, 380, 608, 14, p.Muted);
    }
}

/// <summary>One of the game's boxes: its name and wallpaper. Written to the save with Save.</summary>
public sealed class SaveBoxScreen : FieldScreen
{
    private readonly int _box;
    private string _name;
    private int _wallpaper;
    private readonly int _wallpapers;

    public SaveBoxScreen(App app, int box) : base(app)
    {
        _box = box;
        var sav = app.Mover.Save!.Sav;
        _name = app.Mover.Save.BoxName(box);
        _wallpaper = sav is IBoxDetailWallpaper w ? w.GetBoxWallpaper(box) : -1;
        _wallpapers = sav switch
        {
            SAV3 => 16,
            SAV4DP => 16,
            SAV4 or SAV5 => 24,
            _ => 0,
        };
    }

    protected override IReadOnlyList<Field> Fields
    {
        get
        {
            var sav = App.Mover.Save!.Sav;
            var f = new List<Field> { Field.Head($"箱子 {_box + 1}") };
            if (sav is IBoxDetailName)
                f.Add(new("名称", () => _name, () => Ask.Text(App, "箱子名称", _name, 8, n => _name = n)));
            if (_wallpaper >= 0 && _wallpapers > 0)
            {
                f.Add(new("壁纸", () => sav.Generation == 3 && _wallpaper < GameInfo.Strings.wallpapernames.Length ? GameInfo.Strings.wallpapernames[_wallpaper] : $"{_wallpaper + 1} / {_wallpapers}",
                    null, d => _wallpaper = Ask.Cycle(_wallpaper, Math.Sign(d), _wallpapers)));
            }
            return f;
        }
    }

    protected override void Save()
    {
        App.Run("正在保存...", () =>
        {
            App.Mover.EditSave($"box {_box + 1}", s =>
            {
                if (s is IBoxDetailName n)
                    n.SetBoxName(_box, _name);
                if (s is IBoxDetailWallpaper w && _wallpaper >= 0)
                    w.SetBoxWallpaper(_box, _wallpaper);
            });
            return 0;
        }, _ =>
        {
            App.Pop();
            App.Find<BoxScreen>()?.Refresh();
        }, ex => App.Message("未保存", ex.Message));
    }

    protected override void Cancel() => App.Pop();

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, "箱子", App.Mover.Save!.Entry.GameName);
        var p = c.P;
        c.Text(_name, 320, 150, 40, p.Ink, Align.Center, bold: true, maxW: 600);
        if (_wallpaper >= 0)
            c.Text($"壁纸 {_wallpaper + 1}", 320, 210, 20, p.Muted, Align.Center);
    }
}
