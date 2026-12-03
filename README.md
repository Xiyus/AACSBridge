# AACSBridge

Slay the Spire 2 的纯代码 Bridge Mod（id：`AutoAnthonyCombatSolverBridge`）：让
[CombatSolver](https://github.com/Torch1230/CombatSolver) 能够预测
[AutoAnthony](https://github.com/mewcodex/AutoAnthony) 生成的随机卡牌。

## 重要

本 Mod 人类含量为 0%，出现问题就是蓝色大肥鱼的锅。噢，还有白色龙娘。
以后也未必更新，想适配新版本直接拿本仓库扔给AI。

## 安装与兼容版本

当前工坊版本为 **0.114.525**。已在《Slay the Spire 2》`0.114.0`、AutoAnthony `0.3.174`、CombatSolver `1.0.6` 和 RitsuLib `0.6.16` 上验证。

1. 订阅 [AACSBridge](https://steamcommunity.com/sharedfiles/filedetails/?id=3815127733)、[AutoAnthony](https://steamcommunity.com/sharedfiles/filedetails/?id=3786611028)、[CombatSolver](https://steamcommunity.com/sharedfiles/filedetails/?id=3790899961) 和 [RitsuLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3747602295)。
2. 在游戏的 Mod 菜单中启用这四项，然后重启游戏。桥会自动接入求解器。

手动安装时，将发布包中的 DLL 和同名 JSON 放入 `<游戏>/mods/AutoAnthonyCombatSolverBridge/`。

## 0.114.525 更新

修复了延迟效果保存负数基础伤害时求解失败的问题。能力会保留出牌时的基础伤害，触发时再叠加伤害修正。求解器从战场上已激活的能力继续计算时，也会读回同一个值。

两场定向静音实战用测试附魔构造了负值。普通牌保存 `-1`，触发时加 `6`，实际造成 `5` 点伤害。升级牌保存 `-5`，触发时加 `8`，实际造成 `3` 点伤害。两场的出牌预测和恢复后的预测都与游戏扣血相符。加上铁甲战士和死灵的两场常规对照，四场均完成，非预期重算为零。

离线回归覆盖 25 个种子，12,250 张生成牌的普通版和升级版均可进入求解。

## 生成牌适配

含生成牌的战斗由求解器的 C# 后端处理。

桥按整张牌的执行顺序检查每个效果。格挡、抽牌、能量、星星、治疗、生命流失和多种状态会读取 AutoAnthony 实际调用的游戏命令、目标、数值来源及伤害属性。选牌指令从效果数据读取牌堆和张数。抽到时成长与乐章重打还会读取回调中的增减方向和次数。

角色专属效果、条件、派生牌和跨回合能力沿用求解器已有的结算实现。桥核对该效果实际经过的执行分支、异步恢复后的操作，以及它依赖的事件回调。上游只改文案或重新编译时，已验证的效果可以继续使用。出现无法解释的新命令或回调时，含该效果的整张牌按保守策略处理。

原有生成牌和新增适配的牌共用效果编译器。每张牌按实际生成的操作顺序解析目标、数值来源、选中卡牌、重复条件和触发时机。简单的伤害、格挡、抽牌和状态可以直接编码成求解器原生指令。复杂组合保留完整操作链，使用同一份定义执行。升级、延迟触发和卡牌复制沿用对应形态及实例的数值。

`X` 费效果使用这张牌实际支付的能量或星星。延迟效果保留支付值，重复选牌保留各次选中的具体卡牌。同一种效果出现在不同角色、种子或牌位时可复用这些实现。牌能否在某一步实际打出，取决于当时的资源、可选目标和牌堆状态。

<details>
<summary>此前版本的适配与测试记录</summary>

`0.114.524` 的目录回归核对了七个牌池的 544 条记录，涵盖 430 种模板与变体组合。173 个种子共生成 84,770 张牌，普通版和升级版合计 169,540 个形态全部可进入求解。随机样本未遇到的四种变体另外通过定向结算检查。

`0.114.520` 支持「每回合打出的第一张牌额外打出 X 次」。它记住打出能力牌时支付的资源。从下一回合起，每回合只重打首张牌，支付 0 时也额外重打 1 次。故障机器人「激发所有充能球」的英文牌面也会显示实际次数，包括普通版的 `X` 和升级版的 `X+3`。

用两批互不重复的种子复测 `0.114.520`，共 4,096 个种子。七个牌池的 2,007,040 张牌全部生成，普通版和升级版共 4,014,080 个形态均可进入搜索。旧版排除的 1 张牌已恢复，生成中断时遗漏的 23 张也已补齐。逐张对照旧版能生成的牌，有 2,583 张的普通版英文将错误的固定两次改成了实际次数。

两个故障种子的 1,960 个普通和升级形态均在游戏加载的求解器中执行通过。另跑 63 场静音实战，覆盖不同 X 值、原来失败的开局、游戏内英文牌面和上一轮的 46 场对照。全部获胜，非预期重算为 0。46 场对照的出牌顺序、结束回合和剩余生命均与上一版一致。

此前从 `0.114.518` 升到 `0.114.519` 时，使用相同的 2,048 个种子，在六个角色和无色牌池各生成 70 张牌，得到了以下对照结果。

| 桥接版本 | 普通版和升级版均可进入搜索 | 排除出手动候选 | 因持牌停止求解 |
|---|---:|---:|---:|
| `0.114.518` | 963,805 | 39,327 | 388 |
| `0.114.519` | 1,003,520 | 0 | 0 |

内置目录有 430 种“操作模板＋变体”。随机样本遇到了其中 426 种，另有一种由生成器组合出来的变体。其余 4 种通过定向结算用例验证，分别是星星 X 次随机攻击、成功射箭后的条件、按能量 X 重复和瞄准倍率。

旧牌回归在游戏内对照了七个牌池共 285 张牌的两个形态。568 个形态的战斗结果与旧版一致，另两个是故障机器人的「生成 X 个闪电充能球」普通版和升级版。新版修复了模拟中新生成的这张牌丢失 X 费标记的问题。两种形态也各完成一场原生战斗，非预期重算为 0。

首轮 256 个种子中，旧版有 4,977 张牌被排除或会让求解停止。新版在游戏加载的求解器中逐张回放了全部 9,954 个普通和升级形态，完成 1,575 次选牌和 38,336 次回合结束，全部通过。另用生成牌定向测试 52 场，再跑 12 场常规自动战斗。64 场静音实战全部获胜，日志中的非预期重算均为 0。

兼容包内保留了上一版镜像引擎，供游戏 `0.113.1`、AutoAnthony `0.3.165`、CombatSolver `0.51.9` 的组合使用。归档来自本项目工坊版 `0.114.515`（源码提交 `68f6f60`），Brotli 解压后 DLL 的 SHA-256 为 `7594849DEA075CEB961C850602654198E968CA3EA7568C80498AD7F7FDE08468`。

</details>

## 保守排除策略

- 已支持的生成牌正常参与搜索。仅在打出时产生未支持效果的牌保留在原牌堆，求解器可继续选择其他牌。
- 强制打出未适配的牌会停止对应的搜索分支。桥已接管的随机生成会按游戏顺序保留候选，抽到无法安全导入的牌时停止该分支。按费用筛牌和原版生成流程仍会先检查整个相关牌池。
- 如果当前战场已经存在无法模拟的持牌被动、能力或卡牌实例，桥会停止捕获这场战斗，并在日志中记录原因。
- 更换依赖版本后继续检查实际接口、运行时规格及整卡形状。新版引擎始终启用保守排除。日志中的 `HotKernel 适配已登记` 表示新适配层已加载。

## 旧引擎适配记录

`0.114.515` 在游戏 `0.113.1`、AutoAnthony `0.3.165` 和 CombatSolver `0.51.9` 上通过 487 项离线检查，启动时登记了 606 个卡类型和 273 个翻译键。旧版实现包含愚者射箭、旋律、选牌、复合能力与续算指纹。下列早期版本记录描述这一套镜像引擎。

**0.3.153 适配候选（2026-10-30）**：支持新版逐项伤害成长与复合 Power 的 schema 6。
成长按伤害操作分别记录，在普通出牌和延迟触发时执行；状态分叉、搜索指纹和续算对比均包含这些成长值。
整卡伤害与格挡加成也纳入卡牌指纹，避免成长不同的状态被合并或错误复用。
延迟触发的费用、伤害增长和自动重打使用明确绑定的战斗原卡；没有绑定时只接受唯一牌组来源，
不会按同名内容误选另一张卡。新版生成卡计数伤害继续只计一次。
旧版伤害入口和 schema 5 保留兼容分支，版本号变化仍只强制保守排除，不单独禁用桥。
0.3.153 通过 237 项离线检查；同一桥接 DLL 换用已保存的 0.3.148 DLL 后通过 197 项检查。
当前仍保留 0.3.139 行为参考基线；0.3.153 完整实战验收尚未完成。

**0.3.146 适配候选（2026-10-15）**：修正储君“按本场生成卡牌数量增加伤害”
在计数前缀下重复乘算的问题。例如每张增加 2 点、已生成 3 张时，新版增加 6 点，
桥接不再误算成 18 点。新增回归直接执行伤害计算，覆盖零/一/多张、根历史与模拟历史、
无计数前缀及其他玩家生成的卡牌；184 项离线检查通过。
按伤害计算方法的行为指纹保留 0.3.139/143 旧公式与 0.3.146 新公式；
该方法出现未识别变化时仅排除这一修饰效果，不因版本号禁用整个桥。
方法中其他逻辑变化也可能触发该排除，需复查后才能重新准入。
旧版仅核对了已保存的行为基线与代码，未重新运行旧 DLL；0.3.146 完整实战验收仍待完成。

**0.3.143 适配候选（2026-10-10）**：已让求解器随机变形使用原生默认卡池入口，
避免缓存候选绕过 AutoAnthony 0.3.142 的本局卡池设置。173 项离线检查与构建通过；
新增检查覆盖默认卡池调用路径、分支随机数和 99 层状态的受限效果判定。
0.3.140 的选牌候选刷新与 0.3.143 的生成/升级约束仍沿用原版流程；
完整 UI/战斗差异验证尚未完成，所以保留旧行为基线，在 0.3.143 上继续强制保守排除。

2026-10-08 已同步 AutoAnthony 0.3.139 的三条宿主费用效果：延迟触发时按牌组来源身份优先定位
模拟战斗中的原卡，再修改其费用；没有可用原卡时沿用原版回退规则。
173 项离线检查及构建通过，0.3.139 的实机战斗差异验证仍待完成。

`CompatibilityGuard` 在 Mod 初始化时核验关键类型/成员、RuntimeSpec schema，记录两个 DLL 的
MVID 与 SHA256，并审计相关 Harmony 补丁。版本号或哈希变化不会单独阻止启用；
版本不同、版本无法读取或相关行为基线变化时，桥继续加载，并强制执行保守排除：
未通过卡级 RuntimeSpec 支持矩阵的牌在搜索中不可打出；此时 `AA_BRIDGE_STRICT=1` 不覆盖保守模式。
行为基线差异记录为提示，不单独禁用桥，也不意味着新版本的战斗行为已经验证。
**依赖缺失、必要接口或 RuntimeSpec schema 不兼容 → 桥整体禁用**（日志
逐条列出失败原因），游戏本身不受影响。

## 旧镜像引擎的工作原理

- **镜像注册**（`CombatSolverRegistrar`）：反射枚举全部具体 Chaos 卡类（500+ 个
  sealed 类），逐个登记 OnPlay / IsPlayable / 选牌镜像。CombatSolver 按精确运行时
  类型派发，全部登记在 Mod 初始化期完成（注册表在首次根捕获后冻结）。
- **翻译执行**（`Translation/`）：`RuntimeSpecTranslator` 把每条 spec 路由到
  `(Opcode, Variant)` 键对应的 handler；数值解析复用 AutoAnthony 的 internal 投影
  （`OperationAmount` / `EffectiveRuntimeSpec` 等，publicized 编译期引用 + 守卫
  成员级核验）。
- **复合 Power**（`ChaosCompositePowerMirror`）：触发器/跨回合效果通过
  `ChaosCompositePower` 的武装、事件派发、隐藏状态捕获 / Fork / 指纹接入求解器。
- **只写模拟分支**：handler 永远操作 `SimulatedCombatState`，绝不调用真实 `OnPlay`
  或触碰真实 `CombatState`；RNG 只用模拟分支的（`context.Rng`）。

## 从源码构建

前置条件：

1. .NET SDK 9.0+；
2. 已安装 Slay the Spire 2（Steam 路径自动探测，或在 `Directory.Build.props` 写 `Sts2Path`）；
3. 已订阅 AutoAnthony 与 CombatSolver。

```powershell
git clone https://github.com/Xiyus/AACSBridge.git
cd AACSBridge
# 首次：复制 LocalDependencies.props.example → LocalDependencies.props，
# 改成你机器上两个 Mod 的实际目录
dotnet build AutoAnthonyCombatSolverBridge.csproj -c Release
```

构建成功后自动复制 dll/json/pdb 到 `<游戏>\mods\AutoAnthonyCombatSolverBridge\`。
纯代码改动 Build 即可，无需 Publish/PCK（`has_pck: false`）。

本地构建时传入 `-p:SkipModDeploy=true` 可跳过安装。新内核的离线检查使用游戏和工坊安装的原始 DLL，运行示例如下。

```powershell
dotnet run --project tests/HotBridgeChecks -c Release -- `
  '<游戏>/data_sts2_windows_x86_64' '<AutoAnthony 目录>' '<CombatSolver 目录>' `
  '<RitsuLib>/compat/0.114.0' '<RitsuLib>/shared' '<RitsuLib>'
```

在同一命令末尾追加以下参数可审计生成牌。每张牌的记录包含角色、序号、普通与升级形态、操作链和排除原因。`--require-all` 会在任一形态缺少实现时返回失败。

| 需要检查的样本 | 追加参数 |
|---|---|
| 指定种子的一组 490 张牌 | `--coverage coverage.json --seed 614 --require-all` |
| 复测故障机器人的 X 次重打和充能球牌 | `--coverage-dir audit --seeds 404709872,1887665008 --require-all` |
| 自选种子和闭区间 | `--coverage-dir audit --seeds 0..127,614 --require-all` |
| 2,048 个固定种子，含正负种子 | `--coverage-dir audit --seeds extended --require-all` |

批量模式在输出目录内为每个种子保存一份明细。`summary.json` 汇总未通过的操作组合，并列出本次抽样尚未遇到的内置效果变体。

维护效果适配时，可在离线检查命令末尾加 `--write-effect-contract <临时目录>`，将新依赖的执行路径、操作参数及回调指纹与 `HotKernel/EffectPrograms.tsv`、`HotKernel/EffectMethods.tsv` 和 `HotKernel/EffectCallbacks.tsv` 对照。发布包始终内嵌仓库里的基线。检查上游更新时，先复核发生变化的结算规则，再更新相应记录。

用 `--make-aa-update-fixtures <空目录>` 创建隔离的 AutoAnthony DLL。将依赖目录换成 `rebuilt`，运行 `--test-aa-update <场景>`，可选场景包括 `rebuilt`、`catalog`、`immediate`、`energy-state`、`draw-selector` 和 `block-modifier`。其他场景使用与名称相同的 DLL 目录。用 `draw-command`、`block-props`、`energy-literal` 验证指令按上游的新参数执行，用 `draw-callback` 和 `draw-hook` 验证未知回调的排除范围。

游戏回归使用 PowerShell 7.4 或更高版本运行 `tests/Start-MutedGame.ps1 -GameDirectory <测试游戏目录> -CaseDirectory <隔离测试档目录>`。启动器将测试档主音量、音乐、音效和环境音设为零，并指定 Godot 的 Dummy 音频驱动。固定样本测试插件位于 `tests/FixedSample`，单独构建后装入测试游戏目录。在隔离的游戏用户目录写入 `aacs-fixed-test.json`（例如 `{"Seed":614,"Character":"Ironclad","Slots":[38,40]}`），首次捕获战斗时会逐一验证这两张牌的普通和升级形态，结果写入同目录的 `aacs-fixed-result.json`。

要对照真实出牌结果，在测试手牌里放一张可打出的即时生成牌，在固定样本请求里启用 `PlayGeneratedFirst` 和 `CompareImmediate`。测试插件从同一个战斗状态预测出牌结果，将预测和游戏实际结算的能量、格挡、手牌顺序写入 `aacs-immediate-outcome.json`。

旧引擎的编译与检查步骤见 [BridgeChecks](tests/BridgeChecks/README.md)。

引用规则：两个 Mod 的 DLL 均 `Private=false`——桥只引用，绝不把它们打进自己的
发布包，否则会出现程序集重复加载。发布包只含本 Mod 的 dll + json。

## 项目结构

```
AutoAnthonyCombatSolverBridge/
├── Loader/                            # 按实际求解器接口加载对应实现
├── HotKernel/                         # 新引擎编译、战斗导入与后端路由
├── compat/                            # Brotli 压缩的 0.114.515 桥接 DLL
├── tests/HotBridgeChecks/             # 新内核与实际依赖的离线检查
├── tests/FixedSample/                 # 游戏内固定种子出牌、选牌与跨回合回放
├── AutoAnthonyCombatSolverBridgeCode/  # 旧镜像引擎源码
│   ├── MainFile.cs                    # [ModInitializer] 入口
│   ├── Bootstrap/                     # 守卫与启动（CompatibilityGuard / 行为契约基线）
│   ├── AutoAnthony/                   # AutoAnthony 公共 API 接缝 + RuntimeSpec 读取
│   ├── CombatSolver/                  # 镜像层：OnPlay/IsPlayable/选牌/触发器/复合 Power
│   ├── Translation/                   # 翻译层：handler 注册表 + 20+ 个 handler + 修饰符/条件/目标解析器
│   ├── Patches/                       # Harmony 补丁：自动预出牌、选牌效果、回合顺序、转储
│   └── Diagnostics/                   # 日志
├── tests/BridgeChecks/                # 离线一致性检查（dotnet run）
└── docs/                              # 目录准入审计、行为契约基线
```
