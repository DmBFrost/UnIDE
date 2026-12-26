using System;
using System.Collections.Generic;
using System.Text.Json;

namespace UnIDE.Lsp;

public sealed record DiagnosticItem(
    string FilePath,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn,
    int Severity,
    string Code,
    string Message)
{
    public string SeverityLabel => Severity switch
    {
        1 => "Error",
        2 => "Warning",
        3 => "Info",
        4 => "Hint",
        _ => "Diagnostic"
    };

    public string LocationText => $"{System.IO.Path.GetFileName(FilePath)} ({StartLine + 1}:{StartColumn + 1})";

    public static IReadOnlyList<DiagnosticItem> FromPublishParams(string uri, JsonElement diagnosticsArray)
    {
        if (string.IsNullOrEmpty(uri) || diagnosticsArray.ValueKind != JsonValueKind.Array)
            return Array.Empty<DiagnosticItem>();

        var filePath = Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile
            ? parsed.LocalPath
            : uri;

        var list = new List<DiagnosticItem>();
        foreach (var d in diagnosticsArray.EnumerateArray())
        {
            var range = d.GetProperty("range");
            var start = range.GetProperty("start");
            var end = range.GetProperty("end");

            var severity = d.TryGetProperty("severity", out var s) && s.ValueKind == JsonValueKind.Number
                ? s.GetInt32()
                : 1;

            var code = d.TryGetProperty("code", out var c)
                ? c.ToString()
                : string.Empty;

            var message = d.TryGetProperty("message", out var m)
                ? m.GetString() ?? string.Empty
                : string.Empty;

            list.Add(new DiagnosticItem(
                filePath,
                start.GetProperty("line").GetInt32(),
                start.GetProperty("character").GetInt32(),
                end.GetProperty("line").GetInt32(),
                end.GetProperty("character").GetInt32(),
                severity,
                code,
                message));
        }

        return list;
    }
}