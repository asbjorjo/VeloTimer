using System.Net;
using System.Globalization;
using System.Text.Json;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;
using TimingContracts = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

public sealed class StatisticsAdministrationService(IStatisticsClient client, WebUiCache cache,
    VeloTime.Module.Timing.Client.ITimingClient timing, ILogger<StatisticsAdministrationService> logger) : IStatisticsAdministrationService
{
    public Task<StatisticsEntryContributionsDTO> GetEntryContributionsAsync(Guid entryId, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.EntriesModerate, cancellationToken);
        AdminStatisticsEntrySamplesDTO response;
        Contracts.AdminStatisticsSampleDTO[] samples;
        try
        {
            response = await client.GetAdminStatisticsEntrySamplesAsync(entryId, cancellationToken);
            if (response is null || response.EntryId != entryId || response.TransponderId == Guid.Empty ||
                response.Samples is null || response.Samples.Count > 500)
                throw new InvalidDataException("The statistics entry samples response is invalid.");
            samples = response.Samples.Select(MapSample).ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Statistics entry contributions could not be loaded.");
            throw;
        }

        var from = response.TimeStart.ToUniversalTime();
        var to = response.TimeEnd.ToUniversalTime();
        StatisticsEntryContributionsDTO Result(StatisticsEntryPassingsStatus status,
            IReadOnlyList<TimingContracts.PassingDTO>? passings = null, bool truncated = false) =>
            new(response.EntryId, response.TransponderId, from, to, samples, response.Truncated,
                passings, truncated, status);

        // Never clip or split the authoritative window into misleading partial results.
        if (to - from > TimeSpan.FromDays(7)) return Result(StatisticsEntryPassingsStatus.WindowTooLarge);
        try
        {
            var passings = await timing.GetTransponderPassingsAsync(response.TransponderId,
                from.ToString("O", CultureInfo.InvariantCulture), to.ToString("O", CultureInfo.InvariantCulture), cancellationToken);
            if (passings is null || passings.TransponderId != response.TransponderId ||
                passings.From != from || passings.To != to || passings.Passings is null || passings.Passings.Count > 500)
                throw new InvalidDataException("The timing passings response is invalid.");
            return Result(StatisticsEntryPassingsStatus.Available, passings.Passings.Select(p =>
            {
                if (p is null || p.Id == Guid.Empty || p.Time < from || p.Time > to ||
                    p.TimingPointDescription is null || p.InstallationDescription is null)
                    throw new InvalidDataException("A timing passing response is invalid.");
                return new TimingContracts.PassingDTO(p.Id, p.Time.ToUniversalTime(), p.TimingPointId,
                    p.TimingPointDescription, p.InstallationId, p.InstallationDescription, p.FacilityId,
                    p.LowBattery, p.LowStrength, p.LowHits);
            }).ToArray(), passings.Truncated);
        }
        catch (VeloTime.Module.Timing.Client.ApiException exception) when (exception.StatusCode == 403)
        {
            return Result(StatisticsEntryPassingsStatus.Forbidden);
        }
        catch (VeloTime.Module.Timing.Client.ApiException exception) when (exception.StatusCode is 401 or 404)
        {
            logger.LogWarning("Timing contributions request was rejected with status {Status}.", exception.StatusCode);
            throw new HttpRequestException("Timing contributions could not be loaded.", exception, (HttpStatusCode)exception.StatusCode);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.Forbidden)
        {
            return Result(StatisticsEntryPassingsStatus.Forbidden);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound)
        {
            throw;
        }
        catch (Exception exception) when (exception is VeloTime.Module.Timing.Client.ApiException or HttpRequestException
            or TimeoutException or InvalidDataException or Newtonsoft.Json.JsonException
            or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Timing contributions are unavailable; Statistics samples remain available.");
            return Result(StatisticsEntryPassingsStatus.Unavailable);
        }
    });

    public async Task<IReadOnlyDictionary<Guid, string>> GetCoursePointNamesAsync(IReadOnlyList<Guid> coursePointIds,
        CancellationToken cancellationToken = default)
    {
        await cache.RequirePolicyAsync(AccessPolicies.References, cancellationToken);
        if (coursePointIds is null || coursePointIds.Count > 1000 || coursePointIds.Contains(Guid.Empty))
            throw new HttpRequestException("Supply at most 1000 nonempty course-point IDs.", null, HttpStatusCode.BadRequest);
        try
        {
            var names = new Dictionary<Guid, string>();
            foreach (var id in coursePointIds.Distinct())
                names.Add(id, await CoursePointNames.GetAsync(cache, id, cancellationToken));
            return names;
        }
        catch (VeloTime.Module.Facilities.Client.ApiException exception)
        {
            logger.LogError(exception, "Contribution course-point names could not be resolved.");
            throw new HttpRequestException("Contribution course-point names could not be resolved.", exception,
                exception.StatusCode is 401 or 403 or 404 ? (HttpStatusCode)exception.StatusCode : HttpStatusCode.BadGateway);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Contribution course-point names could not be resolved.");
            throw;
        }
    }

    private static Contracts.AdminStatisticsSampleDTO MapSample(AdminStatisticsSampleDTO sample)
    {
        if (sample is null || sample.Id == Guid.Empty || !double.IsFinite(sample.DistanceMetres) ||
            !TimeSpan.TryParseExact(sample.Duration, "c", CultureInfo.InvariantCulture, out var duration))
            throw new InvalidDataException("A statistics sample response is invalid.");
        return new(sample.Id, sample.TimeStart.ToUniversalTime(), sample.TimeEnd.ToUniversalTime(),
            sample.CoursePointStartId, sample.CoursePointEndId, sample.DistanceMetres, duration,
            sample.SpeedMetresPerSecond is { } speed && double.IsFinite(speed) ? speed : null, sample.FacilityId);
    }

    internal const string DefinitionsTag = "velotime:webui:statistics-definitions";

    public Task<Contracts.AdminStatisticsEntriesPageDTO> ListEntriesAsync(Contracts.GetAdminStatisticsEntriesRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.EntriesModerate, cancellationToken);
        var page = await client.ListAdminStatisticsEntriesAsync(request.FacilityId, request.StatisticsItemId,
            request.StatisticsItemConfigId, request.TransponderId, request.IsValid,
            request.Cursor is { } cursor ? StatisticsEntriesQuery.EncodeCursor(cursor) : null,
            request.Direction?.ToString().ToLowerInvariant(), request.PageSize,
            request.MinDuration?.ToString("c", CultureInfo.InvariantCulture), request.MaxDuration?.ToString("c", CultureInfo.InvariantCulture),
            request.MinSpeedMetresPerSecond?.ToString("R", CultureInfo.InvariantCulture), request.MaxSpeedMetresPerSecond?.ToString("R", CultureInfo.InvariantCulture),
            Contracts.AdminStatisticsEntriesQuery.SortValue(request.Sort), Contracts.AdminStatisticsEntriesQuery.OrderValue(request.Order), cancellationToken);
        if (page?.Items is null) throw new InvalidDataException("The statistics entry page is missing.");
        return new Contracts.AdminStatisticsEntriesPageDTO(page.Items.Select(MapEntry).ToArray(), MapCursor(page.Previous, request), MapCursor(page.Next, request));
    });

    public Task<Contracts.AdminStatisticsEntryDTO> SetManualInvalidationAsync(Guid id, Contracts.StatisticsEntryManualInvalidationRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.EntriesModerate, cancellationToken);
        var entry = await client.SetStatisticsEntryManualInvalidationAsync(id, new StatisticsEntryManualInvalidationRequest
        {
            IsManuallyInvalidated = request.IsManuallyInvalidated, Note = request.Note
        }, cancellationToken);
        if (entry?.Id != id) throw new InvalidDataException("The saved statistics entry has an unexpected ID.");
        return MapEntry(entry);
    });

    public Task<Contracts.ManualDecisionReviewsPageDTO> ListManualDecisionReviewsAsync(Contracts.GetManualDecisionReviewsRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.EntriesModerate, cancellationToken);
        var page = await client.ListManualDecisionReviewsAsync(request.FacilityId, request.StatisticsItemId, request.StatisticsItemConfigId,
            request.TransponderId, request.From, request.To, request.Cursor, request.PageSize, cancellationToken);
        if (page?.Items is null) throw new InvalidDataException("The manual decision review page is missing.");
        return new Contracts.ManualDecisionReviewsPageDTO(page.Items.Select(MapReview).ToArray(), page.Next);
    });

    public Task ResolveManualDecisionReviewAsync(Guid id, Contracts.ResolveManualDecisionReviewRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.EntriesModerate, cancellationToken);
        await AdministrationClientCall.ExecuteNoContent(() => client.ResolveManualDecisionReviewAsync(id,
            new ResolveManualDecisionReviewRequest { Resolution = (int)request.Resolution, EntryId = request.EntryId }, cancellationToken));
        return true;
    });

    private static Contracts.ManualDecisionReviewDTO MapReview(ManualDecisionReviewDTO review)
    {
        if (review is null || review.Id == Guid.Empty || !Enum.IsDefined((Contracts.ManualDecisionReviewOutcome)review.Outcome))
            throw new InvalidDataException("A manual decision review is invalid.");
        return new(review.Id, (Contracts.ManualDecisionReviewOutcome)review.Outcome, review.EntryId, review.StatisticsItemId,
            review.StatisticsItemName, review.StatisticsItemConfigId,
            review.StatisticsItemConfigType is { } type ? (Contracts.StatisticsConfigurationType)type : null,
            review.FacilityId, review.TransponderId, review.TimeStart, review.TimeEnd, ReviewDuration(review.Duration),
            review.DistanceMetres, review.ChangedByUserId, review.ChangedAtUtc, review.Note, review.CreatedAtUtc,
            review.CurrentEntry is { } entry
                ? new(entry.Id, entry.FacilityId, entry.TimeStart, entry.TimeEnd, ReviewDuration(entry.Duration), entry.DistanceMetres,
                    entry.IsValid, entry.InvalidReason is { } reason ? (Contracts.StatisticsEntryInvalidReason)reason : null)
                : null);
    }

    private static TimeSpan ReviewDuration(string value) =>
        TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var duration)
            ? duration : throw new InvalidDataException("A manual decision review duration is invalid.");

    private static Contracts.AdminStatisticsEntryCursorDTO? MapCursor(AdminStatisticsEntryCursorDTO? cursor,
        Contracts.GetAdminStatisticsEntriesRequest request)
    {
        if (cursor is null) return null;
        TimeSpan? duration = null;
        if (cursor.Duration is not null)
        {
            if (!TimeSpan.TryParseExact(cursor.Duration, "c", CultureInfo.InvariantCulture, out var parsed))
                throw new InvalidDataException("The statistics entry cursor duration is invalid.");
            duration = parsed;
        }
        var mapped = new Contracts.AdminStatisticsEntryCursorDTO(cursor.TimeEnd, cursor.Id,
            (Contracts.AdminStatisticsEntriesSort)cursor.Sort, (Contracts.AdminStatisticsEntriesSortOrder)cursor.Order,
            duration, cursor.Speed);
        if (mapped.Sort != request.Sort || mapped.Order != request.Order)
            throw new InvalidDataException("The statistics entry cursor has an unexpected sort or order.");
        try { _ = Contracts.AdminStatisticsEntriesQuery.EncodeCursor(mapped); }
        catch (ArgumentException exception) { throw new InvalidDataException("The statistics entry cursor is invalid.", exception); }
        return mapped;
    }

    private static Contracts.AdminStatisticsEntryDTO MapEntry(AdminStatisticsEntryDTO entry)
    {
        // Recorded durations can be zero or negative: these are important administrative results.
        if (!TimeSpan.TryParseExact(entry.Duration, "c", CultureInfo.InvariantCulture, out var duration))
            throw new InvalidDataException("The recorded statistics duration is invalid.");
        return new(entry.Id, entry.TimeStart, entry.TimeEnd, entry.StatisticsItemId, entry.StatisticsItemName,
            entry.StatisticsItemConfigId, (Contracts.StatisticsConfigurationType)entry.StatisticsItemConfigType,
            entry.FacilityId, entry.TransponderId, entry.StatsProfileUserId, entry.ProfileName, duration,
            entry.SpeedMetresPerSecond is { } speed && double.IsFinite(speed) ? speed : null,
            entry.IsValid, entry.InvalidReason is { } reason ? (Contracts.StatisticsEntryInvalidReason)reason : null,
            entry.IsManuallyInvalidated, entry.ManualInvalidationChangedByUserId, entry.ManualInvalidationChangedAtUtc,
            entry.ManualInvalidationNote, entry.RiderHidden, entry.DernyPaced,
            (Contracts.LeaderboardExclusionKind?)entry.LeaderboardExclusion);
    }

    public Task<IReadOnlyList<Contracts.StatisticsItemDTO>> GetItemsAsync(CancellationToken cancellationToken = default) =>
        GetItemsCoreAsync(cancellationToken);

    public Task<IReadOnlyList<Contracts.StatisticsConfigurationDTO>> GetConfigurationsAsync(CancellationToken cancellationToken = default) =>
        GetConfigurationsCoreAsync(cancellationToken);

    public async Task<IReadOnlyList<StatisticsConfigurationView>> GetConfigurationViewsAsync(CancellationToken cancellationToken = default)
    {
        var configurations = await GetConfigurationsCoreAsync(cancellationToken);
        CourseReferenceSnapshot[] references;
        try { references = await CourseReferenceSnapshot.GetAsync(cache, cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Names only label configurations: keep the page usable when Facilities is unavailable.
            logger.LogError(exception, "Statistics configuration course references could not be loaded.");
            references = [];
        }
        return StatisticsConfigurationViews.Resolve(configurations, references);
    }

    private async Task<IReadOnlyList<Contracts.StatisticsItemDTO>> GetItemsCoreAsync(CancellationToken cancellationToken)
    {
        var snapshots = await cache.GetAdminAsync(
            AccessPolicies.Statistics, "statistics-admin-items", "statistics-item-hall-of-fame-category-v3",
            (IStatisticsClient factoryClient, CancellationToken token) => Execute(async () =>
                (await factoryClient.ListStatisticsItemsAsync(token)
                    ?? throw new InvalidDataException("The statistics item list is missing."))
                .Select(item => Map(item)).ToArray()),
            [DefinitionsTag], cancellationToken);
        return snapshots.ToArray();
    }

    private async Task<IReadOnlyList<Contracts.StatisticsConfigurationDTO>> GetConfigurationsCoreAsync(CancellationToken cancellationToken)
    {
        var snapshots = await cache.GetAdminAsync(
            AccessPolicies.Statistics, "statistics-admin-configurations", "all-configurations-required-points-v3",
            (IStatisticsClient factoryClient, CancellationToken token) => Execute(async () =>
                (await factoryClient.ListStatisticsConfigurationsAsync(null, token)
                    ?? throw new InvalidDataException("The statistics configuration list is missing."))
                .Select(config => StatisticsConfigurationSnapshot.From(Map(config))).ToArray()),
            [DefinitionsTag], cancellationToken);
        // Fresh contracts per call: the cache owns its snapshots, including the point arrays.
        return snapshots.Select(snapshot => snapshot.ToContract()).ToArray();
    }

    public Task<IReadOnlyList<Contracts.StatisticsConfigurationVersionDTO>> GetConfigurationVersionsAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Statistics, cancellationToken);
        var versions = await client.ListStatisticsConfigurationVersionsAsync(id, cancellationToken)
            ?? throw new InvalidDataException("The statistics configuration versions are missing.");
        return (IReadOnlyList<Contracts.StatisticsConfigurationVersionDTO>)versions.Select(version => MapVersion(version, id)).ToArray();
    });

    private static Contracts.StatisticsConfigurationVersionDTO MapVersion(StatisticsConfigurationVersionDTO version, Guid configurationId)
    {
        if (version is null || version.Id == Guid.Empty || version.StatisticsItemConfigId != configurationId ||
            version.StatisticsItemId == Guid.Empty || !Enum.IsDefined((Contracts.StatisticsDistanceMode)version.DistanceMode) ||
            (version.ValidFromUtc is { } from && version.ValidToUtc is { } to && to <= from))
            throw new InvalidDataException("The statistics configuration version is invalid.");
        var required = version.RequiredCoursePoints is { } requirements
            ? new Contracts.StatisticsRequiredCoursePoints(requirements.CourseLayoutId,
                requirements.CoursePointIds?.ToArray() ?? throw new InvalidDataException("The statistics configuration version is invalid."))
            { Match = (Contracts.StatisticsRequiredPointsMatch)requirements.Match }
            : null;
        return new Contracts.StatisticsConfigurationVersionDTO(version.Id, version.StatisticsItemConfigId, version.StatisticsItemId,
            version.ValidFromUtc?.UtcDateTime, version.ValidToUtc?.UtcDateTime, version.Distance,
            (Contracts.StatisticsDistanceMode)version.DistanceMode,
            StatisticsDurationTransport.Parse(version.ItemMinDuration), StatisticsDurationTransport.Parse(version.ItemMaxDuration),
            StatisticsDurationTransport.Parse(version.MinDuration), StatisticsDurationTransport.Parse(version.MaxDuration),
            version.CoursePointStart, version.CoursePointEnd, required, version.ParentConfigId, version.Repetitions)
        {
            SetBestOnly = version.SetBestOnly,
            CreatedAtUtc = version.CreatedAtUtc?.UtcDateTime
        };
    }

    public Task SaveItemAsync(Guid? id, Contracts.SaveStatisticsItemRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Statistics, cancellationToken);
        var body = new SaveStatisticsItemRequest
        {
            Name = request.Name, Description = request.Description, Distance = request.Distance,
            DistanceMode = (int?)request.DistanceMode,
            HallOfFameCategory = request.HallOfFameCategory,
            Sport = request.Sport,
            MinDuration = StatisticsDurationTransport.Format(request.MinDuration),
            MaxDuration = StatisticsDurationTransport.Format(request.MaxDuration),
            EffectiveFromUtc = id.HasValue ? Utc(request.EffectiveFromUtc) : null,
            ApplyToAllHistory = id.HasValue && request.ApplyToAllHistory == true ? true : null
        };
        var response = await cache.WriteAndInvalidateAsync(
            () => id.HasValue ? client.UpdateStatisticsItemAsync(id.Value, body, cancellationToken) : client.CreateStatisticsItemAsync(body, cancellationToken),
            DefinitionsTag, "saving a statistics item");
        _ = Map(response, id);
        return true;
    });

    public Task DeleteItemAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Statistics, cancellationToken);
        await AdministrationClientCall.ExecuteNoContent(() => client.DeleteStatisticsItemAsync(id, cancellationToken));
        await cache.InvalidateTagAsync(DefinitionsTag, "deleting a statistics item");
        return true;
    });

    public Task SaveConfigurationAsync(Guid? id, Contracts.SaveStatisticsConfigurationRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Statistics, cancellationToken);
        var body = new SaveStatisticsConfigurationRequest
        {
            StatisticsItemId = request.StatisticsItemId, Type = (int)request.Type, CoursePointStart = request.CoursePointStart,
            CoursePointEnd = request.CoursePointEnd, ParentConfigId = request.ParentConfigId, Repetitions = request.Repetitions,
            SetBestOnly = request.SetBestOnly,
            IntermediateCoursePointIds = request.IntermediateCoursePointIds?.ToArray(),
            SprintBreakdown = request.SprintBreakdown,
            MinDuration = StatisticsDurationTransport.Format(request.MinDuration),
            MaxDuration = StatisticsDurationTransport.Format(request.MaxDuration),
            RequiredCoursePoints = request.RequiredCoursePoints is { } requirements ? new StatisticsRequiredCoursePoints
            {
                CourseLayoutId = requirements.CourseLayoutId,
                CoursePointIds = requirements.CoursePointIds?.ToArray(),
                Match = (int)requirements.Match
            } : null,
            ValidFromUtc = id.HasValue ? null : Utc(request.ValidFromUtc),
            EffectiveFromUtc = id.HasValue ? Utc(request.EffectiveFromUtc) : null,
            ApplyToAllHistory = id.HasValue && request.ApplyToAllHistory == true ? true : null
        };
        var response = await cache.WriteAndInvalidateAsync(
            () => id.HasValue ? client.UpdateStatisticsConfigurationAsync(id.Value, body, cancellationToken) : client.CreateStatisticsConfigurationAsync(body, cancellationToken),
            DefinitionsTag, "saving a statistics configuration");
        var saved = Map(response, id);
        if (saved.StatisticsItemId != request.StatisticsItemId)
            throw new InvalidDataException("The saved configuration has an unexpected statistics item ID.");
        return true;
    });

    public Task DeleteConfigurationAsync(Guid id, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Statistics, cancellationToken);
        await AdministrationClientCall.ExecuteNoContent(() => client.DeleteStatisticsConfigurationAsync(id, cancellationToken));
        await cache.InvalidateTagAsync(DefinitionsTag, "deleting a statistics configuration");
        return true;
    });

    /// <summary>An effective instant as UTC; an unspecified kind is already UTC (the contract's convention).</summary>
    private static DateTimeOffset? Utc(DateTime? value) => value is { } time
        ? new DateTimeOffset(time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc))
        : null;

    private static Contracts.StatisticsItemDTO Map(StatisticsItemDTO item, Guid? expectedId = null)
    {
        if (item is null || item.Id == Guid.Empty || (expectedId.HasValue && item.Id != expectedId.Value) ||
            string.IsNullOrWhiteSpace(item.Name) ||
            (item.DistanceMode.HasValue && !Enum.IsDefined((Contracts.StatisticsDistanceMode)item.DistanceMode.Value)) ||
            (item.DistanceMode is null or (int)Contracts.StatisticsDistanceMode.Fixed && (!float.IsFinite(item.Distance) || item.Distance <= 0)))
            throw new InvalidDataException("The statistics item response is invalid.");
        return new(item.Id, item.Name, item.Description, item.Distance,
            StatisticsDurationTransport.Parse(item.MinDuration), StatisticsDurationTransport.Parse(item.MaxDuration))
        { DistanceMode = (Contracts.StatisticsDistanceMode?)item.DistanceMode, HallOfFameCategory = item.HallOfFameCategory, Sport = item.Sport };
    }

    private static Contracts.StatisticsConfigurationDTO Map(StatisticsConfigurationDTO config, Guid? expectedId = null)
    {
        if (config is null || config.Id == Guid.Empty || (expectedId.HasValue && config.Id != expectedId.Value) ||
            config.StatisticsItemId == Guid.Empty || config.CoursePointStart == Guid.Empty ||
            config.CoursePointEnd == Guid.Empty || config.ParentConfigId == Guid.Empty ||
            !Enum.IsDefined((Contracts.StatisticsConfigurationType)config.Type))
            throw new InvalidDataException("The statistics configuration response is invalid.");
        if (((Contracts.StatisticsConfigurationType)config.Type == Contracts.StatisticsConfigurationType.Simple &&
             (config.CoursePointStart is null || config.CoursePointEnd is null ||
              config.ParentConfigId is not null || config.Repetitions is not null)) ||
            ((Contracts.StatisticsConfigurationType)config.Type == Contracts.StatisticsConfigurationType.Multi &&
             (config.CoursePointStart is not null || config.CoursePointEnd is not null ||
              config.ParentConfigId is null || config.Repetitions is null or <= 0)))
            throw new InvalidDataException("The statistics configuration response has an invalid shape.");
        return new Contracts.StatisticsConfigurationDTO(config.Id, config.StatisticsItemId, (Contracts.StatisticsConfigurationType)config.Type,
            config.CoursePointStart, config.CoursePointEnd, config.ParentConfigId, config.Repetitions,
            StatisticsDurationTransport.Parse(config.MinDuration), StatisticsDurationTransport.Parse(config.MaxDuration))
        {
            RequiredCoursePoints = StatisticsRequiredPointsTransport.Map(config),
            SetBestOnly = (Contracts.StatisticsConfigurationType)config.Type == Contracts.StatisticsConfigurationType.Multi
                ? config.SetBestOnly ?? false : null,
            IntermediateCoursePointIds = (Contracts.StatisticsConfigurationType)config.Type == Contracts.StatisticsConfigurationType.Simple
                ? config.IntermediateCoursePointIds?.ToArray() ?? [] : null,
            SprintBreakdown = (Contracts.StatisticsConfigurationType)config.Type == Contracts.StatisticsConfigurationType.Simple
                ? config.SprintBreakdown ?? false : null
        };
    }

    public Task<Contracts.RecomputeOverviewDTO> GetRecomputeOverviewAsync(CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Statistics, cancellationToken);
        var overview = await client.GetStatisticsRecomputeOverviewAsync(cancellationToken)
            ?? throw new InvalidDataException("The statistics recompute overview is missing.");
        var backlog = overview.Backlog ?? throw new InvalidDataException("The statistics recompute backlog is missing.");
        return new Contracts.RecomputeOverviewDTO(
            new Contracts.RecomputeBacklogDTO(backlog.TransponderRequests, backlog.RangeRequests, backlog.FailingRequests,
                backlog.OldestRequestCreatedAtUtc, backlog.LastError,
                (backlog.ByReason ?? []).Select(r => new Contracts.RecomputeBacklogReasonDTO(r.Reason ?? "", r.Requests)).ToArray(),
                backlog.UnresolvedPassings, backlog.ManualDecisionReviews, backlog.OldestManualDecisionReviewAtUtc),
            (overview.Jobs ?? []).Select(MapJob).ToArray());
    });

    public Task<Contracts.RecomputeJobDTO> CreateRecomputeJobAsync(Contracts.CreateRecomputeJobRequest request, CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Statistics, cancellationToken);
        try
        {
            return MapJob(await client.CreateStatisticsRecomputeJobAsync(new CreateRecomputeJobRequest
            {
                FromUtc = request.FromUtc?.ToUniversalTime(), ToUtc = request.ToUtc?.ToUniversalTime(),
                TransponderId = request.TransponderId, InstallationId = request.InstallationId, Note = request.Note
            }, cancellationToken));
        }
        catch (ApiException exception) when (exception.StatusCode == 400 && FirstValidationError(exception.Response) is { } message)
        {
            throw new HttpRequestException(message, exception, HttpStatusCode.BadRequest);
        }
    });

    public Task<Contracts.DatabaseStorageDTO> GetDatabaseStorageAsync(CancellationToken cancellationToken = default) => Execute(async () =>
    {
        await cache.RequirePolicyAsync(AccessPolicies.Statistics, cancellationToken);
        var storage = await client.GetDatabaseStorageAsync(cancellationToken)
            ?? throw new InvalidDataException("The database storage report is missing.");
        return new Contracts.DatabaseStorageDTO(storage.DatabaseBytes, (storage.Tables ?? []).Select(table =>
            new Contracts.DatabaseTableSizeDTO(table.Schema ?? "", table.Table ?? "", table.TotalBytes, table.HeapBytes,
                table.IndexBytes, table.ToastBytes, table.EstimatedRows,
                (table.Indexes ?? []).Select(index => new Contracts.DatabaseIndexSizeDTO(index.Name ?? "", index.Bytes)).ToArray()))
            .ToArray());
    });

    private static Contracts.RecomputeJobDTO MapJob(RecomputeJobDTO? job)
    {
        if (job is null || job.Id == Guid.Empty || !Enum.IsDefined((Contracts.RecomputeJobStatus)job.Status))
            throw new InvalidDataException("The statistics recompute job is invalid.");
        return new(job.Id, job.FromUtc, job.ToUtc, job.TransponderId, job.InstallationId, job.FacilityId,
            (Contracts.RecomputeJobTrigger)job.Trigger, job.CausationId, job.Note, job.RequestedByUserId,
            job.CreatedAtUtc, (Contracts.RecomputeJobStatus)job.Status, job.TotalTransponders,
            job.RemainingTransponders, job.FailingTransponders, job.LastError, job.CompletedAtUtc);
    }

    private static string? FirstValidationError(string? response)
    {
        if (string.IsNullOrWhiteSpace(response)) return null;
        try
        {
            using var document = JsonDocument.Parse(response);
            if (!document.RootElement.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Object) return null;
            foreach (var field in errors.EnumerateObject())
                if (field.Value.ValueKind == JsonValueKind.Array)
                    foreach (var message in field.Value.EnumerateArray())
                        if (message.ValueKind == JsonValueKind.String) return message.GetString();
        }
        catch (JsonException)
        {
        }
        return null;
    }

    private static async Task<TResult> Execute<TResult>(Func<Task<TResult>> action)
    {
        try
        {
            return await action();
        }
        catch (ApiException exception) when (exception.StatusCode is 400 or 401 or 403 or 404 or 409 or 422)
        {
            var detail = "The request could not be completed.";
            try
            {
                using var document = JsonDocument.Parse(exception.Response);
                if (document.RootElement.TryGetProperty("detail", out var property) && property.ValueKind == JsonValueKind.String)
                    detail = property.GetString() ?? detail;
            }
            catch (JsonException)
            {
            }
            throw new HttpRequestException(detail, exception, (HttpStatusCode)exception.StatusCode);
        }
    }
}