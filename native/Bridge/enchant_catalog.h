#pragma once
#include <stdbool.h>
#include <stdint.h>
#include <stddef.h>
#include <string.h>

// Vanilla 0.9.4.25 enchantment affix pool extracted directly from
// scr_weapon_generation (0x1081d80) -> scr_weapon_prefix_generation (0x10edc40).
// scr_weapon_generation_prefix_search (0x1089730) matches
// slotmap[key] == data["Metatype"] || slotmap[key] == "all"
// with a 50/50 split between tier 1 (common) and tier 2 (rare).
#define ENCHANT_SCROLL_COST 2
#define ENCHANT_MAX_TRIES 360
#define ENCHANT_MAX_MS 800u
#define ENCHANT_AFFIX_COUNT 45

typedef struct EnchantAffixDef {
    const char* key;
    const char* slot; // "Weapon", "Armor", or "all"
    int tier;         // 1 = common, 2 = rare
    int base_value;
} EnchantAffixDef;

static const EnchantAffixDef enchant_affixes[ENCHANT_AFFIX_COUNT] = {
    {"Lifesteal",           "Weapon", 2,   5},
    {"Manasteal",           "Weapon", 2,   5},
    {"Bleeding_Chance",     "Weapon", 2,   5},
    {"Daze_Chance",         "Weapon", 2,   5},
    {"Stun_Chance",         "Weapon", 2,   5},
    {"Knockback_Chance",    "Weapon", 2,   5},
    {"Fire_Damage",         "Weapon", 2,   1},
    {"Frost_Damage",        "Weapon", 2,   1},
    {"Poison_Damage",       "Weapon", 2,   1},
    {"Shock_Damage",        "Weapon", 2,   1},
    {"Caustic_Damage",      "Weapon", 2,   1},
    {"HP",                  "Armor",  2,   3},
    {"MP",                  "Armor",  2,   3},
    {"Health_Restoration",  "Armor",  2,   4},
    {"MP_Restoration",      "Armor",  2,   2},
    {"Weapon_Damage",       "Weapon", 2,   4},
    {"Armor_Damage",        "Weapon", 2,  10},
    {"Bodypart_Damage",     "Weapon", 2,  10},
    {"Magic_Power",         "Weapon", 2,   4},
    {"Skills_Energy_Cost",  "Weapon", 2,  -4},
    {"Spells_Energy_Cost",  "Weapon", 2,  -4},
    {"Cooldown_Reduction",  "Weapon", 2,  -4},
    {"PRR",                 "Weapon", 1,   3},
    {"Block_Power",         "all",    1,   3},
    {"EVS",                 "Armor",  1,   2},
    {"CTA",                 "Weapon", 1,   3},
    {"Hit_Chance",          "Weapon", 1,   2},
    {"CRT",                 "Weapon", 1,   3},
    {"CRTD",                "Weapon", 1,   8},
    {"FMB",                 "Weapon", 1,  -2},
    {"Armor_Piercing",      "Weapon", 1,   4},
    {"Fortitude",           "Armor",  1,   5},
    {"Healing_Received",    "Armor",  1,  10},
    {"Slashing_Resistance", "Armor",  1,   8},
    {"Piercing_Resistance", "Armor",  1,   8},
    {"Blunt_Resistance",    "Armor",  1,   8},
    {"Rending_Resistance",  "Armor",  1,   8},
    {"Unholy_Resistance",   "Armor",  1,   8},
    {"Stun_Resistance",     "Armor",  1,   8},
    {"Knockback_Resistance","Armor",  1,   8},
    {"Bleeding_Resistance", "Armor",  1,   8},
    {"Physical_Resistance", "Armor",  1,   3},
    {"Nature_Resistance",   "Armor",  1,   5},
    {"Magic_Resistance",    "Armor",  1,   5},
    {"Pain_Resistance",     "Armor",  1,   5}
};

static int enchant_affix_find(const char* key){
    if(!key||!*key)return -1;
    for(int i=0;i<ENCHANT_AFFIX_COUNT;i++)if(!strcmp(enchant_affixes[i].key,key))return i;
    return -1;
}

static bool enchant_metatype_supported(const char* metatype){
    return metatype&&(!strcmp(metatype,"Weapon")||!strcmp(metatype,"Armor"));
}

static bool enchant_affix_legal(const char* metatype,const char* affix){
    if(!enchant_metatype_supported(metatype))return false;
    int idx=enchant_affix_find(affix);
    if(idx<0)return false;
    const char* slot=enchant_affixes[idx].slot;
    return !strcmp(slot,"all")||!strcmp(slot,metatype);
}

// Mirrors o_skill_enchantment_Other_20 (0x46ad9f0) plus quest & metatype safety.
static const char* enchant_item_reason(bool is_weapon,bool identified,bool is_cursed,
                                       int quality,bool is_unique_rarity,bool is_quest,
                                       const char* metatype){
    if(!is_weapon)return "该物品不是可附魔装备";
    if(is_quest)return "任务物品不可附魔";
    if(!identified)return "未鉴定装备不可附魔";
    if(is_cursed)return "诅咒装备不可附魔";
    if(quality==6||is_unique_rarity)return "独特装备不可附魔";
    if(!enchant_metatype_supported(metatype))return "该装备类型不支持附魔";
    return "";
}

static bool enchant_parse_payload(const char* payload,uint64_t* token_out,
                                  int64_t* item_id_out,char* affix_out,size_t affix_cap){
    if(!payload||!token_out||!item_id_out||!affix_out||affix_cap<2)return false;
    uint64_t tok=0;
    for(int i=0;i<16;i++){
        char c=payload[i];int v=-1;
        if(c>='0'&&c<='9')v=c-'0';
        else if(c>='a'&&c<='f')v=10+(c-'a');
        else if(c>='A'&&c<='F')v=10+(c-'A');
        else return false;
        tok=(tok<<4)|(uint64_t)v;
    }
    if(payload[16]!='|')return false;
    const char* p=payload+17;
    if(*p<'0'||*p>'9')return false;
    int64_t id=0;int digits=0;
    while(*p>='0'&&*p<='9'){
        if(++digits>15)return false;
        id=id*10+(*p-'0');p++;
    }
    if(id<=0||*p!='|')return false;
    p++;
    size_t len=strlen(p);
    if(len==0||len>=affix_cap||len>=48)return false;
    for(size_t i=0;i<len;i++){
        char c=p[i];
        bool ok=(c>='A'&&c<='Z')||(c>='a'&&c<='z')||c=='_';
        if(!ok)return false;
    }
    memcpy(affix_out,p,len+1);
    if(enchant_affix_find(affix_out)<0)return false;
    *token_out=tok;*item_id_out=id;
    return true;
}
