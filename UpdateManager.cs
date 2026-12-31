using System.IO;

namespace GachaDesktop;

internal enum UpdatePhase { Idle, Checking, Downloading, Verifying, Extracting, Ready, Applying, Failed }

internal static class UpdateManager
{
    private static readonly object Sync = new();
    private static CancellationTokenSource? cts;
    private static Task? worker;
    private static volatile bool pauseRequested;

    internal static ReleaseInfo? Latest { get; private set; }
    internal static UpdateManifest? LatestManifest { get; private set; }
    private static UpdatePlan? LatestCurrentPlan { get; set; }
    internal static UpdatePhase Phase { get; private set; } = UpdatePhase.Idle;
    internal static int Percent { get; private set; }
    internal static string? Error { get; private set; }
    internal static string SelectedEdition { get; private set; } = UpdateService.Edition;
    internal static UpdatePlan? Plan { get; private set; }
    internal static string? StagedRoot { get; private set; }
    internal static string[] DeletePaths { get; private set; } = [];

    internal static bool Paused => pauseRequested;
    internal static bool IsBusy => Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Verifying
        or UpdatePhase.Extracting or UpdatePhase.Applying;
    internal static bool HasReadyUpdate => Phase == UpdatePhase.Ready && StagedRoot is not null && Plan is not null;

    internal static void Initialize()
    {
        UpdateService.ClearUpdateCache();
        SelectedEdition = UpdateService.Edition;
    }

    internal static async Task<bool> CheckLatestAsync(CancellationToken cancellationToken = default)
    {
        lock (Sync)
        {
            if (Phase is not (UpdatePhase.Idle or UpdatePhase.Failed)) return false;
            Phase = UpdatePhase.Checking;
            Error = null;
        }
        try
        {
            ReleaseInfo? release = await UpdateService.CheckLatestAsync(cancellationToken);
            if (release is null)
            {
                lock (Sync)
                {
                    if (Phase != UpdatePhase.Checking) return false;
                    Error = Lang.T("检查更新失败：{0}", Lang.T("未获取到版本信息。"));
                    Phase = UpdatePhase.Failed;
                }
                return false;
            }
            UpdatePlan? currentPlan;
            try
            {
                using var planTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                planTimeout.CancelAfter(TimeSpan.FromSeconds(60));
                currentPlan = await UpdateService.BuildCurrentEditionPlanAsync(release, planTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                currentPlan = UpdateService.GetFullPlan(release, UpdateService.Edition);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                currentPlan = UpdateService.GetFullPlan(release, UpdateService.Edition);
            }
            lock (Sync)
            {
                if (Phase != UpdatePhase.Checking) return false;
                Latest = release;
                LatestCurrentPlan = currentPlan;
                LatestManifest = currentPlan?.Manifest;
                Phase = UpdatePhase.Idle;
                return true;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            lock (Sync)
            {
                if (Phase == UpdatePhase.Checking)
                {
                    Error = Lang.T("检查更新超时，请稍后重试。");
                    Phase = UpdatePhase.Failed;
                }
            }
            return false;
        }
        catch (OperationCanceledException)
        {
            lock (Sync) { if (Phase == UpdatePhase.Checking) Phase = UpdatePhase.Idle; }
            return false;
        }
        catch (Exception error)
        {
            lock (Sync)
            {
                if (Phase == UpdatePhase.Checking)
                {
                    Error = Lang.T("检查更新失败：{0}", error.Message);
                    Phase = UpdatePhase.Failed;
                }
            }
            return false;
        }
    }

    internal static UpdatePlan? PlanFor(string edition)
    {
        lock (Sync)
        {
            if (Latest is null) return null;
            return edition == UpdateService.Edition ? LatestCurrentPlan : UpdateService.GetFullPlan(Latest, edition);
        }
    }

    internal static UpdatePlan? CurrentPlan => PlanFor(SelectedEdition);

    internal static void SelectEdition(string edition)
    {
        if (UpdateService.EditionChoices.All(choice => choice.Id != edition)) return;
        lock (Sync)
        {
            if (Phase is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Extracting
                or UpdatePhase.Ready or UpdatePhase.Applying) return;
            SelectedEdition = edition;
            if (Phase == UpdatePhase.Failed)
            {
                Error = null;
                Phase = UpdatePhase.Idle;
            }
        }
    }

    internal static bool Start()
    {
        lock (Sync)
        {
            if (Phase is not (UpdatePhase.Idle or UpdatePhase.Failed)) return false;
            if (Latest is null) return false;
            UpdatePlan? plan = PlanFor(SelectedEdition);
            if (plan is null)
            {
                Error = Lang.T("未找到适用于当前版本的更新包（{0}）。", UpdateService.EditionName(SelectedEdition));
                Phase = UpdatePhase.Failed;
                return false;
            }
            Plan = plan;
            StagedRoot = null;
            DeletePaths = [];
            Error = null;
            Percent = 0;
            pauseRequested = false;
            cts = new CancellationTokenSource();
            Phase = UpdatePhase.Downloading;
            CancellationToken token = cts.Token;
            worker = Task.Run(() => RunAsync(plan, token));
            return true;
        }
    }

    private static async Task RunAsync(UpdatePlan plan, CancellationToken token)
    {
        try
        {
            var progress = new ProgressSink(p =>
            {
                if (p.Stage == "verify") Phase = UpdatePhase.Verifying;
                else if (p.Stage == "extract") Phase = UpdatePhase.Extracting;
                else Percent = p.Percent;
            });
            if (plan.Kind == UpdatePlanKind.Delta)
            {
                PreparedDelta prepared = await UpdateService.PrepareDeltaAsync(plan, progress, () => pauseRequested, token);
                StagedRoot = prepared.StagedRoot;
                DeletePaths = prepared.DeletePaths;
            }
            else
            {
                StagedRoot = await UpdateService.PrepareFullAsync(plan, progress, () => pauseRequested, token);
            }
            Percent = 100;
            Phase = UpdatePhase.Ready;
        }
        catch (OperationCanceledException)
        {
            // StopAsync awaits this task, clears the cache and resets the state.
        }
        catch (Exception error)
        {
            StagedRoot = null;
            DeletePaths = [];
            Error = Lang.T("更新失败：{0}", error.Message);
            UpdateService.ClearUpdateCache(plan.Release.Tag);
            Phase = UpdatePhase.Failed;
        }
    }

    internal static void Pause()
    {
        if (Phase == UpdatePhase.Downloading) pauseRequested = true;
    }

    internal static void Resume() => pauseRequested = false;

    internal static async Task StopAsync()
    {
        CancellationTokenSource? source;
        Task? task;
        lock (Sync)
        {
            if (Phase == UpdatePhase.Applying) return;
            source = cts;
            task = worker;
            try { source?.Cancel(); } catch (ObjectDisposedException) { }
        }
        if (task is not null)
        {
            try { await task.ConfigureAwait(false); } catch (Exception) { }
        }
        lock (Sync)
        {
            try { UpdateService.ClearUpdateCache(); } catch (Exception) { }
            source?.Dispose();
            if (ReferenceEquals(cts, source)) cts = null;
            if (ReferenceEquals(worker, task)) worker = null;
            pauseRequested = false;
            Plan = null;
            StagedRoot = null;
            DeletePaths = [];
            Percent = 0;
            Error = null;
            Phase = UpdatePhase.Idle;
        }
    }

    internal static bool Apply()
    {
        lock (Sync)
        {
            if (!HasReadyUpdate || Plan is null || StagedRoot is null) return false;
            Error = null;
            Phase = UpdatePhase.Applying;
            try
            {
                UpdateService.ScheduleApply(Plan, StagedRoot, DeletePaths, Environment.ProcessId);
                return true;
            }
            catch (Exception error)
            {
                Error = Lang.T("更新失败：{0}", error.Message);
                Phase = UpdatePhase.Failed;
                return false;
            }
        }
    }

    internal static void CancelForExit()
    {
        if (Phase == UpdatePhase.Applying) return;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private sealed class ProgressSink(Action<UpdateProgress> action) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) => action(value);
    }
}
