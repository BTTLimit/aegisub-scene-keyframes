using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

[assembly: CompilationRelaxations(8)]
[assembly: RuntimeCompatibility(WrapNonExceptionThrows = true)]
[assembly: AssemblyVersion("0.0.0.0")]
internal static class Program
{
	private struct Cut
	{
		public long Pts;

		public double Time;
	}

	private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

	private const uint WM_COMMAND = 273u;

	private const uint BM_CLICK = 245u;

	private const uint MF_BYPOSITION = 1024u;

	private static Form form;

	private static ProgressBar bar;

	private static Label statusLabel;

	private static volatile bool cancelRequested;

	private static string logPath;

	private static void Log(string message)
	{
		try
		{
			if (logPath == null)
			{
				logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "last_run.log");
			}
			File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + "\r\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		}
		catch
		{
		}
	}

	[STAThread]
	private static void Main()
	{
		try
		{
			Run();
		}
		catch (Exception ex)
		{
			Log("FATAL: " + ex);
			CloseForm();
			MessageBox.Show("生成转场关键帧失败：\n\n" + ex.Message, "转场关键帧", MessageBoxButtons.OK, MessageBoxIcon.Hand);
		}
	}

	private static void Run()
	{
		string text = Path.Combine(Path.GetTempPath(), "AegisubSceneKeyframes_job.txt");
		if (!File.Exists(text))
		{
			throw new Exception("找不到任务文件：\n" + text);
		}
		Dictionary<string, string> map = ReadKeyValues(text);
		string text2 = Get(map, "video");
		if (string.IsNullOrEmpty(text2))
		{
			throw new Exception("任务文件里没有视频路径。");
		}
		if (!File.Exists(text2))
		{
			throw new Exception("视频文件不存在：\n" + text2);
		}
		string text3 = Get(map, "ass");
		Log("job video=[" + text2 + "] ass=[" + text3 + "]");
		string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
		Dictionary<string, string> map2 = ReadKeyValues(Path.Combine(baseDirectory, "config.ini"));
		string text4 = Get(map2, "ffmpeg");
		if (string.IsNullOrEmpty(text4) || !File.Exists(text4))
		{
			text4 = "ffmpeg.exe";
		}
		double threshold = ParseDouble(Get(map2, "threshold"), 0.3);
		int minGap = (int)ParseDouble(Get(map2, "mingap"), 3.0);
		string text5 = Path.Combine(Path.GetDirectoryName(text4) ?? string.Empty, "ffprobe.exe");
		if (!File.Exists(text5))
		{
			text5 = "ffprobe.exe";
		}
		CreateForm();
		try
		{
			ShowStatus("读取视频信息…", 0);
			double duration = GetDuration(text5, text2);
			double fps = GetFps(text5, text2);
			ShowStatus("检测转场中…", 2);
			string stderrDump;
			List<Cut> list = DetectScenes(text4, text2, threshold, duration, out stderrDump);
			if (list.Count == 0)
			{
				throw new Exception("没有检测到转场。可以把 config.ini 里的 threshold 调小（例如 0.20）再试。");
			}
			ShowStatus("计算关键帧帧号…", 96);
			List<int> list2 = MapFrames(text5, text2, list, fps, minGap);
			Log("cuts=" + list.Count + " frames=" + string.Join(",", list2.ToArray()));
			string text6 = BuildOutputPath(text2);
			WriteKeyframes(text6, list2);
			Log("written " + text6);
			ShowStatus("载入关键帧…", 99);
			HideForm();
			IntPtr intPtr = FindAegisubWindow(text3);
			Log("aegisub hwnd=" + intPtr.ToInt64());
			if (intPtr == IntPtr.Zero)
			{
				throw new Exception("找不到 Aegisub 主窗口。请确认 Aegisub 正在运行。");
			}
			string error;
			if (!LoadKeyframes(intPtr, text6, out error))
			{
				throw new Exception(error + "\n\n关键帧文件已生成，可以手动载入：\n" + text6);
			}
		}
		finally
		{
			CloseForm();
		}
	}

	private static Dictionary<string, string> ReadKeyValues(string path)
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (!File.Exists(path))
		{
			return dictionary;
		}
		string[] array = File.ReadAllLines(path, Encoding.UTF8);
		foreach (string text in array)
		{
			string text2 = text.Trim();
			if (text2.Length != 0 && text2[0] != '#' && text2[0] != ';')
			{
				int num = text2.IndexOf('=');
				if (num > 0)
				{
					dictionary[text2.Substring(0, num).Trim()] = text2.Substring(num + 1).Trim();
				}
			}
		}
		return dictionary;
	}

	private static string Get(Dictionary<string, string> map, string key)
	{
		string value;
		return map.TryGetValue(key, out value) ? value : string.Empty;
	}

	private static double ParseDouble(string text, double fallback)
	{
		double result;
		if (!string.IsNullOrEmpty(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
		{
			return result;
		}
		return fallback;
	}

	private static string Q(string value)
	{
		return "\"" + value.Replace("\"", "\\\"") + "\"";
	}

	private static string RunCapture(string exe, string arguments)
	{
		ProcessStartInfo processStartInfo = new ProcessStartInfo(exe, arguments);
		processStartInfo.UseShellExecute = false;
		processStartInfo.CreateNoWindow = true;
		processStartInfo.RedirectStandardOutput = true;
		processStartInfo.RedirectStandardError = true;
		processStartInfo.StandardOutputEncoding = Encoding.UTF8;
		processStartInfo.StandardErrorEncoding = Encoding.UTF8;
		ProcessStartInfo startInfo = processStartInfo;
		Process process = new Process();
		process.StartInfo = startInfo;
		Process process2 = process;
		StringBuilder stdout = new StringBuilder();
		process2.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
		{
			if (e.Data != null)
			{
				lock (stdout)
				{
					stdout.AppendLine(e.Data);
				}
			}
		};
		process2.ErrorDataReceived += delegate
		{
		};
		process2.Start();
		process2.BeginOutputReadLine();
		process2.BeginErrorReadLine();
		while (!process2.WaitForExit(100))
		{
			Application.DoEvents();
			if (cancelRequested)
			{
				TryKill(process2);
				break;
			}
		}
		process2.WaitForExit();
		return stdout.ToString();
	}

	private static void TryKill(Process process)
	{
		try
		{
			if (!process.HasExited)
			{
				process.Kill();
			}
		}
		catch
		{
		}
	}

	private static double GetDuration(string ffprobe, string video)
	{
		string text = RunCapture(ffprobe, "-v error -show_entries format=duration -of default=nw=1:nk=1 " + Q(video));
		double result;
		if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
		{
			return result;
		}
		return 0.0;
	}

	private static double GetFps(string ffprobe, string video)
	{
		string text = RunCapture(ffprobe, "-v error -select_streams v:0 -show_entries stream=r_frame_rate -of default=nw=1:nk=1 " + Q(video));
		string text2 = text.Trim();
		int num = text2.IndexOf('/');
		double result; double result2;
		if (num > 0 && double.TryParse(text2.Substring(0, num), NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.TryParse(text2.Substring(num + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out result2) && result2 != 0.0)
		{
			return result / result2;
		}
		double result3;
		if (double.TryParse(text2, NumberStyles.Float, CultureInfo.InvariantCulture, out result3))
		{
			return result3;
		}
		return 0.0;
	}

	private static List<Cut> DetectScenes(string ffmpeg, string video, double threshold, double duration, out string stderrDump)
	{
		string value = "select='gt(scene," + threshold.ToString("0.####", CultureInfo.InvariantCulture) + ")',showinfo";
		string arguments = "-hide_banner -nostdin -nostats -loglevel info -progress pipe:1 -i " + Q(video) + " -map 0:v:0 -vf " + Q(value) + " -an -sn -f null NUL";
		ProcessStartInfo processStartInfo = new ProcessStartInfo(ffmpeg, arguments);
		processStartInfo.UseShellExecute = false;
		processStartInfo.CreateNoWindow = true;
		processStartInfo.RedirectStandardOutput = true;
		processStartInfo.RedirectStandardError = true;
		processStartInfo.StandardOutputEncoding = Encoding.UTF8;
		processStartInfo.StandardErrorEncoding = Encoding.UTF8;
		ProcessStartInfo startInfo = processStartInfo;
		StringBuilder stderr = new StringBuilder();
		Process process = new Process();
		process.StartInfo = startInfo;
		using (Process process2 = process)
		{
			process2.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
			{
				if (e.Data != null)
				{
					lock (stderr)
					{
						stderr.AppendLine(e.Data);
					}
				}
			};
			process2.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
			{
				if (e.Data != null && !(duration <= 0.0))
				{
					double num2 = ParseProgressSeconds(e.Data);
					if (!(num2 < 0.0))
					{
						int num3 = (int)Math.Min(95.0, Math.Floor(num2 / duration * 95.0));
						ShowStatus("检测转场中… " + num3 + "%", num3);
					}
				}
			};
			process2.Start();
			process2.BeginOutputReadLine();
			process2.BeginErrorReadLine();
			while (!process2.WaitForExit(120))
			{
				Application.DoEvents();
				if (cancelRequested)
				{
					TryKill(process2);
					break;
				}
			}
			process2.WaitForExit();
			stderrDump = stderr.ToString();
			if (cancelRequested)
			{
				throw new Exception("已取消。");
			}
			if (process2.ExitCode != 0)
			{
				throw new Exception("ffmpeg 检测失败（退出码 " + process2.ExitCode + "）：\n" + Tail(stderrDump, 800));
			}
		}
		List<Cut> list = new List<Cut>();
		HashSet<long> hashSet = new HashSet<long>();
		Regex regex = new Regex("\\bpts:\\s*(-?\\d+)", RegexOptions.CultureInvariant);
		Regex regex2 = new Regex("\\bpts_time:\\s*([0-9.]+)", RegexOptions.CultureInvariant);
		string[] array = stderrDump.Split('\n');
		foreach (string text in array)
		{
			if (text.IndexOf("showinfo", StringComparison.Ordinal) < 0)
			{
				continue;
			}
			Match match = regex.Match(text);
			Match match2 = regex2.Match(text);
			long result;
			if (match.Success && long.TryParse(match.Groups[1].Value, out result) && hashSet.Add(result))
			{
				double result2 = 0.0;
				if (match2.Success)
				{
					double.TryParse(match2.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out result2);
				}
				list.Add(new Cut
				{
					Pts = result,
					Time = result2
				});
			}
		}
		return list;
	}

	private static double ParseProgressSeconds(string line)
	{
		string text = null;
		if (line.StartsWith("out_time_us=", StringComparison.Ordinal))
		{
			text = line.Substring("out_time_us=".Length);
		}
		else if (line.StartsWith("out_time_ms=", StringComparison.Ordinal))
		{
			text = line.Substring("out_time_ms=".Length);
		}
		if (text == null)
		{
			return -1.0;
		}
		long result;
		if (!long.TryParse(text.Trim(), out result))
		{
			return -1.0;
		}
		return (double)result / 1000000.0;
	}

	private static string Tail(string text, int maxChars)
	{
		if (text.Length <= maxChars)
		{
			return text;
		}
		return "…" + text.Substring(text.Length - maxChars);
	}

	private static List<int> MapFrames(string ffprobe, string video, List<Cut> cuts, double fps, int minGap)
	{
		string text = RunCapture(ffprobe, "-v error -select_streams v:0 -show_entries packet=pts -of csv=p=0 " + Q(video));
		List<long> list = new List<long>();
		string[] array = text.Split('\n');
		foreach (string text2 in array)
		{
			long result;
			if (long.TryParse(text2.Trim(), out result))
			{
				list.Add(result);
			}
		}
		list.Sort();
		Dictionary<long, int> dictionary = new Dictionary<long, int>();
		for (int j = 0; j < list.Count; j++)
		{
			if (!dictionary.ContainsKey(list[j]))
			{
				dictionary[list[j]] = j;
			}
		}
		SortedSet<int> sortedSet = new SortedSet<int>();
		sortedSet.Add(0);
		foreach (Cut cut in cuts)
		{
			int value = -1;
			if (!dictionary.TryGetValue(cut.Pts, out value))
			{
				if (list.Count > 0)
				{
					value = NearestIndex(list, cut.Pts);
				}
				else if (fps > 0.0 && cut.Time >= 0.0)
				{
					value = (int)Math.Round(cut.Time * fps);
				}
			}
			if (value >= 0)
			{
				sortedSet.Add(value);
			}
		}
		List<int> list2 = new List<int>();
		list2.Add(0);
		int num = Math.Max(1, minGap);
		foreach (int item in sortedSet)
		{
			if (item - list2[list2.Count - 1] >= num)
			{
				list2.Add(item);
			}
		}
		return list2;
	}

	private static int NearestIndex(List<long> sorted, long target)
	{
		int num = 0;
		int num2 = sorted.Count - 1;
		if (num2 < 0)
		{
			return -1;
		}
		while (num < num2)
		{
			int num3 = (num + num2) / 2;
			if (sorted[num3] < target)
			{
				num = num3 + 1;
			}
			else
			{
				num2 = num3;
			}
		}
		if (num > 0 && Math.Abs(sorted[num - 1] - target) <= Math.Abs(sorted[num] - target))
		{
			return num - 1;
		}
		return num;
	}

	private static string BuildOutputPath(string video)
	{
		string directoryName = Path.GetDirectoryName(video);
		string text = Path.GetFileNameWithoutExtension(video) + "_keyframes.txt";
		if (string.IsNullOrEmpty(directoryName))
		{
			return text;
		}
		return Path.Combine(directoryName, text);
	}

	private static void WriteKeyframes(string path, List<int> frames)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append("# keyframe format v1\r\n");
		stringBuilder.Append("fps 0\r\n");
		foreach (int frame in frames)
		{
			stringBuilder.Append(frame.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
		}
		try
		{
			File.WriteAllText(path, stringBuilder.ToString(), Encoding.ASCII);
		}
		catch (UnauthorizedAccessException)
		{
			string path2 = Path.Combine(Path.GetTempPath(), Path.GetFileNameWithoutExtension(path) + "_keyframes.txt");
			File.WriteAllText(path2, stringBuilder.ToString(), Encoding.ASCII);
		}
	}

	private static IntPtr FindAegisubWindow(string assName)
	{
		Process[] processesByName = Process.GetProcessesByName("aegisub");
		if (processesByName.Length == 0)
		{
			return IntPtr.Zero;
		}
		List<KeyValuePair<IntPtr, string>> found = new List<KeyValuePair<IntPtr, string>>();
		Process[] array = processesByName;
		foreach (Process process in array)
		{
			uint pid = (uint)process.Id;
			IntPtr intPtr = new IntPtr(process.Id);
			EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
			{
				uint pid2;
				GetWindowThreadProcessId(hwnd, out pid2);
				if (pid2 != pid)
				{
					return true;
				}
				if (!IsWindowVisible(hwnd))
				{
					return true;
				}
				if (ClassOf(hwnd) != "wxWindowNR")
				{
					return true;
				}
				found.Add(new KeyValuePair<IntPtr, string>(hwnd, TitleOf(hwnd)));
				return true;
			}, IntPtr.Zero);
		}
		if (found.Count == 0)
		{
			return IntPtr.Zero;
		}
		IntPtr foregroundWindow = GetForegroundWindow();
		foreach (KeyValuePair<IntPtr, string> item in found)
		{
			if (item.Key == foregroundWindow)
			{
				return item.Key;
			}
		}
		if (found.Count == 1)
		{
			return found[0].Key;
		}
		if (!string.IsNullOrEmpty(assName))
		{
			foreach (KeyValuePair<IntPtr, string> item2 in found)
			{
				if (item2.Value.IndexOf(assName, StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return item2.Key;
				}
			}
		}
		return found[0].Key;
	}

	private static bool LoadKeyframes(IntPtr aegisub, string keyframesPath, out string error)
	{
		error = null;
		uint num = FindMenuCommand(aegisub, "打开关键帧", "Open Keyframes");
		Log("menu command id=" + num);
		if (num == 0)
		{
			error = "没能在 Aegisub 菜单里找到「打开关键帧」。当前界面语言可能不是中文或英文。";
			return false;
		}
		uint pid;
		GetWindowThreadProcessId(aegisub, out pid);
		PostMessage(aegisub, 273u, new IntPtr(num), IntPtr.Zero);
		IntPtr intPtr = WaitForFileDialog(pid, 6000);
		Log("dialog=" + intPtr.ToInt64());
		if (intPtr == IntPtr.Zero)
		{
			error = "「打开关键帧」对话框没有出现。请重试，或手动载入生成的关键帧文件。";
			return false;
		}
		IntPtr intPtr2 = FindFileNameEdit(intPtr);
		Log("edit=" + intPtr2.ToInt64());
		if (intPtr2 == IntPtr.Zero)
		{
			error = "没能找到对话框里的文件名输入框。";
			return false;
		}
		if (!SetTextVerified(intPtr2, keyframesPath))
		{
			Log("WARN: readback mismatch: [" + TitleOf(intPtr2) + "]");
		}
		IntPtr intPtr3 = FindOpenButton(intPtr);
		Log("button=" + intPtr3.ToInt64());
		if (intPtr3 == IntPtr.Zero)
		{
			error = "没能找到对话框里的「打开」按钮。";
			return false;
		}
		SendMessage(intPtr3, 245u, IntPtr.Zero, IntPtr.Zero);
		if (!WaitDialogClosed(intPtr, 6000))
		{
			error = "对话框没有关闭，关键帧可能没有载入成功。";
			return false;
		}
		Log("loaded ok");
		return true;
	}

	private static uint FindMenuCommand(IntPtr hwnd, params string[] names)
	{
		IntPtr menu = GetMenu(hwnd);
		if (menu == IntPtr.Zero)
		{
			return 0u;
		}
		return WalkMenu(menu, names);
	}

	private static uint WalkMenu(IntPtr menu, string[] names)
	{
		int menuItemCount = GetMenuItemCount(menu);
		for (int i = 0; i < menuItemCount; i++)
		{
			StringBuilder stringBuilder = new StringBuilder(512);
			GetMenuString(menu, (uint)i, stringBuilder, stringBuilder.Capacity, 1024u);
			string text = stringBuilder.ToString().Replace("&", string.Empty);
			IntPtr subMenu = GetSubMenu(menu, i);
			if (subMenu != IntPtr.Zero)
			{
				uint num = WalkMenu(subMenu, names);
				if (num != 0)
				{
					return num;
				}
				continue;
			}
			uint menuItemID = GetMenuItemID(menu, i);
			if (menuItemID == 0 || menuItemID == uint.MaxValue)
			{
				continue;
			}
			foreach (string value in names)
			{
				if (text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return menuItemID;
				}
			}
		}
		return 0u;
	}

	private static IntPtr WaitForFileDialog(uint pid, int timeoutMs)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		while (stopwatch.ElapsedMilliseconds < timeoutMs)
		{
			IntPtr found = IntPtr.Zero;
			EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
			{
				uint pid2;
				GetWindowThreadProcessId(hwnd, out pid2);
				if (pid2 != pid)
				{
					return true;
				}
				if (!IsWindowVisible(hwnd))
				{
					return true;
				}
				if (ClassOf(hwnd) != "#32770")
				{
					return true;
				}
				if (FindWindowEx(hwnd, IntPtr.Zero, "ComboBoxEx32", null) == IntPtr.Zero)
				{
					return true;
				}
				found = hwnd;
				return false;
			}, IntPtr.Zero);
			if (found != IntPtr.Zero)
			{
				return found;
			}
			Thread.Sleep(100);
			Application.DoEvents();
		}
		return IntPtr.Zero;
	}

	private static bool WaitDialogClosed(IntPtr dialog, int timeoutMs)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		while (stopwatch.ElapsedMilliseconds < timeoutMs)
		{
			if (!IsWindow(dialog))
			{
				return true;
			}
			Thread.Sleep(100);
			Application.DoEvents();
		}
		return !IsWindow(dialog);
	}

	private static IntPtr FindFileNameEdit(IntPtr dialog)
	{
		IntPtr intPtr = FindWindowEx(dialog, IntPtr.Zero, "ComboBoxEx32", null);
		if (intPtr != IntPtr.Zero)
		{
			IntPtr intPtr2 = FindWindowEx(intPtr, IntPtr.Zero, "ComboBox", null);
			if (intPtr2 != IntPtr.Zero)
			{
				IntPtr intPtr3 = FindWindowEx(intPtr2, IntPtr.Zero, "Edit", null);
				if (intPtr3 != IntPtr.Zero)
				{
					return intPtr3;
				}
			}
			IntPtr intPtr4 = FindWindowEx(intPtr, IntPtr.Zero, "Edit", null);
			if (intPtr4 != IntPtr.Zero)
			{
				return intPtr4;
			}
		}
		return IntPtr.Zero;
	}

	private static IntPtr FindOpenButton(IntPtr dialog)
	{
		IntPtr result = IntPtr.Zero;
		EnumChildWindows(dialog, delegate(IntPtr hwnd, IntPtr lParam)
		{
			if (GetParent(hwnd) != dialog)
			{
				return true;
			}
			if (ClassOf(hwnd) != "Button")
			{
				return true;
			}
			string text = TitleOf(hwnd).Replace("&", string.Empty);
			if (text.IndexOf("打开", StringComparison.Ordinal) >= 0 || text.IndexOf("Open", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				result = hwnd;
				return false;
			}
			return true;
		}, IntPtr.Zero);
		return result;
	}

	private static bool SetTextVerified(IntPtr hwnd, string text)
	{
		for (int i = 0; i < 8; i++)
		{
			try
			{
				AutomationElement automationElement = AutomationElement.FromHandle(hwnd);
				object patternObject;
				if (automationElement.TryGetCurrentPattern(ValuePattern.Pattern, out patternObject))
				{
					((ValuePattern)patternObject).SetValue(text);
				}
			}
			catch (Exception ex)
			{
				Log("uia attempt " + i + ": " + ex.Message);
			}
			Thread.Sleep(120);
			if (TitleOf(hwnd) == text)
			{
				return true;
			}
			try
			{
				SetWindowText(hwnd, text);
			}
			catch
			{
			}
			Thread.Sleep(120);
			if (TitleOf(hwnd) == text)
			{
				return true;
			}
		}
		return false;
	}

	private static void CreateForm()
	{
		form = new Form();
		form.Text = "转场关键帧";
		form.FormBorderStyle = FormBorderStyle.FixedDialog;
		form.MaximizeBox = false;
		form.MinimizeBox = false;
		form.StartPosition = FormStartPosition.CenterScreen;
		form.ClientSize = new Size(420, 118);
		statusLabel = new Label();
		statusLabel.AutoSize = false;
		statusLabel.Bounds = new Rectangle(12, 12, 396, 42);
		statusLabel.Text = "准备中…";
		bar = new ProgressBar();
		bar.Bounds = new Rectangle(12, 56, 396, 20);
		bar.Minimum = 0;
		bar.Maximum = 100;
		Button button = new Button();
		button.Text = "取消";
		button.Bounds = new Rectangle(330, 84, 78, 24);
		button.Click += delegate
		{
			cancelRequested = true;
		};
		form.Controls.Add(statusLabel);
		form.Controls.Add(bar);
		form.Controls.Add(button);
		form.Show();
		Application.DoEvents();
	}

	private static void ShowStatus(string text, int percent)
	{
		if (form != null)
		{
			statusLabel.Text = text;
			bar.Value = Math.Max(0, Math.Min(100, percent));
			Application.DoEvents();
		}
	}

	private static void HideForm()
	{
		if (form != null)
		{
			form.Hide();
		}
		Application.DoEvents();
	}

	private static void CloseForm()
	{
		if (form != null)
		{
			try
			{
				form.Close();
				form.Dispose();
			}
			catch
			{
			}
			form = null;
		}
	}

	[DllImport("user32.dll")]
	private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

	[DllImport("user32.dll")]
	private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int count);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);

	[DllImport("user32.dll")]
	private static extern bool IsWindowVisible(IntPtr hwnd);

	[DllImport("user32.dll")]
	private static extern bool IsWindow(IntPtr hwnd);

	[DllImport("user32.dll")]
	private static extern IntPtr GetForegroundWindow();

	[DllImport("user32.dll")]
	private static extern IntPtr GetParent(IntPtr hwnd);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string windowName);

	[DllImport("user32.dll")]
	private static extern IntPtr GetMenu(IntPtr hwnd);

	[DllImport("user32.dll")]
	private static extern IntPtr GetSubMenu(IntPtr menu, int position);

	[DllImport("user32.dll")]
	private static extern int GetMenuItemCount(IntPtr menu);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetMenuString(IntPtr menu, uint item, StringBuilder text, int count, uint flags);

	[DllImport("user32.dll")]
	private static extern uint GetMenuItemID(IntPtr menu, int position);

	[DllImport("user32.dll")]
	private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

	[DllImport("user32.dll")]
	private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern bool SetWindowText(IntPtr hwnd, string text);

	private static string ClassOf(IntPtr hwnd)
	{
		StringBuilder stringBuilder = new StringBuilder(256);
		GetClassName(hwnd, stringBuilder, stringBuilder.Capacity);
		return stringBuilder.ToString();
	}

	private static string TitleOf(IntPtr hwnd)
	{
		StringBuilder stringBuilder = new StringBuilder(512);
		GetWindowText(hwnd, stringBuilder, stringBuilder.Capacity);
		return stringBuilder.ToString();
	}
}

