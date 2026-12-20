# Conditions API contract

Current atmospheric conditions and air density per facility
([docs/atmospheric-conditions-plan.md](../docs/atmospheric-conditions-plan.md), phase 1). OpenAPI:
[VeloTime.Module.Conditions.Api.json](VeloTime.Module.Conditions.Api.json). DTOs and routes live in
`Module.Conditions.Interface` (`ConditionsRoutes`, `FacilityConditionsDTO`, `AirDensity`).

## Units

SI and UTC throughout: pressure in Pa, temperature in K, relative humidity as a fraction (0..1), wind in m/s and
degrees clockwise from north (where the wind comes **from**), air density in kg/m³. The UI converts to hPa, °C and %.

## Reads

Both routes are anonymous. Only facilities with the Website subscription in effect are shown (the same rule as public
Statistics reads); the facility list is read through the Facilities client and fails closed.

| Route | Answer |
| --- | --- |
| `GET /api/conditions/facilities/{facilityId}/current` | `200` `FacilityConditionsDTO`; `402` problem with `code` `facility.subscription_inactive` when the facility is not published; `404` when there is no recent reading (no pin, conditions off, nothing fetched yet, or the last reading is over 3 hours old). |
| `GET /api/conditions/facilities/current?ids={id}&ids={id}…` | `200` array of `FacilityConditionsDTO` in the order asked, leaving out facilities that are hidden or have no reading; `400` for more than 200 ids. |

## FacilityConditionsDTO

| Field | Meaning |
| --- | --- |
| `facilityId`, `environment` | The facility and `Indoor` / `Outdoor` (its Facilities setting). |
| `time` | The hour the reading describes (MET's timestep at or just before now). |
| `updatedAt` | When the reading was last fetched or confirmed (`304`). |
| `pressure` | Station pressure at the track, from MET's sea-level pressure and the facility elevation; `null` without an elevation. |
| `pressureSeaLevel` | MET's sea-level pressure. |
| `temperature`, `relativeHumidity`, `temperatureSource` | What riders meet: outdoors MET's values (`MetForecast`); indoors the admin's typical hall values (`Typical`, humidity defaults to 0.5 when only a temperature is set); all `null` for a hall without a typical temperature. |
| `outsideTemperature`, `outsideRelativeHumidity` | MET's values outside. |
| `windSpeed`, `windFromDirection` | MET's wind; the UI shows it for outdoor facilities only. |
| `airDensity` | Humid-air density from `pressure`, `temperature` and `relativeHumidity`; `null` when any is missing. |
| `airDensityEstimated` | `true` when the density uses typical indoor values. |
| `airDensityMean` | Mean density over the facility's readings in the last 30 days (at least 24 hourly readings), computed with today's settings; `null` otherwise. |
| `attribution` | Text, URL and licence to credit (MET Norway, CC BY 4.0). Every view of the data shows it. |

## Fetching

`MetForecastWorker` in the API host polls MET Locationforecast 2.0 `compact` for every facility with conditions on and
a map pin, at most once per `Expires` and never more than once in 55 minutes per facility, with jitter. Coordinates are
truncated to 4 decimals and `altitude` is the facility elevation. One replica claims each source row before fetching.
Configuration (section `Conditions:Met`): `Enabled` (default `true`), `Contact` (required by MET's terms; an e-mail or
URL in the `User-Agent`; the worker stays off while empty), `Interval`, `MinimumRefresh`, `Jitter`, `RetryAfterFailure`.
Only the current hour's timestep is stored (`conditions.reading`, unique per source and hour).

## Facilities fields

`FacilityDTO` gained `elevation` (m), `environment` (`Indoor` / `Outdoor`), `atmosphericConditions` (bool, default
`true`), `indoorTemperature` (K, 253.15..323.15) and `indoorRelativeHumidity` (0..1). `SaveFacilityRequest` takes the
same; `environment` and `atmosphericConditions` keep their value when left out, the indoor values are cleared when
`null`. `PUT .../facility/{id}/location` takes `elevation` (−500..9000 m), cleared with the pin.
