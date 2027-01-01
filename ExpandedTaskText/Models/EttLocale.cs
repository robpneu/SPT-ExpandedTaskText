namespace ExpandedTaskText.Models;

/// <summary>
///     Texts of one language. A text that is missing or null in the file keeps its English default.
/// </summary>
public record EttLocale
{
    public string RequiredForCollector { get; init => field = value ?? field; } = "This quest is required for Collector";
    public string NotRequiredForCollector { get; init => field = value ?? field; } = "This quest is not required for Collector";
    public string RequiredForLightkeeper { get; init => field = value ?? field; } = "This quest is required for Lightkeeper";
    public string NotRequiredForLightkeeper { get; init => field = value ?? field; } = "This quest is not required for Lightkeeper";
    public string RequiresKeys { get; init => field = value ?? field; } = "Requires Key(s):";
    public string NoKeysRequired { get; init => field = value ?? field; } = "No keys required.";
    public string KeyAlternativeSeparator { get; init => field = value ?? field; } = " or ";
    public string LeadsTo { get; init => field = value ?? field; } = "Leads to:";
    public string LeadsToNothing { get; init => field = value ?? field; } = "Leads to: Nothing";
    public string UnlockedOnFailure { get; init => field = value ?? field; } = "{0} (if this quest is failed)";
    public string CountsToward { get; init => field = value ?? field; } = "Counts toward unlocking:";
    public string GroupRequirement { get; init => field = value ?? field; } = "{0} (requires {1} from group)";
    public string RequiredMinDurability { get; init => field = value ?? field; } = "Required minimum gun durability: {0}";
    public string SoldByTrader { get; init => field = value ?? field; } = "Sold by {0} LL {1}";
    public string BarterOffer { get; init => field = value ?? field; } = "(barter)";
    public string OfferUnlockedBy { get; init => field = value ?? field; } = "(unlocked by {0})";
}
