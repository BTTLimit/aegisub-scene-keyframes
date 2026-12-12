// AegisubSceneKeyframes.cs —— 逆向重写版
//
// 原程序（2026-11-18 编译的 AegisubSceneKeyframes.exe）源码已丢失，本文件是按
// 反编译得到的字符串常量、方法表和 Aegisub 关键帧文件格式（keyframe format v1）
// 重写的等价实现。
//
// 流程：
//   1. 读 %TEMP%\AegisubSceneKeyframes_job.txt（video= / ass=）
//   2. 读同目录 config.ini（ffmpeg / ffprobe / threshold / mingap）
//   3. ffprobe 取 fps 与该视频所有 packet 的 pts（用来把转场的 pts 映射成帧号）
//   4. ffmpeg -vf "select='gt(scene,阈值)',showinfo" 扫全片，从 showinfo 行里抓 pts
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
        private static readonly Regex PtsTimeRx = new Regex(@"\bpts_time:\s*([0-9.]+)", RegexOptions.Compiled);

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

                ShowStatus("读取视频信息…");
                double fps = GetFps(ffprobe, video);
                if (fps <= 0) fps = 23.976;

                List<long> packetPts = GetPacketPts(ffprobe, video);
                double duration = GetDuration(ffprobe, video);

                ShowStatus("检测转场中…");
                string filter = "select='gt(scene," + threshold.ToString("0.###", CultureInfo.InvariantCulture) + ")',showinfo";
                List<long> scenePts = DetectScenes(ffmpeg, video, filter, duration);

                if (scenePts.Count == 0)
                {
                    HideForm();
                    MessageBox.Show(
                        "没有检测到转场。可以把 config.ini 里的 threshold 调小（例如 0.20）再试。",
                        "生成并加载转场关键帧", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                ShowStatus("计算关键帧帧号…");
                List<int> frames = MapFrames(scenePts, packetPts, fps, minGap);

                string outPath = BuildOutputPath(ass);
                if (!WriteKeyframes(outPath, fps, frames))
                    return Fail("写关键帧文件失败：\n\n" + outPath);

                HideForm();
                bool loaded = TryLoadIntoAegisub(ass, outPath);
                if (Cli)
                {
                    Console.WriteLine("[done] keyframes=" + outPath + " loaded=" + loaded);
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

        private static string RunCapture(string exe, string arguments)
        {
            var psi = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(psi))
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

        private static List<long> DetectScenes(string ffmpeg, string video, string filter, double duration)
        {
            var args = "-hide_banner -nostdin -nostats -loglevel info -progress pipe:1 -i \"" + video + "\"" +
                       " -map 0:v:0 -vf \"" + filter + "\" -an -sn -f null NUL";

            var psi = new ProcessStartInfo(ffmpeg, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var hits = new List<long>();
            using (var p = Process.Start(psi))
            {
                // showinfo 走 stderr；-progress 走 stdout
                while (!p.StandardError.EndOfStream)
                {
                    string line = p.StandardError.ReadLine();
                    if (line == null) break;
                    Match m = PtsRx.Match(line);
                    if (m.Success)
                        hits.Add(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                }
                p.WaitForExit();
                if (p.ExitCode != 0 && hits.Count == 0)
                    throw new InvalidOperationException("ffmpeg 检测失败（退出码 " + p.ExitCode + "）。");
            }
            return hits;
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

            int videoMenu = FindMenuCommand(menu, hwnd, "Open Keyframes");
            if (videoMenu < 0) return false;

            PostMessage(hwnd, WM_COMMAND, new IntPtr(videoMenu), IntPtr.Zero);
            IntPtr dialog;
            if (!WaitForFileDialog(out dialog, 3000)) return false;

            IntPtr edit = FindFileNameEdit(dialog);
            if (edit == IntPtr.Zero) return false;
            SetWindowText(edit, keyframesPath);

            IntPtr open = FindOpenButton(dialog);
            if (open != IntPtr.Zero) SendMessage(open, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
            return true;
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
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);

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
                if (cls.ToString().IndexOf("Aegisub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.IndexOf("Aegisub", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (want.Length == 0 || t.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        found = h;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static int FindMenuCommand(IntPtr menu, IntPtr hwnd, string text)
        {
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
                    if (sb.ToString().IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                        return (int)GetMenuItemID(sub, j);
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

        private static IntPtr FindFileNameEdit(IntPtr dialog)
        {
            IntPtr edit = FindWindowEx(dialog, IntPtr.Zero, "Edit", null);
            while (edit != IntPtr.Zero)
            {
                var cls = new StringBuilder(64);
                GetClassName(edit, cls, cls.Capacity);
                var txt = new StringBuilder(512);
                GetWindowText(edit, txt, txt.Capacity);
                if (txt.ToString().Length > 0) return edit;
                edit = FindWindowEx(dialog, edit, "Edit", null);
            }
            return IntPtr.Zero;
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

        // ---------------- 极简状态窗口 ----------------

        private static bool Cli;
        private static Form _form;
        private static Label _label;

        private static void ShowStatus(string text)
        {
            if (Cli) { Console.WriteLine("[status] " + text); return; }
            ShowStatusGui(text);
        }

        private static void ShowStatusGui(string text)
        {
            if (_form == null)
            {
                _form = new Form
                {
                    Text = "生成并加载转场关键帧",
                    Width = 380,
                    Height = 120,
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    StartPosition = FormStartPosition.CenterScreen,
                    MaximizeBox = false,
                    MinimizeBox = false,
                    TopMost = true
                };
                _label = new Label { Dock = DockStyle.Fill, TextAlign = System.Drawing.ContentAlignment.MiddleCenter, Text = text };
                _form.Controls.Add(_label);
                _form.Show();
            }
            if (_label != null) _label.Text = text;
            Application.DoEvents();
        }

        private static void HideForm()
        {
            if (Cli) return;
            HideFormGui();
        }

        private static void HideFormGui()
        {
            if (_form != null) { _form.Hide(); _form.Dispose(); _form = null; }
        }

        private static int Fail(string message)
        {
            if (Cli) { Console.WriteLine("[error] " + message); return 1; }
            return FailGui(message);
        }

        private static int FailGui(string message)
        {
            HideForm();
            MessageBox.Show(message, "生成并加载转场关键帧", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

