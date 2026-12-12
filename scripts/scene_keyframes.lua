-- 生成并加载“转场关键帧”
--
-- 作用：检测当前 Aegisub 里打开的视频的转场，生成 Aegisub 关键帧文件，
--       并自动通过“视频 → 打开关键帧…”把它载入当前窗口。
--
-- 依赖：
--   * 同目录 ../scene_keyframes/AegisubSceneKeyframes.exe（由 install.ps1 安装/编译）
--   * ffmpeg / ffprobe（路径写在 ../scene_keyframes/config.ini）
--
-- 快捷键：Alt+Shift+K（由 install.ps1 写入 hotkey.json）

script_name = "生成并加载转场关键帧"
script_description = "检测当前视频的转场，生成 Aegisub 关键帧文件并自动载入当前窗口（Alt+Shift+K）。"
script_author = "DeepSeek"
script_version = "1.0.0"

local MACRO_NAME = "生成并加载转场关键帧"
local HELPER_EXE = "AegisubSceneKeyframes.exe"
local JOB_NAME = "AegisubSceneKeyframes_job.txt"

-- 取本脚本所在目录（Aegisub 的 autoload 目录）。
local function script_dir()
    local src = debug.getinfo(1, "S").source
    if src:sub(1, 1) == "@" then
        src = src:sub(2)
    end
    local dir = src:match("^(.*)[/\\][^/\\]*$")
    return dir or "."
end

-- autoload 的上一级就是 automation 目录，辅助程序放在 automation/scene_keyframes。
local function helper_path()
    local dir = script_dir()
    local automation = dir:match("^(.*)[/\\][^/\\]+$") or dir
    return automation .. "\\scene_keyframes\\" .. HELPER_EXE
end

local function file_exists(path)
    local f = io.open(path, "rb")
    if f then
        f:close()
        return true
    end
    return false
end

local function run_macro(subs, selected_lines)
    local props = aegisub.project_properties()
    local video = props and props.video_file or ""
    if not video or video == "" then
        aegisub.set_status_text("请先打开视频，再运行“生成并加载转场关键帧”。")
        return
    end

    local exe = helper_path()
    if not file_exists(exe) then
        aegisub.set_status_text("找不到 " .. HELPER_EXE .. "，请先运行 install.ps1 安装插件。")
        return
    end

    -- 任务文件放在 %TEMP%，避免安装目录只读、也避免中文路径传参问题。
    local tmp = os.getenv("TEMP")
    if not tmp or tmp == "" then
        tmp = aegisub.decode_path("?user")
    end
    local job = tmp .. "\\" .. JOB_NAME

    local f, err = io.open(job, "wb")
    if not f then
        aegisub.set_status_text("无法写入任务文件：" .. tostring(err))
        return
    end
    f:write("video=", video, "\n")
    f:write("ass=", aegisub.file_name() or "", "\n")
    f:close()

    -- start /b：不等待辅助程序结束，宏立刻返回，Aegisub 保持可操作。
    os.execute('start "" /b "' .. exe .. '"')

    aegisub.set_status_text("已开始检测转场，完成后会自动载入关键帧（进度见任务栏窗口）。")
end

aegisub.register_macro(MACRO_NAME, script_description, run_macro)
