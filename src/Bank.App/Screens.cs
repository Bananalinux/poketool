using System.Net;
using PKHeX.Core;
using Rocknixds.Bank.Trade;

namespace Rocknixds.Bank.App;

/// <summary>The first screen: opens the bank and looks for saves, then hands over to the boxes.</summary>
public sealed class LoadingScreen(App app) : Screen(app)
{
    private bool _started;

    public override void Enter()
    {
        if (_started)
            return;
        _started = true;
        App.Run("正在打开银行...", () =>
        {
            App.Load();
            return SaveScanner.Scan(App.Cfg, App.Log);
        }, saves =>
        {
            App.SetSaves(saves);
            App.Replace(new BoxScreen(App));
            var last = saves.FirstOrDefault(s => s.Path == App.Cfg.LastSave);
            if (last is not null)
                App.OpenSave(last, () => App.Find<BoxScreen>()?.Refresh());
        }, ex => App.Message("无法打开银行", ex.Message, () => App.QuitRequested = true));
    }

    public override void Handle(InputEvent e)
    {
        if (e.Kind == InputKind.Quit)
            App.QuitRequested = true;
    }

    public override void DrawTop(Canvas c)
    {
        var p = c.P;
        c.Fill(0, 0, Canvas.W, Canvas.H, p.Bg);
        c.Fill(220, 170, 24, 24, p.Red);
        c.Text("Poketool", 256, 160, 40, p.Ink, bold: true);
        c.Text("银行 · 编辑 · 交换", 256, 206, 24, p.Muted);
        c.Text("宝可梦银行、存档编辑、合法性检查与联机交换", 320, 300, 16, p.Muted, Align.Center);
    }

    public override void DrawBottom(Canvas c) { }
}

/// <summary>The list of game saves found on the card.</summary>
public sealed class SavePickerScreen(App app) : Screen(app)
{
    private const float RowH = 66, ListY = 50;
    private const int Visible = 5;
    private int _sel, _scroll;
    private float _touchY = -1;
    private int _touchRow = -1;
    private bool _swiped;
    private readonly List<(RectF R, Action A)> _touch = [];

    public override void Enter()
    {
        if (!App.SavesScanned)
            App.ScanSaves();
        else
            App.RefreshOpenSaveEntry();
        var open = App.Mover?.Save?.Path;
        var i = App.Saves.FindIndex(s => s.Path == open);
        if (i >= 0)
            _sel = i;
    }

    private void Open()
    {
        if (App.Saves.Count == 0)
            return;
        var e = App.Saves[_sel];
        App.OpenSave(e, () =>
        {
            App.Pop();
            App.Find<BoxScreen>()?.Refresh();
            App.ShowToast($"已在左侧打开 {e.GameName}（{e.Trainer}）。");
        });
    }

    public override void Handle(InputEvent e)
    {
        int n = App.Saves.Count;
        if (e.Kind == InputKind.TouchDown)
        {
            foreach (var (r, a) in _touch)
            {
                if (r.Contains(e.X, e.Y))
                {
                    a();
                    return;
                }
            }
            _touchY = e.Y;
            _swiped = false;
            _touchRow = e.Y >= ListY && e.Y < ListY + Visible * RowH ? _scroll + (int)((e.Y - ListY) / RowH) : -1;
            return;
        }
        if (e.Kind == InputKind.TouchMove && _touchY >= 0)
        {
            float dy = e.Y - _touchY;
            if (MathF.Abs(dy) > RowH * 0.6f)
            {
                _scroll = Math.Clamp(_scroll - Math.Sign(dy), 0, Math.Max(0, n - Visible));
                _touchY = e.Y;
                _swiped = true;
            }
            return;
        }
        if (e.Kind == InputKind.TouchUp)
        {
            if (!_swiped && _touchRow >= 0 && _touchRow < n)
            {
                int row = _scroll + (int)((e.Y - ListY) / RowH);
                if (row == _touchRow)
                {
                    _sel = row;
                    Open();
                }
            }
            _touchY = -1;
            return;
        }
        if (e.Is(Btn.Up) && n > 0) _sel = (_sel - 1 + n) % n;
        else if (e.Is(Btn.Down) && n > 0) _sel = (_sel + 1) % n;
        else if (e.Is(Btn.L)) _sel = Math.Max(0, _sel - Visible);
        else if (e.Is(Btn.R)) _sel = Math.Min(Math.Max(0, n - 1), _sel + Visible);
        else if (e.Pressed(Btn.A)) Open();
        else if (e.Pressed(Btn.B) || e.Pressed(Btn.Select)) App.Pop();
        else if (e.Pressed(Btn.X)) App.ScanSaves(() => _sel = 0);
        else if (e.Kind == InputKind.Quit) App.QuitRequested = true;
        if (_sel < _scroll) _scroll = _sel;
        if (_sel >= _scroll + Visible) _scroll = _sel - Visible + 1;
    }

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, "游戏存档");
        var p = c.P;
        if (App.Saves.Count == 0)
        {
            c.Text(App.SavesScanned ? "未找到游戏存档" : "正在搜索游戏存档...", 320, 140, 26, p.Ink, Align.Center, bold: true);
            c.Paragraph("搜索目录：" + string.Join("、", App.Cfg.SaveFolders) +
                        " 及其子目录，支持 DraStic 的 .dsv、melonDS 与 GBA 模拟器的 .sav，以及 RetroArch 的 .srm。请先在游戏中存档一次，然后按 X 重新搜索。", 70, 200, 500, 17, p.Muted);
            return;
        }
        Views.SaveDetails(c, App, App.Saves[Math.Clamp(_sel, 0, App.Saves.Count - 1)], null);
    }

    public override void DrawBottom(Canvas c)
    {
        var p = c.P;
        _touch.Clear();
        c.Fill(0, 0, Canvas.W, 44, p.Band);
        c.Text("选择游戏", 16, 11, 20, p.Ink, bold: true);
        c.Text($"找到 {App.Saves.Count} 个", 624, 13, 16, p.Muted, Align.Right);
        var open = App.Mover?.Save?.Path;
        for (int i = 0; i < Visible && _scroll + i < App.Saves.Count; i++)
        {
            int idx = _scroll + i;
            var e = App.Saves[idx];
            float y = ListY + i * RowH;
            bool sel = idx == _sel;
            c.Box(8, y + 2, 600, RowH - 6, sel ? p.Band : p.Body, sel ? p.Edge : p.Rule, 2);
            c.Fill(10, y + 4, 8, RowH - 10, Views.GameColor(e.Version));
            c.Text(e.GameName, 30, y + 9, 19, p.Ink, bold: true, maxW: 300);
            c.Text(string.Join(" · ", new[] { e.Trainer, e.PlayTime, $"箱中 {e.Pokemon} 只" }.Where(t => t.Length > 0)), 30, y + 35, 14, p.Muted, maxW: 330);
            c.Text(e.FileTitle, 596, y + 11, 13, p.Muted, Align.Right, maxW: 250);
            if (e.Path == open)
                c.Tag("已打开", 596 - c.Measure("已打开", 12, true) - 10, y + 34, p.Good, 12);
        }
        // scroll bar
        if (App.Saves.Count > Visible)
        {
            float h = Visible * RowH, th = h * Visible / App.Saves.Count;
            float ty = ListY + (h - th) * _scroll / Math.Max(1, App.Saves.Count - Visible);
            c.Fill(618, ListY, 8, h, p.Chip);
            c.Fill(618, ty, 8, th, p.Line);
        }
        _touch.Add((c.Button("重新搜索", 8, 392, 196, 40, false, size: 16), () => App.ScanSaves(() => _sel = 0)));
        _touch.Add((c.Button("返回", 214, 392, 120, 40, false, size: 16), App.Pop));
        float x = 8;
        x += c.Hint("A", "打开", x, 446);
        x += c.Hint("B", "返回", x, 446);
        c.Hint("X", "重新搜索", x, 446);
    }
}

public static class MainMenu
{
    public static void Show(App app)
    {
        app.Menu("菜单",
        [
            new("选择游戏存档", () => app.Push(new SavePickerScreen(app)), app.Trade is null),
            new("编辑存档：训练家、背包、图鉴", () => SaveEditMenu(app), app.Trade is null && app.Mover.Save is not null),
            new("与其他掌机交换", () => app.Push(new TradeMenuScreen(app)), app.Trade is null),
            new("从 import 文件夹导入文件", () =>
            {
                var notes = app.Bank.ImportDropped(app.History);
                app.Find<BoxScreen>()?.Refresh();
                app.Message("导入", notes.Count == 0 ? $"没有可导入的文件。请将 PKHeX 文件（.pk1 至 .pk9）放入 {app.Cfg.ImportFolder}。" : string.Join("\n", notes.Take(8)));
            }),
            new("设置", () => app.Push(new SettingsScreen(app))),
            new("关于", () => app.Push(new AboutScreen(app))),
            new("退出", () => app.QuitRequested = true),
            new("关闭", () => { }),
        ], cancelIndex: 7);
    }

    /// <summary>The open game's own data: each is edited on a copy and written with its Save.</summary>
    public static void SaveEditMenu(App app)
    {
        var save = app.Mover.Save;
        if (save is null)
            return;
        app.Menu(save.Entry.GameName,
        [
            new("训练家：名字、ID、金钱、时长、徽章", () => app.Push(new TrainerScreen(app))),
            new("背包：道具", () => app.Push(new BagScreen(app)), save.Sav.Inventory.Pouches.Count > 0),
            new("图鉴：见过与捕获", () => app.Push(new DexScreen(app)), save.Sav.HasPokeDex),
            new("关闭", () => { }),
        ], cancelIndex: 3);
    }
}

public sealed class SettingsScreen(App app) : Screen(app)
{
    private int _sel;
    private readonly List<RectF> _rows = [];

    private static readonly string[] Languages = ["en", "ja", "fr", "it", "de", "es", "ko", "zh-Hans", "zh-Hant"];

    private (string Label, string Value, string Help, Action Change)[] Items
    {
        get
        {
            var c = App.Cfg;
            return
            [
                ("配色主题", c.Palette switch { "dark" => "深色", "light" => "浅色", _ => "跟随系统菜单" },
                    "跟随系统菜单：使用 ROCKNIXDS Pixel 浅色主题时为浅色，其余情况为深色。",
                    () =>
                    {
                        c.Palette = c.Palette switch { "auto" => "dark", "dark" => "light", _ => "auto" };
                        App.ApplyPalette();
                    }),
                ("通信进化", c.TradeEvolutions ? "开启" : "关闭",
                    "勇基拉、豪力、隆隆石、鬼斯通、携带道具通信进化以及盖盖虫与小嘴蜗在交换到达时会按游戏规则进化。携带不变之石可阻止进化。",
                    () => c.TradeEvolutions = !c.TradeEvolutions),
                ("不合法宝可梦写入存档", c.BlockIllegalIntoSaves ? "禁止" : "先询问",
                    "将未通过 PKHeX 合法性检查的宝可梦放入游戏存档时：先询问或始终禁止。从存档移出宝可梦始终允许。",
                    () => c.BlockIllegalIntoSaves = !c.BlockIllegalIntoSaves),
                ("交换不合法宝可梦", c.BlockIllegalTrades ? "禁止" : "先询问",
                    "接受对方未通过合法性检查的宝可梦时：先询问或始终禁止。",
                    () => c.BlockIllegalTrades = !c.BlockIllegalTrades),
                ("交换时显示的名字", c.EffectiveTrainerName,
                    "对方在房间列表和交换界面中看到的名字。",
                    () => App.Push(new KeyboardScreen(App, "交换时显示的名字", KeyboardScreen.Kind.Text, c.EffectiveTrainerName, 16, name =>
                    {
                        c.TrainerName = name;
                        App.TrySaveConfig();
                    }))),
                ("宝可梦、招式与道具语言", c.Language,
                    "PKHeX 名称语言：en, ja, fr, it, de, es, ko, zh-Hans, zh-Hant。",
                    () =>
                    {
                        var i = Array.IndexOf(Languages, c.Language);
                        c.Language = Languages[(i + 1) % Languages.Length];
                        Names.SetLanguage(c.Language);
                    }),
                ("互换 A 与 B 键", c.SwapAB ? "开启" : "关闭",
                    "适用于按键布局相反的手柄。下次启动时生效。",
                    () => c.SwapAB = !c.SwapAB),
            ];
        }
    }

    public override void Handle(InputEvent e)
    {
        var items = Items;
        if (e.Kind == InputKind.TouchUp)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Contains(e.X, e.Y))
                {
                    _sel = i;
                    Change(items[i]);
                    return;
                }
            }
            if (e.Y > 420)
                App.Pop();
            return;
        }
        if (e.Is(Btn.Up)) _sel = (_sel - 1 + items.Length) % items.Length;
        else if (e.Is(Btn.Down)) _sel = (_sel + 1) % items.Length;
        else if (e.Pressed(Btn.A) || e.Is(Btn.Right) || e.Is(Btn.Left)) Change(items[_sel]);
        else if (e.Pressed(Btn.B)) App.Pop();
        else if (e.Kind == InputKind.Quit) App.QuitRequested = true;
    }

    private void Change((string Label, string Value, string Help, Action Change) item)
    {
        item.Change();
        App.TrySaveConfig();
    }

    public override void Leave() => App.TrySaveConfig();

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, "设置");
        var p = c.P;
        var item = Items[_sel];
        c.Text(item.Label, 32, 80, 24, p.Ink, bold: true, maxW: 576);
        c.Text(item.Value, 32, 120, 20, p.Accent, maxW: 576);
        c.Paragraph(item.Help, 32, 170, 576, 17, p.Muted);
        c.Paragraph($"配置文件：{App.Cfg.ConfigPath}", 32, 400, 576, 14, p.Muted);
    }

    public override void DrawBottom(Canvas c)
    {
        var p = c.P;
        _rows.Clear();
        var items = Items;
        for (int i = 0; i < items.Length; i++)
        {
            float y = 10 + i * 56;
            bool sel = i == _sel;
            c.Box(8, y, 624, 50, sel ? p.Band : p.Body, sel ? p.Edge : p.Rule, 2);
            c.Text(items[i].Label, 22, y + 14, 17, p.Ink, bold: sel, maxW: 400);
            c.Text(items[i].Value, 618, y + 14, 17, sel ? p.Accent : p.Muted, Align.Right, maxW: 190);
            _rows.Add(new RectF(8, y, 624, 50));
        }
        float x = 8;
        x += c.Hint("A", "更改", x, 446);
        c.Hint("B", "返回", x, 446);
    }
}

public sealed class AboutScreen(App app) : Screen(app)
{
    public override void Handle(InputEvent e)
    {
        if (e.Pressed(Btn.B) || e.Pressed(Btn.A) || e.Kind == InputKind.TouchUp)
            App.Pop();
        else if (e.Kind == InputKind.Quit)
            App.QuitRequested = true;
    }

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, "关于");
        var p = c.P;
        c.Text("Poketool", 32, 64, 28, p.Ink, bold: true);
        c.Text($"版本 {typeof(App).Assembly.GetName().Version?.ToString(3)}", 32, 104, 18, p.Muted);
        float y = 150;
        Line("PKHeX.Core", typeof(PKM).Assembly.GetName().Version?.ToString(3) ?? "?");
        Line("SDL", $"{Sdl.Version} ({Sdl.VideoDriver})");
        Line("手柄", Program.PadDescription);
        Line("银行", $"{App.Bank.Count} 只宝可梦，{App.Bank.BoxCount} 个箱子");
        Line("数据目录", App.Cfg.DataFolder);
        Line("网络", string.Join(", ", Network.LocalAddresses().DefaultIfEmpty("未连接")));

        void Line(string label, string value)
        {
            c.Text(label, 32, y, 16, p.Muted);
            c.Text(value, 160, y, 16, p.Ink, maxW: 450);
            y += 30;
        }
    }

    public override void DrawBottom(Canvas c)
    {
        var p = c.P;
        c.Paragraph(
            "存档读写、跨世代转换与合法性检查由 Kaphotics 及 PKHeX 贡献者的 PKHeX.Core（GPL-3.0）提供，本应用同样采用 GPL-3.0 协议。宝可梦箱子图标来自 PKHeX。字体：Pixelify Sans（SIL Open Font License）。\n\n" +
            "ROCKNIXDS 不支持盗版：请仅使用从自有正版卡带提取的游戏。Pokémon、Nintendo 等名称为各自所有者的商标；本同人项目与官方无关。使用条款见 ROCKNIXDS 仓库中的 LEGAL.md。\n\n" +
            "每次会话中首次修改存档时会自动备份（位于数据目录的 backups 文件夹），所有移动、编辑、导入与交换操作均会记录到 history.log。Poketool 原名 ROCKNIXDS Bank & Trade。",
            24, 24, 592, 16, p.Ink);
        c.Hint("B", "返回", 8, 446);
    }
}

/// <summary>An on-screen keyboard on the bottom screen, the text on the top one.</summary>
public sealed class KeyboardScreen : Screen
{
    public enum Kind { Code, Address, Text, Number }

    private readonly string _title;
    private readonly Kind _kind;
    private readonly int _max;
    private readonly Action<string> _done;
    private readonly Action? _cancel;
    private string _text;
    private int _row, _col;
    private bool _lower;
    private readonly List<(RectF R, string Key)> _hit = [];

    public KeyboardScreen(App app, string title, Kind kind, string initial, int max, Action<string> done, Action? cancel = null) : base(app)
    {
        _title = title;
        _kind = kind;
        _text = initial;
        _max = max;
        _done = done;
        _cancel = cancel;
    }

    private string[][] Rows => _kind switch
    {
        Kind.Code =>
        [
            // ShareCode.Alphabet: no 0/O, 1/I, and none of B, S, Z (G, 5, 2 in the pixel font)
            ["A", "C", "D", "E", "F", "G", "H", "J"],
            ["K", "L", "M", "N", "P", "Q", "R", "T"],
            ["U", "V", "W", "X", "Y", "2", "3", "4"],
            ["5", "6", "7", "8", "9"],
            ["Del", "OK"],
        ],
        Kind.Number =>
        [
            ["1", "2", "3"],
            ["4", "5", "6"],
            ["7", "8", "9"],
            ["0"],
            ["Del", "OK"],
        ],
        Kind.Address =>
        [
            ["1", "2", "3"],
            ["4", "5", "6"],
            ["7", "8", "9"],
            [".", "0", ":"],
            ["Del", "OK"],
        ],
        _ =>
        [
            ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"],
            (_lower ? "qwertyuiop" : "QWERTYUIOP").Select(ch => ch.ToString()).ToArray(),
            (_lower ? "asdfghjkl'" : "ASDFGHJKL'").Select(ch => ch.ToString()).ToArray(),
            (_lower ? "zxcvbnm-._" : "ZXCVBNM-._").Select(ch => ch.ToString()).ToArray(),
            ["Shift", "Space", "Del", "OK"],
        ],
    };

    private void Press(string key)
    {
        switch (key)
        {
            case "Del":
                if (_text.Length > 0)
                    _text = _text[..^1];
                break;
            case "OK":
                Finish();
                break;
            case "Shift":
                _lower = !_lower;
                break;
            case "Space":
                Type(" ");
                break;
            default:
                Type(key);
                break;
        }
    }

    private void Type(string s)
    {
        foreach (var ch in s)
        {
            if (_text.Length >= _max)
                return;
            var c = _kind == Kind.Code ? char.ToUpperInvariant(ch) : ch;
            bool ok = _kind switch
            {
                Kind.Code => ShareCode.Alphabet.Contains(c),
                Kind.Address => char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or '-',
                Kind.Number => char.IsAsciiDigit(c),
                _ => !char.IsControl(c),
            };
            if (ok)
                _text += c;
        }
    }

    private void Finish()
    {
        var t = _text.Trim();
        if (_kind == Kind.Code && !ShareCode.IsComplete(t))
        {
            App.ShowToast($"房间码共有 {ShareCode.Length} 位。", true);
            return;
        }
        if (t.Length == 0)
            return;
        App.Pop();
        _done(t);
    }

    public override void Enter() => Sdl.StartTextInput();
    public override void Leave() => Sdl.StopTextInput();

    public override void Handle(InputEvent e)
    {
        var rows = Rows;
        if (e.Kind == InputKind.Text)
        {
            Type(e.Text!);
            return;
        }
        if (e.Kind == InputKind.TouchUp)
        {
            foreach (var (r, k) in _hit)
            {
                if (r.Contains(e.X, e.Y))
                {
                    Press(k);
                    return;
                }
            }
            return;
        }
        if (e.Is(Btn.Up)) _row = (_row - 1 + rows.Length) % rows.Length;
        else if (e.Is(Btn.Down)) _row = (_row + 1) % rows.Length;
        else if (e.Is(Btn.Left)) _col--;
        else if (e.Is(Btn.Right)) _col++;
        else if (e.Pressed(Btn.A)) Press(rows[_row][Math.Clamp(_col, 0, rows[_row].Length - 1)]);
        else if (e.Is(Btn.B) || e.Is(Btn.Select))
        {
            if (_text.Length > 0)
                _text = _text[..^1];
            else if (e.Pressed(Btn.B))
            {
                App.Pop();
                _cancel?.Invoke();
            }
        }
        else if (e.Pressed(Btn.Start)) Finish();
        else if (e.Pressed(Btn.Y) && _kind == Kind.Text) _lower = !_lower;
        else if (e.Kind == InputKind.Quit) App.QuitRequested = true;
        _col = (_col % rows[_row].Length + rows[_row].Length) % rows[_row].Length;
    }

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, _title);
        var p = c.P;
        c.Box(40, 150, 560, 90, p.Chip, p.Edge, 2);
        var shown = _kind == Kind.Code ? ShareCode.Pretty(_text) : _text;
        float w = c.Text(shown, 320, 170, 44, p.Ink, Align.Center, bold: true, maxW: 520);
        if ((App.Now / 450) % 2 == 0)
            c.Fill(320 + w / 2 + 4, 170, 4, 48, p.Edge);
        string hint = _kind switch
        {
            Kind.Code => "房主显示的 6 位字母与数字房间码。",
            Kind.Address => "房主地址，例如 192.168.1.23（非默认端口请在冒号后输入端口号）。",
            Kind.Number => "输入数字。按 START 或确定提交；按 B 删除一位，为空时返回。",
            _ => $"最多 {_max} 个字符。",
        };
        c.Paragraph(hint, 60, 270, 520, 17, p.Muted);
    }

    public override bool Animating => true;

    public override void DrawBottom(Canvas c)
    {
        var p = c.P;
        _hit.Clear();
        var rows = Rows;
        float top = 14, h = 62, gap = 8;
        for (int r = 0; r < rows.Length; r++)
        {
            var keys = rows[r];
            float kw = (624 - (keys.Length - 1) * gap) / keys.Length;
            for (int k = 0; k < keys.Length; k++)
            {
                float x = 8 + k * (kw + gap), y = top + r * (h + gap);
                bool sel = r == _row && k == _col;
                var key = keys[k];
                c.Box(x, y, kw, h, sel ? p.Band : p.KeyBg, sel ? p.Edge : p.Rule, 2);
                var label = key switch { "Shift" => _lower ? "ABC" : "abc", "Del" => "退格", "Space" => "空格", "OK" => "确定", _ => key };
                c.Text(label, x + kw / 2, y + h / 2 - 13, key.Length > 1 ? 20 : 26, key == "OK" ? p.Good : p.KeyInk, Align.Center, bold: true);
                _hit.Add((new RectF(x, y, kw, h), key));
            }
        }
        float hx = 8;
        hx += c.Hint("A", "输入", hx, 446);
        hx += c.Hint("B", "删除", hx, 446);
        c.Hint("START", "确定", hx, 446);
    }
}

public sealed class TradeMenuScreen(App app) : Screen(app)
{
    private int _sel;
    private readonly List<RectF> _hit = [];

    private static readonly (string Label, string Sub)[] Items =
    [
        ("开设大厅", "展示你提供的宝可梦与想要换取的宝可梦"),
        ("开设私密房间", "显示地址和房间码，供对方加入"),
        ("加入大厅或房间", "查看当前局域网中开放的交换"),
        ("返回", ""),
    ];

    private void Choose(int i)
    {
        switch (i)
        {
            case 0:
                LobbyFlow.Start(App);
                break;
            case 1:
                App.Push(new TradeHostScreen(App));
                break;
            case 2:
                App.Push(new TradeJoinScreen(App));
                break;
            default:
                App.Pop();
                break;
        }
    }

    public override void Handle(InputEvent e)
    {
        if (e.Kind == InputKind.TouchUp)
        {
            for (int i = 0; i < _hit.Count; i++)
            {
                if (_hit[i].Contains(e.X, e.Y))
                {
                    Choose(i);
                    return;
                }
            }
            return;
        }
        if (e.Is(Btn.Up)) _sel = (_sel + Items.Length - 1) % Items.Length;
        else if (e.Is(Btn.Down)) _sel = (_sel + 1) % Items.Length;
        else if (e.Pressed(Btn.A)) Choose(_sel);
        else if (e.Pressed(Btn.B)) App.Pop();
        else if (e.Kind == InputKind.Quit) App.QuitRequested = true;
    }

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, "交换");
        var p = c.P;
        c.Text("与其他掌机交换", 32, 64, 26, p.Ink, bold: true);
        c.Paragraph("两台掌机需连接同一 Wi-Fi。开设大厅可展示你提供的宝可梦及想要的宝可梦，局域网内所有人都能在列表中看到；也可开设私密房间并将房间码告诉对方。双方各提供一只宝可梦，经 PKHeX 检查后双方同意即可成交，收到的宝可梦将存入银行。", 32, 110, 576, 17, p.Muted);
        var ips = Network.LocalAddresses();
        c.Text("本机", 32, 330, 16, p.Muted);
        c.Text(App.Cfg.EffectiveTrainerName, 180, 330, 17, p.Ink, maxW: 420);
        c.Text("地址", 32, 360, 16, p.Muted);
        c.Text(ips.Count > 0 ? string.Join(", ", ips) : "无网络，请先在 ROCKNIX 网络设置中连接 Wi-Fi。", 180, 360, 17,
            ips.Count > 0 ? p.Ink : p.Bad, maxW: 420);
    }

    public override void DrawBottom(Canvas c)
    {
        var p = c.P;
        _hit.Clear();
        for (int i = 0; i < Items.Length; i++)
        {
            bool back = i == Items.Length - 1;
            float y = 16 + i * 96;
            var r = c.Button("", 40, y, 560, back ? 56 : 84, i == _sel);
            c.Text(Items[i].Label, 320, y + (back ? 16 : 14), 22, p.Ink, Align.Center, bold: true);
            if (Items[i].Sub.Length > 0)
                c.Text(Items[i].Sub, 320, y + 50, 15, p.Muted, Align.Center);
            _hit.Add(r);
        }
    }
}

public sealed class TradeHostScreen(App app) : Screen(app)
{
    private TradeHost? _host;
    private readonly List<(RectF R, Action A)> _hit = [];

    public override void Enter()
    {
        if (_host is null)
            Start();
    }

    private void Start()
    {
        _host?.Dispose();
        _host = new TradeHost(App.Cfg, App.Identity);
        _host.Start();
        WriteCodeFile();
    }

    private void NewCode()
    {
        _host?.NewCode();
        WriteCodeFile();
    }

    private string? _codeWritten;

    // scripted runs (two instances trading for the screenshots): tell the joining script the code
    private void WriteCodeFile()
    {
        if (_host is null || _codeWritten == _host.Code)
            return;
        _codeWritten = _host.Code;
        if (Environment.GetEnvironmentVariable("ROCKNIXDS_BANK_CODE_FILE") is { Length: > 0 } codeFile)
            File.WriteAllText(codeFile, _host.Code);
    }

    public override void Leave()
    {
        if (App.Trade is null || _host?.Channel is null)
            _host?.Dispose();
    }

    public override void Update()
    {
        WriteCodeFile();
        if (_host?.Channel is { } ch)
        {
            var session = new TradeSession(ch, App.Cfg, isHost: true);
            App.Trade = new TradeController(App, session);
            _host = null;
            App.PopToRoot();
            App.ShowToast("已连接。按 A 选择要提供的宝可梦。");
        }
    }

    public override void Handle(InputEvent e)
    {
        if (e.Kind == InputKind.TouchUp)
        {
            foreach (var (r, a) in _hit)
            {
                if (r.Contains(e.X, e.Y))
                    a();
            }
            return;
        }
        if (e.Pressed(Btn.B)) App.Pop();
        else if (e.Pressed(Btn.X)) NewCode();
        else if (e.Kind == InputKind.Quit) App.QuitRequested = true;
    }

    public override bool Animating => true;

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, "交换房间已开启", $"ID {App.Identity.Id}");
        var p = c.P;
        if (_host is null)
            return;
        c.Text("房间码", 320, 62, 18, p.Muted, Align.Center);
        c.Text(ShareCode.Pretty(_host.Code), 320, 86, 72, p.Ink, Align.Center, bold: true);
        var ips = Network.LocalAddresses();
        c.Text("地址", 320, 196, 18, p.Muted, Align.Center);
        if (ips.Count == 0)
        {
            c.Text("无网络：请先连接 Wi-Fi", 320, 222, 24, p.Bad, Align.Center);
        }
        else
        {
            var port = _host.Port == 47900 ? "" : $":{_host.Port}";
            for (int i = 0; i < Math.Min(2, ips.Count); i++)
                c.Text(ips[i] + port, 320, 222 + i * 44, i == 0 ? 40 : 24, i == 0 ? p.Ink : p.Muted, Align.Center, bold: i == 0);
        }
        c.Text(App.Cfg.EffectiveTrainerName, 320, 330, 18, p.Muted, Align.Center);
        var status = _host.Status;
        c.Paragraph(status, 60, 380, 520, 17, _host.Failed ? p.Bad : p.Ink, 3);
        if (!_host.Failed)
        {
            int dots = (int)(App.Now / 400 % 4);
            for (int i = 0; i < 3; i++)
                c.Fill(296 + i * 18, 450, 10, 10, i < dots ? p.Edge : p.Rule);
        }
    }

    public override void DrawBottom(Canvas c)
    {
        var p = c.P;
        _hit.Clear();
        c.Paragraph("在另一台掌机上进入：交换 > 加入大厅或房间，在列表中选择本房间并输入房间码。若不在列表中（跨网段或 VPN），请手动输入地址。", 32, 32, 576, 18, p.Ink);
        c.Paragraph("只有持有房间码的设备才能连接，且无法从网络流量中推算房间码。" +
                    $"同一地址输错 {TradeHost.MaxWrongPerAddress} 次将被封禁，累计输错 {TradeHost.MaxWrongPerCode} 次后房间码会自动更换。" +
                    $"对方在你的名字旁看到的本机 ID：{App.Identity.Id}。", 32, 170, 576, 15, p.Muted);
        _hit.Add((c.Button("更换房间码", 32, 330, 270, 56, false), NewCode));
        _hit.Add((c.Button("关闭房间", 338, 330, 270, 56, false), App.Pop));
        float x = 8;
        x += c.Hint("X", "换码", x, 446);
        c.Hint("B", "关闭", x, 446);
    }
}

/// <summary>
/// The lobbies and rooms open on this network. A lobby shows what its host trades away and what it wants for it; an
/// open lobby is joined with one tap, the rest need their host's code.
/// </summary>
public sealed class TradeJoinScreen(App app) : Screen(app)
{
    private const int Visible = 5;
    private const float RowH = 64, ListY = 50;
    private readonly RoomFinder _finder = new();
    private bool _started;
    private int _sel, _scroll;
    private readonly List<(RectF R, int Index)> _hit = [];
    private RectF _back;
    private string? _error;
    private HashSet<ushort> _owned = [];

    public override void Enter()
    {
        if (_started)
            return;
        _started = true;
        _finder.Start(App.Cfg.TradePort);
        _owned = OwnedSpecies(App);
    }

    /// <summary>The species in the bank and the open game's boxes: a lobby that wants one of them is marked.</summary>
    internal static HashSet<ushort> OwnedSpecies(App app)
    {
        var set = new HashSet<ushort>(app.Bank.All().Where(x => !x.Pk.IsEgg).Select(x => x.Pk.Species));
        if (app.Mover.Save is { } save)
        {
            for (int b = 0; b < save.BoxCount; b++)
            {
                for (int i = 0; i < save.SlotsPerBox; i++)
                {
                    if (save.Get(b, i) is { IsEgg: false } pk)
                        set.Add(pk.Species);
                }
            }
        }
        return set;
    }

    // lobbies first (open ones first), then private rooms
    private List<FoundRoom> Rooms => _finder.Rooms
        .OrderBy(r => r.Lobby is null ? 2 : r.Lobby.Open ? 0 : 1).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private void Choose(int i)
    {
        var rooms = Rooms;
        if (i < rooms.Count)
        {
            var r = rooms[i];
            void Go()
            {
                if (r.Lobby is { Open: true, Code: { } code } open)
                    Connect(r.Address, r.Port, code, open, r.Key, r.Name);
                else
                    AskCode(r.Address, r.Port, r.Name, r.Lobby, r.Key);
            }
            var warning = r.Imitated
                ? $"局域网内有两台掌机以相同 ID 广播 {r.Name}：其中一台在冒充另一台。连接时会校验真伪，仅在确认无误时继续。"
                : App.Trainers.TrustOf(r.Key, r.Name) == Trust.Impostor
                    ? $"你曾与名为 {r.Name} 的掌机交换过，但当前这台并非同一设备（ID 为 {r.Id}），可能是同名用户。"
                    : null;
            if (warning is null)
                Go();
            else
                App.Confirm("注意", warning, "仍要加入", Go);
        }
        else
        {
            App.Push(new KeyboardScreen(App, "房主地址", KeyboardScreen.Kind.Address, App.Cfg.LastTradeAddress, 40, addr =>
            {
                var (host, port) = ParseAddress(addr, App.Cfg.TradePort);
                App.Cfg.LastTradeAddress = addr;
                App.TrySaveConfig();
                AskCode(host, port, host, null, null);
            }));
        }
    }

    private static (string Host, int Port) ParseAddress(string addr, int defaultPort)
    {
        var a = addr.Trim();
        int colon = a.LastIndexOf(':');
        if (colon > 0 && a.IndexOf(':') == colon && int.TryParse(a[(colon + 1)..], out var port) && port is > 0 and < 65536)
            return (a[..colon], port);
        return (a, defaultPort);
    }

    private void AskCode(string host, int port, string name, LobbyListing? lobby, byte[]? key) =>
        App.Push(new KeyboardScreen(App, $"{name} 的房间码", KeyboardScreen.Kind.Code, "", ShareCode.Length,
            code => Connect(host, port, code, lobby, key, name)));

    /// <summary>Connects; <paramref name="key"/> is the ID the room was announced with, which the host must prove it
    /// holds (null for a typed address: then whatever answers there is shown with its own ID).</summary>
    private void Connect(string host, int port, string code, LobbyListing? lobby, byte[]? key, string name)
    {
        _error = null;
        App.Run($"正在连接到 {name}...",
            () => TradeClient.ConnectAsync(host, port, code, App.Identity, App.Cfg.EffectiveTrainerName, key).GetAwaiter().GetResult(),
            ch => App.Push(new AdmissionScreen(App, ch, name, lobby, () => _finder.Dispose())),
            ex =>
        {
            _error = ex switch
            {
                ImpostorException imp => imp.Message,
                WrongCodeException => "房间码错误，请核对房主屏幕后重试。",
                TradeRefusedException r => r.Message,
                IOException io => io.Message,
                OperationCanceledException => "房主超时未响应。",
                _ => ex.Message,
            };
            App.Message("无法加入", _error);
        });
    }

    public override void Handle(InputEvent e)
    {
        int n = Rooms.Count + 1;
        if (e.Kind == InputKind.TouchUp)
        {
            if (_back.Contains(e.X, e.Y))
            {
                Close();
                return;
            }
            foreach (var (r, i) in _hit)
            {
                if (r.Contains(e.X, e.Y))
                {
                    _sel = i;
                    Choose(i);
                    return;
                }
            }
            return;
        }
        if (e.Is(Btn.Up)) _sel = (_sel - 1 + n) % n;
        else if (e.Is(Btn.Down)) _sel = (_sel + 1) % n;
        else if (e.Is(Btn.L)) _sel = Math.Max(0, _sel - Visible);
        else if (e.Is(Btn.R)) _sel = Math.Min(n - 1, _sel + Visible);
        else if (e.Pressed(Btn.A)) Choose(Math.Min(_sel, n - 1));
        else if (e.Pressed(Btn.B)) Close();
        else if (e.Kind == InputKind.Quit) App.QuitRequested = true;
    }

    private void Close()
    {
        _finder.Dispose();
        App.Pop();
    }

    public override bool Animating => true;

    public override void DrawTop(Canvas c)
    {
        Views.Header(c, App, "加入大厅或房间");
        var p = c.P;
        var rooms = Rooms;
        if (_sel < rooms.Count && rooms[_sel] is { Lobby: { } l } room)
        {
            // the selected lobby, large: what's offered, what's wanted
            c.Text($"{room.Name} 的大厅", 320, 54, 20, p.Ink, Align.Center, bold: true, maxW: 600);
            c.Panel(32, 86, 250, 210, false);
            c.Mon(l.Species, l.Form, l.Gender, l.Shiny, false, 40, 92, 234, 150, 2);
            c.Text($"{l.OfferName}{(l.Shiny ? " ★" : "")}", 157, 246, 19, p.Ink, Align.Center, bold: true, maxW: 236);
            c.Text($"Lv.{l.Level} · 第 {l.Format} 世代", 157, 270, 15, p.Muted, Align.Center);
            c.Icon(Icons.Right, 300, 178, 4, p.Edge);
            c.Panel(358, 86, 250, 210, false);
            if (l.Want == 0)
                c.Text("任意宝可梦", 483, 170, 22, p.Muted, Align.Center, bold: true);
            else
                c.Mon(l.Want, 0, 0, false, false, 366, 92, 234, 150, 2);
            c.Text(l.Want == 0 ? "接受任意报价" : l.WantName, 483, 246, 19, p.Ink, Align.Center, bold: true, maxW: 236);
            c.Text(l.Want != 0 && _owned.Contains(l.Want) ? "你已拥有" : l.Want == 0 ? "" : "你未拥有", 483, 270, 15,
                l.Want != 0 && _owned.Contains(l.Want) ? p.Good : p.Muted, Align.Center);
            c.Paragraph(l.Open
                    ? "公开大厅：按 A 申请加入，由房主决定是否放行。列表信息由房主掌机签名，连接时会校验身份并核对实际提供的宝可梦，双方同意后才会成交。"
                    : "此大厅需要输入房主的房间码才能加入。",
                32, 316, 576, 15, p.Muted);
            c.Text($"{room.Address}{(room.Port == App.Cfg.TradePort ? "" : $":{room.Port}")} · ID {room.Id} · {App.Trainers.Describe(room.Key, room.Name)}",
                32, 420, 15, room.Imitated || App.Trainers.TrustOf(room.Key, room.Name) == Trust.Impostor ? p.Bad : p.Muted, maxW: 576);
            return;
        }
        c.Paragraph("大厅会展示房主提供的宝可梦及想要的宝可梦，公开大厅可直接申请加入；私密房间需要输入房主屏幕上的房间码。看不到房间？请确保两台掌机连接同一 Wi-Fi，或手动输入房主地址。", 32, 70, 576, 17, p.Muted);
        if (_finder.Error is { } err)
            c.Paragraph(err, 32, 230, 576, 16, p.Bad);
        var ips = Network.LocalAddresses();
        c.Text("本机：" + (ips.Count > 0 ? ips[0] : "无网络"), 32, 420, 16, ips.Count > 0 ? p.Muted : p.Bad);
    }

    /// <summary>"Jorre · ID 4F2A-9C1B · Known · 3 trades", red when it's a copy or not who it claims to be.</summary>
    private void TrustLine(Canvas c, FoundRoom r, float x, float y, float maxW, string prefix = "")
    {
        var p = c.P;
        var trust = App.Trainers.TrustOf(r.Key, r.Name);
        string label = r.Imitated ? "ID 被仿冒！" : trust switch
        {
            Trust.Known => App.Trainers.Describe(r.Key, r.Name),
            Trust.Impostor => "并非之前交换过的设备！",
            _ => "新设备",
        };
        var col = r.Imitated || trust == Trust.Impostor ? p.Bad : trust == Trust.Known ? p.Good : p.Muted;
        c.Text($"{prefix}{r.Name} · ID {r.Id} · {label}", x, y, 13, col, maxW: maxW);
    }

    public override void DrawBottom(Canvas c)
    {
        var p = c.P;
        _hit.Clear();
        var rooms = Rooms;
        int lobbies = rooms.Count(r => r.Lobby is not null);
        c.Fill(0, 0, Canvas.W, 44, p.Band);
        c.Text(rooms.Count == 0 ? "正在搜索大厅与房间..." : $"{lobbies} 个大厅，{rooms.Count - lobbies} 个房间",
            16, 11, 19, p.Ink, bold: true);
        int n = rooms.Count + 1;
        _sel = Math.Clamp(_sel, 0, n - 1);
        if (_sel < _scroll) _scroll = _sel;
        if (_sel >= _scroll + Visible) _scroll = _sel - Visible + 1;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, n - Visible));
        for (int k = 0; k < Visible && _scroll + k < n; k++)
        {
            int i = _scroll + k;
            float y = ListY + k * RowH;
            bool sel = i == _sel;
            c.Box(8, y, 610, RowH - 6, sel ? p.Band : p.Body, sel ? p.Edge : p.Rule, 2);
            if (i < rooms.Count && rooms[i].Lobby is { } l)
            {
                // [offer] Name Lv → [want] Name   host · open/code · you have one
                c.Mon(l.Species, l.Form, l.Gender, l.Shiny, false, 12, y + 3, 52, 52, 1);
                if (l.Shiny)
                    c.Icon(Icons.Star, 14, y + 6, 1, Color.Hex(0xffc93c));
                c.Text($"{l.OfferName} Lv.{l.Level}", 68, y + 7, 17, p.Ink, bold: true, maxW: 190);
                c.Icon(Icons.Right, 268, y + 13, 2, p.Muted);
                if (l.Want != 0)
                    c.Mon(l.Want, 0, 0, false, false, 282, y + 3, 52, 52, 1);
                c.Text(l.Want == 0 ? "任意宝可梦" : l.WantName, l.Want == 0 ? 286 : 338, y + 7, 17, p.Ink, bold: true, maxW: 150);
                TrustLine(c, rooms[i], 68, y + 33, 200);
                float tx = 604;
                tx -= c.Measure(l.Open ? "公开" : "密码", 12, true) + 10;
                c.Tag(l.Open ? "公开" : "密码", tx, y + 8, l.Open ? p.Good : p.Muted, 12);
                if (l.Want != 0 && _owned.Contains(l.Want))
                {
                    tx -= c.Measure("你已拥有", 12, true) + 18;
                    c.Tag("你已拥有", tx, y + 32, p.Accent, 12);
                }
            }
            else if (i < rooms.Count)
            {
                c.Icon(Icons.Lock, 26, y + 20, 3, p.Muted);
                c.Text(rooms[i].Name, 68, y + 8, 18, p.Ink, bold: true, maxW: 380);
                TrustLine(c, rooms[i], 68, y + 33, 520, "私密房间 · ");
            }
            else
            {
                c.Text("手动输入地址...", 24, y + 18, 19, p.Ink);
            }
            _hit.Add((new RectF(8, y, 610, RowH - 6), i));
        }
        if (n > Visible)
        {
            float h = Visible * RowH - 6, th = h * Visible / n, ty = ListY + (h - th) * _scroll / Math.Max(1, n - Visible);
            c.Fill(624, ListY, 8, h, p.Chip);
            c.Fill(624, ty, 8, th, p.Line);
        }
        _back = c.Button("返回", 8, 384, 160, 44, false);
        float x = 8;
        x += c.Hint("A", "加入", x, 446);
        x += c.Hint("L/R", "翻页", x, 446);
        c.Hint("B", "返回", x, 446);
    }
}

/// <summary>A finished trade: what arrived (and what it evolved into), what left.</summary>
public sealed class TradeDoneScreen(App app, TradeResult result) : Screen(app)
{
    private const uint EvolveAt = 1400, FlashFor = 500;
    private readonly uint _start = app.Now;

    private uint Age => App.Now - _start;

    public override void Handle(InputEvent e)
    {
        if (Age < 600)
            return;
        if (e.Pressed(Btn.A) || e.Pressed(Btn.B) || e.Kind == InputKind.TouchUp)
            App.Pop();
    }

    public override bool Animating => Age < EvolveAt + FlashFor + 1000;

    public override void DrawTop(Canvas c)
    {
        var p = c.P;
        Views.Header(c, App, "交换完成");
        float t = Math.Min(1, Age / 700f);
        bool evolves = result.EvolvedInto is not null;
        bool after = !evolves || Age >= EvolveAt + FlashFor / 2;
        var shown = after ? result.Got : result.Arrived;
        c.Text("你收到了", 320, 56, 18, p.Muted, Align.Center);
        c.Mon(shown.Species, shown.Form, shown.Gender, shown.IsShiny, shown.IsEgg, 170, 80 + (1 - t) * 40, 300, 200, 3, (byte)(255 * t));
        if (evolves && Age >= EvolveAt && Age < EvolveAt + FlashFor)
        {
            // the evolution's white flash
            float k = 1 - MathF.Abs((Age - EvolveAt) / (float)FlashFor * 2 - 1);
            c.Fill(0, 42, Canvas.W, 250, new Color(255, 255, 255, (byte)(230 * k)));
        }
        c.Text(shown.Title, 320, 290, 32, p.Ink, Align.Center, bold: true);
        if (evolves && after)
            c.Text($"{result.Arrived.Title} 进化成了 {result.EvolvedInto}！", 320, 334, 22, p.Good, Align.Center, bold: true);
        else if (evolves)
            c.Text($"咦？{result.Arrived.Title} 的样子……！", 320, 334, 22, p.Ink, Align.Center);
        c.Text($"已存入银行：{result.StoredWhere}", 320, 376, 17, p.Muted, Align.Center);
        if (result.Problem is not null)
            c.Paragraph(result.Problem, 40, 408, 560, 15, p.Bad, 3);
    }

    public override void DrawBottom(Canvas c)
    {
        var p = c.P;
        var gave = result.Gave;
        c.Text("你送出了", 320, 40, 18, p.Muted, Align.Center);
        c.Mon(gave.Species, gave.Form, gave.Gender, gave.IsShiny, gave.IsEgg, 220, 70, 200, 150, 2);
        c.Text(gave.Title, 320, 232, 24, p.Ink, Align.Center, bold: true);
        c.Button("确定", 220, 330, 200, 56, true);
        c.Hint("A", "确定", 8, 446);
    }
}
