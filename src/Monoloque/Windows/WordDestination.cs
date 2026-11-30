namespace Monoloque.Windows;

internal sealed class WordDestination : DictationDestination
{
    private const int InsertionPoint = 1;
    private const int MainTextStory = 1;
    private const int NoProtection = -1;
    private const int ContextLength = 32;

    private sealed record Caret(object Document, int Position, int DocumentEnd, string Before, string After);

    private readonly object view;
    private readonly Func<bool> viewFocused;
    private readonly int start;
    private Caret caret;

    private WordDestination(IntPtr pane, object view, Func<bool> viewFocused, Caret caret) : base($"word:{pane}")
    {
        this.view = view;
        this.viewFocused = viewFocused;
        this.caret = caret;
        start = caret.Position;
    }

    public static WordDestination? Bind(IntPtr pane, object view, Func<bool> viewFocused) =>
        DescribeCaret(view) is { } caret ? new(pane, view, viewFocused, caret) : null;

    public override bool Matches(DictationDestination? observed, string inserted) =>
        observed is WordDestination word && Key == word.Key && SameCaret(word.caret);

    private bool SameCaret(Caret other) =>
        ReferenceEquals(caret.Document, other.Document) && caret.Position == other.Position &&
        caret.Before == other.Before && caret.After == other.After;

    public override bool Replace(string previous, string next)
    {
        if (!viewFocused() || DescribeCaret(view) is not { } current || !SameCaret(current))
            return false;

        var expected = WordText(previous);
        var replacement = WordText(next);
        if (TextAt(current.Document, start, current.Position) != expected)
            return false;
        if (expected == replacement)
            return true;

        // Only replace the changed portion of our own dictation. Any surrounding text and
        // formatting, including the portions of the dictation that didn't change, stay intact.
        var (prefix, suffix) = UnchangedText(expected, replacement);
        dynamic document = current.Document;
        dynamic patch = document.Range(start + prefix, current.Position - suffix);
        if (((string?)patch.Text ?? "") != expected.Substring(prefix, expected.Length - prefix - suffix) ||
            !viewFocused())
            return false;

        dynamic selection = ((dynamic)view).Selection;
        if ((int)selection.Start != current.Position || (int)selection.End != current.Position)
            return false;

        var text = replacement.Substring(prefix, replacement.Length - prefix - suffix);
        if ((int)patch.Start == (int)patch.End)
            patch.InsertAfter(text);
        else
            patch.Text = text;

        // Derive the new bounds from Word, rather than assuming every UTF-16 unit
        // advances one position in every document.
        var documentEnd = (int)document.Content.End;
        var position = current.Position + (documentEnd - current.DocumentEnd);
        if (position < start || position >= documentEnd ||
            TextAt(current.Document, start, position) != replacement)
            return false;
        caret = Snapshot(current.Document, position, documentEnd);
        try
        {
            selection = ((dynamic)view).Selection;
            var observedPosition = (int)selection.Start;
            if (viewFocused() && observedPosition == (int)selection.End &&
                (observedPosition == current.Position || observedPosition == position))
                selection.SetRange(position, position);
        }
        catch (Exception error) when (Unavailable(error))
        {
            // Word already accepted the text. Losing the caret stops subsequent corrections.
        }
        return true;
    }

    private static Caret? DescribeCaret(object view)
    {
        dynamic selection = ((dynamic)view).Selection;
        if ((int)selection.Type != InsertionPoint || (int)selection.StoryType != MainTextStory)
            return null;
        var position = (int)selection.Start;
        if (position != (int)selection.End)
            return null;
        object document = selection.Document;
        dynamic word = document;
        if ((bool)word.ReadOnly || (int)word.ProtectionType != NoProtection || (bool)word.TrackRevisions)
            return null;
        var end = (int)word.Content.End;
        return position >= 0 && position < end ? Snapshot(document, position, end) : null;
    }

    private static Caret Snapshot(object document, int position, int end) =>
        new(document, position, end, TextAt(document, Math.Max(0, position - ContextLength), position),
            TextAt(document, position, Math.Min(end, position + ContextLength)));

    private static string TextAt(object document, int start, int end) =>
        (string?)((dynamic)document).Range(start, end).Text ?? "";

    private static string WordText(string text) =>
        text.Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r');

    private static (int Prefix, int Suffix) UnchangedText(string previous, string next)
    {
        var sharedLength = Math.Min(previous.Length, next.Length);
        var prefix = 0;
        while (prefix < sharedLength && previous[prefix] == next[prefix])
            prefix++;
        if (prefix > 0 && char.IsHighSurrogate(previous[prefix - 1]))
            prefix--;
        var suffix = 0;
        while (suffix < sharedLength - prefix && previous[^(suffix + 1)] == next[^(suffix + 1)])
            suffix++;
        if (suffix > 0 && char.IsLowSurrogate(previous[^suffix]))
            suffix--;
        return (prefix, suffix);
    }
}
