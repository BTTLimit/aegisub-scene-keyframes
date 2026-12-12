// AegisubSceneKeyframes.cs —— 逆向重写版
//
// 原程序（2026-11-18 编译的 AegisubSceneKeyframes.exe）源码已丢失，本文件是按
// 反编译得到的字符串常量、方法表和 Aegisub 关键帧文件格式（keyframe format v1）
// 重写的等价实现。
//
// 流程：
//   1. 读 %TEMP%\AegisubSceneKeyframes_job.txt（video= / ass=）
//   2. 读同目录 config.ini（ffmpeg / ffprobe / threshold / mingap）
//   3. ffprobe 取 fps、时长与该视频所有 packet 的 pts（用来把转场的 pts 映射成帧号）
//   4. ffmpeg -vf "select='gt(scene,阈值)',showinfo" 扫全片，从 showinfo 行里抓 pts，
//      同时读 -progress 的 out_time_us 画进度条；可以中途取消（杀掉 ffmpeg）
//   5. 相邻关键帧不足 mingap 帧的丢掉
//   6. 写 "<ass 同名>_keyframes.txt"（# keyframe format v1 / fps / 帧号）
//   7. 找到 Aegisub 主窗口，走「Video → Open Keyframes…」把文件载进去
//
// 编译：build.cmd（用 .NET Framework 自带的 csc.exe）

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace AegisubSceneKeyframes
{
    internal static class Program
    {
        private const string JobName = "AegisubSceneKeyframes_job.txt";
        private static readonly Regex PtsRx = new Regex(@"\bpts:\s*(-?\d+)", RegexOptions.Compiled);
        private static readonly Regex OutTimeRx = new Regex(@"out_time_(?:us|ms)=(\d+)", RegexOptions.Compiled);

        private static bool Cli;
        private static volatile bool _cancelRequested;

        [STAThread]
        private static int Main(string[] args)
        {
            Cli = Array.IndexOf(args, "--cli") >= 0;
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string jobPath = Path.Combine(Path.GetTempPath(), JobName);

                var job = ReadKeyValues(jobPath);
                string video, ass;
                if (!job.TryGetValue("video", out video) || string.IsNullOrEmpty(video))
                    return Fail("任务文件里没有视频路径。\n\n" + jobPath);
                if (!File.Exists(video))
                    return Fail("视频文件不存在：\n\n" + video);
                job.TryGetValue("ass", out ass);

                var cfg = ReadKeyValues(Path.Combine(baseDir, "config.ini"));
                string ffmpeg = Get(cfg, "ffmpeg", "ffmpeg.exe");
                string ffprobe = Get(cfg, "ffprobe", "ffprobe.exe");
                double threshold = ParseDouble(Get(cfg, "threshold", "0.30"), 0.30);
                int minGap = (int)ParseDouble(Get(cfg, "mingap", "3"), 3);
                if (minGap < 0) minGap = 0;

                ShowStatus("读取视频信息…", 0);
                double fps = GetFps(ffprobe, video);
                if (fps <= 0) fps = 23.976;
                double duration = GetDuration(ffprobe, video);
                List<long> packetPts = GetPacketPts(ffprobe, video);

                ShowStatus("检测转场中…", 0);
                string filter = "select='gt(scene," + threshold.ToString("0.###", CultureInfo.InvariantCulture) + ")',showinfo";
                List<long> scenePts = DetectScenes(ffmpeg, video, filter, duration);

                if (_cancelRequested)
                {
                    HideForm();
                    if (Cli) Console.WriteLine("[cancel] 已取消。");
                    else MessageBox.Show("已取消。", "生成并加载转场关键帧", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                if (scenePts.Count == 0)
                {
                    HideForm();
                    return Fail("没有检测到转场。可以把 config.ini 里的 threshold 调小（例如 0.20）再试。");
                }

                ShowStatus("计算关键帧帧号…", 100);
                List<int> frames = MapFrames(scenePts, packetPts, fps, minGap);

                string outPath = BuildOutputPath(ass);
                if (!WriteKeyframes(outPath, fps, frames))
                    return Fail("写关键帧文件失败：\n\n" + outPath);

                HideForm();
                bool loaded = TryLoadIntoAegisub(ass, outPath);
                if (Cli)
                {
                    Console.WriteLine("[done] keyframes=" + outPath + " frames=" + frames.Count + " loaded=" + loaded);
                    return 0;
                }
                if (!loaded)
                {
                    MessageBox.Show(
                        "关键帧已生成：\n" + outPath + "\n\n但没有找到 Aegisub 窗口，" +
                        "请手动用「视频 → 打开关键帧…」载入。",
                        "生成并加载转场关键帧", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 0;
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        // ---------------- 配置 / 任务文件 ----------------

        private static Dictionary<string, string> ReadKeyValues(string path)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return d;
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim().Trim('"');
                if (k.Length > 0) d[k] = v;
            }
            return d;
        }

        private static string Get(Dictionary<string, string> d, string key, string fallback)
        {
            string v;
            return d.TryGetValue(key, out v) && !string.IsNullOrEmpty(v) ? v : fallback;
        }

        private static double ParseDouble(string s, double fallback)
        {
            double v;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        // ---------------- ffprobe / ffmpeg ----------------

        private static ProcessStartInfo ProbeStartInfo(string exe, string arguments)
        {
            return new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
        }

        private static string RunCapture(string exe, string arguments)
        {
            using (var p = Process.Start(ProbeStartInfo(exe, arguments)))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit();
                return stdout;
            }
        }

        private static double GetFps(string ffprobe, string video)
        {
            string text = RunCapture(ffprobe,
                "-v error -select_streams v:0 -show_entries stream=r_frame_rate -of default=nw=1:nk=1 \"" + video + "\"");
            string token = text.Split('\n')[0].Trim();
            if (token.Contains("/"))
            {
                string[] parts = token.Split('/');
                double a, b;
                if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out a) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out b) && b > 0)
                    return a / b;
            }
            return ParseDouble(token, 0);
        }

        private static double GetDuration(string ffprobe, string video)
        {
            string text = RunCapture(ffprobe,
                "-v error -select_streams v:0 -show_entries format=duration -of default=nw=1:nk=1 \"" + video + "\"");
            return ParseDouble(text.Split('\n')[0].Trim(), 0);
        }

        private static List<long> GetPacketPts(string ffprobe, string video)
        {
            string text = RunCapture(ffprobe,
                "-v error -select_streams v:0 -show_entries packet=pts -of csv=p=0 \"" + video + "\"");
            var list = new List<long>();
            foreach (string line in text.Split('\n'))
            {
                long v;
                string s = line.Trim().TrimEnd(',');
                if (s.Length > 0 && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                    list.Add(v);
            }
            list.Sort();
            return list;
        }

        /// <summary>扫全片抓转场 pts；同时按 -progress 更新进度，可被取消。</summary>
        private static List<long> DetectScenes(string ffmpeg, string video, string filter, double duration)
        {
            var args = "-hide_banner -nostdin -nostats -loglevel info -progress pipe:1 -i \"" + video + "\"" +
                       " -map 0:v:0 -vf \"" + filter + "\" -an -sn -f null NUL";

            var hits = new List<long>();
            var psi = ProbeStartInfo(ffmpeg, args);

            var p = new Process { StartInfo = psi };
            p.ErrorDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                Match m = PtsRx.Match(e.Data);
                if (m.Success)
                {
                    lock (hits) hits.Add(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                }
            };
            p.OutputDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                Match m = OutTimeRx.Match(e.Data);
                if (m.Success && duration > 0)
                {
                    double sec = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 1e6;   // us
                    int pct = (int)Math.Max(0, Math.Min(100, sec / duration * 100));
                    ShowStatus("检测转场中…", pct);
                }
            };

            p.Start();
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();

            while (!p.HasExited)
            {
                if (_cancelRequested) TryKill(p);
                Application.DoEvents();
                Thread.Sleep(50);
            }
            p.WaitForExit();

            if (_cancelRequested) return hits;
            if (p.ExitCode != 0 && hits.Count == 0)
                throw new InvalidOperationException("ffmpeg 检测失败（退出码 " + p.ExitCode + "）。");
            return hits;
        }

        private static void TryKill(Process p)
        {
            try { if (!p.HasExited) p.Kill(); } catch { }
        }

        // ---------------- 帧号映射 ----------------

        private static List<int> MapFrames(List<long> scenePts, List<long> packetPts, double fps, int minGap)
        {
            var frames = new List<int>();
            int last = int.MinValue;
            foreach (long pts in scenePts)
            {
                int index = packetPts.Count > 0 ? NearestIndex(packetPts, pts) : (int)Math.Round(FrameOf(pts, fps));
                if (index < 0) index = 0;
                if (frames.Count > 0 && index - last < Math.Max(1, minGap)) continue;
                frames.Add(index);
                last = index;
            }
            return frames;
        }

        private static double FrameOf(long pts, double fps)
        {
            // 没有 packet 表时的退路：showinfo 的 pts 以 1/90000 秒为单位
            return pts / 90000.0 * fps;
        }

        private static int NearestIndex(List<long> sorted, long value)
        {
            int lo = 0, hi = sorted.Count - 1;
            if (hi < 0) return -1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (sorted[mid] < value) lo = mid + 1; else hi = mid;
            }
            int best = lo;
            if (best > 0 && Math.Abs(sorted[best - 1] - value) <= Math.Abs(sorted[best] - value)) best--;
            return best;
        }

        // ---------------- 输出 ----------------

        private static string BuildOutputPath(string ass)
        {
            if (!string.IsNullOrEmpty(ass) && File.Exists(ass))
            {
                string dir = Path.GetDirectoryName(ass);
                string name = Path.GetFileNameWithoutExtension(ass);
                return Path.Combine(dir ?? ".", name + "_keyframes.txt");
            }
            return Path.Combine(Path.GetDirectoryName(Path.GetTempPath()) ?? ".", "keyframes.txt");
        }

        private static bool WriteKeyframes(string path, double fps, List<int> frames)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("# keyframe format v1\n");
                sb.Append("fps ").Append(fps.ToString("0.######", CultureInfo.InvariantCulture)).Append('\n');
                foreach (int f in frames) sb.Append(f).Append('\n');
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                return true;
            }
            catch { return false; }
        }

        // ---------------- 交给 Aegisub ----------------

        private static bool TryLoadIntoAegisub(string ass, string keyframesPath)
        {
            IntPtr hwnd = FindAegisubWindow(ass);
            if (hwnd == IntPtr.Zero) return false;

            IntPtr menu = GetMenu(hwnd);
            if (menu == IntPtr.Zero) return false;

            int cmd = FindMenuCommand(menu, "Open Keyframes", 0);
            if (cmd < 0) cmd = FindMenuCommand(menu, "打开关键帧", 0);
            if (cmd < 0) return false;

            PostMessage(hwnd, WM_COMMAND, new IntPtr(cmd), IntPtr.Zero);

            IntPtr dialog;
            if (!WaitForFileDialog(out dialog, 4000)) return false;

            Thread.Sleep(350);
            if (!FillFileName(dialog, keyframesPath))
            {
                try { Clipboard.SetText(keyframesPath); } catch { }
                MessageBox.Show(
                    "关键帧已生成：\n" + keyframesPath + "\n\n" +
                    "这个 Aegisub 的文件对话框不接受程序写入路径，已把路径复制到剪贴板。\n" +
                    "在对话框里按 Ctrl+V，再回车即可。",
                    "生成并加载转场关键帧", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            IntPtr open = FindOpenButton(dialog);
            if (open != IntPtr.Zero) PostMessage(open, BM_CLICK, IntPtr.Zero, IntPtr.Zero);

            for (int i = 0; i < 60; i++)
            {
                Thread.Sleep(100);
                if (!IsWindow(dialog)) return true;
            }
            return false;
        }
        private const uint WM_COMMAND = 0x0111;
        private const uint BM_CLICK = 0x00F5;
        private const uint MF_BYPOSITION = 0x400;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetMenu(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern IntPtr GetSubMenu(IntPtr hMenu, int pos);
        [DllImport("user32.dll")]
        private static extern int GetMenuItemCount(IntPtr hMenu);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetMenuString(IntPtr hMenu, uint id, StringBuilder text, int max, uint flags);
        [DllImport("user32.dll")]
        private static extern uint GetMenuItemID(IntPtr hMenu, int pos);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetWindowText(IntPtr hWnd, string text);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private static IntPtr FindAegisubWindow(string ass)
        {
            IntPtr found = IntPtr.Zero;
            string want = string.IsNullOrEmpty(ass) ? "" : Path.GetFileName(ass);
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h)) return true;
                var cls = new StringBuilder(256);
                GetClassName(h, cls, cls.Capacity);
                var title = new StringBuilder(512);
                GetWindowText(h, title, title.Capacity);
                string t = title.ToString();
                bool isAegisub = cls.ToString().IndexOf("Aegisub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 t.IndexOf("Aegisub", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isAegisub && (want.Length == 0 || t.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    found = h;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>递归遍历菜单树找命令（原版 WalkMenu 的做法）。</summary>
        private static int FindMenuCommand(IntPtr menu, string text, int depth)
        {
            if (depth > 4) return -1;
            int count = GetMenuItemCount(menu);
            for (int i = 0; i < count; i++)
            {
                IntPtr sub = GetSubMenu(menu, i);
                if (sub == IntPtr.Zero) continue;
                int subCount = GetMenuItemCount(sub);
                for (int j = 0; j < subCount; j++)
                {
                    var sb = new StringBuilder(256);
                    GetMenuString(sub, (uint)j, sb, sb.Capacity, MF_BYPOSITION);
                    string label = sb.ToString().Replace("&", "");
                    if (label.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        uint id = GetMenuItemID(sub, j);
                        if (id != 0xFFFFFFFF && id != 0) return (int)id;
                    }
                    IntPtr deeper = GetSubMenu(sub, j);
                    if (deeper != IntPtr.Zero)
                    {
                        int hit = FindMenuCommand(deeper, text, depth + 1);
                        if (hit >= 0) return hit;
                    }
                }
            }
            return -1;
        }

        private static bool WaitForFileDialog(out IntPtr dialog, int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                IntPtr d = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "#32770", null);
                if (d != IntPtr.Zero) { dialog = d; return true; }
                Thread.Sleep(100);
                waited += 100;
            }
            dialog = IntPtr.Zero;
            return false;
        }


        /// <summary>把路径写进文件名控件，写进去读回来一致才算成功。</summary>
        private static bool FillFileName(IntPtr dialog, string path)
        {
            IntPtr comboEx = FindWindowEx(dialog, IntPtr.Zero, "ComboBoxEx32", null);
            while (comboEx != IntPtr.Zero)
            {
                IntPtr combo = FindWindowEx(comboEx, IntPtr.Zero, "ComboBox", null);
                if (combo != IntPtr.Zero)
                {
                    IntPtr inner = FindWindowEx(combo, IntPtr.Zero, "Edit", null);
                    if (inner != IntPtr.Zero && TrySetText(inner, path)) return true;
                }
                comboEx = FindWindowEx(dialog, comboEx, "ComboBoxEx32", null);
            }
            IntPtr edit = FindWindowEx(dialog, IntPtr.Zero, "Edit", null);
            while (edit != IntPtr.Zero)
            {
                if (TrySetText(edit, path)) return true;
                edit = FindWindowEx(dialog, edit, "Edit", null);
            }
            return false;
        }

        private static bool TrySetText(IntPtr edit, string path)
        {
            for (int i = 0; i < 2; i++)
            {
                SetWindowText(edit, path);
                Thread.Sleep(60);
                var sb = new StringBuilder(1024);
                GetWindowText(edit, sb, sb.Capacity);
                if (sb.ToString() == path) return true;
            }
            return false;
        }
        /// <summary>文件名输入框：优先走 ComboBoxEx32 → ComboBox → Edit，找不到再退回第一个 Edit。</summary>
        private static IntPtr FindFileNameEdit(IntPtr dialog)
        {
            IntPtr comboEx = FindWindowEx(dialog, IntPtr.Zero, "ComboBoxEx32", null);
            if (comboEx != IntPtr.Zero)
            {
                IntPtr combo = FindWindowEx(comboEx, IntPtr.Zero, "ComboBox", null);
                if (combo != IntPtr.Zero)
                {
                    IntPtr inner = FindWindowEx(combo, IntPtr.Zero, "Edit", null);
                    if (inner != IntPtr.Zero) return inner;
                }
            }
            IntPtr edit = FindWindowEx(dialog, IntPtr.Zero, "Edit", null);
            IntPtr first = edit;
            while (edit != IntPtr.Zero)
            {
                var txt = new StringBuilder(512);
                GetWindowText(edit, txt, txt.Capacity);
                if (txt.ToString().Length > 0) return edit;
                edit = FindWindowEx(dialog, edit, "Edit", null);
            }
            return first;
        }

        private static IntPtr FindOpenButton(IntPtr dialog)
        {
            var sb = new StringBuilder(64);
            IntPtr btn = FindWindowEx(dialog, IntPtr.Zero, "Button", null);
            while (btn != IntPtr.Zero)
            {
                GetWindowText(btn, sb, sb.Capacity);
                string t = sb.ToString();
                if (t.StartsWith("Open", StringComparison.OrdinalIgnoreCase) || t.StartsWith("打开"))
                    return btn;
                btn = FindWindowEx(dialog, btn, "Button", null);
            }
            return IntPtr.Zero;
        }

        /// <summary>写入后读回校验，防止对话框还没准备好就点 Open。</summary>
        private static bool SetTextVerified(IntPtr edit, string text)
        {
            for (int i = 0; i < 3; i++)
            {
                SetWindowText(edit, text);
                Thread.Sleep(60);
                var sb = new StringBuilder(1024);
                GetWindowText(edit, sb, sb.Capacity);
                if (sb.ToString() == text) return true;
            }
            return false;
        }

        // ---------------- 状态窗口 ----------------

        private static Form _form;
        private static Label _label;
        private static ProgressBar _bar;

        private static void ShowStatus(string text, int percent)
        {
            if (Cli)
            {
                Console.WriteLine("[status] " + text + (percent > 0 ? " " + percent + "%" : ""));
                return;
            }
            if (_form == null) BuildForm();
            if (_label != null) _label.Text = text;
            if (_bar != null) _bar.Value = Math.Max(0, Math.Min(100, percent));
            Application.DoEvents();
        }

        private static void BuildForm()
        {
            _form = new Form
            {
                Text = "生成并加载转场关键帧",
                ClientSize = new System.Drawing.Size(400, 130),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false,
                MinimizeBox = false,
                TopMost = true
            };
            _label = new Label
            {
                Text = "准备中…",
                Left = 16,
                Top = 16,
                Width = 368,
                Height = 24
            };
            _bar = new ProgressBar
            {
                Left = 16,
                Top = 48,
                Width = 368,
                Height = 18,
                Minimum = 0,
                Maximum = 100
            };
            var cancel = new Button
            {
                Text = "取消",
                Left = 304,
                Top = 84,
                Width = 80,
                Height = 28
            };
            cancel.Click += delegate { _cancelRequested = true; };
            _form.Controls.Add(_label);
            _form.Controls.Add(_bar);
            _form.Controls.Add(cancel);
            _form.Show();
        }

        private static void HideForm()
        {
            if (Cli) return;
            if (_form != null) { _form.Hide(); _form.Dispose(); _form = null; }
        }

        private static int Fail(string message)
        {
            HideForm();
            if (Cli) { Console.WriteLine("[error] " + message); return 1; }
            MessageBox.Show(message, "生成并加载转场关键帧", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}





