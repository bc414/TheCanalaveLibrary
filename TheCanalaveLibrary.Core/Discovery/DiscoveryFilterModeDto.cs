namespace TheCanalaveLibrary.Core;

/// <summary>
/// One search mode's section of the §8.7 override matrix (WU-DiscoveryOverrideUI). Returned by
/// <see cref="IDiscoveryFilterSettingsService.GetMyMatrixAsync"/> — one instance per mode of
/// <c>ServerDiscoveryFilterSettingsService.ConsumedModes</c>, the <see cref="SiteSearchModes"/> a page
/// passes to <see cref="IDiscoveryDefaultsReadService.GetDefaultExcludedInteractionsAsync"/>. The
/// others are deliberately omitted: an editable row that changes nothing is exactly the inert-setting
/// bug class this feature exists to close. A page that starts to read another mode's defaults adds it
/// to that list.
/// </summary>
public record DiscoveryFilterModeDto(
    string SearchModeKey,
    string ModeDisplayName,
    IReadOnlyList<DiscoveryFilterRowDto> Rows);
