# Conditions API contract

Current atmospheric conditions and air density per facility
([docs/atmospheric-conditions-plan.md](../docs/atmospheric-conditions-plan.md), phases 1, 2 and 4). OpenAPI:
[specs/conditions.yaml](specs/conditions.yaml). DTOs and routes live in
`Module.Conditions.Interface` (`ConditionsRoutes`, `FacilityConditionsDTO`, `AirDensity`).

## Units

SI and UTC throughout: pressure in Pa, temperature in K, relative humidity as a fraction (0..1), wind in m/s and
degrees clockwise from north (where the wind comes **from**), air density in kg/m³. The UI converts to hPa, °C and %.

## Reads

These routes are anonymous. Only facilities with the Website subscription in effect are shown (the same rule as public
Statistics reads); the facility list is read through the Facilities client and fails closed.

| Route | Answer |
| --- | --- |
| `GET /api/conditions/facilities/{facilityId}/current` | `200` `FacilityConditionsDTO`; `402` problem with `code` `facility.subscription_inactive` when the facility is not published; `404` when there is no recent reading (conditions off, or neither a MET reading under 3 hours old nor a sensor reading under 15 minutes old). |
| `GET /api/conditions/facilities/{facilityId}/forecast` | `200` `FacilityConditionsForecastDTO` ([Forecast](#forecast)); `402` as above; `404` when conditions are off or there is no MET forecast fetched or confirmed in the last 3 hours. |
| `GET /api/conditions/facilities/current?ids={id}&ids={id}…` | `200` array of `FacilityConditionsDTO` in the order asked, leaving out facilities that are hidden or have no reading; `400` for more than 200 ids. |

## Forecast

`FacilityConditionsForecastDTO` (MCP phase 4, `get_density_forecast`): `facilityId`, `environment`, `updatedAt` (when
MET's forecast was last fetched or confirmed), `airDensityMean` (the 30-day mean of the conditions now, to compare
against; null with too little history), `hours` and `attribution` (MET Norway, always set). `hours` lists the stored
MET timesteps after now, up to 48 hours ahead, oldest first; MET's series is hourly that far. Each
`FacilityConditionsForecastHourDTO` has `time`, `pressure?`, `temperature?`, `relativeHumidity?`, `temperatureSource?`,
`outsideTemperature?`, `outsideRelativeHumidity?`, `windSpeed?`, `windFromDirection?`, `airDensity?` and
`airDensityEstimated`, worked out as for the conditions now from MET and the facility's settings alone:

- Outdoors: MET's temperature and humidity.
- Indoors: the hall's typical values (`Typical`, estimated). A hall without them holds its indoor sensor's reading now
  steady over the hours ahead, also reported as `Typical` and estimated; without either the density is unknown.
- Pressure: MET's sea-level pressure brought up to the facility's elevation. A track sensor has no forecast, so its
  pressure is not used ahead.

The WebUI forwards it as `GET /api/facilities/{facilityId}/conditions/forecast` for the hours on the Race pace page
([race-pace-contract.md](race-pace-contract.md)).

The hours ahead stay stored as they pass. A forecast hour counts as a past hour only when it was fetched or confirmed
at most 3 hours before the hour began (`EffectiveConditions.ForecastCounts`): the hours Statistics copies, the 30-day
mean and the admin history all leave out the older guesses a fetch outage leaves behind.

## History

History is read through the admin route only (below); riders see past conditions through Statistics' hourly copy
(phase 3, [below](#hourly-conditions-for-statistics)).
`bucket` is `hour` (default) or `day`; `from`/`to` (ISO 8601) default to the last 30 days of hours, or 365 days of
days starting at the facility's local midnight. `400` for another bucket, an empty range, more than 93 days of hours
or more than 731 days of days. Hours ahead of now are never included.

`FacilityConditionsHistoryDTO`: `facilityId`, `environment`, `bucket` (`hour`/`day`), `timeZone` (the facility's IANA
zone; day points start at its local midnight), `from`, `to`, `airDensityEstimated`, `points`, `attribution`. Each
`ConditionsPointDTO` has `time` (start of the hour or day, UTC), `hours` (stored hours in it), `pressure?`,
`pressureSeaLevel?`, `temperature?`, `outsideTemperature?`, `outsideRelativeHumidity?`, `windSpeed?` and `airDensity?`,
worked out per hour like the conditions now (with the facility's current elevation and typical values), and
`observedHours` (hours taken from station observations) and `sensorHours` (hours whose temperature or pressure a track
sensor measured). Each hour combines its MET reading with each facility sensor's mean over the hour by the precedence
of the conditions now, so a hall sensor wins over the typical values. An hour with a `MetObservation` reading uses it as
its MET reading; the `MetForecast` reading fills the other hours. `outside*`, `pressureSeaLevel` and `windSpeed` are
`null` in an hour with sensor readings only. A day point averages each value over the hours that have it.
`airDensityEstimated` is `true` when any density in the range uses a typical or assumed hall value. Hours or days
without a stored reading are left out.

## Admin

Facility admins (`Facilities.Admin` entry gate, then `facility.manage` on the facility, `403` otherwise) read their
facility without the subscription gate, also with conditions switched off. Never cached (`no-store`).

| Route | Answer |
| --- | --- |
| `GET /api/conditions/admin/facilities/{facilityId}` | `FacilityConditionsStatusDTO`: `enabled` (the facility's switch), `hasLocation`, `elevation`, `environment`, `indoorTemperature`, `indoorRelativeHumidity`, and `sources`: each `ConditionsSourceStatusDTO` with `id`, `kind`, `lastFetchedAt`, `nextFetchAt`, `lastError`, `readings` (stored hours up to now; a sensor's per-minute readings count once an hour), `firstReading`, `lastReading`, and for observations `station`, `stationName`, `stationDistance` (m), `stationElevation` (m), `fetchedUntil`. `observationsAvailable` says whether an observation backfill can start (Frost configured, a pin, conditions on). `404` for an unknown facility. |
| `GET /api/conditions/admin/facilities/{facilityId}/history?bucket&from&to` | `FacilityConditionsHistoryDTO`, as above. |
| `POST /api/conditions/admin/facilities/{facilityId}/observations` | Body `ObservationBackfillRequest` `{ "from": "2025-01-01T00:00:00Z" }`: fetch station observations from the start of that hour up to now, then keep following. Hours already stored are fetched again. `204`; `400` when `from` is not in the past or more than 20 years back; `409` (`code` `conditions.observations_unavailable`) without Frost configured, a pin, or conditions on, and (`conditions.observations_busy`) while a replica is fetching them; `404` for an unknown facility. |

The WebUI forwards them under `/api/admin/facilities/{facilityId}/conditions`, `.../conditions/history` and
`.../conditions/observations`.

### Hourly conditions for Statistics

`GET /api/conditions/hours?from={instant}&to={instant}` (anonymous, internal: not routed outside the cluster) answers
`200` with a `FacilityConditionsHourDTO` for every stored hour in `[from, to)` that has begun, for every facility with
conditions on, ordered by facility and hour; `400` when `from` is not before `to` or the range is over 31 days. Hours
are worked out with the facility's settings now, so a changed elevation or typical hall value restates history. An
hour's forecast counts only when it was fetched or confirmed at most 3 hours before the hour began (the current read's
age limit), so a fetch outage leaves a gap rather than old guesses. The Statistics live processor copies them into
`statistics.facility_conditions_hour` for the session page and the rider analysis
([docs/atmospheric-conditions-plan.md](../docs/atmospheric-conditions-plan.md), phase 3); facility visibility is
applied there. Fields: `facilityId`, `time`, `environment`, `pressure`, `temperature`, `relativeHumidity`,
`temperatureSource`, `outsideTemperature`, `outsideRelativeHumidity`, `airDensity`, `airDensityEstimated`, with the
meanings below. Each hour combines the hour's MET reading with each facility sensor's mean over the hour by the same
precedence as the conditions now; outside values are null in an hour with sensor readings only. The MET reading is the
station observation (Frost) where there is one, with no age limit and `temperatureSource` `MetObservation`, else the
forecast under the 3-hour rule above.

## FacilityConditionsDTO

| Field | Meaning |
| --- | --- |
| `facilityId`, `environment` | The facility and `Indoor` / `Outdoor` (its Facilities setting). |
| `time` | The newest sensor reading used, else the hour the MET reading describes (MET's timestep at or just before now). |
| `updatedAt` | When the newest value shown was measured, fetched or confirmed (`304`). |
| `pressure`, `pressureSource` | Pressure at the track: a sensor's (`FacilitySensor`, one placed where riders are first, then one on the other side of the wall), else station pressure from MET's sea-level pressure and the facility elevation (`MetForecast`); `null` with neither. |
| `pressureSeaLevel` | MET's sea-level pressure; `null` without a recent MET reading. |
| `temperature`, `relativeHumidity`, `temperatureSource` | What riders meet: a sensor placed where riders are (`FacilitySensor`: inside for a hall, outside for an outdoor track); else outdoors MET's values (`MetForecast`) and indoors the admin's typical hall values (`Typical`); all `null` for a hall with neither. Humidity the source lacks comes from MET outdoors and from the typical value (default 0.5) indoors. |
| `outsideTemperature`, `outsideRelativeHumidity` | MET's values outside; `null` without a recent MET reading. |
| `windSpeed`, `windFromDirection` | MET's wind; the UI shows it for outdoor facilities only. |
| `airDensity` | Humid-air density from `pressure`, `temperature` and `relativeHumidity`; `null` when any is missing. |
| `airDensityEstimated` | `true` when the density uses a typical or assumed indoor value: the typical temperature, or the typical (or default) humidity for a hall sensor without humidity. |
| `airDensityMean` | Mean density over the last 30 days from the same sources as `airDensity`, summed in the database. With MET alone outdoors: the mean stored density (at least 24 hourly readings with a station pressure). Otherwise the density of the sources' mean pressure, temperature and humidity: a sensor's means over its readings (at least 24 hours of them), MET's hourly means, or today's typical values (exact indoors, since density is linear in pressure at a fixed temperature and humidity). `null` when a source has too little history or when `airDensity` is. |
| `attribution` | Text, URL and licence to credit (MET Norway, CC BY 4.0); `null` when no MET value is shown. Every view of MET data shows it. |

## Fetching

`MetForecastWorker` in the API host polls MET Locationforecast 2.0 `compact` for every facility with conditions on and
a map pin, at most once per `Expires` and never more than once in 55 minutes per facility, with jitter. Coordinates are
truncated to 4 decimals and `altitude` is the facility elevation. One replica claims each source row before fetching.
The client has no automatic retries (the service defaults' resilience handler is removed): a 429 or 5xx is one
request, and the fetcher waits for `Retry-After` (an hour for a 429 without one) or `RetryAfterFailure`. An unreadable
body is a failure like any other, and one facility's failure never stops the round for the others.
Configuration (section `Conditions:Met`): `Enabled` (default `true`), `Contact` (required by MET's terms; an e-mail or
URL in the `User-Agent`; the worker stays off while empty), `Interval`, `MinimumRefresh`, `Jitter`, `RetryAfterFailure`.
Each `200` stores the current hour's timestep and the hourly ones up to 48 hours ahead (`conditions.reading`, unique
per source and hour, later forecasts overwrite), so every hour has its own values even when a fetch runs late. When the
facility's elevation or pin changes, it is fetched in the next round, and that `200` works every stored hour's `pressure` and `air_density` out again
from its sea-level pressure at the new elevation, so means never mix two elevations. A `304`
only marks this hour's and later rows as fresh; nothing is copied into an hour the forecast did not cover. Reads show
the newest timestep at or before now.

### Station observations (Frost)

`FrostWorker` in the API host runs every minute for `MetObservation` sources that are due. Picking a station takes two
requests: the five nearest stations in service that list `air_pressure_at_sea_level`
(`sources/v0.jsonld?types=SensorSystem&elements=air_pressure_at_sea_level&geometry=nearest(POINT(lon lat))`), then
`observations/availableTimeSeries/v0.jsonld` for those within `MaximumStationDistance` (50 km), and the nearest whose
main sensor has current hourly series of temperature, humidity and sea-level pressure wins. Without one the error says
so and it looks again a day later. A moved pin picks the station again; when that is another station, the old
station's readings are deleted and the backfill starts again from the first stored hour. Observations come from
`observations/v0.jsonld` with `air_temperature`, `relative_humidity`, `air_pressure_at_sea_level`, `wind_speed`,
`wind_from_direction`, `timeresolutions=PT1H`, `timeoffsets=default`, `levels=default`, one month (`Chunk`) per request,
up to 10 requests per source per round, 1.5 s apart (Frost's terms ask users above one request a second to get in
touch). Only the main sensor (`:0`), the main series (`timeSeriesId` 0) and quality codes 0 to 4 are used;
`referenceTime` is the observation hour (no `timeOffset` is added below a day's resolution); an hour without
temperature, humidity and sea-level pressure is skipped. `412`/`404` mean no data for that month: the cursor moves on
and Frost's reason is logged. A backfill that reaches now without a single complete hour reports that in `lastError`.
Readings are stored like forecasts: the station's temperature is moved to the facility's elevation at 6.5 K/km, and
pressure and density are worked out from the sea-level pressure there. A new elevation moves the stored temperatures by
the same rate and works pressure and density out again, a page at a time. Once caught up, the source follows: every 6
hours (`FollowInterval`) the last 24 hours (`Overlap`) are fetched again, since stations report late and MET's quality
control corrects values. A restart while a replica is fetching the source answers `409` (`code`
`conditions.observations_busy`). Configuration (section `Conditions:Frost`): `Enabled`, `ClientId` (a Frost client id,
sent as the basic-auth user name; the worker stays off and the admin route answers `409` while empty), `Interval`,
`MaximumStationDistance`, `Chunk`, `ChunksPerRound`, `RequestSpacing`, `FollowInterval`, `Overlap`, `RetryAfterFailure`.
The same MET Norway CC BY 4.0 credit covers observations.

## Facilities fields

`FacilityDTO` gained `elevation` (m), `environment` (`Indoor` / `Outdoor`), `atmosphericConditions` (bool, default
`true`), `indoorTemperature` (K, 253.15..323.15) and `indoorRelativeHumidity` (0..1). `SaveFacilityRequest` takes the
same; `environment` and `atmosphericConditions` keep their value when left out, the indoor values are cleared when
`null`. `PUT .../facility/{id}/location` takes `elevation` (−500..9000 m), cleared with the pin.

## Facility sensors

Agents send `AtmosphericReadingV1` (`Agent.Interface`: time, sensor id, placement `Indoor`/`Outdoor`, temperature K,
relative humidity 0..1, pressure Pa as measured; each value optional) on `velotime-agent`, subscription
`infrastructure`. The Timing processor lets through only registered agents, drops values outside −80..+60 °C, 0..1 and
300..1100 hPa (the reading when none is left, an unknown placement, a time over 5 minutes ahead, or a time over a day old), resolves the
installation's facility at the reading's time and enqueues `FacilityAtmosphericReadingV1` (`Module.Timing.Interface`)
on `velotime-timing` through its outbox (message id installation:sensor:ticks, time to live one day). The Conditions API
consumes it from subscription `conditions` when `ConnectionStrings:MessageBus` (or the Azure identity) is configured,
and stores one `FacilitySensor` source per installation and sensor (`sensor_key` `{installation}/{sensor}`) and one row
per reading, density included when all three values are there. A redelivery overwrites the same row. An hourly job
replaces each sensor's readings older than 30 days with one hourly mean per value (`rolled_up`), density worked out
again from the means; a reading arriving later for a rolled-up hour is dropped.

