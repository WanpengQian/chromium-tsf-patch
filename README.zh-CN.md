# ChromiumTsfPatch

[English](README.md)

一个 Windows 小工具，用来绕过 Chromium 的一个 bug：远程桌面连接或会话切换之后，在中文、日文、韩文输入法下，
Chrome、Edge、VS Code 以及其他 Chromium / Electron 程序不再接受键盘和鼠标输入。

上游问题单：https://issues.chromium.org/issues/328859185

![管理窗口](docs/screenshot.png)

## 症状

- 用远程桌面连上电脑，或者远程用完后回到电脑前登录。
- Chromium 系程序的窗口看起来是活的，但打字没反应，点击也没反应。
- 切到别的窗口再切回来，之前按的键会一下子冒出来，然后又卡住。
  往往要反复很多次才恢复；重启这个程序一定能好。
- 记事本这类原生程序不受影响。
- 只在当前输入法是 IME（微软拼音、微软日文输入法等）时出现。

## 下载和使用

从 [Releases](../../releases) 页面下载 `ChromiumTsfPatch.exe`，双击运行。

- **安装 / 更新**：复制到 `%LOCALAPPDATA%\ChromiumTsfPatch\`，设为登录后自动启动，并启动后台常驻。
  不需要管理员权限。
- 列表里是找到的 Chromium 进程和各自的修补状态。程序启动约半分钟后才会出现在列表里，
  后台常驻会在这之前就把它修补好。
- **卸载**：全部移除。在"设置 → 应用"里也能卸载。
- 界面语言跟随 Windows 的显示语言（英文、日文、中文）。

命令行（都是静默执行）：`/install`、`/uninstall`、`/start`、`/stop`。

程序没有代码签名，SmartScreen 可能会要求确认；杀毒软件也可能对"写入其他进程内存"的行为报警。

## 它做了什么

Chromium 的 `TSFTextStore::RequestLock`（`ui/base/ime/win/tsf_text_store.cc`）开头有这样一段：

```cpp
// If the text input type has already switched to NONE in the text input
// client, then do nothing. See crbug.com/1483978.
if (text_input_client_->GetTextInputType() == ui::TEXT_INPUT_TYPE_NONE) {
  return E_FAIL;
}
```

远程桌面接管会话时，Windows 会重启 `ctfmon.exe`，TSF 随后向程序里的每个文本存储重新申请读写锁。
如果这时没有输入框有焦点，请求就命中这个提前返回。此后 TSF 不再为这个窗口申请读写锁，
输入法的编辑写不进去，按键事件永远不完成，Windows 于是扣住这个窗口后续的全部键盘和鼠标输入。

本工具把这个判断的条件跳转在**运行中进程的内存里**改成空操作，让锁照常授予。磁盘上的文件不改。
程序重启后恢复原样，所以由后台常驻对新启动的进程再修补一次（每 5 秒检查一次）。

分析过程和调试器日志见上游问题单里的评论。

## 安全措施

- 按机器码特征定位，要求在模块（`chrome.dll`、`msedge.dll` 或 Electron 程序的主程序）里**只匹配到一处**，否则不动。
- 写入前核对进程内存在该位置前后与磁盘文件完全一致，否则不动。
- 只处理当前会话里的 64 位进程。以管理员身份运行的程序打不开，会跳过。
- 程序升级后如果这段代码变了、特征对不上，工具就不再修补它。

被绕过的这个判断当初是有原因的（Chromium 取消组合时重入 `RequestLock`，crbug.com/1483978）。
后来的 Chromium 改动已经单独处理了那种重入，测试中也没有发现问题，但这终究是绕过，不是修复。
风险自负；Chromium 正式修复之后请卸载它。

## 测试情况

Windows 10 22H2 + 微软拼音：Chrome 158.0.8127.38 和 VS Code 1.148.0（Chromium 150）在同一次远程桌面
会话切换中，不修补会卡死，修补后输入正常。Edge 和 Copilot 应用（`msedge.dll`）能匹配并修补，但没有单独验证。
其他 Electron 程序只要特征匹配就能用，匹配上的会出现在列表里。

## 构建

运行 `.\build.ps1`。它使用 Windows 10/11 自带的 .NET Framework 4.x C# 编译器，不需要安装 SDK。
产物是 `dist\ChromiumTsfPatch.exe`。

- `src\ChromiumTsfPatch.cs`：定位与修补（`Patcher`）、查找进程（`Scanner`）。
- `src\App.cs`：安装卸载与后台常驻（`Setup`）、窗口（`MainForm`）、界面文本（`L`）。

## 许可证

MIT。与 Google、Microsoft 无关。
