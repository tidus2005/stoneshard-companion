using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoneshardCompanion;

internal sealed class NullableFiniteDoubleConverter : JsonConverter<double>
{
    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return 0;
        if (reader.TokenType == JsonTokenType.Number)
            return reader.TryGetDouble(out double value) && double.IsFinite(value) ? value : 0;
        if (reader.TokenType == JsonTokenType.String)
        {
            string? text = reader.GetString();
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed)
                ? parsed
                : 0;
        }
        throw new JsonException($"Unexpected token {reader.TokenType} when reading finite number.");
    }

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(double.IsFinite(value) ? value : 0);
}

public sealed record EnchantAffixInfo(
    string Key,
    string Name,
    string SlotType,
    bool Rare,
    double BaseValue,
    string Unit,
    string Category)
{
    public string MagnitudeHint => $"{(BaseValue > 0 ? "+" : "")}{BaseValue.ToString("0.##", CultureInfo.InvariantCulture)}{Unit}";
    public string PoolLabel => Rare ? "稀有词条池 (50%)" : "常规词条池 (50%)";
    public string Display => $"{Name} ({MagnitudeHint})";
    public bool MatchesMetatype(string? metatype) =>
        string.Equals(SlotType, "All", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(SlotType, metatype, StringComparison.OrdinalIgnoreCase);
}

public sealed record LiveEnchantItem(
    int Id,
    string Name = "",
    string Key = "",
    bool Equipped = false,
    string Metatype = "",
    int Quality = 1,
    string CurrentAffix = "",
    string CurrentSuffix = "",
    [property: JsonConverter(typeof(NullableFiniteDoubleConverter))] double CurrentValue = 0,
    bool Eligible = false,
    string Reason = "",
    string[]? LegalAffixes = null)
{
    public string[] ResolvedLegalAffixes => LegalAffixes ?? [];
    public bool IsBlueRare => Quality == 3;
    public bool IsUncommon => Quality == 2;
    public bool IsCommon => Quality == 1;
    public string CleanName => StatMechanics.CleanLabel(Name);
    public string MetatypeLabel => Metatype switch
    {
        "Weapon" => "武器",
        "Armor" => "护甲",
        _ => string.IsNullOrWhiteSpace(Metatype) ? "装备" : Metatype
    };
    public string QualityLabel => Quality switch
    {
        1 => "普通",
        2 => "精良",
        3 => "稀有（蓝装）",
        6 => "独特",
        _ => $"品质 {Quality}"
    };
}

public sealed record LiveEnchantSnapshot(
    string Token,
    bool SafePlace,
    string Place,
    int Scrolls,
    int Cost,
    bool Locked,
    LiveEnchantItem[] Items);

public sealed record EnchantRequest(int ItemId, string TargetAffix)
{
    public string Payload(LiveEnchantSnapshot snapshot)
    {
        LiveEnchant.Validate(snapshot, this);
        return $"{snapshot.Token}|{ItemId}|{TargetAffix}";
    }
}

public sealed record EnchantApplyResponse(
    bool Ok,
    bool Mutated = false,
    int ItemId = 0,
    string Name = "",
    string Affix = "",
    string Suffix = "",
    [property: JsonConverter(typeof(NullableFiniteDoubleConverter))] double Value = 0,
    int Tries = 0,
    int ScrollsRemaining = 0,
    string? Error = null);

public static class LiveEnchant
{
    public const int DefaultScrollCost = 2;

    // Verified 0.9.4.25 vanilla enchanting pool: 45 unique keys
    // Weapon: 8 common + 18 rare = 26 (25 Weapon + 1 All)
    // Armor: 16 common + 4 rare = 20 (19 Armor + 1 All)
    // Shared ("All"): Block_Power (common)
    public static readonly EnchantAffixInfo[] Affixes =
    [
        // Weapon Common (8, including shared Block_Power)
        new("PRR", "格挡几率", "Weapon", false, 3, "%", "基础攻防"),
        new("Block_Power", "格挡能量", "All", false, 3, "", "基础攻防"),
        new("CTA", "反击率", "Weapon", false, 3, "%", "基础攻防"),
        new("Hit_Chance", "命中率", "Weapon", false, 2, "%", "基础攻防"),
        new("CRT", "暴击率", "Weapon", false, 3, "%", "基础攻防"),
        new("CRTD", "暴击伤害", "Weapon", false, 8, "%", "基础攻防"),
        new("FMB", "失手率", "Weapon", false, -2, "%", "基础攻防"),
        new("Armor_Piercing", "护甲穿透", "Weapon", false, 4, "%", "基础攻防"),

        // Weapon Rare (18)
        new("Lifesteal", "生命汲取", "Weapon", true, 5, "%", "续航汲取"),
        new("Manasteal", "能量汲取", "Weapon", true, 5, "%", "续航汲取"),
        new("Weapon_Damage", "武器伤害", "Weapon", true, 4, "%", "输出强化"),
        new("Armor_Damage", "护甲伤害", "Weapon", true, 10, "%", "输出强化"),
        new("Bodypart_Damage", "部位伤害", "Weapon", true, 10, "%", "输出强化"),
        new("Bleeding_Chance", "流血几率", "Weapon", true, 5, "%", "控制与异常"),
        new("Daze_Chance", "晕眩几率", "Weapon", true, 5, "%", "控制与异常"),
        new("Stun_Chance", "眩晕几率", "Weapon", true, 5, "%", "控制与异常"),
        new("Knockback_Chance", "击退几率", "Weapon", true, 5, "%", "控制与异常"),
        new("Fire_Damage", "火焰伤害", "Weapon", true, 1, "", "元素附伤"),
        new("Frost_Damage", "冰霜伤害", "Weapon", true, 1, "", "元素附伤"),
        new("Poison_Damage", "毒素伤害", "Weapon", true, 1, "", "元素附伤"),
        new("Shock_Damage", "电击伤害", "Weapon", true, 1, "", "元素附伤"),
        new("Caustic_Damage", "腐蚀伤害", "Weapon", true, 1, "", "元素附伤"),
        new("Magic_Power", "法术强度", "Weapon", true, 4, "%", "法术与冷却"),
        new("Skills_Energy_Cost", "技能能耗", "Weapon", true, -4, "%", "法术与冷却"),
        new("Spells_Energy_Cost", "法术能耗", "Weapon", true, -4, "%", "法术与冷却"),
        new("Cooldown_Reduction", "冷却缩减", "Weapon", true, -4, "%", "法术与冷却"),

        // Armor Common (15 armor-only + Block_Power above = 16)
        new("EVS", "闪避率", "Armor", false, 2, "%", "防御机动"),
        new("Fortitude", "坚韧", "Armor", false, 5, "%", "防御机动"),
        new("Healing_Received", "受到的治疗", "Armor", false, 10, "%", "防御机动"),
        new("Physical_Resistance", "物理抗性", "Armor", false, 3, "%", "综合抗性"),
        new("Nature_Resistance", "自然抗性", "Armor", false, 5, "%", "综合抗性"),
        new("Magic_Resistance", "魔法抗性", "Armor", false, 5, "%", "综合抗性"),
        new("Pain_Resistance", "疼痛抗性", "Armor", false, 5, "%", "状态抗性"),
        new("Slashing_Resistance", "斩击抗性", "Armor", false, 8, "%", "物理抗性"),
        new("Piercing_Resistance", "穿刺抗性", "Armor", false, 8, "%", "物理抗性"),
        new("Blunt_Resistance", "钝击抗性", "Armor", false, 8, "%", "物理抗性"),
        new("Rending_Resistance", "撕裂抗性", "Armor", false, 8, "%", "物理抗性"),
        new("Unholy_Resistance", "邪恶抗性", "Armor", false, 8, "%", "元素与邪恶"),
        new("Stun_Resistance", "眩晕抗性", "Armor", false, 8, "%", "状态抗性"),
        new("Knockback_Resistance", "击退抗性", "Armor", false, 8, "%", "状态抗性"),
        new("Bleeding_Resistance", "流血抗性", "Armor", false, 8, "%", "状态抗性"),

        // Armor Rare (4)
        new("HP", "生命上限", "Armor", true, 3, "", "生命与精力"),
        new("MP", "精力上限", "Armor", true, 3, "", "生命与精力"),
        new("Health_Restoration", "生命恢复", "Armor", true, 4, "%", "生命与精力"),
        new("MP_Restoration", "能量恢复", "Armor", true, 2, "%", "生命与精力")
    ];

    public static readonly IReadOnlyDictionary<string, EnchantAffixInfo> AffixByKey =
        Affixes.ToDictionary(a => a.Key, StringComparer.Ordinal);

    public static EnchantAffixInfo? FindAffix(string? key) =>
        string.IsNullOrWhiteSpace(key) ? null : AffixByKey.GetValueOrDefault(key);

    public static string AffixDisplayName(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "无附魔";
        if (AffixByKey.TryGetValue(key, out var info)) return info.Name;
        var stat = StatsCatalog.All.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
        return stat?.Name ?? key;
    }

    public static string FormatCurrentAffix(string? key, double value, string? suffix = null)
    {
        if (string.IsNullOrWhiteSpace(key)) return "暂无附魔";
        string name = AffixDisplayName(key);
        string unit = AffixByKey.TryGetValue(key, out var info)
            ? info.Unit
            : (StatsCatalog.All.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase))?.Unit ?? "");
        string val = double.IsFinite(value) && value != 0
            ? $" {(value > 0 ? "+" : "")}{value.ToString("0.##", CultureInfo.InvariantCulture)}{unit}"
            : "";
        string cleanSuffix = StatMechanics.CleanLabel(suffix ?? "");
        return string.IsNullOrWhiteSpace(cleanSuffix) ? $"{name}{val}" : $"{name}{val}（{cleanSuffix}）";
    }

    public static IReadOnlyList<EnchantAffixInfo> PoolForMetatype(string metatype, bool? rare = null) =>
        Affixes.Where(a => a.MatchesMetatype(metatype) && (rare is null || a.Rare == rare.Value)).ToArray();

    public static double VanillaRollChancePercent(string metatype, bool rare)
    {
        int poolCount = Affixes.Count(a => a.MatchesMetatype(metatype) && a.Rare == rare);
        return poolCount > 0 ? 50.0 / poolCount : 0;
    }

    public static bool EnchantUiClear(uint flags) => (flags & ~8u) == 0;

    public static string? BlueItemWarning(LiveEnchantItem? item) =>
        item is { IsBlueRare: true }
            ? "⚠ 蓝装覆盖警告：所选装备为蓝色稀有装备。按照原版附魔卷轴机制，定向附魔会将其覆盖为绿色精良单词条装备，原有蓝色词条与附加属性将被替换！"
            : null;

    public static LiveEnchantSnapshot Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new IOException("未读到附魔台数据，请进入游戏地图后重试。");

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new IOException("附魔台返回格式异常。");

        if (doc.RootElement.TryGetProperty("error", out var errorProp) && errorProp.ValueKind == JsonValueKind.String)
        {
            string message = errorProp.GetString() ?? "";
            if (!string.IsNullOrWhiteSpace(message))
                throw new IOException(message);
        }

        LiveEnchantSnapshot raw;
        try
        {
            raw = JsonSerializer.Deserialize<LiveEnchantSnapshot>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new IOException("未读到可附魔装备列表。");
        }
        catch (JsonException e)
        {
            throw new IOException("附魔台数据解析失败，请刷新重试或确认助手与游戏组件版本一致。", e);
        }

        if (!Regex.IsMatch(raw.Token ?? "", "^[0-9a-f]{16}$") || raw.Scrolls < 0 || raw.Cost < 1 || raw.Cost > 10 || raw.Items is null)
            throw new IOException("附魔快照数据不完整，请确认使用新版助手组件（v27）。");

        var seenIds = new HashSet<int>();
        var normalized = new LiveEnchantItem[raw.Items.Length];
        for (int i = 0; i < raw.Items.Length; i++)
        {
            var item = raw.Items[i] ?? throw new IOException("装备条目为空。");
            if (item.Id <= 0 || !seenIds.Add(item.Id) || string.IsNullOrWhiteSpace(item.Key))
                throw new IOException("装备标识异常，请刷新后重试。");
            string[] legal = (item.LegalAffixes ?? [])
                .Where(k => !string.IsNullOrWhiteSpace(k) && FodderPolicy.ValidKey(k))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            normalized[i] = item with
            {
                Name = item.Name ?? item.Key,
                Metatype = item.Metatype ?? "",
                CurrentAffix = item.CurrentAffix ?? "",
                CurrentSuffix = item.CurrentSuffix ?? "",
                CurrentValue = double.IsFinite(item.CurrentValue) ? item.CurrentValue : 0,
                Reason = item.Reason ?? "",
                LegalAffixes = legal
            };
        }

        return raw with
        {
            Place = raw.Place ?? "",
            Items = normalized
        };
    }

    public static EnchantApplyResponse? ParseApplyResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var parsed = JsonSerializer.Deserialize<EnchantApplyResponse>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return parsed is null ? null : parsed with
            {
                Name = parsed.Name ?? "",
                Affix = parsed.Affix ?? "",
                Suffix = parsed.Suffix ?? "",
                Value = double.IsFinite(parsed.Value) ? parsed.Value : 0
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void Validate(LiveEnchantSnapshot snapshot, EnchantRequest request)
    {
        if (snapshot.Locked)
            throw new IOException("本次游戏会话的定向附魔因上次异常已锁定。请先退出游戏并核对存档或保险备份，勿重复操作。");
        if (!snapshot.SafePlace)
            throw new IOException("请回到城镇或马车营地再使用定向附魔台。");
        if (snapshot.Scrolls < snapshot.Cost)
            throw new IOException($"I 主背包附魔卷轴不足：当前 {snapshot.Scrolls} 张，定向附魔需消耗 {snapshot.Cost} 张。仅有 1 张卷轴时可使用下方「附魔前快速快照」手动 SL。");
        var item = snapshot.Items.SingleOrDefault(x => x.Id == request.ItemId);
        if (item is null)
            throw new IOException("未找到所选装备，请点击刷新后重试。");
        if (!item.Eligible)
            throw new IOException(string.IsNullOrWhiteSpace(item.Reason) ? "当前装备不符合原版附魔条件。" : item.Reason);
        if (!FodderPolicy.ValidKey(request.TargetAffix))
            throw new IOException("目标词条标识无效。");
        if (!item.ResolvedLegalAffixes.Contains(request.TargetAffix, StringComparer.Ordinal))
            throw new IOException($"词条「{AffixDisplayName(request.TargetAffix)}」不在「{item.CleanName}」的原版合法附魔池内。");
    }

    public static void Verify(
        LiveEnchantSnapshot before,
        LiveEnchantSnapshot after,
        EnchantRequest request,
        EnchantApplyResponse? response = null)
    {
        Validate(before, request);
        if (after.Locked)
            throw new IOException("附魔后组件进入异常锁定状态，请先核对当前装备与保险备份。");
        int expectedScrolls = before.Scrolls - before.Cost;
        if (after.Scrolls != expectedScrolls)
            throw new IOException($"附魔卷轴消耗不符合预期（附魔前 {before.Scrolls}，附魔后 {after.Scrolls}，预期 {expectedScrolls}）。请勿重复操作。");

        var afterItem = after.Items.SingleOrDefault(x => x.Id == request.ItemId);
        if (afterItem is null)
            throw new IOException("附魔后未在物品栏找到目标装备，请立即核对存档与保险备份。");
        if (!string.Equals(afterItem.CurrentAffix, request.TargetAffix, StringComparison.Ordinal))
            throw new IOException($"装备词条未按预期更新（期望 {AffixDisplayName(request.TargetAffix)}，实际 {AffixDisplayName(afterItem.CurrentAffix)}）。请勿重复操作。");
        if (afterItem.Quality != 2)
            throw new IOException($"装备附魔品质异常（预期精良品质 2，实际 {afterItem.Quality}）。请核对保险备份。");

        if (response is not null)
        {
            if (!response.Ok || response.ItemId != request.ItemId ||
                !string.Equals(response.Affix, request.TargetAffix, StringComparison.Ordinal) ||
                response.ScrollsRemaining != expectedScrolls)
            {
                throw new IOException("定向附魔回执与当前装备快照不一致，请先核对存档。");
            }
        }
    }
}

// Per-session transaction lock in %LOCALAPPDATA%\StoneshardCompanion\Locks\.
// Keeps a persistent pending entry on error 26 / unverified post-mutation anomalies
// so a lost acknowledgement or assistant restart never double-consumes scrolls.
public sealed class EnchantJournal(string path)
{
    public sealed record Entry(
        bool Pending,
        string Stage,
        string Backup,
        int ItemId,
        string ItemName,
        string TargetAffix,
        int ScrollsBefore,
        int Cost,
        int? ScrollsAfter = null,
        string? AppliedAffix = null,
        double? AppliedValue = null,
        int? Tries = null,
        string? Error = null);

    public static string ForSession(string sessionKey) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "StoneshardCompanion",
            "Locks",
            $"enchant-{sessionKey}.journal.json");

    public Entry? ReadPending()
    {
        if (!File.Exists(path)) return null;
        Entry entry;
        try
        {
            entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path))
                ?? throw new IOException("定向附魔事务记录为空。");
        }
        catch (JsonException e)
        {
            throw new IOException("上次定向附魔记录损坏，为防止重复消耗附魔卷轴，暂不允许再次附魔。", e);
        }
        return entry.Pending ? entry : null;
    }

    public void RequireClear()
    {
        var pending = ReadPending();
        if (pending is not null)
        {
            throw new IOException(
                $"上次定向附魔（{pending.ItemName} → {LiveEnchant.AffixDisplayName(pending.TargetAffix)}）已提交但尚未完成核验，本次已阻止重复执行。\n请先退出游戏并检查存档，或从保险备份恢复：\n{pending.Backup}");
        }
    }

    public void Write(Entry entry)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(entry, new JsonSerializerOptions { WriteIndented = true });
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public void Release()
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
