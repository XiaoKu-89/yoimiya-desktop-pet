# XiaoGongPet v3.0 源码

日常使用/更新详情见系列根目录的 `README.md`。

## 目录

- `MainWindow.xaml`、`MainWindow.xaml.cs`：透明顶层窗口、状态机、动画、托盘、右键菜单。
- `PetSettings.cs`、`AppPaths.cs`：`settings.json` 原子保存、日志路径。测试时可用环境变量 `XIAOGONG_PET_DATA_DIR` 重定向数据目录。
- `AutoStartManager.cs`：当前用户 `Run` 键读写，能识别旧版本路径。
- `NativeMethods.cs`：Win32 物理像素坐标、显示器工作区和 DPI。
- `assets/`：已烘焙的 12 张 RGBA 素材及透明托盘图标，来源于原 v2.0 的 12 张白底图。
- `tools/prepare_assets.py`：离线把 v2.0 白底图做成本工程的 RGBA 素材（保留原轮廓和透明区域，白边改描边色）。

## 构建

需要 .NET 10 SDK（x64）。在工程目录：

```powershell
# 日常轻量版：依赖机器的 .NET 10 Desktop Runtime
dotnet publish XiaoGongPet.csproj -c Release -o out\light --self-contained false -p:PublishSingleFile=false

# 自包含便携版：单文件但不做单文件压缩（压缩会显著增加工作集）
dotnet publish XiaoGongPet.csproj -c Release -o out\portable
```

只改美术时重新烘焙：

```powershell
python tools\prepare_assets.py
```

## 行为边界

- 程序只允许一个实例；第二次启动向第一个实例发送命名事件并退出。
- 设置：`%LOCALAPPDATA%\XiaoGongPet\settings.json`；日志：同目录 `pet.log`。
- 窗口没有传统标题栏，关闭/Alt+F4 会隐藏到托盘；退出用菜单。
- 透明区域能点击穿透是 WPF 分层窗口自身行为，不额外设置 Region。
