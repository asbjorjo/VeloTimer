using VeloTime.Agent.Interface.Messages.Events;

namespace VeloTime.Agent.Model;

public static class EventMappers
{
    public static PassingObservedV1 ToMessage(this Passing passing)
    {
        return new PassingObservedV1
        (
            SourcePassingId: passing.Id,
            Time: passing.Time,
            LoopId: passing.LoopId,
            TransponderId: passing.TransponderId,
            TransponderType: passing.TransponderType
        )
        {
            LowBattery = passing.LowBattery,
            LowStrength = passing.LowStrength,
            LowHits = passing.LowHits,
            Strength = passing.Strength,
            Hits = passing.Hits
        };
    }

    public static LoopStatusV1 ToMessage(this LoopStatus loopStatus)
    {
        return new LoopStatusV1
        (
            Time: loopStatus.Time,
            LoopId: loopStatus.LoopId,
            Noise: loopStatus.Noise
        )
        {
            LoopTriggers = loopStatus.LoopTriggers,
            DecoderTemperature = loopStatus.DecoderTemperature,
            InputVoltage = loopStatus.InputVoltage,
            TimeSynchronised = loopStatus.TimeSynchronised,
            SatellitesInUse = loopStatus.SatellitesInUse,
            DecoderId = loopStatus.DecoderId,
            NoiseSharesStrengthScale = loopStatus.NoiseSharesStrengthScale
        };
    }

    public static AtmosphericReadingV1 ToMessage(this AtmosphericReading reading)
    {
        return new AtmosphericReadingV1
        (
            Time: reading.Time,
            SensorId: reading.SensorId,
            Placement: reading.Placement
        )
        {
            Temperature = reading.Temperature,
            RelativeHumidity = reading.RelativeHumidity,
            Pressure = reading.Pressure
        };
    }

    public static SystemConfigEvent ToMessage(this SystemConfig config)
    {
        return new SystemConfigEvent
        (
            SystemId: config.SystemId,
            Sport: config.Sport,
            Description: config.Description,
            IsActive: config.IsActive
        );
    }

    public static LoopConfigEvent ToMessage(this LoopConfig config)
    {
        return new LoopConfigEvent
        (
            LoopId: config.LoopId,
            Name: config.Name,
            Order: config.Order,
            SystemId: config.SystemId
        );
    }
    public static SegmentConfigEvent ToMessage(this SegmentConfig config)
    {
        return new SegmentConfigEvent
        (
            SegmentId: config.SegmentId,
            Name: config.Name,
            StartLoopId: config.FromLoopId,
            EndLoopId: config.ToLoopId,
            Length: config.Length,
            SystemId: config.SystemId
        );
    }

    public static InstallationLayoutEvent ToMessage(this InstallationConfig installation)
    {
        return new InstallationLayoutEvent
        (
            Systems: installation.Systems.Select(s => s.ToMessage()).ToList(),
            TimingLoops: installation.Systems.SelectMany(s => s.Loops.Select(l => l.ToMessage())).ToList(),
            Segments: installation.Systems.SelectMany(s => s.Segments.Select(seg => seg.ToMessage())).ToList()
        );
    }
}
