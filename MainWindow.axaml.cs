using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;
using Avalonia.Threading;
using UnIDE.Documents;
using UnIDE.Editor;
using UnIDE.Lsp;
using UnIDE.Workspace;

namespace UnIDE;

public partial class MainWindow : Window
{
    string? currentFilePath;
    bool isDirty;
    bool suppressDirty;
    bool allowClose;
    TextMate.Installation? textMate;
    RegistryOptions? registryOptions;
    readonly DocumentFileService documentFileService = new();
    readonly SolutionExplorerBuilder solutionExplorerBuilder = new();
    LanguageServerSession? languageSession;

    bool closingInProgress;

    DiagnosticAdornmentRenderer? diagnosticRenderer;

    public MainWindow()
    {
        InitializeComponent();
        ConfigureEditor();
        UpdateTitleAndMetrics();
    }

    void InitializeLspAndRenderer()
    {
        diagnosticRenderer = new DiagnosticAdornmentRenderer(Editor);
        Editor.TextArea.TextView.BackgroundRenderers.Add(diagnosticRenderer);
        languageSession = new LanguageServerSession();
        languageSession.StatusChanged += status => Dispatcher.UIThread.Post(() => StatusText.Text = status);
        languageSession.DiagnosticsChanged += () => Dispatcher.UIThread.Post(RefreshDiagnosticsUi);
    }

    void ScheduleDidChange()
    {
        languageSession?.ScheduleDidChange(currentFilePath, Editor.Text);
    }

    void RefreshDiagnosticsUi()
    {
        ProblemsList.ItemsSource = languageSession?.GetAllDiagnostics() ?? Array.Empty<DiagnosticItem>();
        diagnosticRenderer?.SetDiagnostics(string.IsNullOrEmpty(currentFilePath)
            ? Array.Empty<DiagnosticItem>()
            : languageSession?.GetDiagnosticsForFile(currentFilePath) ?? Array.Empty<DiagnosticItem>());
    }

    void OnProblemSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ProblemsList.SelectedItem is not DiagnosticItem item)
            return;

        if (!string.Equals(item.FilePath, currentFilePath, StringComparison.OrdinalIgnoreCase))
            return;

        var line = Math.Clamp(item.StartLine + 1, 1, Editor.Document.LineCount);
        var docLine = Editor.Document.GetLineByNumber(line);
        var offset = Math.Min(docLine.EndOffset, docLine.Offset + Math.Max(0, item.StartColumn));

        Editor.CaretOffset = offset;
        Editor.ScrollTo(line, item.StartColumn + 1);
        Editor.Focus();
    }

    void ConfigureEditor()
    {
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 4;
        Editor.Options.EnableHyperlinks = false;

        registryOptions = new RegistryOptions(ThemeName.DarkPlus);
        textMate = Editor.InstallTextMate(registryOptions);
        ApplyGrammarForFile(".cs");

        Editor.TextChanged += (_, _) =>
        {
            if (suppressDirty)
                return;
            isDirty = true;
            UpdateTitleAndMetrics();
            ScheduleDidChange();
        };

        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdateTitleAndMetrics();
        InitializeLspAndRenderer();
        new SmartEditorInputHandler(Editor);
        Closing += OnWindowClosing;
    }

    void ApplyGrammarForFile(string extension)
    {
        if (textMate is null || registryOptions is null)
            return;

        var language = registryOptions.GetLanguageByExtension(extension);
        if (language is not null) textMate.SetGrammar(registryOptions.GetScopeByLanguageId(language.Id));
    }

    async void OnNewClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardIfDirtyAsync())
            return;

        SetDocumentText(string.Empty, null, ".cs");
        StatusText.Text = "New C# buffer";
    }

    async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardIfDirtyAsync())
            return;

        try
        {
            var opened = await documentFileService.OpenAsync(StorageProvider);
            if (opened is null)
                return;

            SetDocumentText(opened.Content, opened.Path, opened.Extension);
            StatusText.Text = $"Opened {Path.GetFileName(opened.Path)}";
        }
        catch (InvalidOperationException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(currentFilePath))
        {
            await SaveAsAsync();
            return;
        }

        await WriteToPathAsync(currentFilePath);
    }

    async void OnSaveAsClick(object? sender, RoutedEventArgs e)
    {
        await SaveAsAsync();
    }

    async Task<bool> SaveAsAsync()
    {
        string? localPath;
        try
        {
            localPath = await documentFileService.PickSavePathAsync(StorageProvider, currentFilePath);
        }
        catch (InvalidOperationException ex)
        {
            StatusText.Text = ex.Message;
            return false;
        }

        if (localPath is null)
            return false;

        await WriteToPathAsync(localPath);
        return true;
    }

    async Task WriteToPathAsync(string path)
    {
        var content = Editor.Text;
        await documentFileService.WriteAsync(path, content);
        currentFilePath = path;
        isDirty = false;
        ApplyGrammarForFile(Path.GetExtension(path));
        StatusText.Text = $"Saved {Path.GetFileName(path)}";
        UpdateTitleAndMetrics();

        if (languageSession is not null)
            await languageSession.NotifyDocumentSavedAsync(path, content);
    }

    void SetDocumentText(string text, string? filePath, string extension)
    {
        suppressDirty = true;
        Editor.Document.Text = text;
        Editor.CaretOffset = 0;
        suppressDirty = false;

        currentFilePath = filePath;
        isDirty = false;
        if (languageSession is not null)
            _ = languageSession.NotifyDocumentOpenedAsync(filePath, text);
        RefreshDiagnosticsUi();
        ApplyGrammarForFile(extension);
        UpdateTitleAndMetrics();
    }

    async Task<bool> ConfirmDiscardIfDirtyAsync()
    {
        if (!isDirty)
            return true;

        return await UnsavedChangesDialog.ShowAsync(this, SaveAsAsync);
    }

    async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (allowClose)
            return;

        if (isDirty)
        {
            e.Cancel = true;
            if (closingInProgress)
                return;

            _ = PromptSaveAndCloseAsync();
            return;
        }

        if (languageSession?.HasActiveWork == true)
        {
            e.Cancel = true;
            if (closingInProgress)
                return;

            _ = DisposeAndCloseAsync();
        }
    }

    async Task PromptSaveAndCloseAsync()
    {
        closingInProgress = true;
        try
        {
            if (!await ConfirmDiscardIfDirtyAsync())
                return;

            await CleanupLanguageServerAsync();
            allowClose = true;
            Close();
        }
        finally
        {
            closingInProgress = false;
        }
    }

    async Task DisposeAndCloseAsync()
    {
        closingInProgress = true;
        try
        {
            await CleanupLanguageServerAsync();
            allowClose = true;
            Close();
        }
        finally
        {
            closingInProgress = false;
        }
    }

    async Task CleanupLanguageServerAsync()
    {
        if (languageSession is not null)
            await languageSession.DisposeAsync();
        languageSession = null;
    }

    void UpdateTitleAndMetrics()
    {
        var name = string.IsNullOrEmpty(currentFilePath)
            ? "Untitled.cs"
            : Path.GetFileName(currentFilePath);
        var dirtyMark = isDirty ? "*" : string.Empty;
        Title = $"{dirtyMark}{name} — UnIDE";

        var caret = Editor.TextArea.Caret;
        var lines = Editor.Document.LineCount;
        MetricsText.Text = $"Ln {caret.Line}, Col {caret.Column} | Lines: {lines}";
    }

    async void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Unity Project or Folder",
            AllowMultiple = false
        });

        if (folders.Count == 0)
            return;

        var rootPath = folders[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath))
        {
            StatusText.Text = "Selected folder is not a local path.";
            return;
        }

        LoadSolutionTree(rootPath);
    }

    void LoadSolutionTree(string rootPath)
    {
        SolutionTree.Items.Clear();

        var rootName = Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        ExplorerHeader.Text = string.IsNullOrEmpty(rootName) ? "EXPLORER" : rootName.ToUpperInvariant();

        SolutionTree.Items.Add(solutionExplorerBuilder.CreateRootNode(rootPath));

        StatusText.Text = $"Opened folder {rootName}";

        if (languageSession is not null)
            _ = languageSession.StartAsync(rootPath, currentFilePath, Editor.Text);
    }

    async void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SolutionTree.SelectedItem is not TreeViewItem item || item.Tag is not string path)
            return;

        if (!File.Exists(path))
            return;

        if (string.Equals(path, currentFilePath, StringComparison.Ordinal))
            return;

        if (!await ConfirmDiscardIfDirtyAsync())
            return;

        try
        {
            var opened = await documentFileService.ReadAsync(path);
            SetDocumentText(opened.Content, opened.Path, opened.Extension);
            StatusText.Text = $"Opened {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Failed to open file: {ex.Message}";
        }
    }

}