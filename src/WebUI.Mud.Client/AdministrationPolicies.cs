using Microsoft.AspNetCore.Authorization;
using VeloTime.Module.Access.Interface;

namespace VeloTime.WebUI.Mud.Client;

/// <summary>
/// The shared Access policies (<see cref="AccessPolicies"/>) evaluated in the browser over the server's serialized
/// <see cref="AccessClaims"/>. They only decide what the UI shows; every server route checks a fresh snapshot.
/// </summary>
public static class AdministrationPolicies
{
    public const string Facilities = AccessPolicies.Facilities;
    public const string Timing = AccessPolicies.Timing;
    public const string Statistics = AccessPolicies.Statistics;
    public const string TimingLink = AccessPolicies.TimingLink;
    public const string References = AccessPolicies.References;
    public const string TransponderStatusAdmin = AccessPolicies.TransponderStatus;
    public const string Displays = AccessPolicies.Displays;
    public const string Notifications = AccessPolicies.Notifications;
    public const string Access = AccessPolicies.Access;
    public const string Installations = AccessPolicies.Installations;
    public const string TimingView = AccessPolicies.TimingView;
    public const string TranspondersSeen = AccessPolicies.TranspondersSeen;
    public const string EntriesModerate = AccessPolicies.EntriesModerate;
    public const string FacilitySubscriptions = AccessPolicies.FacilitySubscriptions;
    public const string FacilityOverview = AccessPolicies.FacilityOverview;
    public const string Messaging = AccessPolicies.Messaging;
    public const string Challenges = AccessPolicies.Challenges;
    public const string BugReports = AccessPolicies.BugReports;

    public static void Configure(AuthorizationOptions options)
    {
        foreach (var policy in AccessPolicies.All)
            options.AddPolicy(policy.Name, builder => builder.RequireAuthenticatedUser().RequireAssertion(context =>
                policy.IsSatisfiedBy(AccessClaims.FromClaims(context.User))));
    }
}
