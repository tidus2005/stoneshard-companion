using StoneshardCompanion;
using System.Text.Json;

internal static class LiveEnchantChecks
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string name) { checks++; if (!ok) throw new Exception("LiveEnchant check failed: " + name); }
        void Reject(Action action, string name)
        {
            bool rejected = false;
            try { action(); }
            catch (IOException) { rejected = true; }
            Check(rejected, "rejected: " + name);
        }

        // 1. Exact 45 vanilla affix keys matching protocol v27 contract (#23)
        string[] expectedWeaponCommon = ["PRR", "Block_Power", "CTA", "Hit_Chance", "CRT", "CRTD", "FMB", "Armor_Piercing"];
        string[] expectedWeaponRare = ["Lifesteal", "Manasteal", "Bleeding_Chance", "Daze_Chance", "Stun_Chance", "Knockback_Chance", "Fire_Damage", "Frost_Damage", "Poison_Damage", "Shock_Damage", "Caustic_Damage", "Weapon_Damage", "Armor_Damage", "Bodypart_Damage", "Magic_Power", "Skills_Energy_Cost", "Spells_Energy_Cost", "Cooldown_Reduction"];
        string[] expectedArmorCommon = ["Block_Power", "EVS", "Fortitude", "Healing_Received", "Slashing_Resistance", "Piercing_Resistance", "Blunt_Resistance", "Rending_Resistance", "Unholy_Resistance", "Stun_Resistance", "Knockback_Resistance", "Bleeding_Resistance", "Physical_Resistance", "Nature_Resistance", "Magic_Resistance", "Pain_Resistance"];
        string[] expectedArmorRare = ["HP", "MP", "Health_Restoration", "MP_Restoration"];

        Check(LiveEnchant.Affixes.Length == 45, "total unique affixes == 45");
        Check(LiveEnchant.AffixByKey.Count == 45, "all 45 affix keys unique");

        var weaponCommon = LiveEnchant.PoolForMetatype("Weapon", false).Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var weaponRare = LiveEnchant.PoolForMetatype("Weapon", true).Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var armorCommon = LiveEnchant.PoolForMetatype("Armor", false).Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var armorRare = LiveEnchant.PoolForMetatype("Armor", true).Select(a => a.Key).ToHashSet(StringComparer.Ordinal);

        Check(weaponCommon.SetEquals(expectedWeaponCommon), "weapon common pool exact match (8)");
        Check(weaponRare.SetEquals(expectedWeaponRare), "weapon rare pool exact match (18)");
        Check(armorCommon.SetEquals(expectedArmorCommon), "armor common pool exact match (16)");
        Check(armorRare.SetEquals(expectedArmorRare), "armor rare pool exact match (4)");
        Check(LiveEnchant.PoolForMetatype("Weapon").Count == 26, "weapon total pool == 26");
        Check(LiveEnchant.PoolForMetatype("Armor").Count == 20, "armor total pool == 20");
        Check(Math.Abs(LiveEnchant.VanillaRollChancePercent("Weapon", false) - 6.25) < 0.001, "weapon common roll 6.25%");
        Check(Math.Abs(LiveEnchant.VanillaRollChancePercent("Weapon", true) - (50.0 / 18.0)) < 0.001, "weapon rare roll 2.78%");
        Check(Math.Abs(LiveEnchant.VanillaRollChancePercent("Armor", false) - 3.125) < 0.001, "armor common roll 3.125%");
        Check(Math.Abs(LiveEnchant.VanillaRollChancePercent("Armor", true) - 12.5) < 0.001, "armor rare roll 12.5%");

        foreach (var affix in LiveEnchant.Affixes)
        {
            Check(!string.IsNullOrWhiteSpace(affix.Name), $"affix {affix.Key} has Chinese name");
            Check(!string.IsNullOrWhiteSpace(affix.Category), $"affix {affix.Key} has category");
            Check(affix.BaseValue != 0 && !string.IsNullOrWhiteSpace(affix.MagnitudeHint), $"affix {affix.Key} has magnitude hint");
        }
        Check(LiveEnchant.FindAffix("FMB")!.MagnitudeHint == "-2%", "negative fumble hint formatted");
        Check(LiveEnchant.FindAffix("Lifesteal")!.Display == "生命汲取 (+5%)", "lifesteal display formatted");
        Check(LiveEnchant.FormatCurrentAffix("CRT", 3, "暴击").Contains("暴击率 +3%"), "current affix formatted");
        Check(LiveEnchant.FormatCurrentAffix("", 0) == "暂无附魔", "empty current affix label");

        // 2. JSON parsing for EnchantRead & EnchantApply
        string[] weaponLegal = [.. expectedWeaponCommon, .. expectedWeaponRare];
        string[] armorLegal = [.. expectedArmorCommon, .. expectedArmorRare];
        var sword = new LiveEnchantItem(104523, "铁剑", "o_inv_sword_iron", true, "Weapon", 2, "CRT", "精准", 3, true, "", weaponLegal);
        var blueHelm = new LiveEnchantItem(104524, "蓝装头盔", "o_inv_helm_steel", true, "Armor", 3, "HP", "活力", 5, true, "", armorLegal);
        var uniqueRing = new LiveEnchantItem(104525, "独特武器", "o_inv_unique_axe", false, "Weapon", 6, "", "", 0, false, "独特装备不可附魔", []);
        var snap = new LiveEnchantSnapshot("0123456789abcdef", true, "Osbrook", 4, 2, false, [sword, blueHelm, uniqueRing]);

        string snapJson = JsonSerializer.Serialize(snap);
        var parsed = LiveEnchant.Parse(snapJson);
        Check(parsed.Token == snap.Token && parsed.Scrolls == 4 && parsed.Cost == 2 && parsed.Items.Length == 3, "parse valid snapshot");
        Reject(() => LiveEnchant.Parse(""), "empty snapshot json");
        Reject(() => LiveEnchant.Parse("{\"error\":\"游戏未就绪\"}"), "error snapshot json");
        Reject(() => LiveEnchant.Parse(JsonSerializer.Serialize(snap with { Token = "BAD" })), "invalid hex token");
        Reject(() => LiveEnchant.Parse(JsonSerializer.Serialize(snap with { Scrolls = -1 })), "negative scrolls");
        Reject(() => LiveEnchant.Parse(JsonSerializer.Serialize(snap with { Cost = 0 })), "zero cost");
        Reject(() => LiveEnchant.Parse(JsonSerializer.Serialize(snap with { Items = [sword, sword] })), "duplicate item ids");

        var okResp = LiveEnchant.ParseApplyResponse("{\"ok\":true,\"itemId\":104523,\"name\":\"铁剑\",\"affix\":\"Lifesteal\",\"suffix\":\"嗜血\",\"value\":5,\"tries\":17,\"scrollsRemaining\":2}");
        Check(okResp is { Ok: true, ItemId: 104523, Affix: "Lifesteal", Value: 5, Tries: 17, ScrollsRemaining: 2 }, "parse apply ok response");
        var nullValResp = LiveEnchant.ParseApplyResponse("{\"ok\":true,\"itemId\":104523,\"name\":\"铁剑\",\"affix\":\"Lifesteal\",\"suffix\":\"嗜血\",\"value\":null,\"tries\":17,\"scrollsRemaining\":2}");
        Check(nullValResp is { Ok: true, ItemId: 104523, Affix: "Lifesteal", Value: 0, Tries: 17, ScrollsRemaining: 2 }, "parse apply null value response");
        var nullItemSnap = LiveEnchant.Parse(
            "{\"token\":\"0123456789abcdef\",\"safePlace\":true,\"place\":\"奥斯布鲁克\",\"scrolls\":2,\"cost\":2,\"locked\":false,\"items\":[" +
            "{\"id\":200001,\"name\":\"生锈铁剑\",\"key\":\"o_inv_sword_rusty\",\"equipped\":true,\"metatype\":\"Weapon\",\"quality\":1,\"currentAffix\":\"\",\"currentSuffix\":\"\",\"currentValue\":null,\"eligible\":true,\"reason\":\"\",\"legalAffixes\":[\"Lifesteal\",\"CRT\"]}," +
            "{\"id\":200002,\"name\":\"隐士戒指\",\"key\":\"o_inv_ring_hermit\",\"equipped\":true,\"metatype\":\"Armor\",\"quality\":6,\"currentAffix\":\"\",\"currentSuffix\":\"6 Ring\",\"currentValue\":null,\"eligible\":false,\"reason\":\"独特装备不可附魔\",\"legalAffixes\":[]}]}");
        Check(nullItemSnap.Items.Length == 2 && nullItemSnap.Items[0].CurrentValue == 0 && nullItemSnap.Items[0].Eligible && nullItemSnap.Items[1].CurrentValue == 0 && !nullItemSnap.Items[1].Eligible, "parse native snapshot with currentValue:null on unenchanted & unique gear");
        var err25 = LiveEnchant.ParseApplyResponse("{\"ok\":false,\"mutated\":false,\"error\":\"不在安全区\"}");
        Check(err25 is { Ok: false, Mutated: false, Error: "不在安全区" }, "parse apply error 25 response");
        var err26 = LiveEnchant.ParseApplyResponse("{\"ok\":false,\"mutated\":true,\"error\":\"卷轴扣除异常\",\"tries\":360}");
        Check(err26 is { Ok: false, Mutated: true, Tries: 360 }, "parse apply error 26 response");
        Check(LiveEnchant.ParseApplyResponse("{not json") is null, "malformed apply json returns null safely");

        // 3. Blue item warning
        Check(LiveEnchant.BlueItemWarning(blueHelm) is { Length: > 0 } w && w.Contains("蓝色") && w.Contains("绿色"), "blue quality 3 item warning shown");
        Check(LiveEnchant.BlueItemWarning(sword) is null, "green quality 2 item has no blue warning");
        Check(LiveEnchant.BlueItemWarning(sword with { Quality = 1 }) is null, "white quality 1 item has no blue warning");

        // 4. Validation & Payload formatting
        var reqWeapon = new EnchantRequest(104523, "Lifesteal");
        var reqArmor = new EnchantRequest(104524, "HP");
        LiveEnchant.Validate(snap, reqWeapon);
        LiveEnchant.Validate(snap, reqArmor);
        Check(reqWeapon.Payload(snap) == "0123456789abcdef|104523|Lifesteal", "weapon payload format");
        Check(reqArmor.Payload(snap) == "0123456789abcdef|104524|HP", "armor payload format");

        Reject(() => LiveEnchant.Validate(snap with { SafePlace = false }, reqWeapon), "unsafe place refused");
        Reject(() => LiveEnchant.Validate(snap with { Locked = true }, reqWeapon), "locked session refused");
        Reject(() => LiveEnchant.Validate(snap with { Scrolls = 1 }, reqWeapon), "insufficient scrolls refused");
        Reject(() => LiveEnchant.Validate(snap, new EnchantRequest(104525, "Lifesteal")), "ineligible unique item refused");
        Reject(() => LiveEnchant.Validate(snap, new EnchantRequest(999999, "Lifesteal")), "missing item id refused");
        Reject(() => LiveEnchant.Validate(snap, new EnchantRequest(104523, "HP")), "armor affix on weapon refused");
        Reject(() => LiveEnchant.Validate(snap, new EnchantRequest(104524, "Lifesteal")), "weapon affix on armor refused");
        Reject(() => LiveEnchant.Validate(snap, new EnchantRequest(104523, "Bad|Key")), "invalid affix key characters refused");

        // 5. UI flag check
        for (uint flags = 0; flags < 64; flags++)
            Check(LiveEnchant.EnchantUiClear(flags) == (flags is 0 or 8), $"enchant ui flags {flags}");

        // 6. Post-enchant Verify
        var afterWeapon = snap with
        {
            Scrolls = 2,
            Items = [sword with { Quality = 2, CurrentAffix = "Lifesteal", CurrentValue = 5, CurrentSuffix = "嗜血" }, blueHelm, uniqueRing]
        };
        LiveEnchant.Verify(snap, afterWeapon, reqWeapon, okResp);
        Check(true, "verify valid post-enchant state");
        Reject(() => LiveEnchant.Verify(snap, afterWeapon with { Scrolls = 4 }, reqWeapon, okResp), "unconsumed scrolls rejected");
        Reject(() => LiveEnchant.Verify(snap, afterWeapon with { Locked = true }, reqWeapon, okResp), "locked after enchant rejected");
        Reject(() => LiveEnchant.Verify(snap, afterWeapon with { Items = [sword, blueHelm, uniqueRing] }, reqWeapon, okResp), "unchanged affix rejected");
        Reject(() => LiveEnchant.Verify(snap, afterWeapon with { Items = [sword with { Quality = 3, CurrentAffix = "Lifesteal" }, blueHelm, uniqueRing] }, reqWeapon, okResp), "non-uncommon post quality rejected");
        Reject(() => LiveEnchant.Verify(snap, afterWeapon, reqWeapon, okResp! with { ScrollsRemaining = 3 }), "mismatched response scrolls rejected");

        // 7. EnchantJournal lock / recovery lifecycle (isolated temp path)
        string tempDir = Path.Combine(Path.GetTempPath(), "Stoneshard-enchant-journal-" + Guid.NewGuid().ToString("N"));
        try
        {
            string journalPath = Path.Combine(tempDir, "enchant-test.journal.json");
            var journal = new EnchantJournal(journalPath);
            journal.RequireClear();
            Check(journal.ReadPending() is null, "fresh journal is clear");

            journal.Write(new(true, "已提交定向附魔", @"D:\Backups\safety.zip", 104523, "铁剑", "Lifesteal", 4, 2));
            Check(journal.ReadPending() is { Pending: true, Backup: @"D:\Backups\safety.zip" }, "pending lock readable");
            bool blockedWithBackup = false;
            try { new EnchantJournal(journalPath).RequireClear(); }
            catch (IOException e) { blockedWithBackup = e.Message.Contains("safety.zip") && e.Message.Contains("生命汲取"); }
            Check(blockedWithBackup, "pending lock blocks retry and directs to safety backup");

            journal.Write(new(false, "已核验并保存", @"D:\Backups\safety.zip", 104523, "铁剑", "Lifesteal", 4, 2, 2, "Lifesteal", 5, 17));
            new EnchantJournal(journalPath).RequireClear();
            journal.Release();
            Check(!File.Exists(journalPath), "journal lock released cleanly");

            File.WriteAllText(journalPath, "corrupted-json");
            Reject(() => new EnchantJournal(journalPath).RequireClear(), "corrupted journal blocks retry");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }

        Console.WriteLine($"PASS live enchant offline policy ({checks} checks, all 45 affixes & journal verified); temporary fixture only.");
    }
}
