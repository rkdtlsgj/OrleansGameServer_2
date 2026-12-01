using System.Diagnostics;
using System.Net.NetworkInformation;

namespace OrleansGameServer.LoadTests;

// 이번 실행이 직접 시작한 프로세스만 종료한다. 기존 서버가 있으면 시작하지 않는다.
internal sealed class OwnedServers : IDisposable
{
    private Process? _redis;
    private Process? _server;
    private readonly List<Task<string>> _discardedOutput = [];

    internal Process Server => _server ?? throw new InvalidOperationException("ServerNotStarted");

    internal static string FindRepository()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "OrleansGameServer.sln")))
                return directory.FullName;

            directory = directory.Parent;
        }

        throw new InvalidOperationException("RepositoryNotFound");
    }

    internal static void ValidateFilesAndPorts(string repository)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("WindowsRequired");

        string server = Path.Combine(repository, "OrleansGameServer/bin/Release/net10.0/OrleansGameServer.dll");

        if (!File.Exists(server) || !File.Exists("C:/Program Files/Redis/redis-server.exe"))
            throw new InvalidOperationException("ReleaseServerOrRedisMissing");

        int[] ports = [7777, 11111, 30000, 16389];

        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => ports.Contains(endpoint.Port)))
            throw new InvalidOperationException("TestPortAlreadyInUse");
    }

    internal async Task StartRedisAsync(string output, CancellationToken token)
    {
        string directory = Path.Combine(output, "redis");
        Directory.CreateDirectory(directory);
        _redis = Start("C:/Program Files/Redis/redis-server.exe",
            ["--bind", "127.0.0.1", "--port", "16389", "--save", "", "--appendonly", "no", "--dir", directory, "--loglevel", "warning"], []);
        await WaitForPortAsync(_redis, 16389, token);
    }

    internal async Task StartServerAsync(string repository, string postgres, CancellationToken token)
    {
        Stop(_server);
        _server?.Dispose();
        _server = null;
        string dll = Path.Combine(repository, "OrleansGameServer/bin/Release/net10.0/OrleansGameServer.dll");
        _server = Start("dotnet", [dll], new Dictionary<string, string>
        {
            ["ConnectionStrings__GameDatabase"] = postgres,
            ["ConnectionStrings__Redis"] = "127.0.0.1:16389,defaultDatabase=0,abortConnect=true,connectTimeout=5000",
            ["Logging__LogLevel__Default"] = "None"
        });
        await WaitForPortAsync(_server, 7777, token);
    }

    private Process Start(string executable, string[] arguments, Dictionary<string, string> environment)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);

        foreach (string key in start.Environment.Keys.ToArray())
        {
            if (key.StartsWith("ConnectionStrings", StringComparison.OrdinalIgnoreCase) || key.StartsWith("ORLEANS_GAME_TEST_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("CUSTOMCONNSTR_", StringComparison.OrdinalIgnoreCase) || key.StartsWith("SQLCONNSTR_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("SQLAZURECONNSTR_", StringComparison.OrdinalIgnoreCase) || key.StartsWith("MYSQLCONNSTR_", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("PGOPTIONS", StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(key);
        }

        foreach ((string key, string value) in environment)
            start.Environment[key] = value;

        Process process = Process.Start(start) ?? throw new InvalidOperationException("ProcessStartFailed");
        // 자식 예외에 연결 정보가 섞일 수 있어 원문은 보고서나 콘솔로 전달하지 않는다.
        _discardedOutput.Add(process.StandardOutput.ReadToEndAsync());
        _discardedOutput.Add(process.StandardError.ReadToEndAsync());
        return process;
    }

    private static async Task WaitForPortAsync(Process process, int port, CancellationToken token)
    {
        long start = Stopwatch.GetTimestamp();

        while (Stopwatch.GetElapsedTime(start).TotalSeconds < 40)
        {
            if (process.HasExited)
                throw new InvalidOperationException("OwnedProcessExited");

            if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port == port))
                return;

            await Task.Delay(100, token);
        }

        throw new TimeoutException("OwnedProcessStartTimeout");
    }

    internal void StopServer() => Stop(_server);

    private static void Stop(Process? process)
    {
        if (process is null || process.HasExited)
            return;

        process.Kill(entireProcessTree: true);

        if (!process.WaitForExit(15000))
            throw new TimeoutException("OwnedProcessStopTimeout");
    }

    public void Dispose()
    {
        try
        {
            Stop(_server);
        }
        finally
        {
            Stop(_redis);
            _server?.Dispose();
            _redis?.Dispose();
        }
    }
}
