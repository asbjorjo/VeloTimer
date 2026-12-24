using VeloTime.Module.Displays.Interface;

namespace VeloTime.Module.Displays.Model;

/// <summary>An info screen bound to one facility: header, footer and an ordered list of pages.</summary>
public sealed class Display
{
    public Guid Id { get; set; }
    public Guid FacilityId { get; set; }
    public required string Slug { get; set; }
    public required string Name { get; set; }
    public bool IsEnabled { get; set; }
    public DisplayTheme Theme { get; set; } = DisplayTheme.Dark;
    public DisplayLanguage Language { get; set; } = DisplayLanguage.NorwegianBokmal;
    /// <summary>IANA id used to resolve periods; removed when facilities carry a time zone (#206).</summary>
    public string TimeZone { get; set; } = DisplayLimits.DefaultTimeZone;
    public int SeasonStartMonth { get; set; } = DisplayLimits.DefaultSeasonStartMonth;
    public int SeasonEndMonth { get; set; } = DisplayLimits.DefaultSeasonEndMonth;
    public int RefreshSeconds { get; set; } = DisplayLimits.DefaultRefreshSeconds;
    public DisplayHeader Header { get; set; } = new();
    public DisplayFooter Footer { get; set; } = new();
    /// <summary>Optimistic concurrency token; incremented on every save.</summary>
    public long Version { get; set; } = 1;
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }

    public List<DisplayPage> Pages { get; set; } = [];
    public List<DisplayAssetUse> AssetUses { get; set; } = [];
}

/// <summary>Who may open the info screens of one facility. No row, or no networks and no key: everyone.</summary>
public sealed class FacilityScreenAccess
{
    public Guid FacilityId { get; set; }
    /// <summary>Normalised public addresses and CIDR ranges (<see cref="DisplayNetworks"/>).</summary>
    public string[] Networks { get; set; } = [];
    /// <summary>The secret at the end of screen links; null when the secret link is off.</summary>
    public string? Key { get; set; }
    /// <summary>Optimistic concurrency token; incremented on every save.</summary>
    public long Version { get; set; } = 1;
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>Owned JSON column.</summary>
public sealed class DisplayHeader
{
    public bool Enabled { get; set; } = true;
    public Guid? LeftAssetId { get; set; }
    public string? Title { get; set; }
    public Guid? TitleAssetId { get; set; }
    public string? Subtitle { get; set; }
    public Guid? RightAssetId { get; set; }
    public bool ShowClock { get; set; }
    /// <summary>Null (rows saved before the setting existed) reads as standard.</summary>
    public DisplayBarStyle? Style { get; set; }
}

/// <summary>Owned JSON column.</summary>
public sealed class DisplayFooter
{
    public bool Enabled { get; set; } = true;
    public string? Text { get; set; }
    public List<Guid> SponsorAssetIds { get; set; } = [];
    public bool ShowUpdatedTime { get; set; } = true;
    public bool ShowVeloTimeMark { get; set; } = true;
    /// <summary>Null (rows saved before the setting existed) reads as standard.</summary>
    public DisplayBarStyle? Style { get; set; }
    /// <summary>Show the facility's notices in the footer. Null (rows saved before the setting existed) reads as on.</summary>
    public bool? ShowNotices { get; set; }
}

public sealed class DisplayPage
{
    public Guid Id { get; set; }
    public Guid DisplayId { get; set; }
    public int Order { get; set; }
    public string? Title { get; set; }
    public int DurationSeconds { get; set; }
    public DisplayPageLayout Layout { get; set; }
    public List<DisplayPanel> Panels { get; set; } = [];
}

public sealed class DisplayPanel
{
    public Guid Id { get; set; }
    public Guid PageId { get; set; }
    public int Slot { get; set; }
    public DisplayPanelKind Kind { get; set; }
    public string? Title { get; set; }
    /// <summary>Kind-specific settings as jsonb (the normalised DisplayPanelSettingsDTO).</summary>
    public required string Settings { get; set; }
}

/// <summary>An uploaded image, stored in PostgreSQL. Bytes are immutable per id; only Name changes.</summary>
public sealed class DisplayAsset
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Bytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Lowercase hex SHA-256 of Bytes; the ETag.</summary>
    public required string Sha256 { get; set; }
    public DateTimeOffset UploadedAtUtc { get; set; }
}

/// <summary>
/// Derived index of the assets a display references, rewritten on every save. Its restricting foreign key to the
/// asset makes deleting an asset in use fail even under a concurrent save.
/// </summary>
public sealed class DisplayAssetUse
{
    public Guid DisplayId { get; set; }
    public Guid AssetId { get; set; }
}
