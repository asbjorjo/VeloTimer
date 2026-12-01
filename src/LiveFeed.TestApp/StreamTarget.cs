namespace VeloTime.LiveFeed.TestApp;

internal sealed record StreamTarget(string Path, bool IsRiderList = false, bool IgnoreCertificateErrors = false)
{
    public static bool TryParse(string[] args, out StreamTarget? target, out string error)
    {
        target = null;
        error = "Specify me, coached, rider <rider-id>, or squad <id,id,...>.";
        var flagCount = args.Count(arg => arg == "--ignore-ssl-errors");
        if (flagCount > 1)
        {
            error = "Specify --ignore-ssl-errors at most once.";
            return false;
        }
        var ignoreCertificateErrors = flagCount == 1;
        args = args.Where(arg => arg != "--ignore-ssl-errors").ToArray();
        if (args is ["me"])
        {
            target = new("me/live", IgnoreCertificateErrors: ignoreCertificateErrors);
            return true;
        }
        if (args is ["coached"])
        {
            target = new("me/coached-riders", IsRiderList: true, IgnoreCertificateErrors: ignoreCertificateErrors);
            return true;
        }

        if (args is not [var mode, var value] || mode is not ("rider" or "squad"))
            return false;

        var values = value.Split(',');
        if (values.Length > (mode == "rider" ? 1 : 20) ||
            values.Any(v => !Guid.TryParse(v, out _)))
        {
            error = "Use one valid rider GUID, or 1-20 comma-separated valid rider GUIDs for a squad.";
            return false;
        }

        var ids = values.Select(Guid.Parse).ToArray();
        if (ids.Distinct().Count() != ids.Length)
        {
            error = "A squad cannot contain duplicate rider IDs.";
            return false;
        }

        target = new(mode == "rider" ? $"riders/{ids[0]:D}/live" : $"coach/live?riders={string.Join(',', ids)}",
            IgnoreCertificateErrors: ignoreCertificateErrors);
        return true;
    }
}
