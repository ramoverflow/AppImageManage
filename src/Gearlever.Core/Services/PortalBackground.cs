namespace Gearlever.Core.Services;

/// <summary>
/// Best-effort integration with org.freedesktop.portal.Background so "check updates on startup"
/// registers an autostart entry, mirroring the Python app's D-Bus portal call.
/// </summary>
public static class PortalBackground
{
    public static void Request(bool autostart)
    {
        try
        {
            if (ProcessRunner.FindOnPath("gdbus") is null) return;
            var options =
                "{'reason': <'Gear Lever background updates fetch'>, " +
                $"'autostart': <{(autostart ? "true" : "false")}>, " +
                "'background': <true>, " +
                "'commandline': <['gearlever', '--fetch-updates']>}";
            ProcessRunner.Run(
            [
                "gdbus", "call", "--session",
                "--dest", "org.freedesktop.portal.Desktop",
                "--object-path", "/org/freedesktop/portal/desktop",
                "--method", "org.freedesktop.portal.Background.RequestBackground",
                "", options,
            ], timeoutMs: 5000);
        }
        catch (Exception ex)
        {
            Log.Debug("Background portal request failed: " + ex.Message);
        }
    }
}
