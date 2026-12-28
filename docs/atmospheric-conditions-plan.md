# Atmospheric conditions and air density

## Status

Plan, 2026-12-20. The owner took every recommendation the same day (see [Decisions](#decisions)).
Mirrored as a Claude Doc for review.

**Phase 1 implemented** (2026-12-20): Facilities fields, the Conditions module and MET fetcher, the current endpoints
(contract [api/conditions-contract.md](../api/conditions-contract.md)), the BFF, Today's Conditions section and the
facility map line. Where it differs from the design below:

- The admin's **typical indoor temperature and humidity live on the facility** (Facilities, same admin form as the
  environment), not in Conditions behind `PUT .../typical`. They are facility settings like the environment, and
  Conditions already reads facilities. The phase 2 admin section can still show them.
- One replica fetches each source by **claiming its row** (`claimed_until`, a conditional `UPDATE`) instead of a
  PostgreSQL advisory lock: it works through PgBouncer's transaction pooling and lets replicas share the work.
- `conditions.source` keeps only what MET needs today (kind, fetch schedule, last query and error); placement and
  provider details come with the sources that need them (phases 3 to 5).
- The BFF reads use the existing 60 s public facilities output cache, not a new 5 minute policy; Conditions readings
  change hourly, so this only costs a cheap read a minute.
- The elevation is typed with the map pin; Kartverket's height prefill is left for later.
- Each forecast stores the current hour and up to 48 hours ahead (3 until MCP phase 4, which serves them as the
  density forecast), so late fetches leave no
  gaps and a 304 never stands in for a new hour. The 30-day mean is summed in the database.
- Saving a facility without the typical indoor values, or the pin without an elevation, clears them (environment and
  the conditions switch keep their value when left out). Fine while every client is the current WebUI.
- A moved pin or new elevation is fetched in the next round, and that `200` works the stored hours' station pressure
  and density out again for the new elevation. This reuses each hour's stored temperature, which MET corrected for
  the old `altitude` (about 0.2 % density per 100 m of change), and a moved pin keeps the old place's weather in the
  history. Good enough for phase 1's mean; before phase 3's analysis relies on history across such a change, either
  re-fetch it (Frost) or start the history afresh at the change.

**Phase 2 implemented** (2026-12-20): the facility admin status and history routes (hour and day buckets, days in the
facility's time zone), a **Atmospheric conditions** section on the admin facility page (shown or
hidden, what is missing, each source's last and next fetch, stored hours and last error, and density, pressure and
temperature charts over 30 days of hours or 12 months of days), and the info screen **conditions** panel. Where it
differs from the design below:

- No `PUT .../typical` and no per-source switch: the typical values and the on/off switch already live on the facility
  form (phase 1), so the admin section shows them and says what is missing instead of editing them.
- Admins read their facility's status and history through admin routes without the subscription gate, so they can
  check a facility before it publishes.
- No public history route: it had no caller, and an anonymous read of up to two years would need caching. Phase 3
  shows past conditions to riders from Statistics' hourly copy instead.
- History uses the same per-hour choice of source as the conditions now: a track sensor's hourly mean, then MET and the
  typical hall values (since 2026-12-28; it read MET only until then).

**Phase 3 implemented** (2026-12-20): Statistics' hourly copy, conditions on the session page and the rider's
Results and conditions page (`/me/conditions`, coaches at `/coach/riders/{id}/conditions`). Contracts in
[api/conditions-contract.md](../api/conditions-contract.md#hourly-conditions-for-statistics) and
[api/rider-sessions-contract.md](../api/rider-sessions-contract.md#conditions). Where it differs from the design below:

- Statistics **pulls** the hourly copy instead of consuming `FacilityConditionsRecordedV1`. The live Statistics
  Processor's `ConditionsSyncWorker` reads `GET /api/conditions/hours` (started hours, effective conditions with the
  facility's current settings, at most 31 days a call) for the last 48 hours every 15 minutes, and for the last 400
  days at start and every hour (24 hours at first; a Frost backfill then took a day to show), and replaces each range in `statistics.facility_conditions_hour` (hours no longer
  listed go, changed hours are updated). Settings under `Statistics:Conditions` (`Enabled`, `Interval`,
  `RecentWindow`, `FullInterval`, `FullDays`). This needs no Service Bus identity, outbox or topology rule for
  Conditions, and a corrected history (a changed typical hall temperature, a backfill, a sensor) reaches Statistics
  in the next full read without a replay. Nothing joins derivation, so nothing is recomputed.
- A session's conditions are the mean of the hours it overlaps; its reference is the facility's mean density over
  the 30 days before the session ended (at least 24 hours of data, else none).
- The analysis reads a rider's last 200 sessions of an item (newest first, optional period). A result's
  conditions-adjusted time is `t · (ρ_ref / ρ)^(1/3)` with `ρ_ref` the facility's mean density over the analysed
  period when it covers at least 30 days and 24 hours, else the mean of the points' own densities. Density bands are
  0.01 kg/m³ wide. Adjusted times show only on that page, behind a switch, with the caveat; Hall of Fame stays raw.
- **Reference choice** (2026-12-21): the rider picks what adjusted times normalise to: each result's own facility
  (default) or another one, with its average over the period or its current hour, or custom values (altitude with the
  standard atmosphere, altitude and temperature, pressure and temperature, sea-level pressure with altitude and
  temperature, or a density; optional humidity). See
  [rider-sessions-contract.md](../api/rider-sessions-contract.md#conditions).
- Each hour takes the hour's MET forecast and each facility sensor's mean over the hour, with the same precedence as
  the conditions now, so sensor hours (phase 4) reach the analysis; outside values are empty for sensor-only hours.
- The Frost backfill moves to phase 2's history work. The hourly endpoint prefers its observed hours over forecasts,
  and they reach the analysis with Statistics' next full read (no recompute).

**Phase 4 implemented** (2026-12-20, facility sensors through the agent). Where it differs from the design below:

- **Timing forwards the readings.** Agents send `AtmosphericReadingV1` on `velotime-agent` (subscription
  `infrastructure`, like loop status). The Timing processor checks the agent is registered (the agent gate), resolves
  the facility its installation served at the reading's time, drops values outside physical ranges and enqueues
  `FacilityAtmosphericReadingV1` on `velotime-timing` through its outbox. Conditions never needs Timing's agent or
  installation data.
- **No Conditions Processor.** The Conditions API consumes `FacilityAtmosphericReadingV1` (subscription `conditions`)
  when a message bus is configured, as Export's API consumes session events; the hourly rollup runs there too. A
  reading a minute per sensor does not justify another deployment.
- Each sensor (installation and sensor id) is its own `FacilitySensor` source with its placement; per-minute rows are
  kept 30 days and then replaced by hourly means (`rolled_up`).
- Precedence as in [Effective conditions](#effective-conditions), with two details: a sensor counts only while its
  latest reading is under 15 minutes old, and pressure may come from a sensor on either side of the wall (indoor
  first for a hall, outdoor first for an outdoor track), since pressure is the same in and out. A sensor without
  humidity takes the humidity the facility would otherwise use. Conditions show from a sensor alone (no MET reading);
  then the outside values and the MET credit are left out, so `pressureSeaLevel`, `outsideTemperature`,
  `outsideRelativeHumidity` and `attribution` became nullable, and `pressureSource` was added.
- The 30-day mean uses the same sources as the value now: a sensor's own means (from at least 24 hours of its
  readings), otherwise the MET and typical-value rules of phase 1.
- The **device-token ingestion endpoint** for stations without an agent is left for later; nothing asked for it yet.
- Agents register `IAtmosphericSensor` implementations (read every `Agent:AtmosphericSensor:Interval`, default one
  minute, set on the installation's Configuration tab) and advertise the `atmospheric-sensor` capability; the dummy agent has a pretend hall sensor.

**Frost backfill implemented** (2026-12-20, ahead of phase 3 so the analysis has measured history): a facility admin
picks a start date on the admin facility page; the Conditions API then fetches hourly observations from the nearest MET
station with sea-level pressure (within 50 km) a month per request up to now, and keeps following (the last day again
every 6 hours). They are stored as a `MetObservation` source in `conditions.reading` and win over the forecast for any
hour both cover, in history and (phase 3) analysis. Details in [the contract](../api/conditions-contract.md#station-observations-frost).
Where it differs from the design below:

- Not limited to Norway by country: any facility with a MET station with pressure within 50 km can use it, which in
  practice is Norway (and Svalbard).
- The station's sea-level pressure is used, worked out to the facility's elevation like the forecast, rather than its
  `surface_air_pressure`, so both sources go through the same correction. The station's temperature is moved to the
  track's elevation at the standard 6.5 K/km; humidity is the station's own.
- The station must observe temperature, humidity and pressure every hour (checked with `availableTimeSeries`), since
  a reading needs all three.
- MET's quality control can correct values days later; the follow-up re-fetches only the last day. A periodic re-fetch
  of the last month can be added if corrections turn out to matter.
- Needs a Frost client id in `Conditions:Frost:ClientId` (a secret in deployment, never in the repository); without one
  the admin section hides the backfill.

## Ask

Owner request (2026-12-20):

- Pull in atmospheric data (temperature, humidity, pressure), at first from public meteorological services such as
  yr.no (MET Norway), but leave room for **live data from devices at a facility** and **data from user devices after
  the fact**.
- These conditions set the **air density**, which drives aerodynamic drag in cycling and skating.
- First step: show current conditions on the **facility home page** (Today with a facility selected) and on the
  **facilities map** (`/facilities`).
- Later: use the data for **analysis**, so users see under which conditions they get their best results.

## Why air density matters (and how much)

Aerodynamic drag is `F = ½ · ρ · CdA · v²`. At constant power, when drag dominates, speed goes with `ρ^(-1/3)`: 1 %
lower density gives about 0.33 % more speed, about 0.04 s on a 12 s flying 200 m.

| Change | Air density |
| --- | --- |
| Pressure +10 hPa | about +1.0 % |
| Temperature +1 °C | about −0.34 % |
| Relative humidity +10 percentage points at 25 °C | about −0.1 % |
| 100 m higher elevation | about −1.2 % |

So for a given facility the weather-driven **pressure swing** (often ±20–30 hPa over a season in Norway) and the
**hall temperature** are what matter; humidity is a small correction.

### Indoor facilities

Velodromes and skating halls are mostly indoor. Indoors:

- **Pressure** follows the outside pressure (buildings are not airtight; ventilation overpressure is a few pascals), so a
  weather service's pressure is good for indoor use.
- **Temperature and humidity** are set by the building, not by the weather. Outside temperature says little about a
  heated hall in December.

So a facility gets an **Indoor/Outdoor** setting. For an indoor facility the public sources give pressure, and the
weather's temperature and humidity show only as "Outside". Indoor temperature and humidity come from a facility
sensor (phase 4) or, until then, from typical values the facility admin enters (see [question 2](#owner-questions)).

## Sources

### MET Norway Locationforecast 2.0 (phase 1)

`https://api.met.no/weatherapi/locationforecast/2.0/compact?lat=&lon=&altitude=` — global coverage (Nordic model in
the Nordics, ECMWF elsewhere), free, no key.

- `compact` gives per timestep `air_temperature` (°C), `relative_humidity` (%), `air_pressure_at_sea_level` (hPa),
  `wind_speed`, `wind_from_direction`, `cloud_area_fraction`; `complete` adds `dew_point_temperature`. There is no
  station (surface) pressure; we derive it from sea-level pressure and the facility's elevation (below).
- `altitude` (metres) corrects the temperature; without it MET uses a 1 km terrain model. So the facility needs an
  **elevation**.
- [Terms of service](https://docs.api.met.no/doc/TermsOfService): identify with a `User-Agent` naming the app and a
  contact (email or website); cache, never repeat a request before its `Expires`, use `If-Modified-Since`; at most
  4 decimals in coordinates (5+ gives 403); under 20 requests/s for the whole application; spread requests with a
  random offset; browsers should not call the API directly, so we call it from the server. Data is
  [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/): credit "Weather data from MET Norway" with a link wherever
  it is shown, and do not use "Yr" or MET's name in our product.
- At one request per facility per hour this is a handful of requests an hour, far below the limits.

### MET Norway Frost (phase 3, Norway only, optional)

[Frost](https://frost.met.no/howto.html) serves **observations** from MET stations, including history going back
years (`air_temperature`, `relative_humidity`, `surface_air_pressure`, `air_pressure_at_sea_level`). It needs a free
client id tied to an email; [terms](https://frost.met.no/termsofuse2.html) ask heavy users (over 1 request/s on
average) to cache and get in touch. Useful to **backfill** conditions for results recorded before we started
collecting, and as a measured value next to the forecast. The nearest station with pressure can be tens of km away;
pressure is smooth over that distance once corrected for elevation, temperature less so.

### Not chosen

- **Open-Meteo**: good global history (ERA5), but the free API is non-commercial only; VeloTime has facility
  subscriptions, so it would need a paid plan. Can be added later as another source.
- Commercial weather APIs (OpenWeather, Tomorrow.io and similar): keys and fees for no gain over MET.

### Later sources

- **Facility devices** (phase 4): a sensor at the track (for example a BME280/BME680 on the agent's computer, or a
  commercial station) reports temperature, humidity and pressure every minute. This is the only real source for indoor
  temperature and humidity.
- **User devices after the fact** (phase 5): FIT files record `temperature` on many head units and sometimes
  `absolute_pressure`. These arrive with the rider FIT upload in
  [sensor-speed-calibration-plan.md](sensor-speed-calibration-plan.md). Strava data cannot be stored (Strava API
  policy), so Strava is not a source.

## Design

### Units and calculation

Everything stored and exchanged in SI and UTC (AGENTS.md): temperature in **kelvin**, pressure in **pascal**, relative
humidity as a **fraction** (0–1), density in **kg/m³**, wind in m/s, elevation in metres. The WebUI shows °C, hPa, %
and kg/m³ (no temperature unit preference exists today; °F can come with one later).

`AirDensity` (a pure helper in `Module.Conditions.Interface`, shared by the API and WebUI):

- Station pressure from sea-level pressure: `p = p0 · (1 − 0.0065·h / (T + 0.0065·h))^5.257` (T in kelvin, h in
  metres), used only when a source gives sea-level pressure.
- Saturation vapour pressure (Magnus, over water): `es = 611.2 · exp(17.62·t / (243.12 + t))` Pa, t in °C.
- Density of moist air: `ρ = (p − e) / (287.058 · T) + e / (461.495 · T)` with `e = RH · es`.
- Accuracy around 0.1 %, well under the weather and sensor uncertainty.

Density is computed when a reading is stored and kept with it, so analysis can index and filter on it.

### Where it lives: a new Conditions module

A new domain service, **Conditions** (schema `conditions`), following the module layout: `Module.Conditions`,
`.Api`, `.Interface`, `.Client`, `.Migration`. Reasons:

- Facility sensors and user devices will feed it too; it is not a facility setting but a time series with its own
  sources, retention and ingestion.
- The MET fetch is a background job with outbound HTTP and its own failure modes; keeping it out of Facilities keeps
  Facilities a plain configuration service.
- No Processor at first: the fetch worker runs inside the Api like Export's upload worker; a Processor comes with
  agent readings in phase 4.

The alternative (store readings in Facilities and run the fetch in the empty `Module.Facilities.Processor`) is smaller
to start but mixes time-series data into Facilities. See [question 1](#owner-questions).

### Facility settings (Facilities)

Two new facility fields, edited on the admin facility page next to the location pin:

- `Elevation` (metres, nullable). Needed for station pressure. Optionally prefilled when the pin is set from Kartverket's
  open height service in Norway; otherwise the admin types it. Until set, conditions show sea-level pressure only and no density.
- `Environment`: `Indoor` / `Outdoor` (default `Indoor`: velodromes and skating halls; the migration sets existing
  facilities to `Indoor` and the admin changes it where needed).
- Conditions on/off (`AtmosphericConditions`, default on): a facility admin can hide them.

Facilities publishes nothing new; Conditions reads facility location, elevation and environment through the
Facilities client and caches them (facility tag invalidation as other modules do).

### Data model (Conditions)

- `conditions.source`: id, facility id, kind (`MetForecast`, `MetObservation`, `FacilitySensor`, `UserDevice`),
  placement (`Outdoor` / `Indoor`), provider details (station id, device id), enabled.
- `conditions.reading`: source id, facility id, `time` (UTC), `temperature` (K), `relative_humidity`, `pressure`
  (Pa, station level), `pressure_sea_level` (Pa, when the source gives it), `wind_speed`, `wind_direction`,
  `air_density` (computed, nullable when inputs are missing), `fetched_at`. Unique on (source, time). Index on
  (facility, time).
- MET forecasts: each hourly fetch stores **only the timestep for the current hour** (the nearest-to-now forecast,
  which MET updates continually from observations). Over time this builds an hourly history of best-known conditions
  without storing whole forecasts. About 9,000 rows per facility per year.
- Facility sensor readings (phase 4) arrive per minute and are rolled up to hourly means after 30 days; user device
  readings (phase 5) belong to a rider and a session, not a facility, and are only visible to that rider and their
  coaches.

### Effective conditions

The conditions shown for a facility at a time combine sources per quantity, most local first:

| Quantity | Indoor facility | Outdoor facility |
| --- | --- | --- |
| Pressure | indoor sensor → outdoor sensor → MET observation → MET forecast | outdoor sensor → MET observation → MET forecast |
| Temperature, humidity | indoor sensor → admin's typical values → none | outdoor sensor → MET observation → MET forecast |
| Outside temperature, humidity (shown as "Outside") | MET forecast | (same as above) |

The result says which source each value came from, so the UI can label "Measured at the track" versus "MET Norway
forecast", and density is marked "estimated" when it uses typical indoor values.

### API

Conditions Api (contract `api/conditions-contract.md`):

- `GET /api/conditions/facilities/{facilityId}/current` → effective conditions now: values, source per value, time,
  air density, density versus the facility's 30-day mean (percent), attribution. Public (facilities riders can see,
  same visibility and subscription gating as the facility itself; 402 for hidden facilities as today).
- `GET /api/conditions/facilities/current?ids=` → the same for several facilities (map page), one call.
- `GET /api/conditions/facilities/{facilityId}/history?from&to&bucket=hour|day` → series for charts and analysis
  (phase 2).
- Admin: `PUT /api/conditions/facilities/{facilityId}/typical` (indoor typical temperature and humidity), source list
  and enable/disable (phase 2).

WebUI BFF: `GET /api/facilities/{id}/conditions` and a batch for the map, output-cached for 5 minutes in Valkey like
other public pages.

### Fetch worker

`MetForecastWorker` in `Module.Conditions.Api`:

- Every 10 minutes, picks facilities with a location whose MET source is due (`Expires` passed and last fetch over
  55 minutes ago), with a random per-facility offset so requests are spread across the hour.
- Sends `User-Agent: VeloTime/<version> <contact>` (contact from configuration `Conditions:Met:Contact`, see [Decisions](#decisions)),
  `If-Modified-Since`, and coordinates rounded to 4 decimals plus `altitude` from the facility elevation.
- One replica fetches (PostgreSQL advisory lock), so scaling the Api never multiplies MET traffic.
- Timeouts and failures are logged and retried next round; the UI shows the last reading with its age and hides it
  after 3 hours.
- Metrics on the `VeloTime.Module.Conditions` meter: fetches, failures, 304s, reading age.

Production egress to `api.met.no` (and `frost.met.no` later) must be allowed in the cluster network policy, if one
restricts egress.

### UI (phase 1)

- **Today, with a facility selected**: a compact "Conditions" tile next to the existing ones: air density (large),
  with "x % below this facility's 30-day average"; pressure; for indoor halls the hall temperature and humidity when
  known and "Outside 3 °C, 85 %"; updated time; credit line "Weather data from MET Norway" linking to the CC BY page.
  A short info tooltip explains why lower density means faster times.
- **Facilities map**: each facility card gets one line, for example "1.196 kg/m³ · 1004 hPa · Outside 3 °C"; no map
  layer.
- Hidden when the facility has no location or has conditions switched off. Every string in both resx files.
- Info screen panel ("Conditions now") is a small follow-up once phase 1 is out, not part of phase 1.

### Analysis (phase 3)

Results do not change: Hall of Fame and records stay raw times. Conditions are joined to results at read time.

- **Statistics keeps an hourly copy**: Conditions publishes `FacilityConditionsRecordedV1` (facility, hour, effective
  pressure, temperature, humidity, density, sources) through an outbox; Statistics stores
  `statistics.facility_conditions_hour` and joins results and sessions to it by facility and hour. Nothing is part of
  derivation, so new or corrected conditions never trigger a recompute. (Topology rule in `topology.json` and
  `values.yaml`, plus the infra dev patch.)
- **Session page**: the conditions during the session (density, pressure, hall temperature).
- **Rider "Conditions" analysis** (`/me/conditions`, coaches through `/riders/{id}/...`): for a chosen item (200 m,
  lap, 4000 m...) a scatter of results against air density, best result per density band, and the rider's best
  results with the conditions they were set in.
- Optional **conditions-adjusted time** (`t · (ρ_ref / ρ)^(1/3)`, reference = the facility's mean), shown only in the
  analysis with a note that it assumes steady effort and drag-dominated speed. See [question 5](#owner-questions).
- **Backfill**: for Norwegian facilities, an admin action fetches Frost observations from the nearest station with
  pressure for the facility's history so existing results get conditions. See [question 3](#owner-questions).

### Facility devices (phase 4)

- Agents gain an optional `IAtmosphericSensor` provider; the agent sends `AtmosphericReadingV1` (time, temperature,
  humidity, pressure, sensor id, placement) once a minute on its existing message path. Conditions gets a Processor
  that consumes it into `conditions.reading` with an `Indoor` `FacilitySensor` source.
- For stations not attached to an agent, a token-authenticated ingestion endpoint (a facility-scoped device token in
  Access, like personal access tokens).
- Per-minute rows are kept 30 days, then rolled up to hourly means.

### User devices (phase 5)

- From rider-uploaded FIT files (sensor calibration plan): read `temperature` and `absolute_pressure` per record,
  average over each riding session, and store a `UserDevice` reading tied to the rider and session.
- Shown on that rider's session page and analysis, preferred over facility values for that rider's session when the
  device reports both temperature and pressure; head-unit temperature reads high in sun or on the body, so it is
  labelled "From your device".

## Phases

1. **Current conditions**: Facilities elevation/environment/on-off fields with migration; Conditions module (projects,
   schema, AppHost, chart, migration hook); MET worker; current endpoints + BFF; Today tile and map card line; What's new
   item.
2. **History and admin**: history endpoint; admin conditions section on the facility page (sources, last fetch, typical
   indoor values, 30-day chart); info screen panel.
3. **Analysis**: `FacilityConditionsRecordedV1` and Statistics hourly copy; session page conditions; rider analysis
   page; Frost backfill for Norway.
4. **Facility sensors**: agent sensor contract and Conditions Processor; device token ingestion.
5. **User devices**: FIT upload readings (after the sensor calibration upload exists).

## Acceptance (phase 1)

- A facility with a location and elevation shows air density, pressure and outside temperature/humidity on Today and
  on the map within an hour of being saved, with the MET credit.
- MET is called at most once an hour per facility, from one replica, with a `User-Agent` carrying a contact,
  4-decimal coordinates and `If-Modified-Since`; a 304 keeps the stored reading.
- Indoor facilities never show outside temperature as the hall temperature.
- Stored values are SI and UTC; `AirDensity` unit tests match reference values (for example 101325 Pa, 15 °C, 0 % →
  1.225 kg/m³).

## Owner questions

1. **Module**: new Conditions module (recommended), or readings in Facilities with the fetch in the Facilities
   Processor?
2. **Indoor halls before a sensor exists**: let the facility admin enter typical hall temperature and humidity and show
   density as "estimated" (recommended), or show no density for indoor halls until a sensor reports?
3. **Backfill**: fetch Frost observations for Norwegian facilities so existing results get conditions in the analysis
   (recommended, in phase 3), or start the analysis from the day collection starts?
4. **Contact for MET's User-Agent**: which email or website should identify VeloTime (for example
   `https://veloti.me` plus an ops address)?
5. **Conditions-adjusted times**: show them in the rider analysis with a caveat (recommended), or show only raw results
   against conditions?
6. **Wind for outdoor facilities**: outdoor tracks are affected by wind more than by density. Include wind speed and
   direction in the display for outdoor facilities from phase 1 (recommended, it is in the same MET response), or leave
   wind out?

## Decisions

Owner, 2026-12-20: all recommendations taken.

1. A new **Conditions** module.
2. Indoor halls without a sensor use admin-entered typical temperature and humidity; density shows as "estimated".
3. Frost backfill for Norwegian facilities in phase 3.
4. The MET `User-Agent` contact is an email address the owner gave; it lives in configuration
   (`Conditions:Met:Contact`, set in the chart values), not in code.
5. Conditions-adjusted times in the rider analysis only, with a caveat.
6. Wind speed and direction shown for outdoor facilities from phase 1.
