using System.Windows;

namespace GachaDesktop;

public partial class MainWindow
{
    private UpdateWindow? updateWindow;

    private void ShowUpdateWindow(bool checkLatest = true)
    {
        if (updateWindow is { IsLoaded: true })
        {
            updateWindow.Activate();
            if (checkLatest) updateWindow.RequestCheck();
            return;
        }
        updateWindow = new UpdateWindow(checkLatest) { Owner = this };
        updateWindow.Closed += (_, _) => updateWindow = null;
        updateWindow.Show();
        updateWindow.Activate();
    }

    private async Task AutoCheckForUpdatesAsync()
    {
        try
        {
            await Task.Delay(2500);
            if (cancellation is not null || UpdateManager.IsBusy || UpdateManager.Latest is not null) return;
            if (!await UpdateManager.CheckLatestAsync()) return;
            if (UpdateManager.Latest?.IsNewer == true || UpdateManager.CurrentPlan is not null) ShowUpdateWindow(checkLatest: false);
        }
        catch (Exception) { }
    }
}
