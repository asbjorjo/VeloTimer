using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>The shared admin facility choice (docs/facility-admin-overview-plan.md "Shared facility choice", phase 4).</summary>
public sealed class AdminFacilityChoiceTests
{
    private static readonly Guid A = Guid.Parse("0000000a-0000-0000-0000-000000000001");
    private static readonly Guid B = Guid.Parse("0000000b-0000-0000-0000-000000000001");
    private static readonly Guid C = Guid.Parse("0000000c-0000-0000-0000-000000000001");

    private sealed class Saved(Guid? value = null, bool fail = false) : IAdminFacilityService
    {
        public Guid? Value = value;
        public int Reads, Saves;
        public Task<Guid?> GetAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return fail ? throw new HttpRequestException("down") : Task.FromResult(Value);
        }
        public Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default)
        {
            Saves++;
            if (fail) throw new HttpRequestException("down");
            return Task.FromResult(Value = facilityId);
        }
    }

    private sealed class Home(Guid? value) : IHomeFacilityService
    {
        public Task<Guid?> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(value);
        public Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default) => Task.FromResult(facilityId);
    }

    [Fact]
    public async Task Picks_requested_then_saved_then_home_among_listed()
    {
        var choice = new AdminFacilityChoice(new Saved(B), new Home(C));

        Assert.Equal(A, await choice.PickAsync([A, B, C], requested: A));
        Assert.Equal(B, await choice.PickAsync([A, B, C]));
        Assert.Equal(C, await choice.PickAsync([A, C]));
        Assert.Null(await choice.PickAsync([A]));
    }

    [Fact]
    public async Task Remembered_choice_wins_and_is_saved_once()
    {
        var saved = new Saved(B);
        var choice = new AdminFacilityChoice(saved, new Home(null));

        await choice.RememberAsync(A);
        await choice.RememberAsync(A);

        Assert.Equal(A, await choice.PickAsync([A, B]));
        Assert.Equal(1, saved.Saves);
        Assert.Equal(A, saved.Value);
        Assert.Equal(0, saved.Reads);
    }

    [Fact]
    public async Task Reads_the_account_once_per_circuit()
    {
        var saved = new Saved(B);
        var choice = new AdminFacilityChoice(saved, new Home(null));

        await choice.PickAsync([A, B]);
        await choice.PickAsync([B]);

        Assert.Equal(1, saved.Reads);
    }

    [Fact]
    public async Task Account_failures_fall_back_without_throwing()
    {
        var choice = new AdminFacilityChoice(new Saved(fail: true), new Home(C));

        Assert.Equal(C, await choice.PickAsync([A, C]));
        await choice.RememberAsync(A);
        Assert.Equal(A, await choice.PickAsync([A, C]));
    }
}

/// <summary>Registers the shared admin facility choice for page tests; nothing is saved on the account unless given.</summary>
internal static class TestAdminFacilityChoice
{
    public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddTestAdminFacilityChoice(
        this Microsoft.Extensions.DependencyInjection.IServiceCollection services, Guid? saved = null) =>
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped(services,
            _ => new AdminFacilityChoice(new Account(saved), new Account(null)));

    private sealed class Account(Guid? value) : IAdminFacilityService, IHomeFacilityService
    {
        private Guid? _value = value;
        public Task<Guid?> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(_value);
        public Task<Guid?> SaveAsync(Guid? facilityId, CancellationToken cancellationToken = default) => Task.FromResult(_value = facilityId);
    }
}
