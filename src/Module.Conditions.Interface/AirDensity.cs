namespace VeloTime.Module.Conditions.Interface;

/// <summary>
/// Air density from pressure, temperature and humidity (docs/atmospheric-conditions-plan.md, "Units and calculation").
/// Inputs and outputs in SI: pascal, kelvin, relative humidity as a fraction, metres, kg/m³. Accurate to about 0.1 %,
/// well inside weather and sensor uncertainty.
/// </summary>
public static class AirDensity
{
    /// <summary>0 °C in kelvin.</summary>
    public const double ZeroCelsius = 273.15;
    /// <summary>Specific gas constant of dry air, J/(kg·K).</summary>
    public const double DryAirGasConstant = 287.058;
    /// <summary>Specific gas constant of water vapour, J/(kg·K).</summary>
    public const double WaterVapourGasConstant = 461.495;
    /// <summary>The International Standard Atmosphere at sea level (101325 Pa, 15 °C, dry): 1.225 kg/m³.</summary>
    public const double StandardSeaLevel = 1.225;

    private const double LapseRate = 0.0065;
    private const double BarometricExponent = 5.257;

    /// <summary>
    /// The pressure at <paramref name="elevation"/> metres from the pressure reduced to sea level, with the air
    /// temperature at that elevation (the standard reduction run backwards).
    /// </summary>
    public static double StationPressure(double seaLevelPressure, double elevation, double temperature) =>
        seaLevelPressure * Math.Pow(1 - LapseRate * elevation / (temperature + LapseRate * elevation), BarometricExponent);

    /// <summary>The International Standard Atmosphere's sea-level pressure, Pa.</summary>
    public const double StandardSeaLevelPressure = 101_325;
    /// <summary>The International Standard Atmosphere's sea-level temperature, K (15 °C).</summary>
    public const double StandardSeaLevelTemperature = 288.15;

    /// <summary>The International Standard Atmosphere's temperature at <paramref name="elevation"/> metres, K.</summary>
    public static double StandardTemperature(double elevation) => StandardSeaLevelTemperature - LapseRate * elevation;

    /// <summary>The International Standard Atmosphere's pressure at <paramref name="elevation"/> metres, Pa.</summary>
    public static double StandardPressure(double elevation) =>
        StandardSeaLevelPressure * Math.Pow(1 - LapseRate * elevation / StandardSeaLevelTemperature, BarometricExponent);

    /// <summary>Saturation vapour pressure over water in pascal (Magnus formula, WMO coefficients).</summary>
    public static double SaturationVapourPressure(double temperature)
    {
        var celsius = temperature - ZeroCelsius;
        return 611.2 * Math.Exp(17.62 * celsius / (243.12 + celsius));
    }

    /// <summary>Density of moist air in kg/m³: dry air and water vapour as ideal gases at their partial pressures.</summary>
    public static double Of(double pressure, double temperature, double relativeHumidity)
    {
        var vapour = Math.Clamp(relativeHumidity, 0, 1) * SaturationVapourPressure(temperature);
        return (pressure - vapour) / (DryAirGasConstant * temperature) + vapour / (WaterVapourGasConstant * temperature);
    }
}
