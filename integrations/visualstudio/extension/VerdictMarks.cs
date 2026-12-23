using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;
using Task = System.Threading.Tasks.Task;

namespace Agni.VisualStudio;

[Export(typeof(IViewTaggerProvider))]
[ContentType(AgniContent.Name)]
[TextViewRole(PredefinedTextViewRoles.Document)]
[TagType(typeof(IntraTextAdornmentTag))]
[method: ImportingConstructor]
internal sealed class VerdictMarksProvider(AgniLanguageClient client, ITextDocumentFactoryService documents, IClassificationFormatMapService formats) : IViewTaggerProvider
{
    public ITagger<T>? CreateTagger<T>(ITextView textView, ITextBuffer buffer)
        where T : ITag
    {
        return textView is IWpfTextView view && buffer == view.TextBuffer && documents.TryGetTextDocument(buffer, out ITextDocument document)
            ? view.Properties.GetOrCreateSingletonProperty(() => new VerdictMarks(view, document, client, formats.GetClassificationFormatMap(view))) as ITagger<T>
            : null;
    }
}

internal sealed class VerdictMarks : ITagger<IntraTextAdornmentTag>
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    private readonly IWpfTextView _view;

    private readonly ITextDocument _document;

    private readonly AgniLanguageClient _client;

    private readonly IClassificationFormatMap _format;

    private CancellationTokenSource _asking = new();

    private IReadOnlyList<Mark> _marks = [];

    public VerdictMarks(IWpfTextView view, ITextDocument document, AgniLanguageClient client, IClassificationFormatMap format)
    {
        _view = view;
        _document = document;
        _client = client;
        _format = format;
        view.TextBuffer.Changed += OnTextChanged;
        view.Closed += OnClosed;
        view.BackgroundBrushChanged += OnLooksChanged;
        format.ClassificationFormatMappingChanged += OnLooksChanged;
        document.DirtyStateChanged += OnAsk;
        client.VerdictsChanged += OnAsk;
        Ask();
    }

    public event EventHandler<SnapshotSpanEventArgs>? TagsChanged;

    public IEnumerable<ITagSpan<IntraTextAdornmentTag>> GetTags(NormalizedSnapshotSpanCollection spans)
    {
        if (spans.Count == 0)
        {
            yield break;
        }

        ITextSnapshot snapshot = spans[0].Snapshot;
        foreach (Mark mark in _marks)
        {
            var at = new SnapshotSpan(mark.Point.GetPoint(snapshot), 0);
            if (spans.IntersectsWith(at))
            {
                yield return new TagSpan<IntraTextAdornmentTag>(at, TagOf(mark.Element ??= Draw(mark)));
            }
        }
    }

    private void OnTextChanged(object sender, TextContentChangedEventArgs change)
    {
        Show([]);
        Ask();
    }

    private void OnAsk(object sender, EventArgs change) => Ask();

    private void OnLooksChanged(object sender, EventArgs change)
    {
        IReadOnlyList<Mark> same = [.. _marks.Select(static mark => new Mark(mark.Point, mark.Label, mark.Explanation))];
        Show([]);
        Show(same);
    }

    private void OnClosed(object sender, EventArgs closed)
    {
        Interlocked.Exchange(ref _asking, new CancellationTokenSource()).Cancel();
        _view.TextBuffer.Changed -= OnTextChanged;
        _view.Closed -= OnClosed;
        _view.BackgroundBrushChanged -= OnLooksChanged;
        _format.ClassificationFormatMappingChanged -= OnLooksChanged;
        _document.DirtyStateChanged -= OnAsk;
        _client.VerdictsChanged -= OnAsk;
    }

    private void Ask()
    {
        var next = new CancellationTokenSource();
        Interlocked.Exchange(ref _asking, next).Cancel();
        AskAsync(next.Token).FileAndForget("Agni/Verdicts");
    }

    private async Task AskAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Pause, cancellationToken);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            ITextSnapshot snapshot = _view.TextSnapshot;
            Hint[]? hints = null;
            if (!_document.IsDirty)
            {
                var parameters = new
                {
                    textDocument = new { uri = FileUri.Of(_document.FilePath) },
                    range = new { start = new { line = 0, character = 0 }, end = new { line = snapshot.LineCount, character = 0 } },
                };
                hints = await _client.RequestAsync<Hint[]>("textDocument/inlayHint", parameters, cancellationToken);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            }

            if (!_view.IsClosed && _view.TextSnapshot == snapshot)
            {
                Show(_document.IsDirty ? [] : [.. (hints ?? []).Select(hint => MarkOf(hint, snapshot)).OfType<Mark>()]);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is StreamJsonRpc.RemoteRpcException or StreamJsonRpc.ConnectionLostException or ObjectDisposedException)
        {
            await OutputPane.WriteAsync("The verdicts could not be read: " + exception.Message);
        }
    }

    private static Mark? MarkOf(Hint hint, ITextSnapshot snapshot)
    {
        if (hint.position is not { } position || hint.label is not { Length: > 0 } label || position.line < 0 || position.line >= snapshot.LineCount)
        {
            return null;
        }

        ITextSnapshotLine line = snapshot.GetLineFromLineNumber(position.line);
        int at = line.Start.Position + Math.Max(0, Math.Min(position.character, line.Length));
        return new Mark(snapshot.CreateTrackingPoint(at, PointTrackingMode.Negative), label, hint.tooltip ?? string.Empty);
    }

    private void Show(IReadOnlyList<Mark> marks)
    {
        ITextSnapshot snapshot = _view.TextSnapshot;
        if (marks.Count == _marks.Count && marks.Zip(_marks, (first, second) => first.Looks(second, snapshot)).All(static same => same))
        {
            return;
        }

        _marks = marks;
        TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));
    }

    private static IntraTextAdornmentTag TagOf(TextBlock text) =>
        new(text, null, topSpace: 0, baseline: text.BaselineOffset, textHeight: text.DesiredSize.Height, bottomSpace: 0, PositionAffinity.Predecessor);

    private TextBlock Draw(Mark mark)
    {
        var text = new TextBlock
        {
            Text = mark.Label,
            ToolTip = mark.Explanation.Length > 0 ? mark.Explanation : null,
            Margin = new Thickness(12, 0, 4, 0),
            FontFamily = _format.DefaultTextProperties.Typeface.FontFamily,
            FontSize = _format.DefaultTextProperties.FontRenderingEmSize * 0.9,
            Foreground = new SolidColorBrush(ColourOf(mark.Label, IsDark(_view.Background))),
        };
        System.Windows.Automation.AutomationProperties.SetName(text, mark.Label + ". " + mark.Explanation);
        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return text;
    }

    private static Color ColourOf(string label, bool dark) => label[0] switch
    {
        '\u2713' => dark ? Color.FromRgb(0x7C, 0xD3, 0x8F) : Color.FromRgb(0x1A, 0x73, 0x36),
        '\u2717' => dark ? Color.FromRgb(0xFF, 0x8F, 0x85) : Color.FromRgb(0xB4, 0x23, 0x18),
        _ => dark ? Color.FromRgb(0xB8, 0xB8, 0xB8) : Color.FromRgb(0x5C, 0x5C, 0x5C),
    };

    private static bool IsDark(Brush background) =>
        background is SolidColorBrush { Color: var colour } && (0.299 * colour.R) + (0.587 * colour.G) + (0.114 * colour.B) < 128;

    private sealed class Mark(ITrackingPoint point, string label, string explanation)
    {
        public ITrackingPoint Point { get; } = point;

        public string Label { get; } = label;

        public string Explanation { get; } = explanation;

        public TextBlock? Element { get; set; }

        public bool Looks(Mark other, ITextSnapshot snapshot) =>
            Label == other.Label && Explanation == other.Explanation && Point.GetPosition(snapshot) == other.Point.GetPosition(snapshot);
    }
}
