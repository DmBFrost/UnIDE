using System;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;

namespace UnIDE.Editor;

sealed class SmartEditorInputHandler
{
    readonly TextEditor editor;

    public SmartEditorInputHandler(TextEditor editor)
    {
        this.editor = editor;

        editor.TextArea.AddHandler(
            InputElement.KeyDownEvent,
            OnTextAreaKeyDownTunnel,
            RoutingStrategies.Tunnel);

        editor.TextArea.AddHandler(
            InputElement.TextInputEvent,
            OnTextAreaTextInputTunnel,
            RoutingStrategies.Tunnel);
    }

    void OnTextAreaTextInputTunnel(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || e.Text.Length != 1)
            return;

        var textArea = editor.TextArea;
        var doc = editor.Document;
        if (doc is null || !textArea.Selection.IsEmpty)
            return;

        var ch = e.Text[0];
        var caret = textArea.Caret;
        var offset = caret.Offset;

        // Skip over matching closing delimiter
        if (ch is '}' or ')' or ']' or '"' or '\'' &&
            offset < doc.TextLength &&
            doc.GetCharAt(offset) == ch)
        {
            caret.Offset = offset + 1;
            e.Handled = true;
            return;
        }

        var closing = ch switch
        {
            '{' => '}',
            '(' => ')',
            '[' => ']',
            '"' => '"',
            '\'' => '\'',
            _ => '\0'
        };

        if (closing == '\0')
            return;

        // Avoid auto-pairing quotes right after an identifier char
        if (ch is '"' or '\'' && offset > 0 && char.IsLetterOrDigit(doc.GetCharAt(offset - 1)))
            return;

        doc.BeginUpdate();
        try
        {
            doc.Insert(offset, new string(new[] { ch, closing }));
            caret.Offset = offset + 1;
        }
        finally
        {
            doc.EndUpdate();
        }

        e.Handled = true;
    }

    void TryHandleSmartBackspace(KeyEventArgs e)
    {
        var textArea = editor.TextArea;
        var doc = editor.Document;
        if (doc is null || !textArea.Selection.IsEmpty)
            return;

        var caret = textArea.Caret;
        var line = doc.GetLineByNumber(caret.Line);
        var offsetInLine = caret.Offset - line.Offset;

        if (offsetInLine <= 0)
            return;

        var prefix = doc.GetText(line.Offset, offsetInLine);
        var restOfLine = doc.GetText(caret.Offset, line.EndOffset - caret.Offset);

        // Case 1: Blank/whitespace-only line -> collapse back to the previous line
        if (string.IsNullOrWhiteSpace(prefix) && string.IsNullOrWhiteSpace(restOfLine))
        {
            var removeStart = line.PreviousLine is not null
                ? line.PreviousLine.EndOffset
                : line.Offset;
            var removeLength = line.EndOffset - removeStart;

            if (removeLength > 0)
            {
                doc.BeginUpdate();
                try
                {
                    doc.Remove(removeStart, removeLength);
                    caret.Offset = removeStart;
                }
                finally
                {
                    doc.EndUpdate();
                }

                e.Handled = true;
            }
            return;
        }

        // Case 2: Caret is inside leading indentation -> snap back to previous indent stop
        if (IsOnlyWhitespace(prefix))
        {
            var indentSize = Math.Max(1, editor.Options.IndentationSize);
            var column = MeasureColumns(prefix, indentSize);
            var targetColumn = ((column - 1) / indentSize) * indentSize;
            var targetOffset = FindOffsetForColumn(doc, line, targetColumn, indentSize);

            if (targetOffset < caret.Offset)
            {
                doc.BeginUpdate();
                try
                {
                    doc.Remove(targetOffset, caret.Offset - targetOffset);
                    caret.Offset = targetOffset;
                }
                finally
                {
                    doc.EndUpdate();
                }

                e.Handled = true;
            }
        }
    }

    void OnTextAreaKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return;

        if (e.Key is Key.Enter or Key.Return && TryHandleBraceEnter(e))
            return;

        if (e.Key == Key.Back)
        {
            TryHandleSmartBackspace(e);
        }
    }

    bool TryHandleBraceEnter(KeyEventArgs e)
    {
        var textArea = editor.TextArea;
        var doc = editor.Document;
        if (doc is null || !textArea.Selection.IsEmpty)
            return false;

        var offset = textArea.Caret.Offset;
        if (offset <= 0 || offset >= doc.TextLength)
            return false;

        if (doc.GetCharAt(offset - 1) != '{' || doc.GetCharAt(offset) != '}')
            return false;

        var line = doc.GetLineByNumber(textArea.Caret.Line);
        var baseIndent = GetLeadingWhitespace(doc.GetText(line.Offset, offset - line.Offset));
        var innerIndent = baseIndent + GetIndentUnit();
        var eol = GetLineEnding(doc, textArea.Caret.Line);

        var insertion = $"{eol}{innerIndent}{eol}{baseIndent}";
        var targetCaretOffset = offset + eol.Length + innerIndent.Length;

        doc.BeginUpdate();
        try
        {
            doc.Insert(offset, insertion);
        }
        finally
        {
            doc.EndUpdate();
        }

        textArea.Caret.Offset = Math.Clamp(targetCaretOffset, 0, doc.TextLength);
        textArea.Caret.BringCaretToView();

        e.Handled = true;
        return true;
    }

    static string GetLineEnding(AvaloniaEdit.Document.TextDocument doc, int lineNumber)
    {
        var line = doc.GetLineByNumber(lineNumber);
        if (line.DelimiterLength == 2 && line.EndOffset + 2 <= doc.TextLength)
            return "\r\n";
        if (line.DelimiterLength == 1 && line.EndOffset + 1 <= doc.TextLength)
            return doc.GetText(line.EndOffset, 1);
        return "\n";
    }

    string GetIndentUnit()
    {
        var size = Math.Max(1, editor.Options.IndentationSize);
        return editor.Options.ConvertTabsToSpaces
            ? new string(' ', size)
            : "\t";
    }

    static string GetLeadingWhitespace(string text)
    {
        var i = 0;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
            i++;
        return text[..i];
    }

    static bool IsOnlyWhitespace(string text)
    {
        foreach (var ch in text)
            if (ch != ' ' && ch != '\t')
                return false;
        return true;
    }

    static int MeasureColumns(string text, int tabSize)
    {
        var cols = 0;
        foreach (var ch in text)
            cols += ch == '\t' ? tabSize - cols % tabSize : 1;
        return cols;
    }

    static int FindOffsetForColumn(
        AvaloniaEdit.Document.TextDocument doc,
        AvaloniaEdit.Document.DocumentLine line,
        int targetColumn,
        int tabSize)
    {
        var cols = 0;
        var offset = line.Offset;

        while (offset < line.EndOffset && cols < targetColumn)
        {
            var ch = doc.GetCharAt(offset);
            if (ch == ' ')
            {
                cols += 1;
                offset += 1;
            }
            else if (ch == '\t')
            {
                var nextCols = cols + (tabSize - cols % tabSize);
                if (nextCols > targetColumn)
                    break;
                cols = nextCols;
                offset += 1;
            }
            else
            {
                break;
            }
        }

        return offset;
    }
}