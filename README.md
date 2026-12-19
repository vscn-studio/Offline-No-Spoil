# Offline No Spoil

**1.6.1** · Vintage Story **1.22.0+** · VSCN-Studio

[English](README_en.md) · [更新日志 / Changelog](CHANGELOG.md) · [配置生成器](scripts/offlinenospoil-config-generator.html)

玩家离线后，默认暂停快捷栏和背包中食物的腐烂。储物容器根据领地权限、最后使用者和开关状态决定是否保护。服务端计算腐烂进度，客户端显示结果。仅影响腐烂，风干、腌制、成熟等过程照常进行。

## 安装与更新

1. 停止服务器并备份世界。将 `offlinenospoil-1.6.1.zip` 放入服务端和所有客户端的 `VintagestoryData/Mods` 目录。两端版本必须一致，移除旧版和解压副本。
2. 启动服务器，在 `server-main.txt` 中确认出现 `[OfflineNoSpoil] Loaded.`。首次启动会生成 `VintagestoryData/ModConfig/offlinenospoil.json`。
3. 修改服务端配置后，拥有 `controlserver` 权限的管理员可执行 `/offlinenospoil reload`。离线记录和访问策略会保留，已结算的时间不会重新计算。更新模组文件后需要重启两端。

可下载[配置生成器](scripts/offlinenospoil-config-generator.html)后用浏览器打开，导入现有 JSON、修改参数并下载配置。腐烂曲线需要联网加载 ECharts。

## 保护规则

| 存放位置 | 何时保护 |
| --- | --- |
| 快捷栏和背包 | 从服务端记录断线到玩家再次进入游戏。包括保存在 `contents` 中的嵌套物品。 |
| 私人领地内的储物容器 | 无人打开，且领地主、所属组成员、拥有 `Use` 权限的玩家和组成员均离线。安装前已放置的匹配容器也适用。 |
| 领地外、公共领地、重叠领地或权限不明的普通容器 | 对应开关开启且无人打开。默认还要求最后打开者已记录并离线。改用 `WhenUnattended` 可取消此要求。 |
| 放置的陶罐 | 首次取放食物前，只有密封陶罐可受保护。私人领地按授权判断，其他启用保护的区域在首次使用后按最后成功取放食物的玩家判断。 |
| FoodShelves 3.x 封闭容器 | 食品舱门关闭时按相应领地或兜底规则判断。首次交互前可按无人使用保护，此后仅有效取放更新最后使用者。 |

例如，甲打开领地外的箱子后离线，箱子开始受保护。乙打开并关闭箱子后，默认模式下要等乙离线才恢复保护。若希望公共领地的箱子一直正常腐烂，可关闭 `ProtectPublicClaimContainers`。

空手查看陶罐、使用无效餐具或未转移食物都不会改变最后使用者。陶罐的密封和配方倍率仍然生效。

### 领地适配器

1.6.1 内置原版领地和 Claims 适配器，已用 Claims 4.3.44 验证。首次启动会自动补齐旧配置。默认先查 Claims，再查原版。未安装 Claims 时无需修改配置。

```json
{
  "ClaimProviders": {
    "Order": ["claims", "vanilla"],
    "Vanilla": { "Enabled": true },
    "Claims": {
      "Enabled": true,
      "ProtectionMode": "AuthorizedUsers",
      "ProtectPublicPlots": false,
      "ProtectSubPlots": true,
      "IncludeAllies": true
    }
  }
}
```

`Order` 从左到右查询，跳过未注册或已禁用的适配器。第一个命中地块的适配器决定规则。两种领地重叠时若想优先采用原版，可改为 `["vanilla", "claims"]`。全部未命中时使用 `ProtectUnclaimedContainers`。原版内部的多领地重叠仍由 `ProtectOverlappingClaimContainers` 控制。

- `AuthorizedUsers` 为 Claims 私人地块的默认模式。容器关闭且有使用权限的玩家全部离线时保护。检查地块所有者、市长、居民、地块组、好友、子地块成员和获准的盟友。关闭 `IncludeAllies` 后，单凭盟友身份不会影响保护。管理员临时绕过和战时临时访问不作为常驻授权。
- 也可选择 `LastOpener` 或 `WhenUnattended`，分别按最后打开者离线或无人打开判断。陶罐保留首次密封和最后实际使用者规则。
- `ProtectSubPlots` 默认开启，按容器所在的子地块判断。关闭后子地块正常腐烂。允许陌生人使用的地块默认正常腐烂，需同时开启 `ProtectPublicPlots` 和 `ProtectPublicClaimContainers` 才按公共领地兜底模式处理。
- 查询异常、没有可确认的授权成员或候选人数超过 `MaxClaimPolicyPrincipals` 时正常腐烂。修改配置后执行 `/offlinenospoil reload`。领地变更不会补算无法确认的历史时间。

其他领地模组可在服务端加载世界前实现 `IClaimProvider`，调用 `OfflineNoSpoilModSystem.RegisterClaimProvider(id, provider)` 并将该 ID 加入 `Order`。`GetClaim` 返回 `Private` 时需列出包括离线玩家在内的授权 UID 和原版组 ID。仅 `Unclaimed` 会继续查询下一项，明确不保护时返回 `Unprotected`。

### FoodShelves 兼容

FoodShelves 为可选模组。默认自动识别 `jar`、`jarlarge`、`coolingcabinet`、`fruitcooler`、`meatfreezer`、`wallcabinet`、`fooddisplaycase` 七类容器，无需额外的兼容包或通配符。开放式架子、篮子和罐架不在此范围内。

直接取放前先结算已有食物，食品舱门打开期间正常腐烂。门状态随存档恢复。若之前出现柜体消失或 `meshdata cannot be null`，更新后重启客户端，检查空柜、装冰或水的柜子，以及开门后重新进入世界时的显示。

### 倍率、上限与提示

`PlayerInventorySpoilMultiplier` 和 `ContainerSpoilMultiplier` 独立生效。`0` 暂停腐烂，`0.5` 计入一半，`1` 按正常速度计入。地窖、冷藏和物品自身的倍率仍然生效。

例如，将以下字段合并到现有配置。玩家离线 1000 个游戏小时，按 20% 原本计入 200 小时，应用上限后计入 168 小时。

```json
{
  "PlayerInventorySpoilMultiplier": 0.2,
  "MaxPlayerPerishHours": 168
}
```

`MaxPlayerPerishHours` 和 `MaxContainerPerishHours` 限制实际计入的时长。正数上限优先于对应的旧字段，`null` 表示不设新上限。旧字段限制可跳过的时长，迁移时需重新计算。

开启 `ShowOfflineNoSpoilInfo` 后，物品和容器提示显示服务端确认的状态。绿色表示保护倍率或正在保护，橙色表示正常腐烂，灰色显示最后使用者和上限。游戏原有的新鲜度提示仍会显示。

## 配置字段

| 字段 | 默认值 | 说明 |
| --- | ---: | --- |
| `Enabled` | `true` | 总开关。 |
| `ProtectPlayerInventory` | `true` | 是否处理离线玩家库存。倍率由 `PlayerInventorySpoilMultiplier` 控制。 |
| `ProtectPlacedContainers` | `true` | 已放置容器的保护总开关。 |
| `ProtectUnclaimedContainers` | `true` | 保护领地外容器。具体规则由兜底模式决定。 |
| `ProtectPublicClaimContainers` | `true` | 保护公共领地容器。具体规则由兜底模式决定。 |
| `ProtectOverlappingClaimContainers` | `true` | 保护重叠领地容器。具体规则由兜底模式决定。 |
| `ProtectUnknownClaimContainers` | `true` | 保护权限无法确认的容器。具体规则由兜底模式决定。 |
| `ClaimProviders` | 见上方配置 | 领地查询顺序、原版和 Claims 适配选项，详见上方“领地适配器”。 |
| `EnableFoodShelvesCompatibility` | `true` | 自动适配 FoodShelves 3.x 七类封闭容器的直接取放、最后使用者和食品舱门状态。无需额外白名单。 |
| `ShowOfflineNoSpoilInfo` | `true` | 在客户端物品提示中显示 Offline No Spoil 腐烂状态块。 |
| `PlayerInventorySpoilMultiplier` | `0` | 玩家离线时的库存腐败倍率。`0` 完全跳过、`0.5` 只跳过一半、`1` 正常腐败。 |
| `ContainerSpoilMultiplier` | `0` | 全部授权使用者离线且无人打开时的容器腐败倍率。 |
| `MaxPlayerPerishHours` | `null` | 单次玩家离线最多计入的腐败游戏小时数。`null` 不限制。 |
| `MaxContainerPerishHours` | `null` | 单次容器实际最多承受的腐败游戏小时数。`null` 不限制。 |
| `MaxSpoilageHours` | `null` | 兼容旧配置，单次玩家登录最多跳过的腐败小时数。 |
| `MaxContainerSkippedHours` | `null` | 兼容旧配置，单次容器最多跳过的腐败小时数。 |
| `FallbackContainerProtectionMode` | `LastOpener` | 普通兜底容器默认要求最后打开者离线。`WhenUnattended` 只要求无人打开。 |
| `MaxPlayerSlotsPerTick` | `64` | 每个 50 ms 调度周期最多处理的玩家槽位数。 |
| `MaxPlayerWorkPerTick` | `1024` | 每个调度周期的玩家嵌套物品工作量预算。 |
| `MaxPlayerSlotsPerSession` | `512` | 单个玩家每个调度周期最多处理的槽位数。超过后会由同一会话游标在后续周期继续，不会截断保护。 |
| `MaxContainerSlotsPerTick` | `256` | 每个调度周期最多处理的容器槽位成本。 |
| `MaxContainerWorkPerTick` | `4096` | 每个调度周期的容器嵌套物品工作量预算。 |
| `MaxSlotsPerContainer` | `256` | 单个容器允许处理的最大槽位数。 |
| `MaxNestedDepth` | `8` | 单个槽位内 `contents` 的最大递归深度。 |
| `MaxNestedStacksPerSlot` | `256` | 单个槽位最多检查的嵌套物品数。 |
| `MaxPendingContainerJobs` | `20000` | 容器待处理队列的最大长度。 |
| `MaxDeferredContainerJobs` | `20000` | 预留给主队列已满后的有界延后重试容量。 |
| `MaxPendingPlayerJobs` | `1024` | 玩家库存待处理队列的最大长度。 |
| `MaxDeferredPlayerJobs` | `1024` | 主玩家队列满时保留登录时库存快照的延后队列上限。 |
| `MaxOwnerContainersScheduledPerEvent` | `2048` | 一次玩家上线或断线事件最多调度的相关容器数。字段名为兼容旧配置而保留。 |
| `MaxAccessPoliciesPerEvent` | `2048` | 一次上线、断线或后续分批处理最多推进的访问策略数。 |
| `MaxPendingAccessEvents` | `4096` | 待处理访问状态事件的最大数量。同一玩家会合并为最新事件。 |
| `MaxClaimPolicyPrincipals` | `4096` | 一条私人领地策略可包含的玩家和组主体总数。 |
| `MaxAccessPolicies` | `10000` | 内存中保留的容器访问策略总数。闲置且无已加载容器绑定的策略可按 TTL 回收。 |
| `MaxAccessPoliciesPerPrincipal` | `8192` | 单一玩家或组可关联的策略数。 |
| `MaxAccessPolicyPrincipalReferences` | `20000` | 所有策略中玩家/组主体引用的总预算。 |
| `AccessPolicyIdleHours` | `720` | 无已加载容器绑定的策略在此游戏小时数后可回收。 |
| `MaxTrackedPlayers` | `100000` | 持久化离线状态可跟踪的玩家数。 |
| `PlayerStateIdleHours` | `8760` | 闲置玩家状态的回收阈值（游戏小时）。 |
| `MaxStateBytes` | `16777216` | 世界存档中模组状态的目标字节上限。策略会先被确定性裁剪。 |
| `PlayerInventoryClasses` | `hotbar`, `backpack` | 需要保护的玩家库存类型。 |
| `ContainerBlockCodePatterns` | 见配置文件 | 允许保护的容器方块代码通配符。FoodShelves 七类封闭容器由专用兼容自动识别。 |

`ContainerBlockCodePatterns` 支持不区分大小写的 `*` 和 `?`。为其他模组添加普通储物容器时，在原列表中追加类似 `examplemod:foodstorage-*` 的规则。避免单独使用 `*`，以免匹配机器。地面物品、交易库存和其他玩家库存类型默认不受保护。

## 验证与排错

- 用测试世界验证离线前后的食物进度，再让一名拥有 `Use` 权限的玩家上线，检查私人领地容器是否恢复正常腐烂。用两名玩家轮流打开领地外的箱子，检查最后使用者是否切换。
- 只补偿有可靠记录的时段。安装前、权限变更前无法确认的历史不会补算。登录时记录的物品快照不会套用到新物品上。若结算中途重启，未完成时段按正常腐烂处理。
- 容器按访问策略索引，任务每 50 ms 分批处理，排队期间继续使用实时倍率。槽位或工作量超限、权限读取失败或无法建立策略时按正常腐烂处理。优先保留默认预算。
- 正常保存会保留最后打开者和共享保护时钟。存档空间不足时优先裁剪闲置策略并保留玩家记录，缺少策略的容器重新加载后从新的时间点开始计算。
- 排查问题时检查 `server-main.txt` 中相邻的完整日志，并记录游戏和模组版本、配置、容器方块代码、领地权限、最后使用者是否在线以及容器是否打开。

## 构建与测试

需要 .NET 10 SDK 或更高版本。将 `VINTAGE_STORY` 指向含 `VintagestoryAPI.dll`、`Mods` 和 `Lib` 的游戏安装目录。可选环境变量 `FOODSHELVES_TEST_DLL` 指向实际的 `FoodShelves.dll`，用于额外验证渲染补丁。可将 `CLAIMS_TEST_DLL` 指向从 Claims 4.3.44 ZIP 中解压的 `claims.dll`，运行地块权限集成测试。

```powershell
$env:VINTAGE_STORY = 'D:\Games\VintageStory'
./build.ps1
dotnet run --project tests/OfflineNoSpoil.Tests -c Release --no-build
./package.ps1
```

Linux 下设置相同的环境变量后运行 `sh build.sh`，测试命令相同。源码在 `src/`，测试在 `tests/`。打包脚本校验 `Directory.Build.props` 与 `modinfo.json` 中的版本，生成 `artifacts/offlinenospoil-1.6.1.zip`。

## 许可证

[MIT License](LICENSE)
