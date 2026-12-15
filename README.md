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

测试使用假 adb，不会连接真机。界面截图脚本（`tests/screenshot_app.py`）依赖的环境变量钩子只在 Debug 构建里编译，截图时需用 Debug 产物。

## 使用

1. 手机打开 USB 调试，或点“Wi-Fi 连接”（第一次先配对）；
2. 点“刷新设备”，勾选要处理的应用；
3. “卸载选中”或“恢复选中”，日志可导出。

勾选「卸载前备份 APK」时，会把 APK（含 split 包）备份到程序目录的 `Backup\<时间>\<包名>\`（默认不勾选、不备份）。备份失败只记日志、不影响卸载。

卸载日志里的两个规则：规则 1 是 `pm uninstall`；HyperOS 4 起会拒绝，提示 `only root can delete system app`（HyperOS 3 及以前 `pm uninstall` 正常，不会走到规则 2）。这时自动尝试规则 2，具体原理见下一节。

## 规则 2：dex + app_process 是怎么工作的

`pm uninstall` 只是 PackageManagerService 外面的一层 shell 命令。HyperOS 4 起在这层加了限制，shell 执行时会直接返回：

```
Failure [only root can delete system app for a particular user]
```

限制在命令层，Binder 接口本身仍然接受 shell（uid 2000）的调用。规则 2 跳过 `pm`，直接调用隐藏接口：

1. 把内置的 `Assets/UninstallHelper.dex`（2.7 KB）推到 `/data/local/tmp/debloat_helper_<随机>.dex`
2. 用 `app_process` 以 shell 身份运行 dex 里的 `PackageUninstaller`
3. 反射拿到 `ActivityThread.getPackageManager()`，调用  
   `IPackageManager.deletePackageAsUser(包名, 版本号, observer, userId, DELETE_SYSTEM_APP)`
4. 删除是异步的，程序轮询 `pm list packages` 确认包已消失（最多等 6 秒）
5. 无论成功、失败还是取消，都删除手机上的 dex 和本机临时文件

几个关键点：

- **版本号**从 `dumpsys package` 的 `Packages` 段读取。同名包在 `Hidden system packages` 里还有一份旧副本，要避开，否则版本对不上
- dex 启动后先检查 `Process.myUid() == 2000`，不是 shell 就退出
- 只处理 user 0；APK 仍在系统分区，随时可以用 `cmd package install-existing --user 0` 恢复
- 不需要 root，也不需要 Shizuku / Dhizuku —— adb shell 本身就是 uid 2000
- dex 是编译期生成一次后固定不变的，内嵌在 exe 里，不是每次运行重新生成；只有规则 1 被系统拒绝时才会用到

`deletePackageAsUser` 是隐藏 API，不同 ROM 的签名可能变化。方法找不到或调用失败时，程序会记日志并把该应用标为失败，不影响其他应用。

## 图标

图标素材来自 Microsoft Fluent Emoji（MIT），许可见 `LICENSE-FluentEmoji.txt`；成品为 `app.ico`。

## 许可

除另有说明外，本项目代码采用 [PolyForm Noncommercial License 1.0.0](https://polyformproject.org/licenses/noncommercial/1.0.0)，全文见 `LICENSE`：允许非商业用途的使用、修改和分发，禁止商业用途。图标素材仍按上述 MIT 许可。
