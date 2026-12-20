using VeloTime.Agent.Atmosphere;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Model;

namespace VeloTime.Agent.Dummy;

/// <summary>
/// A pretend hall sensor (docs/atmospheric-conditions-plan.md, phase 4): about 20 °C, 40 % humidity and 1005 hPa,
/// each drifting slowly. On unless <c>Dummy:AtmosphericSensor</c> is false.
/// </summary>
internal sealed class DummyAtmosphericSensor : IAtmosphericSensor
{
    private readonly Random random = new();
    private double temperature = 293.15, humidity = 0.4, pressure = 100_500;

    public Task<AtmosphericReading?> ReadAsync(CancellationToken cancellationToken)
    {
        // Random walks pulled back towards the nominal hall.
        temperature = Math.Clamp(temperature + (random.NextDouble() - 0.5) * 0.1 + (293.15 - temperature) * 0.02, 288.15, 298.15);
        humidity = Math.Clamp(humidity + (random.NextDouble() - 0.5) * 0.01 + (0.4 - humidity) * 0.02, 0.2, 0.7);
        pressure = Math.Clamp(pressure + (random.NextDouble() - 0.5) * 20, 97_000, 104_000);
        return Task.FromResult<AtmosphericReading?>(new AtmosphericReading
        {
            Time = DateTime.UtcNow,
            SensorId = "dummy-hall",
            Placement = AtmosphericSensorPlacements.Indoor,
            Temperature = Math.Round(temperature, 2),
            RelativeHumidity = Math.Round(humidity, 3),
            Pressure = Math.Round(pressure, 0),
        });
    }
}
