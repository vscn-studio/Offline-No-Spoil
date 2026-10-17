# 贡献指南

感谢参与 `Offline No Spoil`。提交代码前，请先确认修改与服务端模组的范围一致，并在测试副本中验证游戏内行为。

## 开发环境

- .NET SDK 10.0 或更高版本
- Vintage Story 1.22.0 或更高版本
- `VINTAGE_STORY` 环境变量，指向包含 `VintagestoryAPI.dll`、`Mods/VSSurvivalMod.dll`、`Mods/VSEssentials.dll` 和 `Lib/Newtonsoft.Json.dll` 的游戏目录

PowerShell 示例：

```powershell
$env:VINTAGE_STORY = 'D:\Games\VintageStory'
dotnet build OfflineNoSpoil.slnx -c Release
dotnet run --project OfflineNoSpoil.Tests/OfflineNoSpoil.Tests.csproj -c Release
```

可选设置 `FOODSHELVES_TEST_DLL` 为实际安装的 `FoodShelves.dll` 完整路径，测试会额外验证网格缓存与绘制顺序两个补丁是否适用于该 DLL；不设置时仍运行网格缓存及已保存动画恢复的回归测试。

## 提交修改

1. 保持修改聚焦；不要提交 `bin/`、`obj/`、`artifacts/` 或本地游戏文件。
2. 为配置校验、通配符匹配、腐败进度计算等可独立验证的逻辑补充测试。
3. 运行构建和测试命令，并确认没有新增编译器警告或持续刷新的逐物品日志。
4. 提交信息使用简短、明确的动词描述，例如 `Fix container owner cleanup`。

涉及玩家数据格式、配置字段或兼容性时，请同步更新 `README.md` 和 `CHANGELOG.md`。
