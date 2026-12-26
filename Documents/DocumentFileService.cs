using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;

namespace UnIDE.Documents;

sealed class DocumentFileService
{
    public async Task<OpenedDocument?> OpenAsync(IStorageProvider storageProvider)
    {
        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open C# or Text File",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("C# Scripts") { Patterns = new[] { "*.cs" } },
                new FilePickerFileType("Shaders") { Patterns = new[] { "*.shader", "*.hlsl", "*.cginc" } },
                FilePickerFileTypes.TextPlain,
                FilePickerFileTypes.All
            }
        });

        if (files.Count == 0)
            return null;

        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
            throw new InvalidOperationException("Selected file is not a local path.");

        return await ReadAsync(path);
    }

    public async Task<OpenedDocument> ReadAsync(string path)
    {
        var content = await File.ReadAllTextAsync(path);
        var extension = string.IsNullOrEmpty(Path.GetExtension(path)) ? ".txt" : Path.GetExtension(path);
        return new OpenedDocument(path, content, extension);
    }

    public async Task<string?> PickSavePathAsync(IStorageProvider storageProvider, string? currentFilePath)
    {
        var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save File",
            DefaultExtension = "cs",
            SuggestedFileName = string.IsNullOrEmpty(currentFilePath)
                ? "NewBehaviourScript.cs"
                : Path.GetFileName(currentFilePath),
            FileTypeChoices = new[]
            {
                new FilePickerFileType("C# Scripts") { Patterns = new[] { "*.cs" } },
                FilePickerFileTypes.TextPlain
            }
        });

        if (file is null)
            return null;

        var path = file.TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
            throw new InvalidOperationException("Unable to resolve local save path.");

        return path;
    }

    public Task WriteAsync(string path, string content) => File.WriteAllTextAsync(path, content);
}

sealed record OpenedDocument(string Path, string Content, string Extension);