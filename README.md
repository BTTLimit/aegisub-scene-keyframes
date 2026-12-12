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

同一段视频（`打轴参考.mp4`，60 fps）、同一份 `config.ini`（`threshold=0.30`、`mingap=3`）：

| | 结果 |
| --- | --- |
| 重写版 | 137 秒完成，生成 29 个关键帧（`# keyframe format v1` / `fps 60`） |
| 原版 | 6 分钟内没有产出文件（在没有 Aegisub 运行的情况下），无法直接比对 |

**所以「输出与原版逐字节相同」这条没有验证过。** 能确认的是：重写版用自己的流程能稳定产出 Aegisub 可读的关键帧文件；原版似乎要在 Aegisub 窗口存在时才写文件，这点可能和重写版不同（重写版先写文件、再尝试载入）。

真正的对照需要在装了 Aegisub、打开同一集的情况下两边各跑一次。

## 源码说明

原版 exe 是 2026-11-18 编译的，**源码已丢失**。本仓库的 C# 是按反编译得到的字符串常量与方法表重写的等价实现，过程记在 [docs/逆向记录.md](docs/逆向记录.md)。

行为上对齐原版，包括：

- 任务文件 / config.ini 的键名与默认值
- ffprobe 的两条命令、ffmpeg 的滤镜串
- `# keyframe format v1` 文件头与 `fps` 行
- 菜单项按英文 "Open Keyframes" 查找（所以 Aegisub 用英文界面时最稳）

## 许可

[MIT](LICENSE)
