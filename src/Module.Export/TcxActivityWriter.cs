using System.Globalization;
using System.Text;
using System.Xml;

namespace VeloTime.Module.Export;

/// <summary>
/// Writes an <see cref="ExportActivity"/> as a Garmin Training Center (TCX v2) activity: sport from <see cref="ExportSport"/> (Biking, Running or Other), one Lap per
/// lap with its trackpoints (time, position when the activity has positions, cumulative distance, speed in the
/// ActivityExtension). TCX has no
/// timer pauses; a pause shows as the gap between two laps.
/// <para>
/// With device data (api/export-contract.md "Device data") trackpoints carry <c>HeartRateBpm</c>, <c>Cadence</c> and power
/// as the <c>ns3:TPX/ns3:Watts</c> extension, and laps <c>AverageHeartRateBpm</c> and <c>MaximumHeartRateBpm</c>. Device
/// seconds in a pause go into a second track of the lap before it, as a device writes a track after the timer stops.
/// </para>
/// </summary>
public static class TcxActivityWriter
{
    public const string ContentType = "application/vnd.garmin.tcx+xml";

    private const string Tcx = "http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2";
    private const string Ax = "http://www.garmin.com/xmlschemas/ActivityExtension/v2";

    public static byte[] Write(ExportActivity activity)
    {
        using var stream = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true };
        using (var xml = XmlWriter.Create(stream, settings))
        {
            xml.WriteStartDocument();
            xml.WriteStartElement("TrainingCenterDatabase", Tcx);
            xml.WriteAttributeString("xmlns", "ns3", null, Ax);
            xml.WriteStartElement("Activities", Tcx);
            xml.WriteStartElement("Activity", Tcx);
            xml.WriteAttributeString("Sport", ExportSport.For(activity.Sport).Tcx);
            xml.WriteElementString("Id", Tcx, Time(activity.Start));

            var records = activity.Records.OrderBy(r => r.Time).ToList();
            var laps = activity.Laps.Count > 0
                ? activity.Laps
                : [new ExportLap(activity.Start, activity.End, activity.DistanceMetres, activity.MaxSpeed ?? 0)];
            var next = 0;
            for (var lapIndex = 0; lapIndex < laps.Count; lapIndex++)
            {
                var lap = laps[lapIndex];
                xml.WriteStartElement("Lap", Tcx);
                xml.WriteAttributeString("StartTime", Time(lap.Start));
                xml.WriteElementString("TotalTimeSeconds", Tcx, Number(lap.ElapsedTime.TotalSeconds));
                xml.WriteElementString("DistanceMeters", Tcx, Number(lap.DistanceMetres));
                xml.WriteElementString("MaximumSpeed", Tcx, Number(lap.MaxSpeed));
                xml.WriteElementString("Calories", Tcx, "0");
                if (HeartRate(lap.Device?.AverageHeartRate) is { } average) WriteHeartRate(xml, "AverageHeartRateBpm", average);
                if (HeartRate(lap.Device?.MaxHeartRate) is { } maximum) WriteHeartRate(xml, "MaximumHeartRateBpm", maximum);
                xml.WriteElementString("Intensity", Tcx, "Active");
                xml.WriteElementString("TriggerMethod", Tcx, "Distance");
                xml.WriteStartElement("Track", Tcx);
                // Each passing once: a point on a lap boundary belongs to the lap it ends.
                while (next < records.Count && records[next].Time < lap.Start) next++;
                for (; next < records.Count && records[next].Time <= lap.End; next++)
                    WriteTrackpoint(xml, records[next], lap);
                xml.WriteEndElement();
                // Device seconds after the lap and before the next one (a pause): their own track, so heart rate is kept.
                var following = lapIndex + 1 < laps.Count ? laps[lapIndex + 1] : null;
                var paused = records.Skip(next)
                    .TakeWhile(r => following is null || r.Time < following.Start)
                    .Where(r => r.Source == ExportRecordSource.Device)
                    .ToList();
                if (paused.Count > 0)
                {
                    xml.WriteStartElement("Track", Tcx);
                    foreach (var record in paused) WriteTrackpoint(xml, record, lap);
                    xml.WriteEndElement();
                }
                xml.WriteStartElement("Extensions", Tcx);
                xml.WriteStartElement("LX", Ax);
                xml.WriteElementString("AvgSpeed", Ax, Number(lap.AverageSpeed));
                xml.WriteEndElement();
                xml.WriteEndElement();
                xml.WriteEndElement();
            }

            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndDocument();
        }
        return stream.ToArray();
    }

    private static void WriteTrackpoint(XmlWriter xml, ExportRecord record, ExportLap lap)
    {
        xml.WriteStartElement("Trackpoint", Tcx);
        xml.WriteElementString("Time", Tcx, Time(record.Time));
        if (record.Position is { } position)
        {
            xml.WriteStartElement("Position", Tcx);
            xml.WriteElementString("LatitudeDegrees", Tcx, Degrees(position.Latitude));
            xml.WriteElementString("LongitudeDegrees", Tcx, Degrees(position.Longitude));
            xml.WriteEndElement();
        }
        xml.WriteElementString("DistanceMeters", Tcx, Number(record.DistanceMetres));
        if (HeartRate(record.HeartRate) is { } heartRate) WriteHeartRate(xml, "HeartRateBpm", heartRate);
        if (record.Cadence is >= 0 and <= 254) xml.WriteElementString("Cadence", Tcx, record.Cadence.Value.ToString(CultureInfo.InvariantCulture));
        var speed = record.Speed is { } value && record.Time > lap.Start ? value : (double?)null;
        var watts = record.Power is >= 0 ? record.Power : null;
        if (speed is not null || watts is not null)
        {
            xml.WriteStartElement("Extensions", Tcx);
            xml.WriteStartElement("TPX", Ax);
            if (speed is { } metresPerSecond) xml.WriteElementString("Speed", Ax, Number(metresPerSecond));
            if (watts is { } power) xml.WriteElementString("Watts", Ax, power.ToString(CultureInfo.InvariantCulture));
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
    }

    /// <summary>A TCX heart rate (a byte of at least 1), rounded, or null outside it.</summary>
    private static int? HeartRate(double? value) =>
        value is { } v && double.IsFinite(v) && Math.Round(v) is >= 1 and <= 255 ? (int)Math.Round(v) : null;

    private static void WriteHeartRate(XmlWriter xml, string element, int value)
    {
        xml.WriteStartElement(element, Tcx);
        xml.WriteElementString("Value", Tcx, value.ToString(CultureInfo.InvariantCulture));
        xml.WriteEndElement();
    }

    private static string Time(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Degrees(double value) => value.ToString("0.0000000", CultureInfo.InvariantCulture);
}
