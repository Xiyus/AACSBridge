# AACSBridge

让《Slay the Spire 2》的 [CombatSolver](https://github.com/Torch1230/CombatSolver) 能在规划战斗时计算并打出 [AutoAnthony](https://github.com/mewcodex/AutoAnthony)（东尼算法）生成的随机卡牌。

## 安装

在 Steam 创意工坊订阅 [AACSBridge](https://steamcommunity.com/sharedfiles/filedetails/?id=3815127733)、[AutoAnthony](https://steamcommunity.com/sharedfiles/filedetails/?id=3786611028)、[CombatSolver](https://steamcommunity.com/sharedfiles/filedetails/?id=3790899961) 和 [RitsuLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3747602295)。在游戏的 Mod 菜单启用这四项并重启游戏。

| 已验证的桥版本 | 游戏 | AutoAnthony | CombatSolver | RitsuLib |
| --- | --- | --- | --- | --- |
| **0.115.528** | 0.115.0 | 0.3.190 | 1.1.1 | 0.6.21 |
| **0.115.528** | 0.115.0 | 0.3.189 | 1.1.1 | 0.6.19 |
| [0.114.526](https://github.com/Xiyus/AACSBridge/tree/d74021447da41543f44ae9e5a44ceb85daef3cdf) | 0.114.0 | 0.3.174 | 1.0.6 | 0.6.16 |

日志中出现 `[AA-CS Bridge] C# HotKernel 适配已启用` 表示接入成功。桥按整张牌的实际效果判断能否求解。遇到未知效果时会保守排除相关卡牌，单纯的版本号变化不会禁用桥。

## 0.115.528 更新

- 修复 AutoAnthony 0.3.190 的文案和旋律标签变化导致生成牌被全部排除的问题，保留对 0.3.189 的支持。
- 复用卡牌效果校验结果，减少首次战斗建模耗时和内存分配，简化跨回合触发与 X 费用处理。

两组依赖各通过 256 个种子的编译检查，覆盖 125,440 张牌的普通版和升级版。31 场静音实测均无非预期重算。

## 从源码构建

安装 .NET 9 SDK，将 [LocalDependencies.props.example](LocalDependencies.props.example) 复制为 `LocalDependencies.props`，填入 AutoAnthony 和 CombatSolver 的安装目录。

```powershell
dotnet build AutoAnthonyCombatSolverBridge.csproj -c Release
```

构建后自动安装到游戏的 `mods/AutoAnthonyCombatSolverBridge/` 目录。只编译时加 `-p:SkipModDeploy=true`。

> 本 Mod 人类含量为 0%，出现问题就是蓝色大肥鱼的锅。噢，还有白色龙娘。
