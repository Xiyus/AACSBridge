# AACSBridge

Slay the Spire 2 的纯代码 Bridge Mod（id：`AutoAnthonyCombatSolverBridge`）：让
[CombatSolver](https://github.com/Torch1230/CombatSolver) 能够预测
[AutoAnthony](https://github.com/mewcodex/AutoAnthony) 生成的随机卡牌。

## 重要

本 Mod 人类含量为 0%，出现问题就是蓝色大肥鱼的锅。噢，还有白色龙娘。
以后也未必更新，想适配新版本直接拿本仓库扔给AI。

## 当前状态

工坊版 `0.114.515` 适配游戏 `0.113.1`、AutoAnthony `0.3.165` 和 CombatSolver `0.51.9`。
新增愚者的射箭、瞄准、旋律、悲伤、选牌与自动出牌预测。修正回合开始时重复获得 Vigor、
选牌后牌堆顺序和变形卡池，并将待移动、待变形和复合能力状态纳入搜索与续算。
487 项离线检查通过。Steam 启动验证登记了 606 个卡类型、273 个翻译键。
六个角色目录共 544 项，511 项通过单项检查，其余 33 项搭配所需操作后通过结构检查。
完整卡组的战斗预测仍需按实际对局验证。

它不生成新内容，也不修改两个原 Mod。它做的事只有一条链：

```
AutoAnthony 生成牌 → 读取结构化 OperationRuntimeSpec → 翻译成 CombatSolver 的预测行为 → CombatSolver 正常搜索
```

不解析卡牌中文/英文描述——AutoAnthony 官方契约（`COMPONENT_API.md`）明确
`OperationRuntimeSpec`（Opcode / Variant / Target / Zones / Flags / ValueSlots /
Condition / Trigger）才是执行来源，本地化文本只是输出投影。

## 安装

1. 在 Steam 订阅 [AACSBridge](https://steamcommunity.com/sharedfiles/filedetails/?id=3815127733)、[AutoAnthony](https://steamcommunity.com/sharedfiles/filedetails/?id=3786611028) 和 [CombatSolver](https://steamcommunity.com/sharedfiles/filedetails/?id=3790899961)，并安装求解器要求的 RitsuLib。
2. 在游戏 Mod 菜单启用这些项目，然后重启游戏。手动安装时，将发布包中的 DLL 和同名 JSON 放入 `<游戏>\mods\AutoAnthonyCombatSolverBridge\`。

两个 Mod 同时启用时桥自动生效，无需配置。

## 保守排除策略

超出支持矩阵的卡牌在模拟中按**不可打出**处理，减少使用未适配效果的风险。
已准入的效果仍可能存在实现偏差，保守排除不能保证全部预测正确。设置环境变量 `AA_BRIDGE_STRICT=1` 可关闭该模式
（矩阵外卡打出时搜索中止，fail-closed）。

## 兼容性

| 组件 | 历史行为基线 | 本次验证版本 |
|---|---|---|
| Slay the Spire 2 | 0.111.0 | 0.113.1 |
| AutoAnthony | 0.3.139 | 0.3.165 |
| CombatSolver | 0.50.1 | 0.51.9 |

当前组合仍使用保守排除。桥按实际接口及整张牌的操作组合判定准入。带独立激活范围的嵌套能力会被排除。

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

## 工作原理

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

引用规则：两个 Mod 的 DLL 均 `Private=false`——桥只引用，绝不把它们打进自己的
发布包，否则会出现程序集重复加载。发布包只含本 Mod 的 dll + json。

## 项目结构

```
AutoAnthonyCombatSolverBridge/
├── AutoAnthonyCombatSolverBridgeCode/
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
