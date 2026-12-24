using AppImageManage.Core.Models;
using AppImageManage.Core.Update;

namespace AppImageManage.Core.Services;

public static class BackgroundUpdatesFetcher
{
    public const string OneUpdateLabel = "1 update available";
    public const string UpdatesLabel = "{n} updates available";

    public static async Task<int> FetchAsync(CoreContext ctx, CancellationToken ct = default)
    {
        Log.Warn("Fetching updates in the background");
        if (!await HttpNetwork.CheckInternetAsync(ctx.EffectiveProxy, ct)) return 0;

        var installed = ctx.Provider.ListInstalled();
        var updatesAvailable = 0;
        var checks = await UpdateCheckerService.CheckUpdatesAsync(ctx, installed, null, 4, ct);
        updatesAvailable = checks.Count(r => r.UpdateAvailable == true);

        if (updatesAvailable > 0)
        {
            var content = updatesAvailable == 1
                ? OneUpdateLabel
                : UpdatesLabel.Replace("{n}", updatesAvailable.ToString());
            const int expireTime = 1000 * 60 * 10;
            var openLabel = "Open AppImageManage";
            try
            {
                if (ProcessRunner.FindOnPath("notify-send") is not null)
                {
                    var result = ProcessRunner.Run(
                    [
                        "notify-send", content,
                        $"--action={openLabel}",
                        $"--expire-time={expireTime}",
                    ], host: true, timeoutMs: 15000);
                    var action = result.StdOut.Trim();
                    if (action == "0")
                    {
                        if (AppPaths.IsFlatpak)
                        {
                            var flatpakId = Environment.GetEnvironmentVariable("FLATPAK_ID") ?? AppPaths.AppId;
                            ProcessRunner.StartDetached(["flatpak", "run", flatpakId]);
                        }
                        else
                        {
                            var executable = ProcessRunner.FindOnPath("AppImageManage") ?? Environment.ProcessPath;
                            if (!string.IsNullOrEmpty(executable))
                                ProcessRunner.StartDetached([executable]);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Notification failed: " + ex.Message);
            }
        }
        else
        {
            Log.Warn("No available updates found");
        }
        return updatesAvailable;
    }
}
