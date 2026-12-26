using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;

namespace UnIDE.Editor;

sealed class DiagnosticAdornmentRenderer : IBackgroundRenderer
{
    readonly TextEditor editor;
    IReadOnlyList<Lsp.DiagnosticItem> diagnostics = Array.Empty<Lsp.DiagnosticItem>();

    public DiagnosticAdornmentRenderer(TextEditor editor)
    {
        this.editor = editor;
    }

    public KnownLayer Layer => KnownLayer.Selection;

    public void SetDiagnostics(IReadOnlyList<Lsp.DiagnosticItem> items)
    {
        diagnostics = items;
        editor.TextArea.TextView.InvalidateLayer(Layer);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (diagnostics.Count == 0 || !textView.VisualLinesValid)
            return;

        var doc = editor.Document;
        if (doc is null)
            return;

        foreach (var diag in diagnostics)
        {
            var startLine = Math.Clamp(diag.StartLine + 1, 1, doc.LineCount);
            var endLine = Math.Clamp(diag.EndLine + 1, startLine, doc.LineCount);

            var lineStart = doc.GetLineByNumber(startLine);
            var lineEnd = doc.GetLineByNumber(endLine);

            var startOffset = Math.Min(lineStart.EndOffset, lineStart.Offset + Math.Max(0, diag.StartColumn));
            var endOffset = Math.Max(startOffset + 1, Math.Min(lineEnd.EndOffset, lineEnd.Offset + Math.Max(0, diag.EndColumn)));

            var segment = new AvaloniaEdit.Document.TextSegment
            {
                StartOffset = startOffset,
                EndOffset = endOffset
            };

            var brush = diag.Severity == 2 ? Brushes.Goldenrod : Brushes.IndianRed;
            var pen = new Pen(brush, 1.5);

            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
            {
                var y = rect.Bottom - 1;
                var x = rect.Left;
                var step = 4.0;
                var up = false;

                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(new Point(x, y), false);
                    while (x < rect.Right)
                    {
                        x = Math.Min(rect.Right, x + step);
                        ctx.LineTo(new Point(x, up ? y - 2.0 : y));
                        up = !up;
                    }
                }

                drawingContext.DrawGeometry(null, pen, geometry);
            }
        }
    }
}