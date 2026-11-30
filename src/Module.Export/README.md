# VeloTime.Module.Export

Turns a riding session into an indoor track cycling activity and writes it as FIT or TCX
(docs/session-export-plan.md). `ExportActivityBuilder` builds one `ExportActivity` from the session and its
Statistics samples: one record per passing, laps of the layout's full closed-loop length, and pauses at track exits
(samples of 2 minutes or more, the moving-time rule). `FitActivityWriter` uses the Garmin FIT SDK;
`TcxActivityWriter` writes TCX v2.

Phase 1 runs this library inside the WebUI BFF for file downloads. Service targets (Strava, intervals.icu) come with
the Export service in later phases.
