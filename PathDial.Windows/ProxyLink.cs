using System.Diagnostics;
using System.Text;

namespace PathDial.Windows;

/// <summary>
/// Publishes the active dynamic local proxy URL for the current Windows user and supports one-shot proxied execution.
/// Never modifies system proxy settings or global environment variables.
/// </summary>
public static class ProxyLink
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PathDial", "proxy.txt");

    public static void Publish(string? proxyUrl)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(proxyUrl))
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
                return;
            }
            AtomicFile.Write(FilePath, Encoding.UTF8.GetBytes(proxyUrl.Trim() + "\n"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static string? Read()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var text = File.ReadAllText(FilePath, Encoding.UTF8).Trim();
            return Uri.TryCreate(text, UriKind.Absolute, out _) ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static int RunWithProxy(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("用法：PathDial --run <命令> [参数...]");
            return 2;
        }
        var proxy = Read();
        if (proxy is null)
        {
            Console.Error.WriteLine("PathDial 代理未开启，请先启动并连接 PathDial。");
            return 1;
        }
        var start = new ProcessStartInfo(args[0])
        {
            UseShellExecute = false
        };
        for (var i = 1; i < args.Length; i++) start.ArgumentList.Add(args[i]);
        start.Environment["HTTP_PROXY"] = proxy;
        start.Environment["HTTPS_PROXY"] = proxy;
        start.Environment["ALL_PROXY"] = proxy;
        start.Environment["http_proxy"] = proxy;
        start.Environment["https_proxy"] = proxy;
        start.Environment["all_proxy"] = proxy;
        using var process = Process.Start(start);
        if (process is null) return 1;
        process.WaitForExit();
        return process.ExitCode;
    }
}
