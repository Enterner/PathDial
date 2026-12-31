using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using PathDial.Core;

namespace PathDial.Windows;

public static class AutoStart
{
    public const string TaskName = "PathDial";
    public const string LaunchArgument = "--autostart";

    public static string? Target(string taskName = TaskName)
    {
        try
        {
            var result = RunSchTasks(["/Query", "/TN", taskName, "/XML"]);
            return result.ExitCode == 0 ? TargetFromXml(result.Output) : default;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PathDialException or System.Xml.XmlException)
        {
            return default;
        }
    }

    internal static string? TargetFromXml(string xml)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var task = XDocument.Parse(xml).Root;
        if ((bool?)task?.Element(ns + "Settings")?.Element(ns + "Enabled") == false) return default;
        var command = task?.Element(ns + "Actions")?.Element(ns + "Exec")?.Element(ns + "Command")?.Value;
        return command?.Trim('"');
    }

    public static void SetEnabled(bool enabled, string? executablePath = null, string taskName = TaskName)
    {
        if (enabled)
        {
            var path = string.IsNullOrWhiteSpace(executablePath) ? Environment.ProcessPath : executablePath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw new PathDialException("未找到 PathDial 可执行文件，无法设置开机自启。");
            var userId = WindowsIdentity.GetCurrent().Name;
            var xml = BuildTaskXml(path, userId, LaunchArgument);
            var temp = Path.Combine(Path.GetTempPath(), $"pathdial-autostart-{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(temp, xml, Encoding.Unicode);
                var result = RunSchTasks(["/Create", "/TN", taskName, "/XML", temp, "/F"]);
                if (result.ExitCode != 0)
                    throw new PathDialException(FormatFailure("无法开启开机自启", result));
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
        else
        {
            var query = RunSchTasks(["/Query", "/TN", taskName]);
            if (query.ExitCode != 0) return;
            var result = RunSchTasks(["/Delete", "/TN", taskName, "/F"]);
            if (result.ExitCode != 0)
                throw new PathDialException(FormatFailure("无法关闭开机自启", result));
        }
    }

    internal static string BuildTaskXml(string executablePath, string userId, string arguments = LaunchArgument)
    {
        var fullPath = Path.GetFullPath(executablePath);
        var workingDirectory = Path.GetDirectoryName(fullPath) ?? "";
        var escapedUser = SecurityElement.Escape(userId);
        var escapedPath = SecurityElement.Escape(fullPath);
        var escapedArgs = SecurityElement.Escape(arguments);
        var escapedDir = SecurityElement.Escape(workingDirectory);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>PathDial 开机自启</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{escapedUser}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{escapedUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escapedPath}</Command>
                  <Arguments>{escapedArgs}</Arguments>
                  <WorkingDirectory>{escapedDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private static string FormatFailure(string prefix, (int ExitCode, string Error, string Output) result)
    {
        if (!WindowsPlatform.Administrator)
            return $"{prefix}：需要管理员权限。";
        return result.Error.Length > 0 ? $"{prefix}：{result.Error}" : $"{prefix}（错误码 {result.ExitCode}）。";
    }

    private static (int ExitCode, string Error, string Output) RunSchTasks(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new PathDialException("无法启动 Windows 任务计划程序命令。");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new PathDialException("Windows 任务计划程序命令超时。");
        }
        var errText = error.GetAwaiter().GetResult().Trim();
        return (process.ExitCode, errText, output.GetAwaiter().GetResult());
    }
}
