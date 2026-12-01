using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Displays.Storage;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Displays.Api.Test;

/// <summary>
/// Stands in for the Facilities visibility snapshot: every facility with a saved display, and
/// <see cref="FakeDependencies.FacilityId"/>, has Website and Info screens in effect unless a test switches Info screens
/// off (<see cref="WithoutDisplays"/>), switches Website off (<see cref="WithoutWebsite"/>) or makes Facilities
/// unreachable (<see cref="Failure"/>).
/// </summary>
public sealed class TestFacilityVisibility(IServiceProvider services) : IFacilityVisibility
{
    public HashSet<Guid> WithoutDisplays { get; } = [];
    public HashSet<Guid> WithoutWebsite { get; } = [];
    public Exception? Failure { get; set; }

    public async Task<FacilityVisibilitySnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        if (Failure is { } failure) throw failure;
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DisplaysDbContext>();
        var facilities = await db.Displays.Select(display => display.FacilityId).Distinct().ToListAsync(cancellationToken);
        return new FacilityVisibilitySnapshot
        {
            Facilities = facilities.Append(FakeDependencies.FacilityId).Distinct().Select(facility => new FacilityVisibilityEntry
            {
                FacilityId = facility, Website = !WithoutWebsite.Contains(facility), Displays = !WithoutDisplays.Contains(facility)
            }).ToList()
        };
    }
}
