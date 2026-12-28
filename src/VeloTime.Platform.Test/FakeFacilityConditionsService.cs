using VeloTime.Module.Conditions.Interface;
using VeloTime.WebUI.Mud.Client.Conditions;

namespace VeloTime.Platform.Test;

/// <summary>Conditions for page tests: none unless a test adds some.</summary>
public sealed class FakeFacilityConditionsService : IFacilityConditionsService
{
    public Dictionary<Guid, FacilityConditionsDTO> Conditions { get; } = [];

    public Task<FacilityConditionsDTO?> GetAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Conditions.GetValueOrDefault(facilityId));

    public Dictionary<Guid, FacilityConditionsForecastDTO> Forecasts { get; } = [];

    public Task<FacilityConditionsForecastDTO?> GetForecastAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Forecasts.GetValueOrDefault(facilityId));

    public Task<IReadOnlyList<FacilityConditionsDTO>> GetManyAsync(IReadOnlyCollection<Guid> facilityIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FacilityConditionsDTO>>(
            [.. facilityIds.Where(Conditions.ContainsKey).Select(id => Conditions[id])]);
}

/// <summary>Admin conditions for page tests and the browser host: a hall with a MET source and a month of hours.</summary>
public sealed class FakeFacilityConditionsAdminService : IFacilityConditionsAdminService
{
    public Dictionary<Guid, FacilityConditionsStatusDTO> Status { get; } = [];
    public Dictionary<Guid, List<ConditionsPointDTO>> Hours { get; } = [];
    public List<(Guid Facility, string Bucket)> HistoryCalls { get; } = [];
    public List<(Guid Facility, DateTimeOffset From)> ObservationStarts { get; } = [];

    public Task StartObservationsAsync(Guid facilityId, DateTimeOffset from, CancellationToken cancellationToken = default)
    {
        ObservationStarts.Add((facilityId, from));
        return Task.CompletedTask;
    }

    public Task<FacilityConditionsStatusDTO> GetStatusAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        Status.TryGetValue(facilityId, out var status)
            ? Task.FromResult(status)
            : Task.FromException<FacilityConditionsStatusDTO>(new HttpRequestException("Not found", null, System.Net.HttpStatusCode.NotFound));

    public Task<FacilityConditionsHistoryDTO> GetHistoryAsync(Guid facilityId, string bucket, DateTimeOffset? from, DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        HistoryCalls.Add((facilityId, bucket));
        var hours = Hours.GetValueOrDefault(facilityId) ?? [];
        var points = bucket == "day"
            ? hours.GroupBy(point => new DateTimeOffset(point.Time.UtcDateTime.Date, TimeSpan.Zero)).Select(day => new ConditionsPointDTO
            {
                Time = day.Key, Hours = day.Count(), Pressure = day.Average(p => p.Pressure), PressureSeaLevel = day.Average(p => p.PressureSeaLevel),
                Temperature = day.Average(p => p.Temperature), OutsideTemperature = day.Average(p => p.OutsideTemperature),
                OutsideRelativeHumidity = day.Average(p => p.OutsideRelativeHumidity), AirDensity = day.Average(p => p.AirDensity),
                ObservedHours = day.Sum(p => p.ObservedHours), SensorHours = day.Sum(p => p.SensorHours),
            }).ToList()
            : hours;
        var environment = Status.TryGetValue(facilityId, out var status) ? status.Environment : ConditionsEnvironment.Indoor;
        return Task.FromResult(new FacilityConditionsHistoryDTO
        {
            FacilityId = facilityId, Environment = environment, Bucket = bucket, TimeZone = "Europe/Oslo",
            From = hours.FirstOrDefault()?.Time ?? DateTimeOffset.UtcNow, To = DateTimeOffset.UtcNow,
            AirDensityEstimated = environment == ConditionsEnvironment.Indoor, Points = points,
        });
    }

    /// <summary>A heated hall at 100 m: 30 days of hourly weather with a few passing lows.</summary>
    public static FakeFacilityConditionsAdminService Hall(Guid facilityId, DateTimeOffset now)
    {
        var fake = new FakeFacilityConditionsAdminService();
        var end = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        var start = end.AddDays(-30);
        var hours = new List<ConditionsPointDTO>();
        for (var time = start; time <= end; time = time.AddHours(1))
        {
            var t = (time - start).TotalHours;
            var seaLevel = 101300 + 1500 * Math.Sin(t / 70) + 600 * Math.Sin(t / 17);
            var outside = 273.15 + 2 + 5 * Math.Sin((t - 15) / 24 * 2 * Math.PI) / 2 - 4 * Math.Sin(t / 120);
            var pressure = AirDensity.StationPressure(seaLevel, 100, outside);
            hours.Add(new ConditionsPointDTO
            {
                Time = time, Hours = 1, Pressure = pressure, PressureSeaLevel = seaLevel, Temperature = 295.15,
                OutsideTemperature = outside, OutsideRelativeHumidity = 0.8, WindSpeed = 3,
                AirDensity = AirDensity.Of(pressure, 295.15, 0.5),
            });
        }
        fake.Hours[facilityId] = hours;
        fake.Status[facilityId] = new FacilityConditionsStatusDTO
        {
            FacilityId = facilityId, Enabled = true, HasLocation = true, Elevation = 100, Environment = ConditionsEnvironment.Indoor,
            IndoorTemperature = 295.15, IndoorRelativeHumidity = 0.5,
            Sources =
            [
                new ConditionsSourceStatusDTO
                {
                    Id = Guid.Parse("50c00000-0000-4000-8000-000000000001"), Kind = ConditionsSourceKind.MetForecast,
                    LastFetchedAt = end.AddMinutes(12), NextFetchAt = end.AddMinutes(71), Readings = hours.Count,
                    FirstReading = start, LastReading = end,
                },
                new ConditionsSourceStatusDTO
                {
                    Id = Guid.Parse("50c00000-0000-4000-8000-000000000002"), Kind = ConditionsSourceKind.MetObservation,
                    LastFetchedAt = end.AddMinutes(-40), NextFetchAt = end.AddHours(5), Readings = 8760,
                    FirstReading = end.AddDays(-365), LastReading = end.AddHours(-1), Station = "SN18700", StationName = "OSLO - BLINDERN",
                    StationDistance = 3400, StationElevation = 94, FetchedUntil = end,
                },
            ],
            ObservationsAvailable = true,
        };
        return fake;
    }

    /// <summary>The same hall with a sensor for the last ten days, swinging around 18 °C.</summary>
    public static FakeFacilityConditionsAdminService HallWithSensor(Guid facilityId, DateTimeOffset now)
    {
        var fake = Hall(facilityId, now);
        var measured = fake.Hours[facilityId].TakeLast(240).ToList();
        foreach (var (point, index) in measured.Select((point, index) => (point, index)))
        {
            point.Temperature = 291.15 + 1.5 * Math.Sin(index / 24.0 * 2 * Math.PI);
            point.AirDensity = AirDensity.Of(point.Pressure!.Value, point.Temperature.Value, 0.42);
            point.SensorHours = 1;
        }
        fake.Status[facilityId].Sources.Add(new ConditionsSourceStatusDTO
        {
            Id = Guid.Parse("50c00000-0000-4000-8000-000000000003"), Kind = ConditionsSourceKind.FacilitySensor,
            LastFetchedAt = now, NextFetchAt = measured[0].Time, Readings = measured.Count,
            FirstReading = measured[0].Time, LastReading = now,
        });
        return fake;
    }
}
