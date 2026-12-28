# Poketool 中文版

<p align="center">
  <img src="device/logo/logo-256.png" width="128" alt="Poketool Logo">
</p>

<p align="center">
  <strong>BananaOS / ROCKNIX 双屏掌机（RG DS / RG DS Plus）专用的宝可梦银行、存档修改器、合法性检查与局域网交换工具</strong>
</p>

<p align="center">
  基于上游 <a href="https://github.com/Bananalinux/poketool">Bananalinux/poketool</a> 与 <a href="https://github.com/kwsch/PKHeX">PKHeX.Core</a> 构建 · 简体中文全量汉化版
</p>

---

## 界面预览（虚拟机双屏实拍）

<p align="center">
  <img src="docs/shots/01-box.png" width="760" alt="银行与宝可梦详情界面">
</p>
<p align="center"><sub>左侧为游戏存档箱子，右侧为本地宝可梦银行，上屏实时显示当前宝可梦的性格、特性、招式、个体/努力/能力值与 PKHeX 合法性结果。</sub></p>

<p align="center">
  <img src="docs/shots/02-menu.png" width="760" alt="主菜单界面">
</p>

<p align="center">
  <img src="docs/shots/03-settings.png" width="760" alt="局域网交换界面">
</p>

---

## 中文版专属优化

- **全量简体中文界面**：宝可梦银行、存档编辑器（宝可梦 / 训练家 / 背包 / 图鉴 / 箱子）、合法性检测、局域网交换大厅与设置菜单全部中文化。
- **PKHeX 官方中文数据**：默认启用 `zh-Hans`（兼容 `zh` / `zh-cn`），全世代宝可梦名、招式、特性、道具、性格、精灵球均为官方中文。
- **内置像素中文字体**：直接内嵌 BananaOS 同款 `fusion-pixel-12px-proportional-zh_hans.ttf`，开箱即清晰显示像素中文，无需额外安装字体。
- **自动化 CI 编译与验收**：内置 GitHub Actions 工作流，每次提交自动跑完单元测试、打包 `linux-arm64` 安装包并在无头虚拟机中截屏验证。

---

## 核心功能

- **多模拟器存档直读**：自动扫描存储卡上的 DraStic `.dsv`（保留 DeSmuME 页脚）、melonDS / GBA `.sav`、RetroArch `.srm`，完整覆盖 1–5 世代游戏存档。
- **本地宝可梦银行**：默认提供 40 个箱子（可配置），以标准 `.pk3` / `.pk4` / `.pk5` 文件存储，支持与电脑端 PKHeX 互通。
- **队伍与箱子自由互传**：游戏侧箱子前直接显示「队伍」页（按 `L` 或点击「队伍」），支持直接移入/移出并自动维护合法队形。
- **一键复制宝可梦**：按 `Y → 复制` 可快速复制到下一个空位或指定槽位。
- **完整存档编辑器**：
  - 宝可梦编辑：种属、形态、昵称、等级/经验、性格、特性、携带道具、性别、闪光、精灵球、亲密度、宝可梦病毒、招式与 PP、初训家、个体值/努力值；支持一键 **「尝试修正为合法」** 及新建/放生/导入导出 `.pk*` 文件。
  - 存档编辑：训练家姓名/ID/金钱/游玩时长/徽章、背包道具、图鉴（见过/捕获）、箱子名称与壁纸。
- **跨世代单向传输**：支持 3 → 4（伙伴公园）与 4 → 5（宝可传送）格式升级，自动拦截目标版本不支持的宝可梦并提示原因。
- **PKHeX 合法性检查**：后台实时检测所有宝可梦，不合法条目以红标提示，按 `X` 查看完整 PKHeX 报告。
- **局域网 Wi-Fi 双机交换**：
  - 支持 **公开大厅**（展示提供与想要的宝可梦，房主确认放行）与 **私密房间**（6 位房间码 + SPAKE2 加密认证）。
  - 交换到达时自动触发通讯进化（如勇基拉、鬼斯通、携带金属膜的大岩蛇、盖盖虫/小嘴蜗等，携带不变之石则保持不进化）。

---

## 下载与安装

前往 [**Releases 页面**](https://github.com/zjz1012/poketool/releases) 下载最新 `rocknixds-bank-*-aarch64.tar.gz`（已内置 .NET 运行时，无需额外依赖）：

1. 将压缩包解压到掌机应用目录（BananaOS 路径为 `/data/store/apps/poketool/`，ROCKNIX 路径为 `/storage/.config/rocknixds/bank/`）。
2. 或在掌机终端执行离线安装脚本：
   ```sh
   BANK_TARBALL=/path/to/rocknixds-bank-0.2.0-aarch64.tar.gz sh device/install-bank.sh
   ```

> **使用前提醒**：请先**完全关闭游戏**再打开 Poketool；修改或移动宝可梦后请勿读取修改前的即时存档（Savestate），否则会覆盖新存档。每次修改前系统都会自动在 `backups/` 目录留存最近 10 份备份。

---

## 按键说明

| 按键 | 功能 |
|---|---|
| **A** / 触屏 | 拿起或放下宝可梦（支持直接触控拖拽） |
| **B** | 放回 / 返回 / 撤回交换报价 |
| **L / R** | 切换箱子（游戏侧箱子 1 之前为「队伍」） |
| **X** | 查看完整 PKHeX 合法性报告 |
| **Y** / 选项 | 宝可梦操作（编辑 / 复制 / 报告 / 导出 / 放生）或空位操作（新建 / 导入） |
| **SELECT** | 切换左侧打开的游戏存档 |
| **START** | 打开主菜单（编辑存档、导入、设置等）；交换界面中按 START 确认交换 |
| **SELECT + START** | 退出应用 |

---

## 本地编译与测试

需要 .NET 10 SDK：

```sh
dotnet test tests/Bank.Tests/Bank.Tests.csproj -c Release
sh build.sh                                        # 生成 dist/rocknixds-bank-<version>-aarch64.tar.gz
RID=linux-x64 sh build.sh                          # 生成 PC Linux 测试包
```

---

## 致谢与开源协议

- 上游项目：[Bananalinux/poketool](https://github.com/Bananalinux/poketool)（作者 **JorreFog**）
- 核心库：[PKHeX.Core](https://github.com/kwsch/PKHeX)
- 像素中文字体：[Fusion Pixel Font](https://github.com/TakWolf/fusion-pixel-font)
- 开源协议：**GPL-3.0**（详见 [LICENSE](LICENSE) 与 [THIRD_PARTY.md](THIRD_PARTY.md)）。

<sub>Pokémon 及相关名称为 Nintendo、Creatures、GAME FREAK 及 The Pokémon Company 的注册商标。本项目为开源爱好者工具，仅用于管理个人存档。</sub>
