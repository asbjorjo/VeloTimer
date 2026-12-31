using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.Module.Notifications.Interface;

public static class BugReportRoutes
{
    public const string Create = "/api/bug-reports";
    public const string Administration = "/api/admin/bug-reports";
    public const string AdministrationItem = "/api/admin/bug-reports/{id:guid}";
    public const string Handled = "/api/admin/bug-reports/{id:guid}/handled";
}

public static class BugReportLimits
{
    public const int MaximumWhatHappenedLength = 2_000;
    public const int MaximumStepsLength = 1_000;
    public const int MaximumFeatureLength = 100;
    public const int MaximumPageLength = 500;
    public const int MaximumVersionLength = 50;
    public const int MaximumLanguageLength = 20;
    public const int MaximumBrowserLength = 400;
    public const int MaximumReporterNameLength = 200;
    /// <summary>Reports one user may send in <see cref="WindowSeconds"/>.</summary>
    public const int MaximumPerUser = 10;
    public const int WindowSeconds = 86_400;
    /// <summary>The administration list holds at most this many reports, newest first.</summary>
    public const int MaximumListed = 500;
    /// <summary>How long platform admins see the notice about a report nobody has handled.</summary>
    public const int NoticeSeconds = 7 * 86_400;
}

/// <summary>Validation shared by the API and the form; codes are those of <see cref="NotificationRules"/>.</summary>
public static class BugReportRules
{
    public static IReadOnlyDictionary<string, string[]> Validate(CreateBugReportRequest request)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (request.Id == Guid.Empty) errors["id"] = [NotificationRules.Required];
        Field("whatHappened", request.WhatHappened, BugReportLimits.MaximumWhatHappenedLength, required: true);
        Field("steps", request.Steps, BugReportLimits.MaximumStepsLength);
        Field("feature", request.Feature, BugReportLimits.MaximumFeatureLength, required: true);
        Field("page", request.Page, BugReportLimits.MaximumPageLength, required: true);
        Field("version", request.Version, BugReportLimits.MaximumVersionLength, required: true);
        Field("language", request.Language, BugReportLimits.MaximumLanguageLength, required: true);
        Field("browser", request.Browser, BugReportLimits.MaximumBrowserLength);
        return errors;

        void Field(string name, string? value, int maximum, bool required = false)
        {
            if (required && string.IsNullOrWhiteSpace(value)) errors[name] = [NotificationRules.Required];
            else if (value?.Length > maximum) errors[name] = [NotificationRules.TooLong];
        }
    }
}
