# Aegisub 转场关键帧

在 Aegisub 里按一个键，自动检测当前视频的**硬切/转场**，生成关键帧文件并直接载入当前窗口——不用自己拉时间轴找切点。

```
Alt+Shift+K  →  扫全片 → 生成 xxx_keyframes.txt → 视频 → 打开关键帧
```

## 组成

| 文件 | 说明 |
| --- | --- |
| `src/AegisubSceneKeyframes.cs` | 主程序（C#，单文件） |
| `build.cmd` | 用 .NET Framework 自带的 `csc.exe` 编译，不需要装 SDK |
| `config.ini` | ffmpeg 路径、灵敏度、最小间隔 |
| `scripts/scene_keyframes.lua` | Aegisub 宏：写任务文件 + 拉起主程序 |

安装：把 `AegisubSceneKeyframes.exe`、`config.ini` 放进 `Aegisub\automation\scene_keyframes\`，
`scene_keyframes.lua` 放进 `Aegisub\automation\autoload\`。

## 工作原理

1. Lua 宏把当前视频和字幕路径写进 `%TEMP%\AegisubSceneKeyframes_job.txt`，然后 `start /b` 拉起 exe（宏立刻返回，不卡 Aegisub）
2. exe 用 `ffprobe` 取帧率，以及**全部视频帧的 pts 列表**
3. `ffmpeg -vf "select='gt(scene,阈值)',showinfo"` 扫全片，从 showinfo 行里抓转场帧的 `pts`
4. 用 pts 去第 2 步的列表里找最近的下标 —— 这样不用换算时间基，得到的就是**帧号**
5. 相邻关键帧间隔小于 `mingap` 的丢掉，避免同一个切点重复
6. 写出 `# keyframe format v1` 格式的关键帧文件
7. 找到 Aegisub 窗口，走菜单「Video → Open Keyframes…」，把路径填进对话框

## 配置

`config.ini`（改完立即生效，不用重装）：

```ini
# ffmpeg.exe 的完整路径；只写 ffmpeg.exe 表示用 PATH 里的
ffmpeg=C:\Software_Portable\ffmpeg-...\bin\ffmpeg.exe
# 转场灵敏度 0~1，越小越灵敏（0.30 适合大多数动画/实拍）
threshold=0.30
# 两处关键帧之间至少间隔多少帧
mingap=3
```

`ffprobe` 默认取同目录或 PATH 里的 `ffprobe.exe`，也可以在 ini 里用 `ffprobe=` 指定。

## 命令行

```bat
AegisubSceneKeyframes.exe --cli
```

`--cli` 不弹窗、把状态打到控制台，方便脚本调用和自测（读的仍然是 `%TEMP%` 里那份任务文件）。

## 关键帧文件格式

Aegisub 的 keyframes 文本格式：

```
# keyframe format v1
fps 60
1380
1444
1491
...
```

第一行版本，第二行帧率，之后每行一个帧号。

## 验证情况

| 测试 | 结果 |
| --- | --- |
| 40 秒片段（60 fps，`threshold=0.30`、`mingap=3`） | 1.1 秒跑完，8 个关键帧，进度条走到 47% 时刷出 |
| 24 分钟全片 | 约 137 秒，29 个关键帧 |
| 取消 | 运行中点「取消」，`ffmpeg` 子进程在 3 秒内消失，主程序停在「已取消。」 |
| 真实视频（《学生会也有穴》第 9 集，435 MB / 24 分钟 / 23.976 fps） | 约 40 秒跑完，写出 **496 个关键帧**（2815 字节） |
| 真机 Aegisub（3.5.1 中文界面） | 「视频 → 打开关键帧…」**能触发**，对话框正常弹出 |
| 对话框自动填路径 | **失败**：这个 Aegisub 的文件对话框不吃 WM_SETTEXT / CDM_SETCONTROLTEXT，路径写不进去，最后点「打开」时是空的，对话框会停在那里 |
| 与原版比对 | **未做成**：原版在没有 Aegisub 运行时不产出文件（6 分钟未生成），没法逐字节对照 |

所以能确认的是：重写版自己跑得通、进度和取消都有效；但**输出是否和原版逐帧一致没有验证**。要对照得开着 Aegisub 同片各跑一次。

## 源码说明

原版 exe 编译于 2026-11-18，源码丢失。后来用 ILSpy 反编译把源码取回来了：

```bash
dotnet tool install --global ilspycmd --version 9.1.0.7988
ilspycmd -o decompiled AegisubSceneKeyframes.exe
```

`src/AegisubSceneKeyframes.cs` 就是反编译结果，做了两处纯语法降级让它能用 .NET Framework 自带的老 csc 编译：

1. `out var x` → 先声明再 `out x`（C# 5 不支持内联声明）
2. `using Process p = ...;` → 普通声明（C# 8 的 using 声明）

逻辑一行没动。编译出的 exe 放进 Aegisub 实测：检测、写文件、开对话框、填路径、载入、关对话框全流程通过，`last_run.log` 记到 `loaded ok`。

## 关键实现（原版就是这么写的）

- 对话框按 **Aegisub 的进程号**等：`WaitForFileDialog(pid, 6000)`
- 文件名输入框用 **UI Automation 的 ValuePattern** 写值（失败再退回 `SetWindowText`），写完读回校验，最多 8 次
- 「打开」按钮用 **`SendMessage(BM_CLICK)`**（同步），不是 `PostMessage`
- 关键帧文件写到**视频所在目录**：`<视频名>_keyframes.txt`

## 许可

[MIT](LICENSE)
