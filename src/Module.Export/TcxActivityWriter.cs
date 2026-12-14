using System.Globalization;
using System.Text;
using System.Xml;

namespace VeloTime.Module.Export;

/// <summary>
/// Writes an <see cref="ExportActivity"/> as a Garmin Training Center (TCX v2) activity: sport from <see cref="ExportSport"/> (Biking, Running or Other), one Lap per
/// lap with its trackpoints (time, position when the activity has positions, cumulative distance, speed in the
/// ActivityExtension). TCX has no
/// timer pauses; a pause shows as the gap between two laps.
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
            foreach (var lap in laps)
            {
                xml.WriteStartElement("Lap", Tcx);
                xml.WriteAttributeString("StartTime", Time(lap.Start));
                xml.WriteElementString("TotalTimeSeconds", Tcx, Number(lap.ElapsedTime.TotalSeconds));
                xml.WriteElementString("DistanceMeters", Tcx, Number(lap.DistanceMetres));
                xml.WriteElementString("MaximumSpeed", Tcx, Number(lap.MaxSpeed));
                xml.WriteElementString("Calories", Tcx, "0");
                xml.WriteElementString("Intensity", Tcx, "Active");
                xml.WriteElementString("TriggerMethod", Tcx, "Distance");
                xml.WriteStartElement("Track", Tcx);
                // Each passing once: a point on a lap boundary belongs to the lap it ends.
                while (next < records.Count && records[next].Time < lap.Start) next++;
                for (; next < records.Count && records[next].Time <= lap.End; next++)
                {
                    var record = records[next];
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
                    if (record.Speed is { } speed && record.Time > lap.Start)
                    {
                        xml.WriteStartElement("Extensions", Tcx);
                        xml.WriteStartElement("TPX", Ax);
                        xml.WriteElementString("Speed", Ax, Number(speed));
                        xml.WriteEndElement();
                        xml.WriteEndElement();
                    }
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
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

    private static string Time(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Degrees(double value) => value.ToString("0.0000000", CultureInfo.InvariantCulture);
}
