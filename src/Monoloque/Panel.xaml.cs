using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Monoloque.Core;
using Monoloque.Windows;
using Forms = System.Windows.Forms;

namespace Monoloque;

public partial class Panel : Window
{
    private enum Phase { Idle, Recording, Busy, Ready, Failed }

    private readonly DraftStore store;
    private readonly LocalAi local;
    private readonly Pipeline pipeline;
    private readonly DispatcherTimer timer;
    private readonly Stopwatch elapsed = new();
    private readonly List<Dictation> history = [];
    private readonly HashSet<string> shotHashes = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly Forms.NotifyIcon tray;
    private Preferences preferences;
    private Hotkeys? hotkeys;
    private HistoryWindow? historyWindow;
    private HwndSource? source;
    private Phase phase;
    private Draft? draft;
    private MicrophoneCapture? microphone;
    private LiveDictation? liveDictation;
    private string liveText = "";
    private Task? stopping;
    private FileSystemWatcher? screenshotsWatcher;
    private CancellationTokenSource? workCancellation;
    private Task? work;
    private Task? screenshot;
    private Task screenshotWrite = Task.CompletedTask;
    private int queuedImages;
    private readonly Dictionary<string, Task> systemCaptures = new(StringComparer.OrdinalIgnoreCase);
    private uint clipboardSequence;
    private string ScreenshotFolder => preferences.ScreenshotFolder.Length > 0 ? preferences.ScreenshotFolder :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Monoloque", "Screenshots");
    private string? lastCleanupFolder;
    private DateTime nextScreenshotCleanup;
    private CancellationTokenSource? cleanupCancellation;
    private Task screenshotCleanup = Task.CompletedTask;
    private int historyIndex;
    private bool skipTranslation;
    private bool translationInstalled;
    private WritingAction? writingAction;
    private bool instantMode;
    private bool skipContext;
    private bool draggingFile;
    private bool settingsOpen;
    private bool prompting;
    private int displayedSecond;
    private bool closing;
    private string detail = "";
    private string? statusOverride;
    private string? lastProgress;

    private Dictation? Selected => history.Count > 0 ? history[historyIndex] : null;
    private bool CanStart => !settingsOpen && !prompting && !closing && workCancellation is null && (phase is Phase.Idle or Phase.Ready);

    internal Panel(string folder, bool forTests = false, LocalAi? inference = null, bool updated = false)
    {
        store = new(folder);
        showUpgradeNotes = !forTests && (updated || store.HasSavedPreferences);
        notesEnabled = !forTests;
        local = inference ?? new LocalAi(folder);
        pipeline = new(local, store);
        preferences = store.LoadPreferences();
        T.Apply(preferences.UiLanguage);
        Desktop.SetTheme(preferences.Theme);
        InitializeComponent();
        Desktop.ProtectTextCopy(this);
        Topmost = preferences.AlwaysOnTop;
        var area = SystemParameters.WorkArea;
        Left = VisibleCoordinate(preferences.Left, SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenWidth, area.Right - Width - 22, 94);
        Top = VisibleCoordinate(preferences.Top, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenHeight, area.Bottom - 199, 54);
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background, Tick, Dispatcher);
        timer.Stop();
        Closing += (_, e) =>
        {
            if (closing)
                return;
            e.Cancel = true;
            if (phase != Phase.Recording)
                Hide();
        };

        tray = new Forms.NotifyIcon { Text = "Monoloque" };
        if (!forTests)
        {
            var appIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            tray.Icon = appIcon ?? System.Drawing.SystemIcons.Application;
            tray.DoubleClick += (_, _) => ShowPanel(activate: true);
            tray.BalloonTipClicked += async (_, _) => await InstallNotifiedUpdateAsync();
            UpdateTray();
            tray.Visible = true;
            store.CleanWorkDirectories();
            draft = store.LoadDraft();
            if (draft is not null)
            {
                phase = Phase.Failed;
                detail = T.Get("Recovery");
            }
            Dispatcher.InvokeAsync(CleanScreenshots, DispatcherPriority.Background);
        }
        Render();
    }

    internal void ShowPreview(string state)
    {
        preferences = new Preferences { UiLanguage = "de", Theme = "dark", TargetLanguage = "en", IncludeClipboard = true };
        T.Apply(preferences.UiLanguage);
        Desktop.SetTheme(preferences.Theme);
        phase = state switch { "aufnahme" => Phase.Recording, "verarbeitung" => Phase.Busy, _ => Phase.Ready };
        draft = new Draft { TargetLanguage = "en", IncludeClipboard = true };
        draft.Screenshots.Add("Konzept.png");
        draft.CopiedItems.Add("https://example.com/projekt");
        history.Clear();
        history.AddRange(AppPreviews.Examples);
        detail = phase switch
        {
            Phase.Recording => "Bildschirm und kopierten Link angehängt",
            Phase.Busy => "Whisper · Spracherkennung …",
            _ => "Whisper / GPU · Mit Strg+V einfügen"
        };
        statusOverride = phase == Phase.Ready ? T.Get("Done") : null;
        Render();
        if (phase == Phase.Recording)
        {
            StatusText.Text = "Aufnahme · 0:18";
            LevelMeter.Value = .74;
        }
        else if (phase == Phase.Busy)
        {
            LevelMeter.IsIndeterminate = false;
            LevelMeter.Value = .45;
        }
    }

    internal void ShowPanel(bool activate = false)
    {
        if (!IsVisible)
            Show();
        if (activate)
            Activate();
        QueueReleaseNotes();
    }

    internal void StartServices()
    {
        new WindowInteropHelper(this).EnsureHandle();
        _ = Automation.ServeAsync(command => Dispatcher.InvokeAsync(() => HandleAutomationAsync(command)).Task.Unwrap(), lifetime.Token);
        Dispatcher.BeginInvoke(() =>
        {
            if (!closing)
                _ = CheckUpdatesPeriodicallyAsync(lifetime.Token);
        }, DispatcherPriority.Background);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        Desktop.ProtectFromCapture(source.Handle);
        hotkeys = new Hotkeys(source.Handle);
        ApplyHotkeysAtLaunch();
        source.AddHook(WindowMessage);
        Render();
    }

    private void ApplyHotkeysAtLaunch()
    {
        var unavailable = hotkeys!.RegisterAvailable(preferences.RecordShortcut, preferences.ScreenshotShortcut, preferences.HistoryShortcut);
        if (phase != Phase.Failed && unavailable.Count > 0)
            detail = T.Format("HotkeysUnavailable", string.Join(", ", unavailable));
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == Desktop.HotkeyMessage)
        {
            var id = wParam.ToInt32();
            if (id is Hotkeys.Record or Hotkeys.Screenshot or Hotkeys.History)
            {
                handled = true;
                Dispatcher.BeginInvoke(async () =>
                {
                    if (id == Hotkeys.History)
                        ShowHistory();
                    else if (id == Hotkeys.Record)
                    {
                        if (!prompting && !closing && (CanStart || phase is Phase.Recording or Phase.Failed))
                        {
                            ShowPanel();
                            await RecordOrStopAsync();
                        }
                    }
                    else if (phase == Phase.Recording)
                        await CaptureAsync();
                });
            }
        }
        else if (message == Desktop.ClipboardMessage && phase == Phase.Recording && draft is { } pending)
        {
            var sequence = Desktop.ClipboardSequence;
            if (sequence != clipboardSequence)
            {
                clipboardSequence = sequence;
                Dispatcher.BeginInvoke(async () => await CollectClipboardAsync(pending, sequence));
            }
        }
        return IntPtr.Zero;
    }

    private async void MainAction(object sender, RoutedEventArgs e)
    {
        if (phase == Phase.Busy)
            workCancellation?.Cancel();
        else
            await RecordOrStopAsync();
    }

    private async Task RecordOrStopAsync()
    {
        if (settingsOpen || prompting || closing)
            return;
        if (phase == Phase.Failed && draft is { } pending)
        {
            if (await CheckModelsAsync(pending, interactive: true) && !closing)
                await ProcessDraftAsync();
        }
        else if (phase == Phase.Recording)
            await StopAsync();
        else if (CanStart)
            await StartRecordingAsync();
    }

    private async Task<bool> CheckModelsAsync(Draft next, bool interactive)
    {
        var previous = phase;
        string? missing = null;
        try
        {
            await RunWorkAsync(async (progress, token) =>
            {
                progress(T.Get("CheckingModels"));
                var canToggle = !instantMode && !string.IsNullOrEmpty(preferences.TargetLanguage) &&
                    !Core.Language.Matches(next.Language, preferences.TargetLanguage);
                var installed = await Task.Run(() => local.CheckInstallationAsync(next.NeedsTextModel || canToggle,
                    preferences.AllowCpuTranslation, token), token);
                token.ThrowIfCancellationRequested();
                translationInstalled = installed.Translation;
                missing = !installed.Speech ? WhisperSpeech.Name :
                    (next.Action is not null || next.NeedsTranslation && next.Language.Length > 0) && !installed.Translation ? LocalAi.TextModel : null;
            });
        }
        catch (Exception error)
        {
            detail = error is OperationCanceledException ? "" : error.Message;
            return false;
        }
        finally { phase = previous; Render(); }

        if (missing is null) return !closing;
        detail = T.Format("LocalModelUnavailable", missing);
        RenderDetails();
        if (interactive && !closing && Confirm("OpenModelSettings", missing))
            await SettingsAsync();
        return false;
    }

    internal async Task<bool> StartRecordingAsync(bool interactive = true)
    {
        if (!CanStart) return false;
        var next = CreateDraft();
        if (!await CheckModelsAsync(next, interactive) || !CanStart || !AllowMicrophone(interactive))
            return false;

        if (interactive && next.IsInstant == false)
            AskAboutAutoCopy();
        if (!CanStart)
            return false;
        var previousPhase = phase;
        MicrophoneCapture? input = null;
        try
        {
            CleanScreenshots();
            store.SaveDraft(next);
            input = new MicrophoneCapture(preferences.Microphone, store.AudioPath(next));
            liveText = "";
            liveDictation = new LiveDictation(local, store, next, preferences, input.BytesPerSecond,
                message => { detail = message; RenderDetails(); }, lifetime.Token, UpdateLivePreview);
            input.Start();
            microphone = input;
            draft = next;
            phase = Phase.Recording;
            detail = next.IsInstant == true ? T.Get("LiveTarget") : "";
            statusOverride = null;
            elapsed.Restart();
            timer.Start();
            shotHashes.Clear();
            UpdateClipboardListener(next);
            if (preferences.IncludeSystemScreenshots && preferences.AllowScreenshots)
                StartScreenshotWatcher(next);
            Desktop.Sound(preferences.Sounds);
            Render();
            liveDictation?.Tick(0);
            _ = ObserveMicrophoneAsync(input);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or InvalidOperationException or
            System.Security.Cryptography.CryptographicException)
        {
            if (microphone is not null && microphone == input)
            {
                EndRecordingListeners();
                microphone = null;
                draft = null;
                phase = previousPhase;
            }
            await AbortLiveDictationAsync();
            input?.Dispose();
            SafeDiscard(next);
            detail = T.Get("MicError");
            Render();
            return false;
        }
    }

    private bool AllowMicrophone(bool interactive)
    {
        if (Desktop.MicrophoneBlocked)
        {
            detail = T.Get("MicDisabled");
            if (interactive && Confirm("OpenMicSettings"))
                Desktop.OpenMicrophoneSettings();
            Render();
            return false;
        }
        if (preferences.AllowMicrophone)
            return true;
        if (!interactive || !Confirm("MicPrompt"))
        {
            detail = T.Get("PermissionNeeded");
            Render();
            return false;
        }

        preferences.AllowMicrophone = true;
        SavePosition();
        return true;
    }

    private void AskAboutAutoCopy()
    {
        if (preferences.AutoCopy != "ask")
            return;

        preferences.AutoCopy = Confirm("AutoCopyPrompt") ? "allow" : "deny";
        SavePosition();
    }

    private bool Confirm(string message, params object?[] values)
    {
        if (prompting || closing)
            return false;
        prompting = true;
        try
        {
            ShowPanel(activate: true);
            return MessageBox.Show(this, T.Format(message, values), "Monoloque", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        finally { prompting = false; }
    }

    private Draft CreateDraft() => new()
    {
        Action = writingAction is null ? null : writingAction with { },
        PersonalStyle = writingAction is null ? "" : preferences.PersonalStyle,
        Language = preferences.Language,
        IsInstant = instantMode,
        TargetLanguage = instantMode || skipTranslation ? "" : preferences.TargetLanguage,
        IncludeContext = !skipContext && preferences.Context.Length > 0,
        IncludeClipboard = preferences.IncludeClipboard
    };

    private async Task ObserveMicrophoneAsync(MicrophoneCapture input)
    {
        try { await input.Completion; }
        catch (Exception) { /* StopAsync reports a requested stop; here we handle device loss. */ }
        if (closing || phase != Phase.Recording || microphone != input)
            return;
        await StopAsync(interrupted: true);
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (phase != Phase.Recording || microphone is null)
            return;

        liveDictation?.Tick(microphone.BytesWritten, microphone.Level);
        LevelMeter.Value = Math.Min(1, Math.Sqrt(microphone.Level) * 1.35);
        if (displayedSecond != (int)elapsed.Elapsed.TotalSeconds)
            UpdateRecordingStatus();
        if (elapsed.Elapsed.TotalMinutes >= preferences.MaxMinutes)
            _ = StopAsync();
    }

    private Task StopAsync(bool interrupted = false) =>
        stopping is { IsCompleted: false } ? stopping : stopping = FinishRecordingAsync(interrupted);

    private Task FinishRecordingAsync(bool interrupted)
    {
        if (phase != Phase.Recording || microphone is not { } capture)
            return Task.CompletedTask;

        EndRecordingListeners();
        return ProcessDraftAsync(capture, interrupted);
    }

    private async Task AbortLiveDictationAsync()
    {
        var live = liveDictation;
        liveDictation = null;
        liveText = "";
        if (live is not null) await live.AbortAsync();
    }

    private async Task EndMicrophoneAsync()
    {
        if (microphone is not { } input)
            return;

        microphone = null;
        try { await input.StopAsync(); }
        finally { input.Dispose(); }
    }

    private async Task AbandonCaptureAsync()
    {
        // Stop accepting audio immediately. Live inference may take time to cancel.
        var microphoneStop = EndMicrophoneAsync();
        try { await AbortLiveDictationAsync(); }
        finally
        {
            try { await microphoneStop; }
            catch (Exception) { /* The remaining recording can still be retried or removed. */ }
        }
    }

    private void EndRecordingListeners()
    {
        elapsed.Stop();
        timer.Stop();
        if (source is not null)
            Desktop.ListenToClipboard(source.Handle, enabled: false);
        screenshotsWatcher?.Dispose();
        screenshotsWatcher = null;
    }

    private async Task ProcessDraftAsync(MicrophoneCapture? capture = null, bool interrupted = false)
    {
        if (closing || draft is not { } pending)
            return;

        try
        {
            await RunWorkAsync(async (progress, token) =>
            {
                var live = liveDictation;
                using (live?.CancelWith(token) ?? default(CancellationTokenRegistration))
                {
                    if (capture is not null)
                        await EndMicrophoneAsync();
                    if (interrupted)
                        throw new IOException(T.Get("MicError"));
                    await WaitForAttachmentsAsync();
                    token.ThrowIfCancellationRequested();
                    store.SaveDraft(pending);
                }
                liveDictation = null;
                Dictation result;
                try
                {
                    if (live is not null && pending.IsInstant == true)
                        result = await live.FinishAsync(capture!.BytesWritten, token, progress);
                    else
                    {
                        SpeechPart? recognized = null;
                        if (live is not null)
                        {
                            try { recognized = await live.FinishSpeechAsync(capture!.BytesWritten, token, progress); }
                            catch (InvalidOperationException) when (!token.IsCancellationRequested)
                            {
                                // Retry from the retained recording if the live decoder failed.
                            }
                        }
                        result = await Task.Run(() => pipeline.RunAsync(pending, preferences, progress, token, recognized), token);
                    }
                }
                catch (COMException error) { throw new InvalidDataException(T.Get("InvalidMedia"), error); }

                token.ThrowIfCancellationRequested();
                store.Complete(pending);
                liveText = "";
                draft = null;
                skipContext = false;
                skipTranslation = false;
                history.Insert(0, result);
                if (history.Count > 10)
                    history.RemoveAt(10);
                historyIndex = 0;
                historyWindow?.SetEntries(history);
                phase = Phase.Ready;
                detail = result.Notice ?? result.Engine;
                Render();
                if (pending.IsInstant == false && preferences.AutoCopy == "allow")
                    await CopyResultAsync(result);
            });
        }
        catch (Exception error)
        {
            await AbortLiveDictationAsync();
            phase = Phase.Failed;
            detail = interrupted ? T.Get("MicError") :
                error is OperationCanceledException ? T.Get("Recovery") : error.Message;
            Render();
        }
    }

    private async Task RunWorkAsync(Func<Action<string>, CancellationToken, Task> operation)
    {
        phase = Phase.Busy;
        detail = T.Get("Working");
        statusOverride = null;
        lastProgress = null;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        workCancellation = cancellation;
        Render();
        void Progress(string text) => Dispatcher.BeginInvoke(() =>
        {
            if (workCancellation == cancellation && phase == Phase.Busy && text != lastProgress)
            {
                lastProgress = text;
                detail = text;
                RenderDetails();
            }
        }, DispatcherPriority.Background);

        try
        {
            work = operation(Progress, cancellation.Token);
            await work;
        }
        finally
        {
            work = null;
            workCancellation = null;
            cancellation.Dispose();
            Render();
        }
    }

    private async Task PrepareModelsAsync()
    {
        var previous = phase;
        try
        {
            await RunWorkAsync(async (progress, token) =>
            {
                await Task.Run(() => local.ReleaseModelsAsync(token), token);
                var text = ModelSetup.NeedsTextModel(CreateDraft(), draft);
                await ModelSetup.PrepareAsync(text, progress, token);
                detail = await Task.Run(() => local.VerifySpeechAsync(progress, token), token);
            });
        }
        catch (Exception error)
        {
            detail = error is OperationCanceledException ? T.Get("Cancel") : error.Message;
        }
        finally
        {
            phase = previous;
            Render();
        }
    }

    private async void DiscardClick(object sender, RoutedEventArgs e) => await DiscardAsync();

    private Task DiscardAsync() =>
        stopping is { IsCompleted: false } ? stopping : stopping = DiscardCoreAsync();

    private async Task DiscardCoreAsync()
    {
        if (draft is not { } pending || phase is not (Phase.Recording or Phase.Failed))
            return;

        phase = Phase.Busy;
        EndRecordingListeners();
        Render();
        try
        {
            await AbandonCaptureAsync();
            await WaitForAttachmentsAsync();
            store.Discard(pending);
            draft = null;
            skipTranslation = false;
            skipContext = false;
            phase = history.Count > 0 ? Phase.Ready : Phase.Idle;
            detail = "";
            statusOverride = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            phase = Phase.Failed;
            detail = error.Message;
        }
        Render();
    }

    private void SafeDiscard(Draft pending)
    {
        try { store.Discard(pending); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async void TakeShot(object sender, RoutedEventArgs e) => await CaptureAsync();

    private async Task<bool> CaptureAsync(bool interactive = true)
    {
        if (phase != Phase.Recording || screenshot is not null || draft is not { } pending)
            return false;

        var captured = false;
        async Task CaptureCore()
        {
            await Task.Yield();
            if (closing || phase != Phase.Recording || draft != pending)
                return;
            try
            {
                if (!preferences.AllowScreenshots)
                {
                    if (!interactive || !Confirm("ScreenPrompt") || phase != Phase.Recording || draft != pending)
                        return;
                    preferences.AllowScreenshots = true;
                    SavePosition();
                }
                if (preferences.ScreenshotFolder.Length == 0)
                {
                    var folder = SettingsWindow.SelectFolder(this, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
                    if (folder is null || draft != pending || phase != Phase.Recording)
                        return;
                    if (!LocalPath.IsLocal(folder))
                    {
                        detail = T.Get("LocalFolderRequired");
                        RenderDetails();
                        return;
                    }
                    preferences.ScreenshotFolder = Path.Combine(folder, "Monoloque");
                    store.SavePreferences(preferences);
                }

                var wasVisible = IsVisible;
                if (wasVisible)
                    Hide();
                BitmapSource image;
                try
                {
                    // Let DWM redraw the desktop behind the panel before taking a GDI capture.
                    await Task.Delay(80);
                    if (closing || phase != Phase.Recording || draft != pending)
                        return;
                    image = Desktop.CaptureScreen();
                }
                finally
                {
                    if (wasVisible && !closing)
                        ShowPanel();
                }
                captured = await SaveScreenshotAsync(pending, image);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.ComponentModel.Win32Exception or ExternalException or System.Security.Cryptography.CryptographicException)
            {
                detail = T.Get("ShotError");
                RenderDetails();
            }
        }

        var operation = CaptureCore();
        screenshot = operation;
        try { await operation; }
        finally { screenshot = null; }
        return captured;
    }

    private Task<bool> SaveScreenshotAsync(Draft pending, BitmapSource image)
    {
        if (queuedImages >= 3 || !Desktop.SupportedImageSize(image.PixelWidth, image.PixelHeight))
        {
            detail = T.Get("ShotError");
            RenderDetails();
            return Task.FromResult(false);
        }

        if (!image.IsFrozen)
            image.Freeze();
        var previous = screenshotWrite;
        queuedImages++;
        var operation = WriteAsync();
        screenshotWrite = operation;
        return operation;

        async Task<bool> WriteAsync()
        {
            string? created = null;
            try
            {
                await previous;
                var folder = ScreenshotFolder;
                if (!LocalPath.IsLocal(folder))
                    throw new IOException(T.Get("LocalFolderRequired"));
                var hash = await Task.Run(() => Desktop.PixelHash(image));
                if (shotHashes.Contains(hash))
                    return true;

                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, $"Monoloque-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}-{Guid.NewGuid():N}.png");
                created = path;
                await Task.Run(() => Desktop.SavePng(image, path));
                pending.Screenshots.Add(path);
                store.SaveDraft(pending);
                shotHashes.Add(hash);
                Desktop.Sound(preferences.Sounds);
                Render();
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExternalException or
                InvalidOperationException or NotSupportedException or ArgumentException or InvalidDataException or
                System.Security.Cryptography.CryptographicException)
            {
                if (created is not null)
                {
                    pending.Screenshots.Remove(created);
                    if (LocalPath.IsLocal(created))
                        DraftStore.TryDelete(created);
                }
                detail = T.Get("ShotError");
                RenderDetails();
                return false;
            }
            finally { queuedImages--; }
        }
    }

    private void StartScreenshotWatcher(Draft pending)
    {
        var folder = preferences.SystemScreenshotFolder.Length == 0 ? Desktop.WindowsScreenshots : preferences.SystemScreenshotFolder;
        if (!LocalPath.IsLocal(folder) || !Directory.Exists(folder))
            return;

        try
        {
            screenshotsWatcher = new FileSystemWatcher(folder, "*.png");
            screenshotsWatcher.Created += (_, e) => QueueSystemScreenshot(pending, e.FullPath);
            screenshotsWatcher.Renamed += (_, e) => QueueSystemScreenshot(pending, e.FullPath);
            screenshotsWatcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            screenshotsWatcher?.Dispose();
            screenshotsWatcher = null;
        }
    }

    private async Task WaitForAttachmentsAsync()
    {
        if (screenshot is not null)
            await screenshot;
        await Task.WhenAll(systemCaptures.Values.ToArray());
        await screenshotWrite;
    }

    private void QueueSystemScreenshot(Draft pending, string path)
    {
        if (DraftStore.IsMonoloqueScreenshot(path))
            return;
        Dispatcher.BeginInvoke(async () =>
        {
            if (closing || phase != Phase.Recording || draft != pending ||
                systemCaptures.Count >= 2 || systemCaptures.ContainsKey(path))
                return;
            var operation = ReadAsync();
            systemCaptures.Add(path, operation);
            try { await operation; }
            finally { systemCaptures.Remove(path); }
        });

        async Task ReadAsync()
        {
            for (var attempt = 0; attempt < 3 && !closing && phase == Phase.Recording && draft == pending; attempt++)
            {
                try
                {
                    if (!LocalPath.IsLocal(path) || queuedImages >= 3)
                        return;
                    using var file = File.OpenRead(path);
                    var image = await Task.Run(() => Desktop.DecodeImage(file));
                    if (!closing && draft == pending)
                        await SaveScreenshotAsync(pending, image);
                    return;
                }
                catch (Exception error) when (error is IOException or NotSupportedException or COMException or
                    FormatException or UnauthorizedAccessException or InvalidDataException)
                {
                    await Task.Delay(110);
                }
            }
        }
    }

    private void UpdateClipboardListener(Draft pending)
    {
        clipboardSequence = Desktop.ClipboardSequence;
        var requested = preferences.IncludeClipboard && pending.IncludeClipboard ||
            preferences.AllowScreenshots && preferences.IncludeSystemScreenshots;
        var allowed = requested && Desktop.CanUseLocalClipboard;
        Desktop.ListenToClipboard(source!.Handle, allowed);
        if (requested && !allowed)
            detail = T.Get("RemoteClipboard");
    }

    private async Task CollectClipboardAsync(Draft pending, uint sequence)
    {
        for (var attempt = 0; attempt < 3 && !closing && draft == pending && phase == Phase.Recording &&
            sequence == Desktop.ClipboardSequence; attempt++)
        {
            try
            {
                bool collectText = preferences.IncludeClipboard && pending.IncludeClipboard && pending.CopiedItems.Count < 30;
                bool collectImage = preferences.AllowScreenshots && preferences.IncludeSystemScreenshots && queuedImages < 3;
                if (!collectText && !collectImage)
                    return;
                var data = Desktop.ReadClipboard(sequence);
                if (data is null)
                    return;

                // Extract only the permitted standard formats from this specific clipboard object.
                BitmapSource? image = null;
                if (collectImage && Desktop.ClipboardBitmapFits(sequence))
                    data.TryGetData(DataFormats.Bitmap, false, out image);
                string[] items = [];
                if (collectText)
                {
                    if (Desktop.ClipboardFormatFits(sequence, 15, 512 * 1024) && data.TryGetData<string[]>(DataFormats.FileDrop, false, out var files))
                        items = files;
                    else if (Desktop.ClipboardFormatFits(sequence, 13, 16_400) && data.TryGetData<string>(DataFormats.UnicodeText, false, out var text))
                        items = [text];
                }
                if (Desktop.ClipboardSequence != sequence || draft != pending || closing || phase != Phase.Recording || !Desktop.CanUseLocalClipboard)
                    return;
                if (items.Length > 0 && pending.IncludeClipboard)
                {
                    AddCopied(pending, items);
                    Render();
                }
                if (image is not null)
                    await SaveScreenshotAsync(pending, image);
                return;
            }
            catch (ExternalException) { await Task.Delay(65); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or
                InvalidOperationException or ArgumentException or FormatException or InvalidDataException) { return; }
        }
    }

    private static void AddCopied(Draft pending, IEnumerable<string> items)
    {
        foreach (var item in items)
        {
            if (pending.CopiedItems.Count >= 30)
                break;
            var text = item.Trim();
            if (text.Length is > 0 and <= 8192 && !pending.CopiedItems.Contains(text))
                pending.CopiedItems.Add(text);
        }
    }

    private void CleanScreenshots()
    {
        var folder = ScreenshotFolder;
        if (!preferences.CleanScreenshots || closing)
        {
            cleanupCancellation?.Cancel();
            lastCleanupFolder = null;
            return;
        }
        if (string.Equals(folder, lastCleanupFolder, StringComparison.OrdinalIgnoreCase) &&
            DateTime.UtcNow < nextScreenshotCleanup)
            return;

        cleanupCancellation?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        cleanupCancellation = cancellation;
        lastCleanupFolder = folder;
        nextScreenshotCleanup = DateTime.UtcNow.AddDays(1);
        var keep = (draft?.Screenshots ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        screenshotCleanup = CleanAsync();

        async Task CleanAsync()
        {
            try
            {
                await Task.Run(() =>
                {
                    if (!LocalPath.IsLocal(folder) || !Directory.Exists(folder))
                        return;
                    var cutoff = DateTime.UtcNow.AddDays(-7);
                    foreach (var file in Directory.EnumerateFiles(folder, "Monoloque-*.png"))
                    {
                        if (cancellation.IsCancellationRequested)
                            return;
                        if (!keep.Contains(file) && DraftStore.IsMonoloqueScreenshot(file) &&
                            LocalPath.IsLocal(file) && File.GetLastWriteTimeUtc(file) < cutoff)
                            DraftStore.TryDelete(file);
                    }
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                if (cleanupCancellation == cancellation)
                    cleanupCancellation = null;
                cancellation.Dispose();
            }
        }
    }

    private void ToggleClipboard(object sender, RoutedEventArgs e)
    {
        if (phase == Phase.Recording && draft is { } pending)
        {
            pending.IncludeClipboard = !pending.IncludeClipboard;
            if (!pending.IncludeClipboard)
                pending.CopiedItems.Clear();
            UpdateClipboardListener(pending);
        }
        Render();
    }

    private void ToggleContext(object sender, RoutedEventArgs e)
    {
        if (phase == Phase.Recording && draft is { } pending)
            SetDraftOptions(pending, !pending.IncludeContext, pending.TargetLanguage);
        else
            skipContext = !skipContext;
        Render();
    }

    private void ToggleTranslation(object sender, RoutedEventArgs e)
    {
        if (phase == Phase.Recording && draft is { } pending)
        {
            if (pending.TargetLanguage.Length == 0 && !translationInstalled &&
                !Core.Language.Matches(pending.Language, preferences.TargetLanguage))
            {
                detail = T.Format("LocalModelUnavailable", LocalAi.TextModel);
                RenderDetails();
                return;
            }
            SetDraftOptions(pending, pending.IncludeContext,
                pending.TargetLanguage.Length == 0 ? preferences.TargetLanguage : "");
        }
        else
            skipTranslation = !skipTranslation;
        Render();
    }

    private void SetDraftOptions(Draft pending, bool includeContext, string targetLanguage)
    {
        var previousContext = pending.IncludeContext;
        var previousLanguage = pending.TargetLanguage;
        pending.IncludeContext = includeContext;
        pending.TargetLanguage = targetLanguage;
        try { store.SaveDraft(pending); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            pending.IncludeContext = previousContext;
            pending.TargetLanguage = previousLanguage;
            detail = T.Get("SaveDraftError");
        }
    }

    private async void OpenFile(object sender, RoutedEventArgs e)
    {
        if (!CanStart)
            return;
        var picker = new OpenFileDialog
        {
            Title = T.Get("OpenAudio"),
            Filter = MediaImport.DialogFilter,
            DereferenceLinks = false,
            AddToRecent = false
        };
        if (picker.ShowDialog(this) == true)
            await ProcessFileAsync(picker.FileName);
    }

    private bool CanAccept(DragEventArgs e) =>
        CanStart && e.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        draggingFile = CanAccept(e);
        e.Effects = draggingFile ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        RenderDetails();
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        draggingFile = false;
        RenderDetails();
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        draggingFile = false;
        RenderDetails();
        if (CanAccept(e) && e.Data.GetData(DataFormats.FileDrop, autoConvert: false) is string[] { Length: 1 } files)
        {
            e.Handled = true;
            await ProcessFileAsync(files[0]);
        }
    }

    internal async Task ProcessFileAsync(string path)
    {
        if (!CanStart)
            return;
        if (!MediaImport.Accepts(path))
        {
            detail = T.Get("LocalMediaOnly");
            RenderDetails();
            return;
        }
        var defaults = CreateDraft();
        if (!await CheckModelsAsync(defaults, interactive: true) || !CanStart) return;
        AskAboutAutoCopy();
        if (!CanStart) return;
        draft = new Draft
        {
            Action = defaults.Action,
            PersonalStyle = defaults.PersonalStyle,
            ImportedFile = path,
            IsInstant = false,
            Language = defaults.Language,
            TargetLanguage = defaults.TargetLanguage,
            IncludeContext = defaults.IncludeContext
        };
        await ProcessDraftAsync();
    }

    private async void CopyText(object sender, RoutedEventArgs e)
    {
        if (Selected is { } selected)
            await CopyResultAsync(selected);
    }

    private async void CopyOriginal(object sender, RoutedEventArgs e)
    {
        if (Selected is { Original: { } original } selected)
            await CopyResultAsync(selected with { Text = original });
    }

    private async Task CopyResultAsync(Dictation result)
    {
        var clipboardText = result.ClipboardText;
        try
        {
            await Desktop.CopyAsync(clipboardText);
            statusOverride = T.Get("Done");
            detail = result.Notice ?? result.Engine + " · " + T.Get("PasteHint");
        }
        catch (ExternalException)
        {
            statusOverride = null;
            detail = Desktop.ClipboardError;
            RenderDetails();
            return;
        }

        RenderDetails();
    }

    private async void CopyImages(object sender, RoutedEventArgs e)
    {
        var files = Selected?.Screenshots.Where(LocalPath.IsLocal).Where(File.Exists).ToArray() ?? [];
        if (files.Length == 0)
            return;

        try
        {
            await Desktop.CopyAsync("", files);
            detail = T.Get("ImagesCopied");
        }
        catch (ExternalException) { detail = Desktop.ClipboardError; }
        RenderDetails();
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => ChangeHistory(1);
    private void NextClick(object sender, RoutedEventArgs e) => ChangeHistory(-1);

    private void ChangeHistory(int offset)
    {
        var index = historyIndex + offset;
        if (phase != Phase.Ready || index < 0 || index >= history.Count)
            return;

        historyIndex = index;
        statusOverride = null;
        detail = history[index].Notice ?? history[index].Engine;
        Render();
    }

    private void ShowHistoryClick(object sender, RoutedEventArgs e) => ShowHistory();

    private void ShowHistory()
    {
        if (settingsOpen || closing)
            return;
        if (historyWindow is not null)
        {
            historyWindow.Close();
            return;
        }

        historyWindow = new HistoryWindow(history, CopyHistoryAsync, ClearHistory) { Topmost = Topmost };
        historyWindow.Closed += (_, _) => historyWindow = null;
        historyWindow.Show();
        historyWindow.Activate();
    }

    private async Task<bool> CopyHistoryAsync(int index)
    {
        if (index < 0 || index >= history.Count)
            return false;

        try
        {
            var result = history[index];
            await Desktop.CopyAsync(result.ClipboardText);
            var currentIndex = history.IndexOf(result);
            if (phase == Phase.Ready && currentIndex >= 0)
            {
                historyIndex = currentIndex;
                statusOverride = T.Get("Done");
                detail = result.Notice ?? result.Engine + " · " + T.Get("PasteHint");
                Render();
            }
            return true;
        }
        catch (ExternalException) { return false; }
    }

    private void ClearHistory()
    {
        history.Clear();
        Preview.Clear();
        historyIndex = 0;
        historyWindow?.SetEntries(history);
        if (phase == Phase.Ready)
        {
            phase = Phase.Idle;
            detail = "";
            statusOverride = null;
        }
        Render();
    }

    private async void SendClick(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } result || !preferences.EnableAutomation)
            return;

        var save = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "Monoloque.json" };
        if (save.ShowDialog(this) != true)
            return;
        try
        {
            if (!LocalPath.IsLocal(save.FileName))
                throw new IOException();
            await File.WriteAllTextAsync(save.FileName, Automation.Export(result));
            detail = T.Get("Sent");
        }
        catch (IOException) { detail = T.Get("SendError"); }
        catch (UnauthorizedAccessException) { detail = T.Get("SendError"); }
        RenderDetails();
    }

    private async Task<AutomationReply> HandleAutomationAsync(string command)
    {
        if (command == "show")
        {
            ShowPanel(activate: true);
            return new(true, "");
        }
        if (!preferences.EnableAutomation)
            return new(false, T.Get("AutomationOff"));
        if (command == "start" && CanStart)
        {
            ShowPanel();
            return new(await StartRecordingAsync(interactive: false), detail);
        }
        if (command == "stop" && phase == Phase.Recording)
        {
            _ = StopAsync();
            return new(true, "");
        }
        if (command == "screenshot" && phase == Phase.Recording)
        {
            if (!preferences.AllowScreenshots)
                return new(false, T.Get("PermissionNeeded"));
            if (preferences.ScreenshotFolder.Length == 0)
                return new(false, T.Get("ShotFolderRequired"));
            return new(await CaptureAsync(interactive: false), detail);
        }
        if (command == "send" && phase == Phase.Ready && Selected is { } result)
            return new(true, T.Get("Sent"), Automation.Export(result));

        return new(false, T.Get(command == "screenshot" && preferences.ScreenshotFolder.Length == 0
            ? "ShotFolderRequired" : "AutomationBusy"));
    }

    private void ChooseMode(object sender, RoutedEventArgs e)
    {
        if (!CanStart) return;
        var menu = new ContextMenu { PlacementTarget = ModeButton };
        void Add(string title, WritingAction? action, bool instant = false)
        {
            var item = new MenuItem { Header = title, IsCheckable = true,
                IsChecked = writingAction == action && instantMode == instant };
            item.Click += (_, _) => { writingAction = action; instantMode = instant; Render(); };
            menu.Items.Add(item);
        }
        Add(T.Get("PlainMode"), null);
        Add(T.Get("InstantMode"), null, true);
        foreach (var action in preferences.WritingActions) Add(action.Name, action);
        menu.IsOpen = true;
    }

    private async void OpenSettings(object sender, RoutedEventArgs e) => await SettingsAsync();

    private async Task SettingsAsync()
    {
        if (settingsOpen || prompting || closing || phase is Phase.Recording or Phase.Busy)
            return;

        ShowPanel(activate: true);
        var window = new SettingsWindow(preferences, ApplyPreferences) { Owner = this };
        settingsOpen = true;
        hotkeys?.Dispose();
        try { window.ShowDialog(); }
        finally
        {
            ApplyHotkeysAtLaunch();
            settingsOpen = false;
        }
        Render();
        if (window.PrepareRequested)
            await PrepareModelsAsync();
    }

    private void ApplyPreferences(Preferences value)
    {
        var previous = preferences;
        hotkeys!.Update(value.RecordShortcut, value.ScreenshotShortcut, value.HistoryShortcut,
            (previous.RecordShortcut, previous.ScreenshotShortcut, previous.HistoryShortcut));
        var loginUpdated = false;
        try
        {
            if (value.LaunchAtLogin != previous.LaunchAtLogin)
            {
                Desktop.LaunchAtLogin(value.LaunchAtLogin);
                loginUpdated = true;
            }
            store.SavePreferences(value);
        }
        catch
        {
            // Leave capture fields usable while the settings dialog remains open.
            hotkeys.Dispose();
            if (loginUpdated)
            {
                try { Desktop.LaunchAtLogin(previous.LaunchAtLogin); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // Keep the original save failure visible.
                }
            }
            throw;
        }

        preferences = value;
        writingAction = preferences.WritingActions.FirstOrDefault(a => a.Name == writingAction?.Name);
        if (previous.CleanScreenshots != value.CleanScreenshots || previous.ScreenshotFolder != value.ScreenshotFolder)
            CleanScreenshots();
        Topmost = value.AlwaysOnTop;
        if (previous.UiLanguage != value.UiLanguage)
        {
            T.Apply(value.UiLanguage);
            UpdateTray();
            statusOverride = null;
            detail = "";
        }
        Desktop.SetTheme(value.Theme);
        skipTranslation = false;
        skipContext = false;
    }

    private void UpdateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(T.Get("Show"), null, (_, _) => ShowPanel(activate: true));
        menu.Items.Add(T.Get("History"), null, (_, _) => ShowHistory());
        menu.Items.Add(T.Get("Settings"), null, async (_, _) => await SettingsAsync());
        menu.Items.Add(T.Get("CheckForUpdates"), null, async (_, _) => await CheckUpdatesAsync(interactive: true));
        if (availableUpdate is { } update)
            menu.Items.Add(T.Format("InstallVersion", update.Version), null, async (_, _) => await InstallUpdateAsync(update));
        menu.Items.Add(T.Get("WhatsNew"), null, (_, _) => ShowReleaseNotes());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(T.Get("Quit"), null, async (_, _) => await QuitAsync());
        tray.ContextMenuStrip?.Dispose();
        tray.ContextMenuStrip = menu;
    }

    private async Task QuitAsync()
    {
        if (closing)
            return;

        closing = true;
        await lifetime.CancelAsync();
        if (stopping is { IsCompleted: false }) await stopping;
        if (phase == Phase.Recording)
            EndRecordingListeners();
        await AbandonCaptureAsync();
        await WaitForAttachmentsAsync();
        await screenshotCleanup;
        if (work is not null)
        {
            try { await work; }
            catch (Exception) { }
        }
        SavePosition();
        hotkeys?.Dispose();
        historyWindow?.Close();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        local.Dispose();
        lifetime.Dispose();
        Close();
        Application.Current.Shutdown();
    }

    private void HidePanel(object sender, RoutedEventArgs e)
    {
        if (phase != Phase.Recording)
            Hide();
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && phase != Phase.Recording)
        {
            Hide();
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
            SavePosition();
        }
    }

    private void SavePosition()
    {
        preferences.Left = Left;
        preferences.Top = Top;
        try { store.SavePreferences(preferences); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.Cryptography.CryptographicException) { }
    }

    private async void PanelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.OriginalSource is not Button)
        {
            e.Handled = true;
            await RecordOrStopAsync();
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (phase is Phase.Failed or Phase.Recording)
                await DiscardAsync();
            else if (phase == Phase.Busy)
                workCancellation?.Cancel();
            else
                Hide();
        }
    }

    private void Render()
    {
        var recording = phase == Phase.Recording;
        var ready = phase == Phase.Ready;
        var pending = draft;
        var result = Selected;
        ModeLabel.Text = instantMode ? T.Get("InstantMode") : writingAction?.Name ?? T.Get("PlainMode");
        ModeButton.IsEnabled = CanStart;
        MainButton.ToolTip = T.Get(phase switch
        {
            Phase.Recording => "Stop", Phase.Busy => "Cancel", Phase.Failed => "Retry", _ => "Start"
        });
        if ((CanStart || recording) && preferences.RecordShortcut.Length > 0)
            MainButton.ToolTip += " · " + preferences.RecordShortcut;
        MainGlyph.Text = phase switch
        {
            Phase.Recording => "\uE71A", Phase.Busy => "\uE711", Phase.Failed => "\uE72C", _ => "\uE720"
        };
        MainButton.IsEnabled = phase == Phase.Busy ? workCancellation is not null : CanStart || recording || phase == Phase.Failed;
        MainButton.SetResourceReference(BackgroundProperty, recording ? "Error" : "Accent");
        MainButton.SetResourceReference(BorderBrushProperty, recording ? "Error" : "Accent");
        HistoryButton.ToolTip = T.Get("History") + (preferences.HistoryShortcut.Length > 0 ? " · " + preferences.HistoryShortcut : "");
        SettingsButton.IsEnabled = phase is not (Phase.Recording or Phase.Busy);
        HideButton.IsEnabled = !recording;
        DiscardButton.Visibility = Visible(recording || phase == Phase.Failed);
        ShotButton.Visibility = Visible(recording);
        ShotCount.Text = pending?.Screenshots.Count > 0 ? $"  {pending.Screenshots.Count}" : "";
        ClipboardButton.Visibility = Visible(recording && preferences.IncludeClipboard);
        ClipboardCount.Text = pending?.CopiedItems.Count > 0 ? $"  {pending.CopiedItems.Count}" : "";
        SetHighlight(ClipboardButton, pending?.IncludeClipboard == true);
        ContextButton.Visibility = Visible((recording || CanStart) && preferences.Context.Length > 0);
        SetHighlight(ContextButton, recording ? pending?.IncludeContext == true : !skipContext);
        TranslateButton.Visibility = Visible(!instantMode && (recording || CanStart) && preferences.TargetLanguage.Length > 0);
        var translate = recording ? pending?.TargetLanguage.Length > 0 : !skipTranslation;
        TargetLabel.Text = translate && preferences.TargetLanguage.Length > 0
            ? " " + preferences.TargetLanguage[..Math.Min(2, preferences.TargetLanguage.Length)].ToUpperInvariant() : "";
        TranslateButton.ToolTip = translate ? T.Format("TranslateOn", Core.Language.NameOf(preferences.TargetLanguage)) : T.Get("TranslateOff");
        SetHighlight(TranslateButton, translate);
        OpenFileButton.Visibility = Visible(CanStart);
        SendButton.Visibility = Visible(ready && result is not null && preferences.EnableAutomation);
        CopyTextButton.Visibility = Visible(ready && result is not null);
        OriginalButton.Visibility = Visible(ready && result?.Original is not null);
        CopyImagesButton.Visibility = Visible(ready && result?.Screenshots.Length > 0);
        PreviousButton.Visibility = NextButton.Visibility = Visible(ready && history.Count > 1);
        PreviousButton.IsEnabled = historyIndex < history.Count - 1;
        NextButton.IsEnabled = historyIndex > 0;
        MeterRow.Visibility = Visible(recording || phase == Phase.Busy);
        LevelMeter.IsIndeterminate = phase == Phase.Busy;
        var showLive = (recording || phase == Phase.Busy) && liveText.Length > 0;
        SetPreview(showLive ? liveText : ready ? result?.Text ?? "" : "", showLive);
        RenderDetails();
    }

    private void UpdateLivePreview(string text)
    {
        if (phase is not (Phase.Recording or Phase.Busy)) return;
        liveText = text;
        SetPreview(text, live: true);
    }

    private void SetPreview(string text, bool live)
    {
        Preview.Visibility = Visible(text.Length != 0);
        System.Windows.Automation.AutomationProperties.SetName(Preview, T.Get(live ? "LivePreview" : "Result"));
        if (Preview.Text == text) return;
        Preview.Text = text;
        Preview.FlowDirection = Core.Language.IsRightToLeft(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (live) Preview.ScrollToEnd();
        else Preview.ScrollToHome();
    }

    private void RenderDetails()
    {
        if (phase == Phase.Recording)
        {
            UpdateRecordingStatus();
            return;
        }

        StatusText.Text = draggingFile ? T.Get("DropHere") : (phase == Phase.Ready ? statusOverride : null) ?? T.Get(phase switch
        {
            Phase.Ready => "Result", Phase.Failed => "Failed", Phase.Busy => "Working", _ => "Ready"
        });
        var fallback = phase == Phase.Failed ? T.Get("RetryHint") : phase == Phase.Idle && preferences.RecordShortcut.Length > 0
            ? preferences.RecordShortcut + " · " + T.Get("DropHint") : T.Get("DropHint");
        DetailText.Text = detail.Length == 0 && phase != Phase.Ready ? fallback : detail;
        DetailText.ToolTip = DetailText.Text;
    }

    private void UpdateRecordingStatus()
    {
        displayedSecond = (int)elapsed.Elapsed.TotalSeconds;
        StatusText.Text = T.Get("Recording") + $" · {displayedSecond / 60}:{displayedSecond % 60:00}";
        DetailText.Text = detail.Length == 0 ? T.Get("Stop") + " · " + preferences.RecordShortcut : detail;
        DetailText.ToolTip = DetailText.Text;
    }

    private static void SetHighlight(Button button, bool on) =>
        button.SetResourceReference(BorderBrushProperty, on ? "Accent" : "Stroke");

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private static double VisibleCoordinate(double? value, double start, double size, double fallback, double grip) =>
        value is { } coordinate && coordinate >= start - grip && coordinate <= start + size - grip ? coordinate : fallback;
}
