namespace VeloTime.WebUI.Mud.Client.Layout;

/// <summary>The three top-level areas of the app shell, derived from the URL.</summary>
public enum AppArea { Results, MyRiding, Admin, Other }

public static class AppAreas
{
    public static AppArea FromPath(string relativePath)
    {
        var path = relativePath.Split('?', '#')[0].Trim('/').ToLowerInvariant();
        if (path.Length == 0 || path == "results" || path.StartsWith("results/") || path == "hall-of-fame" || path == "facilities"
            || path == "challenges" || path.StartsWith("challenges/"))
            return AppArea.Results;
        if (path == "me" || path.StartsWith("me/") || path == "coach" || path.StartsWith("coach/"))
            return AppArea.MyRiding;
        if (path == "admin" || path.StartsWith("admin/") || path.StartsWith("debug/"))
            return AppArea.Admin;
        return AppArea.Other;
    }
}
