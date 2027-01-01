using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ExpandedTaskText.Models;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Locales;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;


namespace ExpandedTaskText;

// Load as late as possible so custom quests and trader offers from other mods exist.
// int.MaxValue is also the default priority: mods that do not set one tie with this class and are
// then ordered by mod GUID, so those with a later GUID still run afterwards.
[Injectable(TypePriority = int.MaxValue)]
public class ExpandedTaskText(
        ISptLogger<ExpandedTaskText> logger,
        LocaleTable localeTable,
        TradersTable tradersTable,
        TemplateTable templateTable,
        LocaleService localeService,
        FileUtil fileUtil,
        JsonUtil jsonUtil
    ) : IOnLoad
{
    private const string LogPrefix = "[Expanded Task Text]";
    private const string English = "en";

    // Used whenever a translation has an invalid placeholder
    private static readonly EttLocale BuiltInLocale = new();

    private Dictionary<MongoId, QuestInfo> _questInfos = [];
    private Dictionary<MongoId, GunsmithInfo> _gunsmithInfos = [];
    private EttConfig _config = new();
    private string? _forcedLanguage;
    private Dictionary<string, EttLocale> _modLocales = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _englishLocales = [];

    // Quest -> quests that list it as a prerequisite. The value is true when only failing the quest unlocks them
    private Dictionary<MongoId, Dictionary<MongoId, bool>> _nextQuests = [];

    // Quest -> quests gated on a variable group it belongs to, and how many of the group they need
    private Dictionary<MongoId, Dictionary<MongoId, int>> _groupUnlocks = [];

    private Dictionary<MongoId, List<TraderOffer>> _traderOffersByTemplate = [];

    private sealed record TraderOffer(MongoId TraderId, int LoyaltyLevel, bool IsBarter, MongoId? UnlockedBy);

    private sealed record QuestTarget(Quest Quest, QuestInfo? Info, string DescriptionKey, bool UsesGlobalLocale);

    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();

        var questInfoText = await fileUtil.ReadFileAsync(Path.Combine(EttMetadata.ResourcesDirectory, "QuestInfo.json"), cancellationToken);
        _questInfos = (jsonUtil.Deserialize<List<QuestInfo>>(questInfoText) ?? []).ToDictionary(info => info.Id);

        var gunsmithText = await fileUtil.ReadFileAsync(Path.Combine(EttMetadata.ResourcesDirectory, "GunsmithInfo.json"), cancellationToken);
        _gunsmithInfos = jsonUtil.Deserialize<Dictionary<MongoId, GunsmithInfo>>(gunsmithText) ?? [];

        _config = await ReadUserFileAsync<EttConfig>(Path.Combine(EttMetadata.ResourcesDirectory, "EttConfig.json"), cancellationToken) ?? new EttConfig();

        await LoadModLocalesAsync(cancellationToken);
        _englishLocales = localeService.GetLocaleDb(English);
        _forcedLanguage = ResolveForcedLanguage();

        BuildQuestLookups();
        BuildTraderOffers();
        var updatedCount = UpdateAllTaskText();

        var loadedLangs = string.Join(", ", _modLocales.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        logger.Success($"{LogPrefix} Updated {updatedCount} quests (locales: {loadedLangs}) in {(sw.ElapsedMilliseconds / 1000f):F2} seconds.");
    }

    /// <summary>
    ///     Reads a file users are expected to edit. A broken one is reported and skipped, because an exception
    ///     here would stop the whole server from starting.
    /// </summary>
    private async Task<T?> ReadUserFileAsync<T>(string path, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return jsonUtil.Deserialize<T>(await fileUtil.ReadFileAsync(path, cancellationToken));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.Warning($"{LogPrefix} Could not read `{Path.GetFileName(path)}`, using defaults instead: {ex.Message}");
            return null;
        }
    }

    private async Task LoadModLocalesAsync(CancellationToken cancellationToken)
    {
        _modLocales = new Dictionary<string, EttLocale>(StringComparer.OrdinalIgnoreCase);
        var localesDir = Path.Combine(EttMetadata.ResourcesDirectory, "Locales");

        if (Directory.Exists(localesDir))
        {
            foreach (var filePath in Directory.GetFiles(localesDir, "*.json"))
            {
                var locale = await ReadUserFileAsync<EttLocale>(filePath, cancellationToken);
                if (locale is not null)
                {
                    _modLocales[Path.GetFileNameWithoutExtension(filePath)] = locale;
                }
            }
        }

        _modLocales.TryAdd(English, BuiltInLocale);
    }

    private string? ResolveForcedLanguage()
    {
        var language = _config.ForceLanguage?.Trim();
        if (string.IsNullOrEmpty(language))
        {
            return null;
        }

        if (localeTable.Global.ContainsKey(language))
        {
            return language;
        }

        logger.Warning($"{LogPrefix} Ignoring unknown ForceLanguage `{language}`. Valid values: {string.Join(", ", localeTable.Global.Keys.Order())}");
        return null;
    }

    private void BuildQuestLookups()
    {
        _nextQuests = [];
        _groupUnlocks = [];

        foreach (var (qid, quest) in templateTable.Quests)
        {
            // Some regular quests, such as Knock-Knock, are flagged as not displayed. QuestInfo.json tells them apart
            if (IsInternalQuest(quest) && !_questInfos.ContainsKey(qid))
            {
                continue;
            }

            foreach (var condition in quest.Conditions.AvailableForStart)
            {
                if (string.IsNullOrEmpty(condition.Target?.Item) || !MongoId.IsValidMongoId(condition.Target.Item))
                {
                    continue;
                }

                var targetId = new MongoId(condition.Target.Item);
                switch (condition.ConditionType)
                {
                    case "Quest":
                        AddNextQuest(targetId, qid, condition.Status);
                        break;
                    case "GlobalVariableValue" when condition is { CompareMethod: ">=", Value: >= 1 }:
                        AddGroupUnlock(targetId, qid, (int)condition.Value.Value);
                        break;
                }
            }
        }
    }

    private static bool IsInternalQuest(Quest quest)
    {
        return quest.IsStoryQuest == true || quest.NotDisplayedQuest == true;
    }

    private void AddNextQuest(MongoId prerequisiteId, MongoId nextQuestId, HashSet<QuestStatusEnum>? statuses)
    {
        if (!_nextQuests.TryGetValue(prerequisiteId, out var nextQuests))
        {
            nextQuests = [];
            _nextQuests[prerequisiteId] = nextQuests;
        }

        var onlyOnFailure = statuses is { Count: > 0 }
            && statuses.All(status => status is QuestStatusEnum.Fail or QuestStatusEnum.FailRestartable or QuestStatusEnum.MarkedAsFailed);

        nextQuests[nextQuestId] = onlyOnFailure && nextQuests.GetValueOrDefault(nextQuestId, true);
    }

    /// <summary>
    ///     SPT 5.0 gates many quests on a variable group. Each completed member quest raises the group's total,
    ///     and the gated quest opens once that total is high enough.
    /// </summary>
    private void AddGroupUnlock(MongoId groupId, MongoId gatedQuestId, int required)
    {
        if (!templateTable.QuestVariables.TryGetValue(groupId, out var group))
        {
            return;
        }

        foreach (var memberId in group.Quests.Keys)
        {
            if (memberId == gatedQuestId)
            {
                continue;
            }

            if (!_groupUnlocks.TryGetValue(memberId, out var unlocks))
            {
                unlocks = [];
                _groupUnlocks[memberId] = unlocks;
            }

            unlocks[gatedQuestId] = Math.Max(required, unlocks.GetValueOrDefault(gatedQuestId));
        }
    }

    private void BuildTraderOffers()
    {
        _traderOffersByTemplate = [];
        var moneyTemplates = Money.GetMoneyTpls();

        foreach (var (tid, trader) in tradersTable)
        {
            if (trader?.Assort?.Items is null || trader.Assort.LoyalLevelItems is null)
            {
                continue;
            }

            var unlockingQuests = new Dictionary<MongoId, MongoId>();
            foreach (var (offerId, questId) in trader.QuestAssort?.Values.SelectMany(offers => offers) ?? [])
            {
                unlockingQuests.TryAdd(offerId, questId);
            }

            foreach (var item in trader.Assort.Items)
            {
                if (!trader.Assort.LoyalLevelItems.TryGetValue(item.Id, out var loyaltyLevel))
                {
                    continue;
                }

                if (!_traderOffersByTemplate.TryGetValue(item.Template, out var offers))
                {
                    offers = [];
                    _traderOffersByTemplate[item.Template] = offers;
                }

                var payment = trader.Assort.BarterScheme?.GetValueOrDefault(item.Id)?.FirstOrDefault();
                var offer = new TraderOffer(
                    tid,
                    loyaltyLevel,
                    payment?.Any(cost => !moneyTemplates.Contains(cost.Template)) ?? false,
                    unlockingQuests.TryGetValue(item.Id, out var unlockedBy) ? unlockedBy : (MongoId?)null);

                if (!offers.Contains(offer))
                {
                    offers.Add(offer);
                }
            }
        }
    }

    private int UpdateAllTaskText()
    {
        var targets = GetQuestTargets();
        var languages = targets
            .SelectMany(target => target.Quest.Localization?.Keys ?? Enumerable.Empty<string>())
            .Concat(localeTable.Global.Keys)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // The server caches every locale it reads. Only keep the ones it is going to need anyway
        var localesToKeep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { English, localeService.GetDesiredGameLocale() };
        if (_forcedLanguage is not null)
        {
            localesToKeep.Add(_forcedLanguage);
        }

        foreach (var language in languages)
        {
            var textLanguage = _forcedLanguage ?? language;
            var modLocale = _modLocales.GetValueOrDefault(textLanguage) ?? _modLocales[English];
            var gameLocales = localeService.GetLocaleDb(textLanguage);
            var globalTexts = new Dictionary<string, string>();

            foreach (var target in targets)
            {
                if (target.UsesGlobalLocale)
                {
                    globalTexts[target.DescriptionKey] = BuildInfoText(target, modLocale, textLanguage, gameLocales);
                }
                else if (target.Quest.Localization!.TryGetValue(language, out var questTexts)
                    && questTexts.TryGetValue(target.DescriptionKey, out var lore))
                {
                    questTexts[target.DescriptionKey] = CombineWithLore(BuildInfoText(target, modLocale, textLanguage, gameLocales), lore);
                }
            }

            if (!localeTable.Global.TryGetValue(language, out var globalLocale))
            {
                continue;
            }

            if (globalTexts.Count > 0)
            {
                var englishLocales = _englishLocales;
                globalLocale.AddTransformer(data =>
                {
                    foreach (var (key, infoText) in globalTexts)
                    {
                        if (data is not null && (data.TryGetValue(key, out var lore) || englishLocales.TryGetValue(key, out lore)))
                        {
                            data[key] = CombineWithLore(infoText, lore);
                        }
                    }

                    return data;
                });
            }

            if (!localesToKeep.Contains(language))
            {
                globalLocale.Clear();
            }
        }

        return targets.Count;
    }

    private List<QuestTarget> GetQuestTargets()
    {
        var targets = new List<QuestTarget>();

        foreach (var (qid, quest) in templateTable.Quests)
        {
            var info = _questInfos.GetValueOrDefault(qid);

            // Quests missing from QuestInfo.json come from other mods, or are internal to the game
            if (info is null && (IsInternalQuest(quest) || string.IsNullOrWhiteSpace(GetQuestName(qid, English, _englishLocales))))
            {
                continue;
            }

            var descriptionKey = string.IsNullOrEmpty(quest.Description) ? $"{qid} description" : quest.Description;

            // Custom quests usually keep their text in the global locale
            var usesGlobalLocale = quest.Localization?.Values.Any(texts => texts.ContainsKey(descriptionKey)) != true;
            if (usesGlobalLocale && !_englishLocales.ContainsKey(descriptionKey))
            {
                continue;
            }

            targets.Add(new QuestTarget(quest, info, descriptionKey, usesGlobalLocale));
        }

        return targets;
    }

    private string CombineWithLore(string infoText, string lore)
    {
        if (!_config.DisplayAfterLore)
        {
            return $"{infoText}\n\n{lore}";
        }

        return string.IsNullOrEmpty(lore) ? infoText : $"{lore}\n\n{infoText}";
    }

    private string BuildInfoText(QuestTarget target, EttLocale modLocale, string language, Dictionary<string, string> locales)
    {
        var (quest, info, _, _) = target;
        var sections = new List<string>();

        // Collector, Lightkeeper and key data only exists for the quests in QuestInfo.json
        if (info is not null)
        {
            sections.Add(string.Join('\n',
                info.KappaRequired ? modLocale.RequiredForCollector : modLocale.NotRequiredForCollector,
                info.LightkeeperRequired ? modLocale.RequiredForLightkeeper : modLocale.NotRequiredForLightkeeper,
                GetKeyInfoForQuest(info, modLocale, locales)));
        }

        sections.Add(GetNextQuests(quest.Id, modLocale, language, locales));

        if (_gunsmithInfos.TryGetValue(quest.Id, out var gunsmithInfo))
        {
            sections.Add(GetGunsmithPartsList(quest, gunsmithInfo, modLocale, language, locales));
        }

        return string.Join("\n\n", sections);
    }

    private string GetNextQuests(MongoId questId, EttLocale modLocale, string language, Dictionary<string, string> locales)
    {
        var nextQuests = _nextQuests.GetValueOrDefault(questId) ?? [];
        var directEntries = new List<string>();
        foreach (var (nextQuestId, onlyOnFailure) in nextQuests)
        {
            var name = GetQuestName(nextQuestId, language, locales);
            if (!string.IsNullOrWhiteSpace(name))
            {
                directEntries.Add(onlyOnFailure
                    ? SafeFormat(modLocale.UnlockedOnFailure, BuiltInLocale.UnlockedOnFailure, name)
                    : name);
            }
        }

        var groupEntries = new List<string>();
        foreach (var (gatedQuestId, required) in _groupUnlocks.GetValueOrDefault(questId) ?? [])
        {
            var name = GetQuestName(gatedQuestId, language, locales);
            if (!nextQuests.ContainsKey(gatedQuestId) && !string.IsNullOrWhiteSpace(name))
            {
                groupEntries.Add(SafeFormat(modLocale.GroupRequirement, BuiltInLocale.GroupRequirement, name, required));
            }
        }

        var sections = new List<string>();
        if (directEntries.Count > 0)
        {
            sections.Add(modLocale.LeadsTo + FormatEntries(directEntries));
        }

        if (groupEntries.Count > 0)
        {
            sections.Add(modLocale.CountsToward + FormatEntries(groupEntries));
        }

        return sections.Count > 0 ? string.Join("\n\n", sections) : modLocale.LeadsToNothing;
    }

    private string GetKeyInfoForQuest(QuestInfo info, EttLocale modLocale, Dictionary<string, string> locales)
    {
        var entries = new List<string>();

        // Every group is required, any key of a group will do
        foreach (var keyGroup in info.QuestObjectives.SelectMany(objective => objective.RequiredKeys ?? []))
        {
            var keyNames = (keyGroup ?? [])
                .Select(key => GetLocale($"{key.Id} Name", locales) is { Length: > 0 } name ? name : key.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct();

            var entry = string.Join(modLocale.KeyAlternativeSeparator, keyNames);
            if (entry.Length > 0)
            {
                entries.Add(entry);
            }
        }

        return entries.Count > 0
            ? modLocale.RequiresKeys + FormatEntries(entries)
            : modLocale.NoKeysRequired;
    }

    private string GetGunsmithPartsList(Quest quest, GunsmithInfo info, EttLocale modLocale, string language, Dictionary<string, string> locales)
    {
        var minDurability = 60;
        foreach (var condition in quest.Conditions.AvailableForFinish)
        {
            if (condition.ConditionType == "WeaponAssembly" && condition.Durability is not null)
            {
                minDurability = Math.Max(minDurability, (int)Math.Round(condition.Durability.Value));
            }
        }

        var sb = new StringBuilder();
        sb.Append(SafeFormat(modLocale.RequiredMinDurability, BuiltInLocale.RequiredMinDurability, minDurability));

        foreach (var partId in info.RequiredParts)
        {
            sb.Append($"\n{GetLocale($"{partId} Name", locales)}");

            foreach (var offer in _traderOffersByTemplate.GetValueOrDefault(partId) ?? [])
            {
                var traderName = GetLocale($"{offer.TraderId} Nickname", locales);
                if (string.IsNullOrWhiteSpace(traderName))
                {
                    continue;
                }

                sb.Append("\n\t");
                sb.Append(SafeFormat(modLocale.SoldByTrader, BuiltInLocale.SoldByTrader, traderName, offer.LoyaltyLevel));

                if (offer.IsBarter)
                {
                    sb.Append($" {modLocale.BarterOffer}");
                }

                if (offer.UnlockedBy is { } unlockedBy
                    && GetQuestName(unlockedBy, language, locales) is { Length: > 0 } questName)
                {
                    sb.Append($" {SafeFormat(modLocale.OfferUnlockedBy, BuiltInLocale.OfferUnlockedBy, questName)}");
                }
            }
        }

        return sb.ToString();
    }

    private static string FormatEntries(IEnumerable<string> entries)
    {
        return string.Join(", ", entries.Distinct().Select(entry => $"\n\t{entry}"));
    }

    private static string SafeFormat(string format, string fallbackFormat, params object[] args)
    {
        try
        {
            return string.Format(format, args);
        }
        catch (FormatException)
        {
            return string.Format(fallbackFormat, args);
        }
    }

    /// <summary>
    ///     SPT's quests carry their own text, custom quests usually use the global locale
    /// </summary>
    private string GetQuestName(MongoId questId, string language, Dictionary<string, string> locales)
    {
        if (templateTable.Quests.TryGetValue(questId, out var quest)
            && (quest.Localization?.TryGetValue(language, out var texts) ?? false)
            && texts.TryGetValue(quest.Name, out var name)
            && !string.IsNullOrWhiteSpace(name))
        {
            return name.Trim();
        }

        return GetLocale($"{questId} name", locales).Trim();
    }

    private string GetLocale(string key, Dictionary<string, string> locales)
    {
        if (locales.TryGetValue(key, out var text) && !string.IsNullOrEmpty(text))
        {
            return text;
        }

        return _englishLocales.GetValueOrDefault(key) ?? string.Empty;
    }
}
