using System.ComponentModel;
using System.Text.Json;
using System.Windows.Threading;
using Monoloque.Core;
using Monoloque.Windows;
using Forms = System.Windows.Forms;

namespace Monoloque;

public partial class Panel
{
    private readonly bool notesEnabled;
    private readonly bool showUpgradeNotes;
    private bool notesQueued;
    private WhatsNewWindow? releaseNotesWindow;
    private ReleaseUpdate.UpdateRelease? availableUpdate;
    private ReleaseUpdate.UpdateRelease? notifiedUpdate;
    private bool checkingUpdate;
    private bool installingUpdate;

    private bool CanInstallUpdate => !closing && !prompting && !settingsOpen && workCancellation is null &&
        phase is not (Phase.Recording or Phase.Busy);

    private async Task CheckUpdatesPeriodicallyAsync(CancellationToken token)
    {
        try
        {
            // The restarted app may be running before Inno Setup releases the downloaded EXE.
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            await Task.Run(ReleaseUpdate.PruneStaged, token);
            using var interval = new PeriodicTimer(TimeSpan.FromDays(1));
            do
            {
                if (preferences.AutomaticUpdateChecks)
                    await CheckUpdatesAsync(interactive: false);
            }
            while (await interval.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task CheckUpdatesAsync(bool interactive)
    {
        if (checkingUpdate || installingUpdate || closing)
            return;

        checkingUpdate = true;
        ReleaseUpdate.UpdateRelease? release;
        try { release = await UpdateHost.CheckAsync(lifetime.Token); }
        catch (OperationCanceledException) when (closing) { return; }
        catch (Exception error) when (IsUpdateFailure(error))
        {
            if (interactive && !closing)
                NotifyUpdate(T.Get("UpdateCheckFailed"));
            return;
        }
        finally { checkingUpdate = false; }

        if (closing || !interactive && !preferences.AutomaticUpdateChecks)
            return;

        var newlyAvailable = release is not null && release.Version != availableUpdate?.Version;
        if (release?.Version != availableUpdate?.Version)
        {
            availableUpdate = release;
            UpdateTray();
        }
        if (release is not null)
        {
            if (interactive)
                await InstallUpdateAsync(release);
            else if (newlyAvailable)
                NotifyUpdate(T.Format("UpdateAvailable", release.Version), release);
        }
        else if (interactive)
            NotifyUpdate(T.Get("UpdateCurrent"));
    }

    private async Task InstallNotifiedUpdateAsync()
    {
        var release = notifiedUpdate;
        notifiedUpdate = null;
        if (release is not null && release.Version == availableUpdate?.Version)
            await InstallUpdateAsync(release, notificationClicked: true);
    }

    private async Task InstallUpdateAsync(ReleaseUpdate.UpdateRelease release, bool notificationClicked = false)
    {
        if (installingUpdate || checkingUpdate || closing)
            return;
        if (!CanInstallUpdate)
        {
            NotifyUpdate(T.Get("UpdateBusy"));
            return;
        }
        if (!notificationClicked && (!Confirm("UpdateConfirm", release.Version) || !CanInstallUpdate))
            return;
        if (notificationClicked)
            ShowPanel(activate: true);

        installingUpdate = true;
        var previousPhase = phase;
        ReleaseUpdate.StagedUpdate? staged = null;
        FileStream? verifiedInstaller = null;
        var started = false;
        try
        {
            await RunWorkAsync(async (progress, token) =>
            {
                progress(T.Format("UpdateDownloading", release.Version));
                staged = await UpdateHost.StageAsync(release.Version, token);
                progress(T.Get("UpdateVerifying"));
                verifiedInstaller = await Task.Run(() => ReleaseUpdate.OpenVerifiedInstallerAsync(staged, token), token);
                token.ThrowIfCancellationRequested();
            });
            if (closing || staged is null || verifiedInstaller is null)
                return;
            UpdateHost.StartInstaller(staged);
            verifiedInstaller.Dispose();
            verifiedInstaller = null;
            started = true;
            await QuitAsync();
        }
        catch (OperationCanceledException) { detail = T.Get("UpdateCancelled"); }
        catch (Exception error) when (IsUpdateFailure(error)) { detail = T.Get("UpdateFailed"); }
        finally
        {
            verifiedInstaller?.Dispose();
            if (!started && staged is not null)
                ReleaseUpdate.RemoveStaged(staged);
            installingUpdate = false;
            if (!closing)
            {
                phase = previousPhase;
                Render();
            }
        }
    }

    private void NotifyUpdate(string message, ReleaseUpdate.UpdateRelease? release = null)
    {
        notifiedUpdate = release;
        if (IsVisible && CanInstallUpdate)
        {
            detail = message;
            RenderDetails();
        }
        tray.ShowBalloonTip(6000, "Monoloque", message, Forms.ToolTipIcon.Info);
    }

    private static bool IsUpdateFailure(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or
            InvalidOperationException or JsonException or OperationCanceledException;

    private void QueueReleaseNotes()
    {
        var version = typeof(Panel).Assembly.GetName().Version!;
        if (!notesEnabled || notesQueued || !WhatsNewWindow.IsUnseenVersion(version, preferences.LastSeenRelease))
            return;
        notesQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            notesQueued = false;
            if (!IsVisible || !CanInstallUpdate || !WhatsNewWindow.IsUnseenVersion(version, preferences.LastSeenRelease))
                return;
            if (showUpgradeNotes)
                ShowReleaseNotes();
            preferences.LastSeenRelease = version.ToString(3);
            SavePosition();
        }, DispatcherPriority.ApplicationIdle);
    }

    private void ShowReleaseNotes()
    {
        if (!CanInstallUpdate)
            return;
        if (releaseNotesWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        if (!IsVisible)
            ShowPanel();
        var window = new WhatsNewWindow(ReleaseUpdate.CurrentVersion) { Owner = this };
        releaseNotesWindow = window;
        window.Closed += (_, _) => releaseNotesWindow = null;
        window.Show();
    }
}
