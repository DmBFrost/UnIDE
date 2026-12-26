using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UnIDE.Lsp;

sealed class CSharpLanguageClient : IAsyncDisposable
{
    Process? process;
    Stream? stdin;
    Stream? stdout;
    CancellationTokenSource? cts;
    Task? readerTask;
    int nextId;
    readonly SemaphoreSlim writeLock = new(1, 1);
    readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();

    event Action<string, JsonElement>? NotificationReceived;

    static string ResolveCSharpLsPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidate = Path.Combine(home, ".dotnet", "tools", OperatingSystem.IsWindows() ? "csharp-ls.exe" : "csharp-ls");
        return File.Exists(candidate) ? candidate : "csharp-ls";
    }
    
    public async Task StartAsync(string workspaceRoot, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ResolveCSharpLsPath(),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start csharp-ls.");
        stdin = process.StandardInput.BaseStream;
        stdout = process.StandardOutput.BaseStream;

        cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readerTask = Task.Run(() => ReadLoopAsync(stdout, cts.Token));

        // Drain stderr so the server pipe never blocks
        _ = Task.Run(async () =>
        {
            using var reader = process.StandardError;
            while (!reader.EndOfStream && !cts.IsCancellationRequested)
                _ = await reader.ReadLineAsync();
        });

        var rootUri = new Uri(Path.GetFullPath(workspaceRoot)).AbsoluteUri;
        var initParams = new
        {
            processId = Environment.ProcessId,
            rootUri,
            capabilities = new
            {
                textDocument = new
                {
                    synchronization = new { dynamicRegistration = false, didSave = true },
                    completion = new { completionItem = new { snippetSupport = false } },
                    hover = new { contentFormat = new[] { "plaintext", "markdown" } },
                    definition = new { dynamicRegistration = false },
                    publishDiagnostics = new { relatedInformation = true }
                }
            }
        };

        await SendRequestAsync("initialize", initParams, ct);
        await SendNotificationAsync("initialized", new { }, ct);
    }

    public Task NotifyDidOpenAsync(string filePath, string text, int version = 1, CancellationToken ct = default)
    {
        var uri = new Uri(Path.GetFullPath(filePath)).AbsoluteUri;
        return SendNotificationAsync("textDocument/didOpen", new
        {
            textDocument = new
            {
                uri,
                languageId = "csharp",
                version,
                text
            }
        }, ct);
    }

    public Task NotifyDidChangeAsync(string filePath, string fullText, int version, CancellationToken ct = default)
    {
        var uri = new Uri(Path.GetFullPath(filePath)).AbsoluteUri;
        return SendNotificationAsync("textDocument/didChange", new
        {
            textDocument = new { uri, version },
            contentChanges = new[] { new { text = fullText } }
        }, ct);
    }

    public Task<JsonElement> RequestCompletionAsync(string filePath, int lineZeroBased, int characterZeroBased, CancellationToken ct = default)
    {
        var uri = new Uri(Path.GetFullPath(filePath)).AbsoluteUri;
        return SendRequestAsync("textDocument/completion", new
        {
            textDocument = new { uri },
            position = new { line = lineZeroBased, character = characterZeroBased }
        }, ct);
    }

    public void OnDiagnostics(Action<string, JsonElement> handler)
    {
        NotificationReceived += (method, @params) =>
        {
            if (method != "textDocument/publishDiagnostics")
                return;

            var uri = @params.TryGetProperty("uri", out var u) ? u.GetString() ?? string.Empty : string.Empty;
            var diags = @params.TryGetProperty("diagnostics", out var d) ? d : default;
            handler(uri, diags);
        };
    }
    
    public Task NotifyDidSaveAsync(string filePath, string text, CancellationToken ct = default)
    {
        var uri = new Uri(Path.GetFullPath(filePath)).AbsoluteUri;
        return SendNotificationAsync("textDocument/didSave", new
        {
            textDocument = new { uri },
            text
        }, ct);
    }

    async Task<JsonElement> SendRequestAsync(string method, object @params, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = tcs;

        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            jsonrpc = "2.0",
            id,
            method,
            @params
        });

        await WriteFrameAsync(payload, ct);

        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        return await tcs.Task;
    }

    Task SendNotificationAsync(string method, object @params, CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            jsonrpc = "2.0",
            method,
            @params
        });

        return WriteFrameAsync(payload, ct);
    }

    async Task WriteFrameAsync(byte[] body, CancellationToken ct)
    {
        if (stdin is null)
            return;

        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await writeLock.WaitAsync(ct);
        try
        {
            await stdin.WriteAsync(header, ct);
            await stdin.WriteAsync(body, ct);
            await stdin.FlushAsync(ct);
        }
        finally
        {
            writeLock.Release();
        }
    }

    async Task ReadLoopAsync(Stream stdout, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var length = await ReadContentLengthAsync(stdout, ct);
            if (length <= 0)
                break;

            var buffer = new byte[length];
            var read = 0;
            while (read < length)
            {
                var n = await stdout.ReadAsync(buffer.AsMemory(read, length - read), ct);
                if (n == 0)
                    return;
                read += n;
            }

            using var doc = JsonDocument.Parse(buffer);
            var root = doc.RootElement;

            if (root.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.Number)
            {
                var id = idProp.GetInt32();
                if (pending.TryRemove(id, out var tcs))
                {
                    if (root.TryGetProperty("result", out var result))
                        tcs.TrySetResult(result.Clone());
                    else if (root.TryGetProperty("error", out var err))
                        tcs.TrySetException(new Exception(err.ToString()));
                }
            }
            else if (root.TryGetProperty("method", out var methodProp))
            {
                var method = methodProp.GetString() ?? string.Empty;
                var @params = root.TryGetProperty("params", out var p) ? p.Clone() : default;
                NotificationReceived?.Invoke(method, @params);
            }
        }
    }

    static async Task<int> ReadContentLengthAsync(Stream stream, CancellationToken ct)
    {
        var contentLength = -1;
        var lineBuilder = new StringBuilder();

        while (!ct.IsCancellationRequested)
        {
            var b = stream.ReadByte();
            if (b == -1)
                return -1;

            if (b == '\n')
            {
                var line = lineBuilder.ToString().TrimEnd('\r');
                lineBuilder.Clear();

                if (line.Length == 0)
                    return contentLength;

                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(line["Content-Length:".Length..].Trim(), out var parsed))
                {
                    contentLength = parsed;
                }
            }
            else
            {
                lineBuilder.Append((char)b);
            }
        }

        return -1;
    }

    public async ValueTask DisposeAsync()
    {
        cts?.Cancel();
        if (readerTask is not null)
        {
            try { await readerTask; } catch { /* ignore on shutdown */ }
        }

        if (process is { HasExited: false })
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
        }

        process?.Dispose();
        cts?.Dispose();
        writeLock.Dispose();
    }
}