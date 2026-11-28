using Monoloque.Core;

namespace Monoloque.Windows;

// Runs on the panel dispatcher, except for decoding. Queue offsets, never audio buffers.
internal sealed class InstantDictation(LocalAi ai, DraftStore store, Draft draft, Preferences preferences,
    int rate, Action<string> status, CancellationToken lifetime)
{
    private sealed class Visit(DictationDestination? target)
    {
        public DictationDestination? Target { get; } = target;
        public List<string> Parts { get; } = [];
        public string Inserted { get; set; } = "";
        public bool Blocked { get; set; }
    }

    private sealed class Span(long start, Visit visit)
    {
        public long Start { get; } = start;
        public long End { get; set; } = start;
        public long Checked { get; set; } = start;
        public bool Closed { get; set; }
        public string Language { get; set; } = "";
        public Visit Visit { get; } = visit;
        public int Index { get; } = visit.Parts.Count;
    }

    private readonly CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
    private readonly RyzenSpeech? speechSession = ai.CreateSpeechSession(draft.MediumSpeech);
    private readonly List<Visit> visits = [];
    private readonly Queue<Span> waiting = new();
    private readonly HashSet<string> engines = [];
    private Span? current;
    private Task job = Task.CompletedTask;
    private long lastProbe;
    private Exception? failure;
    private readonly bool localSession = Desktop.CanUseLocalClipboard;
    private bool missed;

    public void Tick(long position)
    {
        if (failure is not null || cancel.IsCancellationRequested) return;
        if (current is null || Environment.TickCount64 - lastProbe >= 180)
        {
            lastProbe = Environment.TickCount64;
            var destination = localSession ? DictationDestination.Capture() : null;
            if (current is null || (current.Visit.Target is { } target
                ? !target.Matches(destination, current.Visit.Inserted) : destination is not null) ||
                (current.Visit.Blocked && destination is not null))
            {
                if (current is not null) { current.End = position; current.Closed = true; }
                var visit = new Visit(destination);
                visits.Add(visit);
                Start(position, visit);
            }
        }
        current!.End = position;
        if (position - current.Start >= 14L * rate)
        {
            current.Closed = true;
            Start(position, current.Visit);
        }
        if (job.IsCompleted) job = PumpAsync(final: false);
    }

    private void Start(long offset, Visit visit)
    {
        current = new Span(offset, visit);
        visit.Parts.Add("");
        waiting.Enqueue(current);
    }

    private async Task PumpAsync(bool final)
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
                if (!closed && end - piece.Checked < rate * 2L) break;
                var decoded = await Task.Run(() => DecodeAsync(piece.Start, end, closed, piece.Language, cancel.Token), cancel.Token);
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
                    engines.Add(part.Engine);
                    if (decoded.End - piece.Start >= rate * 4L && part.Language.Length > 0)
                        piece.Language = part.Language;
                    var formatted = TextProcessing.FormatDictation(part.Text, Language.Normalize(part.Language),
                        preferences.Polish, preferences.SpokenBreaks);
                    visit.Parts[piece.Index] = formatted;
                    var text = Join(visit.Parts);
                    if (text != visit.Inserted && !visit.Blocked)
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

    private async Task<(bool Ready, long End, SpeechPart? Part)> DecodeAsync(long start, long end, bool closed, string knownLanguage, CancellationToken token)
    {
        var folder = store.WorkPath(draft);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "live.wav");
        try
        {
            var heard = AudioFiles.WriteLiveWindow(store.AudioPath(draft), start, ref end, closed, file, token);
            if (heard != true) return (heard.HasValue, end, null);
            try { return (true, end, await ai.TranscribeAsync([file], knownLanguage.Length > 0 ? knownLanguage : draft.Language, _ => { }, token, draft.MediumSpeech, speechSession)); }
            catch (InvalidDataException e) when (e.Message == T.Get("NoSpeech")) { return (true, end, null); }
        }
        finally { DraftStore.TryDelete(file); }
    }

    private static string Join(IEnumerable<string> parts) =>
        System.Text.RegularExpressions.Regex.Replace(string.Join(" ", parts.Where(s => s.Length != 0)), @" *\r?\n *", "\r\n");

    public async Task<Dictation> FinishAsync(long end)
    {
        try
        {
            if (current is not null) { current.End = end; current.Closed = true; }
            await job;
            if (failure is null) await PumpAsync(final: true);
            if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
            var text = Join(visits.Select(v => Join(v.Parts)));
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException(T.Get("NoSpeech"));
            return new(text, draft.IncludeContext ? preferences.Context : "", draft.IncludeClipboard ? draft.CopiedItems.ToArray() : [],
                draft.Screenshots.Where(LocalPath.IsLocal).Where(File.Exists).ToArray(), preferences.ScreenshotNote,
                string.Join(" / ", engines), missed ? T.Get("LivePreserved") : null);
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
        await ai.ReleaseModelsAsync(CancellationToken.None);
        DraftStore.TryDeleteWork(store.WorkPath(draft));
        cancel.Dispose();
    }
}
