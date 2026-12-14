# Flight-Simulation

## 在另一台电脑上打开工程

安装 Git、Git LFS 和 Unity Hub，再通过 Unity Hub 安装 Unity 编辑器 `2022.3.62f2c1`。在终端运行：

```powershell
git lfs install
git clone --branch codex/unity-project --single-branch https://github.com/yuxintang5101-cpu/Flight-Simulation.git
cd Flight-Simulation
git lfs pull
```

请用 Git 克隆来取得 LFS 管理的大型模型和 Cesium 原生插件。然后在 Unity Hub 里选择 **Add → Add project from disk**，指定包含 `Assets`、`Packages` 和 `ProjectSettings` 的项目根目录。首次打开时保持联网，让 Unity 解析依赖并导入资源。

主场景是 `Assets/FlightSimPlatform/Samples/Scenes/FlightSim_KTEX_V2.unity`。使用文档在 `Docs/`，数据分析和设备检查脚本在 `Tools/`。

加载 Cesium 在线地图或地形时，请在 Unity 的 **Cesium → Cesium** 窗口连接自己的 Cesium ion 账户并设置具备所需资产读取权限的项目令牌。请将令牌保存在本机。
