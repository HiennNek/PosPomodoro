using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PosturePomodoro.Installer;

internal static class Program
{
    private const string ServiceName = "PosturePomodoroGuardian";
    private const string DisplayName = "Posture Pomodoro Guardian";
    private const string ProductName = "Posture Pomodoro";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PosturePomodoro";
    private const string Sddl =
        "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)" +
        "(A;;CCLCSWRPLOCRRC;;;IU)(A;;CCLCSWRPLOCRRC;;;SU)" +
        "S:(AU;FA;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;WD)";

    private static readonly string LogPath = Path.Combine(
        Path.GetTempPath(), "PosturePomodoro-Setup.log");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr parent, string text, string caption, uint type);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existingFileName, string? newFileName, uint flags);

    private const uint MoveFileDelayUntilReboot = 0x4;

    private const uint MbInformation = 0x40;
    private const uint MbError = 0x10;

    private static int Main(string[] args)
    {
        try
        {
            Log("Setup started: " + string.Join(" ", args));

            if (!IsAdministrator())
            {
                RelaunchElevated(args);
                return 0;
            }

            var uninstall = Has(args, "--uninstall");
            Exception? failure = null;
            var freshInstall = false;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var progress = new SetupProgressForm(uninstall);
            progress.Shown += (_, _) => ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (uninstall)
                    {
                        Uninstall(Has(args, "--remove-data"), progress.Report);
                    }
                    else
                    {
                        freshInstall = Install(GetOption(args, "--source"), progress.Report);
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    try
                    {
                        progress.Complete();
                    }
                    catch (Exception ex)
                    {
                        Log("Could not close the progress window: " + ex.Message);
                    }
                }
            });
            Application.Run(progress);

            if (failure is not null)
            {
                Log("FAILED: " + failure);
                MessageBoxW(
                    IntPtr.Zero,
                    failure.Message,
                    ProductName + (uninstall ? " - Lỗi gỡ cài đặt" : " - Lỗi cài đặt"),
                    MbError);
                return 1;
            }

            var message = uninstall
                ? "Đã gỡ cài đặt Posture Pomodoro."
                : freshInstall
                    ? "Đã cài đặt Posture Pomodoro.\n\nTrình hướng dẫn thiết lập sẽ mở tự động khi ứng dụng khởi động."
                    : "Đã cập nhật Posture Pomodoro.\n\nCài đặt và mật khẩu của bạn được giữ nguyên.";
            MessageBoxW(IntPtr.Zero, message, ProductName, MbInformation);
            return 0;
        }
        catch (Exception ex)
        {
            Log("FAILED: " + ex);
            MessageBoxW(IntPtr.Zero, ex.Message, ProductName + " - Lỗi cài đặt", MbError);
            return 1;
        }
    }

    /// <returns>True when this was a fresh install and the wizard is required.</returns>
    private static bool Install(string? source, Action<string, int> report)
    {
        var installDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PosturePomodoro");
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PosturePomodoro");
        var agentExe = Path.Combine(installDir, "Agent", "PosturePomodoro.Agent.exe");
        var guardianExe = Path.Combine(installDir, "Guardian", "PosturePomodoro.Guardian.exe");
        var firstRun = !File.Exists(Path.Combine(dataDir, "settings.bin"));

        Step(report, "Đang dừng phiên bản cũ...", 5);
        Log("Stopping previous installation...");
        StopExisting();

        Step(report, "Đang cài đặt tệp chương trình...", 20);
        Log("Installing files to " + installDir);
        DeleteDirectory(installDir);
        Directory.CreateDirectory(installDir);
        if (string.IsNullOrWhiteSpace(source))
        {
            ExtractPayload(installDir);
        }
        else
        {
            CopyTree(Path.GetFullPath(source), installDir);
        }

        if (!File.Exists(agentExe) || !File.Exists(guardianExe))
        {
            throw new FileNotFoundException("Tệp của ứng dụng hoặc Guardian bị thiếu.");
        }

        Step(report, "Đang bảo vệ thư mục dữ liệu...", 45);
        Log("Hardening ProgramData...");
        Directory.CreateDirectory(dataDir);
        Run("icacls.exe",
            $"\"{dataDir}\" /inheritance:r /grant:r \"*S-1-5-18:(OI)(CI)F\" \"*S-1-5-32-544:(OI)(CI)F\"");

        Step(report, "Đang chuẩn bị trình gỡ cài đặt...", 55);
        Log("Storing the uninstaller...");
        var setupCopy = Path.Combine(dataDir, "Setup", "PosturePomodoro.Setup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(setupCopy)!);
        if (!string.Equals(Environment.ProcessPath, setupCopy, StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(Environment.ProcessPath!, setupCopy, overwrite: true);
        }

        // Windows Settings launches the uninstall string with the user's
        // (filtered) token. The data directory itself stays admin-only, but the
        // stored uninstaller must be readable/executable by standard users so
        // "Uninstall" does not fail with access denied. It self-elevates after
        // launch.
        Log("Granting access to the stored uninstaller...");
        var setupDir = Path.GetDirectoryName(setupCopy)!;
        Run("icacls.exe", $"\"{setupDir}\" /grant \"*S-1-5-32-545:(OI)(CI)(RX)\"");
        Run("icacls.exe", $"\"{setupCopy}\" /grant \"*S-1-5-32-545:(RX)\"");

        foreach (var stale in Directory.EnumerateFiles(setupDir, "*.delete-*"))
        {
            TryDelete(stale);
        }

        Step(report, "Đang tạo dịch vụ Guardian...", 65);
        Log("Creating the Guardian service...");
        var created = false;
        for (var attempt = 0; attempt < 5 && !created; attempt++)
        {
            try
            {
                Run("sc.exe",
                    $"create {ServiceName} binPath= \"{guardianExe}\" start= auto DisplayName= \"{DisplayName}\" obj= LocalSystem");
                created = true;
            }
            catch (Exception ex)
            {
                Log("Could not create the service yet: " + ex.Message);
                Thread.Sleep(1000);
            }
        }

        if (!created)
        {
            throw new InvalidOperationException("Không thể tạo dịch vụ Guardian. Hãy khởi động lại máy và thử lại.");
        }

        Run("sc.exe",
            $"description {ServiceName} \"Owns the Pomodoro timer, settings and password; relaunches the tray agent if it exits.\"");
        Run("sc.exe", $"failure {ServiceName} reset= 86400 actions= restart/1000/restart/2000/restart/5000");
        Run("sc.exe", $"sdset {ServiceName} \"{Sddl}\"");

        Step(report, "Đang chặn kết nối mạng của ứng dụng...", 75);
        Log("Adding firewall blocks...");
        TryRun("netsh.exe",
            $"advfirewall firewall delete rule name=\"{ProductName} - block network (PosturePomodoro.Agent.exe)\"");
        TryRun("netsh.exe",
            $"advfirewall firewall delete rule name=\"{ProductName} - block network (PosturePomodoro.Guardian.exe)\"");
        foreach (var program in new[] { guardianExe, agentExe })
        {
            var name = $"{ProductName} - block network ({Path.GetFileName(program)})";
            TryRun("netsh.exe",
                $"advfirewall firewall add rule name=\"{name}\" dir=out program=\"{program}\" action=block enable=yes profile=any");
            TryRun("netsh.exe",
                $"advfirewall firewall add rule name=\"{name} (inbound)\" dir=in program=\"{program}\" action=block enable=yes profile=any");
        }

        Step(report, "Đang tạo lối tắt trong Start Menu...", 85);
        Log("Creating the Start Menu shortcut...");
        CreateShortcut(agentExe);

        Log("Registering uninstall information...");
        using (var key = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", ProductName);
            key.SetValue("DisplayVersion", "1.0.0");
            key.SetValue("Publisher", "PosturePomodoro");
            key.SetValue("InstallLocation", installDir);
            key.SetValue("DisplayIcon", agentExe);
            key.SetValue("UninstallString", $"\"{setupCopy}\" --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        Step(report, "Đang chuẩn bị trình hướng dẫn thiết lập...", 92);
        if (firstRun)
        {
            // Write the marker into the profile of the interactive user, not
            // the profile of the elevated process that happens to run Setup.
            var markerDir = Path.Combine(GetInteractiveLocalAppData(), "PosturePomodoro");
            Directory.CreateDirectory(markerDir);
            File.WriteAllText(Path.Combine(markerDir, "setup-required.json"), "{\"pending\":true}");
        }
        else
        {
            Log("Existing settings found; keeping the user's configuration.");
        }

        Step(report, "Đang khởi động Guardian...", 96);
        Log("Starting the Guardian...");
        Run("sc.exe", $"start {ServiceName}");

        Step(report, "Hoàn tất.", 100);
        return firstRun;
    }

    private static void Uninstall(bool removeData, Action<string, int> report)
    {
        Step(report, "Đang dừng dịch vụ...", 15);
        Log("Uninstalling...");
        StopExisting();
        KillProcesses();

        Step(report, "Đang xóa quy tắc tường lửa...", 35);
        foreach (var name in new[]
                 {
                     $"{ProductName} - block network (PosturePomodoro.Agent.exe)",
                     $"{ProductName} - block network (PosturePomodoro.Guardian.exe)"
                 })
        {
            TryRun("netsh.exe", $"advfirewall firewall delete rule name=\"{name}\"");
            TryRun("netsh.exe", $"advfirewall firewall delete rule name=\"{name} (inbound)\"");
        }

        // Remove both spellings: older builds used the name without a space.
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        foreach (var name in new[] { "Posture Pomodoro.lnk", "PosturePomodoro.lnk" })
        {
            var shortcut = Path.Combine(programs, name);
            if (File.Exists(shortcut))
            {
                TryDelete(shortcut);
            }
        }

        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);

        Step(report, "Đang xóa tệp chương trình...", 60);
        var installDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PosturePomodoro");
        DeleteDirectory(installDir);

        // A normal uninstall removes everything. --remove-data is kept only as
        // a compatibility alias; there is no data left to remove twice.
        Step(report, "Đang dọn dữ liệu thiết lập...", 85);
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PosturePomodoro");
        RemoveDataDirectory(dataDir);
        DeleteDirectory(Path.Combine(GetInteractiveLocalAppData(), "PosturePomodoro"));

        Step(report, "Hoàn tất.", 100);
        TryDelete(LogPath);
    }

    private static void Step(Action<string, int> report, string message, int percent)
    {
        Log(message);
        report(message, percent);
    }

    /// <summary>
    /// The elevated process can belong to a different account than the person
    /// sitting at the console. Prefer that user's LocalAppData for the marker.
    /// </summary>
    private static string GetInteractiveLocalAppData()
    {
        try
        {
            var explorer = Process.GetProcessesByName("explorer")
                .FirstOrDefault(p => p.Id > 0 && p.SessionId == WtsGetActiveConsoleSessionId());
            if (explorer is not null && TryGetUserSid(explorer, out var sid))
            {
                using var key = Registry.Users.OpenSubKey($"{sid}\\Environment")
                                ?? Registry.Users.OpenSubKey($"{sid}\\Volatile Environment");
                var value = key?.GetValue("LOCALAPPDATA") as string;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return Environment.ExpandEnvironmentVariables(value);
                }
            }
        }
        catch (Exception ex)
        {
            Log("Could not resolve the interactive user profile: " + ex.Message);
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    }

    private static bool TryGetUserSid(Process process, out string sid)
    {
        sid = string.Empty;
        try
        {
            if (!OpenProcessToken(process.Handle, 0x0008, out var token))
            {
                return false;
            }

            var buffer = Marshal.AllocHGlobal(1024);
            try
            {
                if (!GetTokenInformation(token, 1, buffer, 1024, out _))
                {
                    return false;
                }

                var pointer = Marshal.ReadIntPtr(buffer);
                sid = new SecurityIdentifier(pointer).Value;
                return !string.IsNullOrWhiteSpace(sid);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                CloseHandle(token);
            }
        }
        catch (Exception ex)
        {
            Log("Could not read a process owner SID: " + ex.Message);
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "WTSGetActiveConsoleSessionId")]
    private static extern uint WtsGetActiveConsoleSessionId();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        int tokenInformationLength,
        out int returnLength);

    private static void RemoveDataDirectory(string dataDir)
    {
        if (!Directory.Exists(dataDir))
        {
            return;
        }

        var setupDir = Path.Combine(dataDir, "Setup");
        var setupDirFull = Path.GetFullPath(setupDir);
        var self = Environment.ProcessPath;
        var selfInSetup = self is not null &&
            string.Equals(
                Path.GetDirectoryName(Path.GetFullPath(self)),
                setupDirFull,
                StringComparison.OrdinalIgnoreCase);

        foreach (var entry in Directory.EnumerateFileSystemEntries(dataDir))
        {
            if (string.Equals(entry, setupDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (Directory.Exists(entry))
            {
                DeleteDirectory(entry);
            }
            else
            {
                File.Delete(entry);
            }
        }

        if (Directory.Exists(setupDir))
        {
            foreach (var file in Directory.EnumerateFiles(setupDir))
            {
                if (selfInSetup && string.Equals(file, self, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                TryDelete(file);
            }

            if (selfInSetup)
            {
                // Rename the running uninstaller first so a reinstall before the
                // next reboot does not get deleted by the pending delete.
                var renamed = self + ".delete-" + DateTime.UtcNow.Ticks;
                try
                {
                    File.Move(self!, renamed);
                    ScheduleDeleteOnReboot(renamed);
                }
                catch (Exception ex)
                {
                    Log("Could not rename the running uninstaller: " + ex.Message);
                    ScheduleDeleteOnReboot(self!);
                }

                // Only the file is scheduled. Scheduling deletion of the
                // folder itself would also remove a fresh setup copy if the
                // user reinstalls before the next reboot.
            }
            else
            {
                try
                {
                    Directory.Delete(setupDir, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log("Could not delete the setup directory: " + ex.Message);
                }
            }
        }

        if (!selfInSetup)
        {
            try
            {
                if (Directory.Exists(dataDir) && !Directory.EnumerateFileSystemEntries(dataDir).Any())
                {
                    Directory.Delete(dataDir);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log("Could not delete the data directory: " + ex.Message);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log("Could not delete " + path + ": " + ex.Message);
        }
    }

    private static void ScheduleDeleteOnReboot(string path)
    {
        try
        {
            if (!MoveFileEx(path, null, MoveFileDelayUntilReboot))
            {
                Log("Could not schedule delete-on-reboot for " + path);
            }
        }
        catch (Exception ex)
        {
            Log("Could not schedule delete-on-reboot: " + ex.Message);
        }
    }

    private static void ExtractPayload(string destination)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Payload.zip")
                           ?? throw new InvalidOperationException("The installer payload is missing.");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var target = Path.GetFullPath(Path.Combine(destination, relative));
            if (!target.StartsWith(destination, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Invalid payload path: " + entry.FullName);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void CopyTree(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (Path.GetExtension(file).Equals(".pdb", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void CreateShortcut(string target)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell")
                   ?? throw new InvalidOperationException("WScript.Shell is not available.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                "Posture Pomodoro.lnk");
            dynamic shortcut = shell.CreateShortcut(path);
            shortcut.TargetPath = target;
            shortcut.WorkingDirectory = Path.GetDirectoryName(target);
            shortcut.IconLocation = target + ",0";
            shortcut.Description = ProductName;
            shortcut.Save();
        }
        finally
        {
            Marshal.ReleaseComObject(shell);
        }
    }

    private static void StopExisting()
    {
        TryRun("sc.exe", $"query {ServiceName}");
        TryRun("sc.exe", $"stop {ServiceName}");
        TryRun("sc.exe", $"delete {ServiceName}");

        // Windows can leave a deleted service in "marked for deletion" state
        // briefly; creating it again too early fails with error 1073.
        for (var i = 0; i < 20; i++)
        {
            RunCapture("sc.exe", $"query {ServiceName}", out var code);
            if (code != 0)
            {
                break;
            }

            Thread.Sleep(500);
        }

        KillProcesses();
        Thread.Sleep(1200);
    }

    private static string RunCapture(string file, string arguments, out int exitCode)
    {
        var start = new ProcessStartInfo(file)
        {
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start)
                            ?? throw new InvalidOperationException("Could not start " + file);
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        exitCode = process.ExitCode;
        return output + error;
    }

    private static void DeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log("Retrying directory delete (" + attempt + "): " + ex.Message);
                Thread.Sleep(500);
            }
        }

        throw new IOException("Could not remove " + path + "; files may still be in use.");
    }

    private static void KillProcesses()
    {
        foreach (var name in new[] { "PosturePomodoro.Agent", "PosturePomodoro.Guardian" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                    Log("Stopped process " + process.Id);
                }
                catch (Exception ex)
                {
                    Log("Could not stop process " + process.Id + ": " + ex.Message);
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
    }

    private static void RelaunchElevated(string[] args)
    {
        Log("Requesting elevation...");
        var arguments = string.Join(" ", Environment.GetCommandLineArgs()
            .Skip(1)
            .Append("--elevated")
            .Select(value => "\"" + value + "\""));

        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = "runas",
            Arguments = arguments
        };
        Process.Start(start);
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool Has(string[] args, string option) =>
        args.Any(arg => string.Equals(arg, option, StringComparison.OrdinalIgnoreCase));

    private static string? GetOption(string[] args, string option)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], option, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static void Run(string file, string arguments)
    {
        Log($"RUN {file} {arguments}");
        var start = new ProcessStartInfo(file)
        {
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start)
                            ?? throw new InvalidOperationException("Could not start " + file);
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Log($"EXIT {process.ExitCode} {output} {error}");
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{file} failed with exit code {process.ExitCode}: {output} {error}");
        }
    }

    private static void TryRun(string file, string arguments)
    {
        try
        {
            Run(file, arguments);
        }
        catch (Exception ex)
        {
            Log("NON-FATAL: " + ex.Message);
        }
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(
                LogPath,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
        }
        catch
        {
        }
    }
}
