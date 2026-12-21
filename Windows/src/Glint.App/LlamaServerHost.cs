using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Glint.Platform;

namespace Glint.App;

/// <summary>
/// Runs llama.cpp's llama-server.exe as a hidden child process bound to 127.0.0.1.
/// The process belongs to a job object, so it exits together with Glint.
/// </summary>
public sealed class LlamaServerHost : IDisposable
{
    private readonly JobObject? _job;
    private Process? _process;

    public LlamaServerHost()
    {
        try
        {
            _job = new JobObject();
        }
        catch (Exception error)
        {
            Log.Write($"job object unavailable: {error.GetType().Name}");
        }
    }

    public string? RunningKey { get; private set; }

    public bool IsRunning => _process is { HasExited: false };

    public static string Key(string serverPath, string modelPath, int port) => $"{serverPath}|{modelPath}|{port}";

    /// <summary>Starts the server; returns null on success or a readable error.</summary>
    public string? Start(string serverPath, string modelPath, int port)
    {
        Stop();
        if (!File.Exists(serverPath))
        {
            return "找不到 llama-server.exe";
        }
        if (!File.Exists(modelPath))
        {
            return "找不到模型文件（.gguf）";
        }
        if (!IsPortFree(port))
        {
            // Another server on this port would answer /health and be mistaken for ours.
            return $"端口 {port} 已被其他程序占用，请换一个端口";
        }
        var threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        var info = new ProcessStartInfo(serverPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(serverPath) ?? "",
        };
        foreach (var argument in new[]
        {
            "-m", modelPath,
            "--host", "127.0.0.1",
            "--port", port.ToString(),
            "-c", "2048",
            "-np", "1",
            "-t", threads.ToString(),
        })
        {
            info.ArgumentList.Add(argument);
        }
        try
        {
            var process = Process.Start(info);
            if (process is null)
            {
                return "llama-server 启动失败";
            }
            _job?.Assign(process);
            _process = process;
            RunningKey = Key(serverPath, modelPath, port);
            Log.Write($"llama-server started pid={process.Id} port={port}");
            return null;
        }
        catch (Exception error)
        {
            Log.Write($"llama-server start failed: {error.GetType().Name}");
            return $"llama-server 启动失败：{error.Message}";
        }
    }

    /// <summary>Polls /health until the model is loaded. Returns null when ready, else an error.</summary>
    public async Task<string?> WaitReadyAsync(int port, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_process is { HasExited: true } exited)
            {
                return $"llama-server 已退出（代码 {exited.ExitCode}），请确认模型文件和 llama.cpp 版本";
            }
            try
            {
                using var response = await http.GetAsync($"http://127.0.0.1:{port}/health", cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    // Our process must still be alive: a listener that answered while it failed
                    // to bind is someone else's server.
                    await Task.Delay(300, cancellationToken);
                    return _process is { HasExited: false } ? null : $"端口 {port} 已被其他程序占用，请换一个端口";
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
            await Task.Delay(500, cancellationToken);
        }
        return "等待本地模型加载超时";
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
            listener.Server.ExclusiveAddressUse = true;
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    public void Stop()
    {
        var process = _process;
        _process = null;
        RunningKey = null;
        if (process is null)
        {
            return;
        }
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
        }
        catch (Exception error)
        {
            Log.Write($"llama-server stop failed: {error.GetType().Name}");
        }
        finally
        {
            process.Dispose();
        }
    }

    public void Dispose()
    {
        Stop();
        _job?.Dispose();
    }
}
