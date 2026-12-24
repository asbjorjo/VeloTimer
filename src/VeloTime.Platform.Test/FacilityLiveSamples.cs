using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Platform.Test;

/// <summary>A 250 m track, an info screen that shows it live, and stand-ins for the Statistics API's facility live stream.</summary>
internal static class FacilityLiveSamples
{
    public static readonly Guid Finish = Guid.Parse("1a700000-0000-4000-8000-0000000000a1");
    public static readonly Guid Pursuit = Guid.Parse("1a700000-0000-4000-8000-0000000000a2");
    public static readonly Guid Sprint = Guid.Parse("1a700000-0000-4000-8000-0000000000a3");

    public static readonly DisplayTrackDTO Track = new(Guid.Parse("1a700000-0000-4000-8000-000000000001"), true, 250,
        LayoutOutlineBuilder.Oval(10.7600, 59.9178, 35, 25, 250, 18),
        [new(Finish, "Finish", 0, true), new(Pursuit, "Pursuit B", 125, false), new(Sprint, "200 m", 200, true)]);

    public static DisplayContentPanelDTO Panel(int slot = 0) => new(Guid.Parse("0000d15a-0000-0000-0009-000000000001"), slot, DisplayPanelKind.TrackMap,
        null, new(), DisplayPanelStatus.Ok, TrackMap: new([Track]));

    public static readonly Guid Flying200 = Guid.Parse("1a700000-0000-4000-8000-0000000000b1");

    /// <summary>The same with speed, 200 m time and laps under each rider's name.</summary>
    public static DisplayContentPanelDTO ValuesPanel() => Panel() with
    {
        Settings = new(ItemId: Flying200, RiderValues: [DisplayRiderValue.Speed, DisplayRiderValue.Time, DisplayRiderValue.Laps]), ItemName = "200 m"
    };

    /// <summary>The sample screen with the track on one page: alone, or beside the latest results.</summary>
    public static DisplayContentDTO Screen(DisplayContentDTO sample, bool alone, bool values = false) => sample with
    {
        Pages = [sample.Pages[0] with
        {
            Layout = alone ? DisplayPageLayout.Single : DisplayPageLayout.TwoColumns,
            Panels = alone ? [values ? ValuesPanel() : Panel()] : [values ? ValuesPanel() : Panel(), sample.Pages[0].Panels[0] with { Slot = 1 }]
        }]
    };

    public static string Event<T>(string type, T data) => $"event: {type}\ndata: {JsonSerializer.Serialize(data, JsonSerializerOptions.Web)}\n\n";

    /// <summary>An upstream the test writes to: each request gets the next answer, a stream stays open until completed.</summary>
    public sealed class Upstream : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<Pipe> Streams { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        /// <summary>Written to every new stream; empty sends nothing.</summary>
        public string Opening { get; set; } = "";

        public async Task Send(string text) => await Streams[^1].Writer.WriteAsync(Encoding.UTF8.GetBytes(text));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request);
            if (Status != HttpStatusCode.OK) return new(Status);
            var pipe = new Pipe();
            if (Opening.Length > 0) await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(Opening), cancellationToken);
            Streams.Add(pipe);
            return new(HttpStatusCode.OK) { Content = new StreamContent(pipe.Reader.AsStream()) };
        }
    }

    /// <summary>Riders at steady speeds past the finish and 200 m loops, for the browser harness; events come 1.5 s late, as in production.</summary>
    public sealed class Riding : HttpMessageHandler
    {
        private static readonly (string Name, double Speed, double Ahead)[] Riders =
        [
            ("Kari Nordmann", 13.2, 0), ("Ola Nordmann", 13.2, -4), ("Ingrid Haugen", 13.2, -8), ("Magnus Berg", 11.1, 60),
            ("Sofie Johansen", 9.4, 120), ("Henrik Larsen", 16.4, 170), ("Emma Solberg", 10.3, 215)
        ];
        private static readonly DateTimeOffset Start = DateTimeOffset.UtcNow.AddMinutes(-5);
        private static readonly TimeSpan Late = TimeSpan.FromSeconds(1.5);

        private static Guid Session(int rider) => Guid.Parse($"5e550000-0000-4000-8000-{rider * 7919 + 1:x12}");

        /// <summary>The rider's sample that ended with loop number <paramref name="loop"/> (even: finish, odd: 200 m).</summary>
        private static FacilityLiveSampleDTO Sample(int rider, int loop)
        {
            var (_, speed, ahead) = Riders[rider];
            DateTimeOffset At(int n) => Start.AddSeconds((n / 2 * 250 + n % 2 * 200 - ahead) / speed);
            var metres = loop % 2 == 1 ? 200 : 50;
            return new(Guid.Parse($"5a3e0000-0000-4000-8{rider:x3}-{loop:x12}"), Session(rider), loop % 2 == 1 ? Finish : Sprint, loop % 2 == 1 ? Sprint : Finish,
                At(loop - 1), At(loop), At(loop) - At(loop - 1), metres, speed, Track.LayoutId, 250);
        }

        private static FacilityLiveRiderDTO Rider(int rider, int loop) => new(Session(rider), Riders[rider].Name, Start) { LapCount = loop / 2 };

        /// <summary>The 200 m result of a rider at that loop, null at the finish.</summary>
        private static FacilityLiveEntryDTO? Entry(int rider, int loop)
        {
            if (loop % 2 == 0) return null;
            var split = Sample(rider, loop);
            return new(Guid.Parse($"e0700000-0000-4000-8{rider:x3}-{loop:x12}"), split.SessionId, Flying200, "200 m", 200, split.TimeStart, split.TimeEnd,
                split.Duration, split.Speed, 200, false);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var pipe = new Pipe();
            _ = Task.Run(async () =>
            {
                var next = new int[Riders.Length];
                var now = DateTimeOffset.UtcNow;
                var samples = new List<FacilityLiveSampleDTO>();
                var entries = new List<FacilityLiveEntryDTO>();
                for (var rider = 0; rider < Riders.Length; rider++)
                    for (next[rider] = 1; Sample(rider, next[rider]) is var sample && sample.TimeEnd + Late <= now; next[rider]++)
                    {
                        if (sample.TimeEnd <= now.AddMinutes(-2)) continue;
                        samples.Add(sample);
                        if (Entry(rider, next[rider]) is { } entry) entries.Add(entry);
                    }
                await Write(Event(FacilityLiveEvents.Snapshot, new FacilityLiveSnapshotDTO(Guid.Empty, now, TimeSpan.FromMinutes(2),
                    Riders.Select((_, i) => Rider(i, next[i] - 1)).ToArray(), samples, entries)));
                while (true)
                {
                    await Task.Delay(100);
                    for (var rider = 0; rider < Riders.Length; rider++)
                        for (; Sample(rider, next[rider]) is var sample && sample.TimeEnd + Late <= DateTimeOffset.UtcNow; next[rider]++)
                        {
                            await Write(Event(FacilityLiveEvents.Sample, sample));
                            if (Entry(rider, next[rider]) is { } entry) await Write(Event(FacilityLiveEvents.Entry, entry));
                            else await Write(Event(FacilityLiveEvents.Rider, Rider(rider, next[rider])));
                        }
                }
            }, CancellationToken.None);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(pipe.Reader.AsStream()) });

            async Task Write(string text) => await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(text));
        }
    }
}
