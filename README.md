# 安卓系统应用精简助手

把 32 个旧的 adb 卸载脚本里可安全移除的应用，加上 14 个运营商遥测 / 自注册组件，整合成一个带界面的 Windows 小工具：USB / Wi-Fi 无线调试连接手机，批量卸载或恢复应用，支持自定义包名。

只对当前用户（user 0）移除应用，随时可以恢复；只依赖 adb，不需要 root。

## 环境

- 构建：.NET 10 SDK
- 运行：.NET 10 桌面运行时
- adb：仓库不包含 `platform-tools`。把 Android SDK 的 `platform-tools` 文件夹放到工程根目录（发布时会一起复制到输出目录），或直接放到 exe 同目录。

## 构建 / 发布

在工程根目录运行：

```
dotnet publish DebloatAssistant.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

发布出的 `DebloatAssistant.exe` 依赖 .NET 10 桌面运行时；`platform-tools\` 要和 exe 放在同一目录。

## 测试

```
dotnet run --project tests -c Release -- "<python.exe 路径>" "<tests/fake_adb.py 路径>"
```

测试使用假 adb，不会连接真机。

## 使用

1. 手机打开 USB 调试，或点“Wi-Fi 连接”（第一次先配对）；
2. 点“刷新设备”，勾选要处理的应用；
3. “卸载选中”或“恢复选中”，日志可导出。

勾选「卸载前备份 APK」时，会把 APK（含 split 包）备份到程序目录的 `Backup\<时间>\<包名>\`（默认不勾选、不备份）。备份失败只记日志、不影响卸载。

卸载日志里的两个规则：规则 1 是 `pm uninstall`；部分系统（如 HyperOS）会拒绝，提示 `only root can delete system app`。这时自动尝试规则 2：把内置的卸载组件（`Assets/UninstallHelper.dex`，2.7 KB）推到 `/data/local/tmp`，用 `app_process` 以 shell 身份直接调用系统包管理接口完成卸载；用完（包括失败或取消）自动删除手机上的临时文件，不留残留。

原脚本里的“应用商店”“系统更新”风险过高（原标注“不要卸载，会卡米”），程序未收录。

## 图标

图标素材来自 Microsoft Fluent Emoji（MIT），许可见 `LICENSE-FluentEmoji.txt`；成品为 `app.ico`。
