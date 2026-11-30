using Monoloque.Core;

namespace Monoloque.Windows;

// Runs on the panel dispatcher, except for decoding. Queue offsets, never audio buffers.
internal sealed class LiveDictation(LocalAi ai, DraftStore store, Draft draft, Preferences preferences,
    int rate, Action<string> status, CancellationToken lifetime, Action<string>? preview = null)
{
    private sealed class Visit(DictationDestination? target)
    {
        public DictationDestination? Target { get; } = target;
        public List<Span> Parts { get; } = [];
        public string Inserted { get; set; } = "";
        public bool Blocked { get; set; }
    }

    private sealed class Span(long start, Visit visit)
    {
        public long Start { get; } = start;
        public long End { get; set; } = start;
        public long LastSound { get; set; } = start;
        public long Checked { get; set; } = start;
        public bool Closed { get; set; }
        public string Language { get; set; } = "";
        public Visit Visit { get; } = visit;
        public string Text { get; set; } = "";
        public SpeechPart? Speech { get; set; }
    }

    private readonly CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
    private readonly WhisperSpeech speechSession = ai.CreateSpeechSession();
    private readonly Dictionary<string, Visit> lastVisit = new(StringComparer.Ordinal);
    private readonly List<Span> recordingOrder = [];
    private readonly Queue<Span> waiting = new();
    private readonly HashSet<string> engines = [];
    private Span? current;
    private Task job = Task.CompletedTask;
    private long lastProbe;
    private Exception? failure;
    private readonly bool typeIntoDestination = draft.IsInstant == true;
    private readonly bool localSession = draft.IsInstant == true && Desktop.CanUseLocalClipboard;
    private bool missed;

    public void Tick(long position, float level = 0)
    {
        if (failure is not null || cancel.IsCancellationRequested) return;
        if (current is null || typeIntoDestination && Environment.TickCount64 - lastProbe >= 180)
        {
            lastProbe = Environment.TickCount64;
            ObserveTarget(position, localSession ? DictationDestination.Capture() : null);
        }
        current!.End = position;
        if (level >= 0.018f)
            current.LastSound = position;
        var keyboard = current.Visit.Target?.SupportsRevisions == false;
        var length = position - current.Start;
        var quiet = position - current.LastSound;
        var heard = current.LastSound > current.Start;
        if (typeIntoDestination ? ShouldCloseSpan(length, quiet, heard, rate, keyboard) :
            length >= 7L * rate || heard && length >= 3L * rate && quiet >= rate * 4L / 5)
        {
            current.Closed = true;
            Start(position, current.Visit);
        }
        if (job.IsCompleted) job = PumpAsync(final: false);
    }

    internal static bool ShouldCloseSpan(long length, long quiet, bool heard, int rate, bool keyboard) =>
        length >= 14L * rate || keyboard && heard &&
        (length >= 5L * rate || length >= rate && quiet >= rate * 4L / 5);

    internal void ObserveTarget(long position, DictationDestination? destination)
    {
        if (current is { } prior)
        {
            var visit = prior.Visit;
            if (destination is null ? visit.Target is null : !visit.Blocked && visit.Target?.Matches(destination, visit.Inserted) == true)
                return;
            prior.End = position;
            prior.Closed = true;
        }

        var next = new Visit(destination);
        if (destination is not null)
        {
            // Reuse the insertion region when returning to an unchanged cell before
            // its earlier audio has finished decoding. Keep history in capture order.
            if (lastVisit.TryGetValue(destination.Key, out var previous) &&
                !previous.Blocked && previous.Target!.Matches(destination, previous.Inserted))
                next = previous;
            else
                lastVisit[destination.Key] = next;
        }
        Start(position, next);
    }

    private void Start(long offset, Visit visit)
    {
        var span = new Span(offset, visit);
        current = span;
        visit.Parts.Add(span);
        recordingOrder.Add(span);
        waiting.Enqueue(span);
    }

    private async Task PumpAsync(bool final, Action<string>? progress = null)
    {
        try
        {
            while (waiting.TryPeek(out var piece))
            {
                cancel.Token.ThrowIfCancellationRequested();
                var end = piece.End;
                var closed = piece.Closed;
                if (closed && (end == piece.Checked || end - piece.Start < rate / 5))
                {
                    waiting.Dequeue();
                    continue;
                }
                if (!closed && (!typeIntoDestination || piece.Visit.Target?.SupportsRevisions == false || end - piece.Checked < rate * 2L))
                    break;
                progress?.Invoke(T.Get("ProgressAudio"));
                var decoded = await Task.Run(() => DecodeAsync(piece.Start, end, closed, piece.Language, progress, cancel.Token), cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                if (!decoded.Ready)
                {
                    if (final) throw new IOException(T.Get("InvalidMedia"));
                    break;
                }
                piece.Checked = decoded.End;
                var visit = piece.Visit;
                if (decoded.Part is { } part)
                {
                    piece.Speech = part;
                    engines.Add(part.Engine);
                    if (decoded.End - piece.Start >= rate * 4L && part.Language.Length > 0)
                        piece.Language = part.Language;
                    piece.Text = TextProcessing.FormatDictation(part.Text, Language.Normalize(part.Language),
                        preferences.Polish, preferences.SpokenBreaks);
                    preview?.Invoke(Join(recordingOrder.Select(span => span.Text)));
                    var text = typeIntoDestination ? Join(visit.Parts.Select(span => span.Text)) : "";
                    if (typeIntoDestination && text != visit.Inserted && !visit.Blocked)
                    {
                        try
                        {
                            if (Desktop.CanUseLocalClipboard && visit.Target?.Replace(visit.Inserted, text) == true)
                                visit.Inserted = text;
                            else visit.Blocked = true;
                        }
                        catch (Exception e) when (DictationDestination.Unavailable(e)) { visit.Blocked = true; }
                        if (visit.Blocked) { missed = true; status(T.Get("LivePreserved")); }
                    }
                }
                if (closed) waiting.Dequeue();
                else if (!piece.Closed) break;
            }
        }
        catch (Exception e)
        {
            failure = e;
            if (!cancel.IsCancellationRequested) status(e.Message);
        }
    }

    private async Task<(bool Ready, long End, SpeechPart? Part)> DecodeAsync(long start, long end, bool closed, string knownLanguage,
        Action<string>? progress, CancellationToken token)
    {
        var folder = store.WorkPath(draft);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "live.wav");
        try
        {
            var heard = AudioFiles.WriteLiveWindow(store.AudioPath(draft), start, ref end, closed, file, token);
            if (heard != true) return (heard.HasValue, end, null);
            var language = knownLanguage.Length > 0 ? knownLanguage : draft.Language;
            try { return (true, end, await ai.TranscribeAsync([file], language, progress ?? (_ => { }), token, speechSession, preferAccuracy: draft.Action is not null)); }
            catch (InvalidDataException e) when (e.Message == T.Get("NoSpeech")) { return (true, end, null); }
        }
        finally { DraftStore.TryDelete(file); }
    }

    private static string Join(IEnumerable<string> parts) =>
        System.Text.RegularExpressions.Regex.Replace(string.Join(" ", parts.Where(s => s.Length != 0)), @" *\r?\n *", "\r\n");

    internal CancellationTokenRegistration CancelWith(CancellationToken token) => token.Register(cancel.Cancel);

    public async Task<Dictation> FinishAsync(long end, CancellationToken token, Action<string>? progress = null)
    {
        await FinishDecodingAsync(end, token, progress);
        var text = Join(recordingOrder.Select(span => span.Text));
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException(T.Get("NoSpeech"));
        return new(text, draft.IncludeContext ? preferences.Context : "", draft.IncludeClipboard ? draft.CopiedItems.ToArray() : [],
            draft.Screenshots.Where(LocalPath.IsLocal).Where(File.Exists).ToArray(), preferences.ScreenshotNote,
            string.Join(" / ", engines), missed ? T.Get("LivePreserved") : null);
    }

    public async Task<SpeechPart> FinishSpeechAsync(long end, CancellationToken token, Action<string> progress)
    {
        await FinishDecodingAsync(end, token, progress);
        var recognized = recordingOrder.Where(span => span.Speech is not null).Select(span => span.Speech!);
        var languages = recognized.Select(part => Language.Normalize(part.Language)).Where(code => code.Length > 0).Distinct().ToArray();
        return new(Join(recognized.Select(part => part.Text)), string.Join(" / ", engines),
            languages.Length > 1 ? "mul" : languages.FirstOrDefault() ?? "");
    }

    private async Task FinishDecodingAsync(long end, CancellationToken token, Action<string>? progress)
    {
        try
        {
            using var cancellation = CancelWith(token);
            if (current is not null) { current.End = end; current.Closed = true; }
            await job;
            if (failure is null) await PumpAsync(final: true, progress);
            cancel.Token.ThrowIfCancellationRequested();
            if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
        }
        finally { await CleanAsync(); }
    }

    public async Task AbortAsync()
    {
        cancel.Cancel();
        await job;
        await CleanAsync();
    }

    private async Task CleanAsync()
    {
        try { await ai.ReleaseModelsAsync(CancellationToken.None); }
        finally
        {
            cancel.Dispose();
            DraftStore.TryDeleteWork(store.WorkPath(draft));
        }
    }
}
