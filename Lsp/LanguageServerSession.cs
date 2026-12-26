using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace UnIDE.Lsp;

sealed class LanguageServerSession : IAsyncDisposable
{
    readonly ConcurrentDictionary<string, IReadOnlyList<DiagnosticItem>> diagnosticsByFile =
        new(StringComparer.OrdinalIgnoreCase);

    CSharpLanguageClient? client;
    CancellationTokenSource? changeDebounceCts;
    int documentVersion = 1;

    public event Action? DiagnosticsChanged;
    public event Action<string>? StatusChanged;
    public bool HasActiveWork => client is not null || changeDebounceCts is not null;

    public async Task StartAsync(string rootPath, string? currentFilePath, string text)
    {
        changeDebounceCts?.Cancel();
        changeDebounceCts?.Dispose();
        changeDebounceCts = null;

        var previousClient = client;
        client = null;
        if (previousClient is not null)
            await previousClient.DisposeAsync();

        diagnosticsByFile.Clear();
        DiagnosticsChanged?.Invoke();

        CSharpLanguageClient? newClient = null;
        try
        {
            newClient = new CSharpLanguageClient();
            newClient.OnDiagnostics((uri, rawDiagnostics) =>
            {
                var items = DiagnosticItem.FromPublishParams(uri, rawDiagnostics);
                if (items.Count == 0 && Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile)
                    diagnosticsByFile.TryRemove(parsed.LocalPath, out _);
                else if (items.Count > 0)
                    diagnosticsByFile[items[0].FilePath] = items;

                DiagnosticsChanged?.Invoke();
            });

            await newClient.StartAsync(rootPath);
            client = newClient;
            StatusChanged?.Invoke("C# LSP ready");

            if (IsCSharpFile(currentFilePath))
            {
                documentVersion = 1;
                await newClient.NotifyDidOpenAsync(currentFilePath!, text, documentVersion);
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(client, newClient))
                client = null;
            if (newClient is not null)
                await newClient.DisposeAsync();
            StatusChanged?.Invoke($"LSP unavailable: {ex.Message}");
        }
    }

    public void ScheduleDidChange(string? filePath, string text)
    {
        if (client is null || !IsCSharpFile(filePath))
            return;

        changeDebounceCts?.Cancel();
        changeDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        changeDebounceCts = cts;

        var version = ++documentVersion;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, cts.Token);
                if (client is not null)
                    await client.NotifyDidChangeAsync(filePath!, text, version, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer keystroke
            }
        });
    }

    public Task NotifyDocumentOpenedAsync(string? filePath, string text)
    {
        if (client is null || !IsCSharpFile(filePath))
            return Task.CompletedTask;

        return client.NotifyDidOpenAsync(filePath!, text, ++documentVersion);
    }

    public Task NotifyDocumentSavedAsync(string filePath, string text)
    {
        if (client is null || !IsCSharpFile(filePath))
            return Task.CompletedTask;

        return client.NotifyDidSaveAsync(filePath, text);
    }

    public IReadOnlyList<DiagnosticItem> GetDiagnosticsForFile(string filePath) =>
        diagnosticsByFile.TryGetValue(filePath, out var items) ? items : Array.Empty<DiagnosticItem>();

    public IReadOnlyList<DiagnosticItem> GetAllDiagnostics() => diagnosticsByFile.Values
        .SelectMany(items => items)
        .OrderBy(item => item.FilePath, StringComparer.OrdinalIgnoreCase)
        .ThenBy(item => item.StartLine)
        .ThenBy(item => item.StartColumn)
        .ToList();

    public async ValueTask DisposeAsync()
    {
        changeDebounceCts?.Cancel();
        changeDebounceCts?.Dispose();
        changeDebounceCts = null;

        var currentClient = client;
        client = null;
        if (currentClient is not null)
            await currentClient.DisposeAsync();
    }

    static bool IsCSharpFile(string? filePath) =>
        !string.IsNullOrEmpty(filePath) && filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}