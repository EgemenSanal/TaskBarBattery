using Microsoft.Win32;

namespace TaskBarBattery.Tray;

/// <summary>
/// Windows 11 puts new notification icons in the ^ overflow. It records each icon under
/// HKCU\Control Panel\NotifyIconSettings\&lt;n&gt; (ExecutablePath, UID, IsPromoted, ...);
/// IsPromoted = 1 means "show on the taskbar". This layout is undocumented but widely relied on.
///
/// Each icon is promoted only the first time it is seen, so if the user later hides one in
/// Settings, TaskBarBattery respects that and does not promote it again.
/// </summary>
internal static class TrayPromotion
{
    private const string IconSettingsPath = @"Control Panel\NotifyIconSettings";

    /// <summary>
    /// Promotes those of <paramref name="ids"/> not promoted before. Returns the ids that were
    /// just promoted, and outputs ids Windows has not registered yet (retry those later).
    /// </summary>
    public static List<ushort> PromoteNew(IReadOnlyCollection<ushort> ids, out List<ushort> notYetRegistered)
    {
        var promoted = new List<ushort>();
        notYetRegistered = new List<ushort>();
        var done = AppSettings.PromotedIconIds;
        var pending = ids.Where(id => !done.Contains(id)).ToHashSet();
        if (pending.Count == 0) return promoted;

        string exeName = "\\" + Path.GetFileName(Environment.ProcessPath ?? "TaskBarBattery.exe");
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(IconSettingsPath);
            if (root is null)
            {
                notYetRegistered.AddRange(pending);
                return promoted;
            }

            var found = new HashSet<ushort>();
            foreach (string name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name, writable: true);
                if (key?.GetValue("ExecutablePath") is not string path ||
                    !path.EndsWith(exeName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (key.GetValue("UID") is not int uid || uid is < 0 or > ushort.MaxValue) continue;

                ushort id = (ushort)uid;
                if (!pending.Contains(id)) continue;

                found.Add(id);
                if (key.GetValue("IsPromoted") is not int p || p != 1)
                {
                    key.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                    promoted.Add(id);
                }
                done.Add(id);
            }

            notYetRegistered.AddRange(pending.Where(id => !found.Contains(id)));
            AppSettings.PromotedIconIds = done;
            if (promoted.Count > 0) Log.Write($"Promoted tray icons: {string.Join(", ", promoted)}");
        }
        catch (Exception ex)
        {
            Log.Write($"Tray promotion failed: {ex}");
        }
        return promoted;
    }
}
