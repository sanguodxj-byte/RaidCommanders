# 袭击增强：指挥官与特殊兵种 (Raid Commanders — RimWorld 1.7)

面向 **RimWorld 1.7 (.NET 10 / `net10.0`)** 从零重做的完整战术袭击增强模组。严格遵循 RimMod 规范（标准 `LoadFolders.xml`、ASCII 程序集命名、`[DefOf]` 零反射热路径、完整中英双语 `Keyed`/`DefInjected` 本地化、全状态 `IExposable` 存档安全）。

## 编译与部署（Windows / RimWorld 1.7）

1. 确保本机已安装 **.NET 10 SDK** 与 **RimWorld 1.7**（以及 Steam Workshop Harmony `2009463077`）。
2. 在 PowerShell 中运行：

```powershell
cd Source\RaidCommanders
.\Build.ps1 -RimWorldDir "D:\Steam\steamapps\common\RimWorld" -DeployToMods
```

编译产物 `RaidCommanders.dll` 将直接输出到 `1.7\Assemblies\RaidCommanders.dll`，加上 `-DeployToMods` 会自动同步至 `RimWorld\Mods\RaidCommanders`。
