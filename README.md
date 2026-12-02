# AACSBridge

Slay the Spire 2 的纯代码 Bridge Mod（id：`AutoAnthonyCombatSolverBridge`）：让
[CombatSolver](https://github.com/Torch1230/CombatSolver) 能够预测
[AutoAnthony](https://github.com/mewcodex/AutoAnthony) 生成的随机卡牌。

## 重要

本 Mod 人类含量为 0%，出现问题就是蓝色大肥鱼的锅。噢，还有白色龙娘。
以后也未必更新，想适配新版本直接拿本仓库扔给AI。

## 当前状态

工坊版 `0.114.516` 适配游戏 `0.114.0`、AutoAnthony `0.3.174`、CombatSolver `1.0.6` 和 RitsuLib `0.6.16`。

新版求解器更换了战斗引擎。桥读取 AutoAnthony 的结构化操作，在 C# HotKernel 中预测已验证的即时伤害、多段攻击、格挡、抽牌、资源和部分状态效果。生成牌保留自己的 ID、升级状态、费用和牌堆位置。包含这类牌的搜索使用 C# 后端。

新内核目前覆盖旧版能力的一部分。选牌、复合能力、愚者箭事件等旧镜像的支持范围仅适用于旧引擎。下表给出编译层的检查口径，实际准入还取决于升级变化、实例状态和当前战斗。

| AutoAnthony 0.3.174 检查对象 | 可编译 | 仅保留在牌堆并排除手动打出 | 拒绝捕获 |
|---|---:|---:|---:|
| 七个目录中的 544 项组件，按单项构造 | 87 | 416 | 41 |
| 固定种子 614 在七个目录生成的 490 张整牌 | 72 | 361 | 57 |

发布包通过了 79 项新内核检查和 487 项旧镜像检查。隔离存档中，六个角色共八场战斗达到预设出牌及胜利条件。铁甲战士实际打出了普通和升级生成牌，两回合样例中只搜索一次、第二回合复用计划。其余五个角色验证了手中有生成牌时仍可打出原版攻击牌。

另有两个样例因未适配的持有效果或选牌操作而停止求解。猎人仅有生成牌 `CHAOS_SILENT_CARD026` 的样例中，求解器没有出牌，预测落败，实际在第九回合落败。加入原版打击后，同一遭遇首回合获胜。

兼容包内保留了上一版镜像引擎，供游戏 `0.113.1`、AutoAnthony `0.3.165`、CombatSolver `0.51.9` 的组合使用。归档来自本项目工坊版 `0.114.515`（源码提交 `68f6f60`），Brotli 解压后 DLL 的 SHA-256 为 `7594849DEA075CEB961C850602654198E968CA3EA7568C80498AD7F7FDE08468`。

## 安装

1. 在 Steam 订阅 [AACSBridge](https://steamcommunity.com/sharedfiles/filedetails/?id=3815127733)、[AutoAnthony](https://steamcommunity.com/sharedfiles/filedetails/?id=3786611028) 和 [CombatSolver](https://steamcommunity.com/sharedfiles/filedetails/?id=3790899961)，并安装求解器要求的 RitsuLib。
2. 在游戏 Mod 菜单启用这些项目，然后重启游戏。手动安装时，将发布包中的 DLL 和同名 JSON 放入 `<游戏>\mods\AutoAnthonyCombatSolverBridge\`。

两个 Mod 同时启用时桥自动生效，无需配置。

## 保守排除策略

- 已支持的生成牌正常参与搜索。仅在打出时产生未支持效果的牌保留在原牌堆，求解器可继续选择其他牌。
- 强制打出未适配牌，或使用包含不明效果的生成池时，停止对应搜索分支。遇到持牌时即会生效的未支持被动、未知能力或无法导入的实例时，停止捕获这场战斗。日志给出原因。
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
dotnet build -c Release
```

构建成功后自动复制 dll/json/pdb 到 `<游戏>\mods\AutoAnthonyCombatSolverBridge\`。
纯代码改动 Build 即可，无需 Publish/PCK（`has_pck: false`）。

本地构建时传入 `-p:SkipModDeploy=true` 可跳过安装。新内核的离线检查使用游戏和工坊安装的原始 DLL，运行示例如下。

```powershell
dotnet run --project tests/HotBridgeChecks -c Release -- `
  '<游戏>/data_sts2_windows_x86_64' '<AutoAnthony 目录>' '<CombatSolver 目录>' `
  '<RitsuLib>/compat/0.114.0' '<RitsuLib>/shared' '<RitsuLib>'
```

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
