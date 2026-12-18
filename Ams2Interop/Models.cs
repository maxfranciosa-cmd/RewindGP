namespace Ams2Interop;

/// <summary>
/// AI/opponents configuration. Every property is nullable - null means "don't force," matching
/// the -1 sentinel convention AMS2 itself uses throughout.
/// </summary>
public sealed class OpponentsConfig
{
    public NumOpponentsType? NumOpponentsType { get; init; }
    public OpponentsTypeKind? OpponentsType { get; init; }
    public int? OpponentCount { get; init; }

    /// <summary>70-120. Values outside this range are rejected rather than silently clamped.</summary>
    public int? Skill { get; init; }

    /// <summary>0-200.</summary>
    public int? AiWetWeatherSkill { get; init; }

    public AiMistakeFrequency? AiMistakeFrequency { get; init; }
}

/// <summary>
/// Session/rules configuration. Every property is nullable - null means "don't force." See
/// Ams2Constants.Vm550Slot for the slot mapping.
/// </summary>
public sealed class SessionRulesConfig
{
    public OnOff? PrivateQualiSession { get; init; }
    public OnOff? MandatoryPitStop { get; init; }
    public StartType? RollingStart { get; init; }
    public OnOff? RefuellingAllowed { get; init; }
    public TimeProgression? TimeProgression { get; init; }
    public DateType? DateType { get; init; }
    public PitTyreCount? PitMinTyres { get; init; }

    /// <summary>The compulsory stop must switch tyre compound (waived on wet or intermediate tyres). AMS2 build 6B255D25 and later.</summary>
    public OnOff? MandatoryPitChangeCompound { get; init; }

    /// <summary>0-23.</summary>
    public int? StartHour { get; init; }

    /// <summary>Populates day/month/year. Only meaningful when DateType is Custom.</summary>
    public DateTime? RaceDate { get; init; }

    public DurationType? DurationType { get; init; }

    /// <summary>Laps if DurationType is LapBased, minutes if TimeBased.</summary>
    public int? DurationValue { get; init; }

    /// <summary>Race session's weather - see SessionWeatherConfig's doc comment.</summary>
    public SessionWeatherConfig? Weather { get; init; }

    /// <summary>
    /// Pit lane speed limit in km/h, 40-240 (the range the Rules &amp; Regulations page allows).
    /// Lives on the Rules object, not VM550 (see Ams2Constants.RulesSlot) - best-effort: when that
    /// object can't be found or doesn't look as expected, it's skipped without failing the call.
    /// </summary>
    public int? PitSpeedLimitKph { get; init; }

    /// <summary>The Full Course Yellow switch (not the scheduled FCY). Rules object, best-effort - see PitSpeedLimitKph.</summary>
    public OnOff? FullCourseYellow { get; init; }

    /// <summary>True when any setting of the Rules object is asked for.</summary>
    public bool HasRules => PitSpeedLimitKph != null || FullCourseYellow != null;
}

/// <summary>
/// Up to 4 weather slots for one session - CONFIRMED: count at Vm550Slot.WeatherSlotCount
/// (clamped 0-4), values at Vm550Slot.WeatherSlot1-4 in order. AMS2 itself repeats the last given
/// slot when fewer than 4 are supplied (its own documented behavior) - this library writes
/// exactly the slots you give it and lets AMS2 handle the repeat, rather than pre-filling the
/// remaining slots itself.
///
/// The historic-vs-custom weather mode is its own slot, Vm550Slot.WeatherType (28): ApplyWeather
/// writes 0 (custom) before the slots, or 2 (historic, with a count of 0) when HistoricalWeather
/// is set - mirroring RaceDate needing DateType=Custom. UNCONFIRMED / CONFLICTING: an older note
/// on Ams2Constants.Vm550Slot says slot 28 is always sent as the constant 12; which reading holds
/// needs in-game verification (see Vm550Slot.WeatherType). If slots write and verify but the
/// weather doesn't visibly change in-game, that's the first thing to suspect.
/// </summary>
public sealed class SessionWeatherConfig
{
    /// <summary>1-4 slots, in order. Null/empty = don't force (matches every other config's convention). More than 4 is rejected (reported via UnverifiedFields), not truncated.</summary>
    public IReadOnlyList<WeatherType>? Slots { get; init; }
    /// <summary>if true, slots are ignored and set to zero. otherwise, use the slots above. null = don't force.</summary>
    public bool? HistoricalWeather { get; init; }
}

/// <summary>
/// Practice or Qualifying session configuration - see Native/SessionVmResolver.cs's doc comment
/// for the background. Applied against that session's own separately-resolved VM pointer (NOT the
/// main VM550 SessionRulesConfig targets), reusing the same Vm550Slot numbers on the theory that
/// Practice1/Qualifying1 are structurally-identical VM550 instances.
/// </summary>
public sealed class PracticeQualifySessionConfig
{
    /// <summary>
    /// On/off. CONFIRMED: always writes three slots together as a group
    /// (Vm550Slot.SessionEnabled/SessionEnabledPaired1/2) rather than a single flag - see those
    /// constants' doc comments for the exact pattern this replicates.
    /// </summary>
    public OnOff? Enabled { get; init; }

    /// <summary>
    /// Minutes. Unlike the race session (SessionRulesConfig.DurationType/DurationValue), AMS2's
    /// Practice/Qualifying sessions are always time-based - there's no lap-based option for them -
    /// so there's no DurationType here; DurationTypeFlag (slot 7) is written as TimeBased(0)
    /// automatically whenever DurationValue is supplied.
    /// </summary>
    public int? DurationValue { get; init; }

    /// <summary>0-23. UNCONFIRMED whether this session's own VM has a meaningful Hour slot independent of the main VM550's.</summary>
    public int? StartHour { get; init; }

    /// <summary>This session's weather - see SessionWeatherConfig's doc comment.</summary>
    public SessionWeatherConfig? Weather { get; init; }
}

/// <summary>
/// AMS2's global tyre-wear / fuel-usage settings as stored (raw indices, 0-8) - what
/// Ams2RaceConfigurator.TryApplyWearMultipliers found before changing them, to be handed back to
/// TryRestoreWearSettings once the race is over.
/// </summary>
public readonly record struct WearSettingsSnapshot(int TyreWearIndex, int FuelUsageIndex)
{
    /// <summary>
    /// Where the settings block's player identity (its Country field) was when these values were
    /// read - the anchor the wear fields' offsets are derived from (see Native/SettingsBlockLayout.cs).
    /// TryRestoreWearSettings refuses to write if the layout now resolves elsewhere. Null on a
    /// snapshot built by hand: then the currently resolved layout is used.
    /// </summary>
    public int? LayoutAnchor { get; init; }
}

/// <summary>
/// The player's identity in AMS2's profile ("Edit info"): names, the three-letter handle shown on
/// the timing screens, and the nationality as AMS2's country id. Also what
/// Ams2RaceConfigurator.TryApplyPlayerIdentity found before changing it, for
/// TryRestorePlayerIdentity.
/// </summary>
public sealed record PlayerIdentity(string Forename, string Surname, string Handle, uint CountryId)
{
    /// <summary>The name the game shows, composed as it composes it.</summary>
    public string FullName => $"{Forename} {Surname}";

    /// <summary>
    /// The settings block offset of the Country field this identity was read at (see
    /// Native/SettingsBlockLayout.cs); TryRestorePlayerIdentity refuses to write if the layout now
    /// resolves elsewhere. Null on an identity built by the caller.
    /// </summary>
    public int? LayoutAnchor { get; init; }

    /// <summary>Same names, handle and nationality, whatever the LayoutAnchor.</summary>
    public bool SameValues(PlayerIdentity other) =>
        Forename == other.Forename && Surname == other.Surname && Handle == other.Handle && CountryId == other.CountryId;
}

/// <summary>
/// Result of an ApplyRaceConfigAsync call. A write that was attempted but didn't read back
/// correctly is reported, not silently ignored.
/// </summary>
public sealed class RaceConfigResult
{
    /// <summary>No errors, and nothing unverified except AdvisoryFields entries.</summary>
    public bool Success => Errors.Count == 0 && UnverifiedFields.All(u => AdvisoryFields.Contains(u.Field));

    /// <summary>
    /// Names of UnverifiedFields entries that are reported for diagnosis only and don't make the
    /// call unsuccessful - so far only the UNCONFIRMED sanity check after commit
    /// ("Commit result unverified", see CustomRaceWriter.CheckCommitResult).
    /// </summary>
    public IReadOnlyCollection<string> AdvisoryFields { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

    public IReadOnlyList<(string Field, int Wanted, int? Got)> UnverifiedFields { get; init; } =
        Array.Empty<(string, int, int?)>();

    /// <summary>
    /// A Custom Race object didn't have the layout this AMS2 version is expected to have (see
    /// Native/Ams2LayoutCheck.cs), so nothing was written to it - most likely an AMS2 update moved
    /// something. Callers should treat it like Ams2ResolvedOffsets.IsDegraded: the game version
    /// isn't recognised. The failing slots are listed in UnverifiedFields as "LayoutCheck(...)".
    /// </summary>
    public bool LayoutCheckFailed { get; init; }
}
