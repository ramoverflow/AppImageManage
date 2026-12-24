using Gearlever.Core.Models;
using Gearlever.Core.Update;

namespace Gearlever.Core.Services;

public static class BackgroundUpdatesFetcher
{
    public const string OneUpdateLabel = "1 update available";
    public const string UpdatesLabel = "{n} updates available";

    public static async Task<int> FetchAsync(GearContext ctx, CancellationToken ct = default)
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
            var openLabel = "Open Gear Lever";
            try
            {
                if (ProcessRunner.FindOnPath("notify-send") is not null)
                {
                    var result = ProcessRunner.Run(
                    [
                        "notify-send", content,
                        $"--action={openLabel}",
                        $"--expire-time={expireTime}",
                    ], timeoutMs: 15000);
                    var action = result.StdOut.Trim();
                    if (action == "0")
                    {
                        var gearlever = ProcessRunner.FindOnPath("gearlever") ?? Environment.ProcessPath;
                        if (!string.IsNullOrEmpty(gearlever))
                            ProcessRunner.StartDetached([gearlever]);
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
