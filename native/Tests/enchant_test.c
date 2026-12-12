// Standalone offline test for vanilla-faithful targeted enchanting:
// exercises enchant_catalog.h + full production enchant.h against mocked YYC API.
#define WIN32_LEAN_AND_MEAN
#include "../Bridge/protocol.h"
#include "../Bridge/enchant_catalog.h"
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>

typedef struct RV { union { double real; void* ptr; int64_t integer; }; uint32_t flags; int32_t kind; const char* text; } RV;
typedef struct MockObj {
    int id;
    int type; // 1=player, 2=inv, 3=trade_inv, 10=scroll, 20=item
    bool alive;
    bool equipped;
    bool owned;
    bool trade_owned;
    bool is_weapon;
    bool is_quest;
    double stack;
    const char* obj_name;
    const char* loc_name;
    // data map fields
    bool bad_map;
    bool identified;
    bool is_cursed;
    int quality;
    const char* rarity;
    char metatype[24];
    char affix[48];
    char suffix[96];
    double affix_val;
} MockObj;

static SharedState storage, *shared = &storage;
static MockObj objs[64];
static int obj_count;
static uint64_t mock_now = 10000;
#define GetTickCount64() mock_now
static bool mock_safe_place = true, mock_idle = true, mock_threat = false;
static int forage_phase = 0;
static bool br_safe_place = true;
static char br_place[80] = "Osbrook";
static bool mock_prologue_ok = true;
#define ENCHANT_PROLOGUE_MOCK_OK mock_prologue_ok
static int reroll_calls, refresh_cache_calls, recalc_calls, destroy_calls;
static int hit_on_try = 5;
static bool fail_destroy = false;
static bool force_curse_on_roll = false;
static char roll_target[48] = "Lifesteal";
static int checks;

enum { WALK_ACTIVE = 1 };

static size_t br_at;
static bool br_full;
static void bj(const char* s){size_t n=strlen(s);if(br_at+n>=sizeof(shared->build_response)){br_full=true;return;}memcpy(shared->build_response+br_at,s,n+1);br_at+=n;}
static void bq(const char* s){bj("\"");for(int i=0;s&&s[i]&&i<256;i++){unsigned char c=s[i];char b[8];if(c=='"'||c=='\\'){b[0]='\\';b[1]=c;b[2]=0;bj(b);}else if(c<32){snprintf(b,sizeof(b),"\\u%04x",c);bj(b);}else{b[0]=c;b[1]=0;bj(b);}}bj("\"");}
static void bn(double n){char b[40];if(!isfinite(n)){bj("null");return;}snprintf(b,sizeof(b),"%.12g",n);bj(b);}

static RV numeric(double n){return (RV){.real=n,.kind=0};}
static RV invalid(void){return (RV){.kind=5};}
static RV str_rv(const char* s){return (RV){.kind=1,.text=s};}
static double number(RV r){return r.kind==0?r.real:NAN;}
static bool valid_object(RV r){return r.kind==6&&r.ptr&&((MockObj*)r.ptr)->alive;}
static const char* text_value(RV r){return r.kind==1&&r.text?r.text:"";}
static void release_value(RV* r){*r=invalid();}

static RV find_instance(const char* name){
    if(!strcmp(name,"o_player"))return objs[0].alive?(RV){.ptr=&objs[0],.kind=6}:invalid();
    return invalid();
}
static RV instance_from_id(RV id){
    double n=number(id);
    if(!isfinite(n))return invalid();
    for(int i=0;i<obj_count;i++)if(objs[i].alive&&objs[i].id==(int)n)return (RV){.ptr=&objs[i],.kind=6};
    return invalid();
}
static RV indexed_instance(const char* name,int idx){
    int want=!strcmp(name,"o_inv_scroll_enchant")?10:!strcmp(name,"o_inv_slot")?20:-1;
    if(want<0)return invalid();
    for(int i=0;i<obj_count;i++)if(objs[i].alive&&objs[i].type==want&&idx--==0)return (RV){.ptr=&objs[i],.kind=6};
    return invalid();
}
static RV object_name(RV r){return valid_object(r)?str_rv(((MockObj*)r.ptr)->obj_name):str_rv("");}
static bool inventory_owned(RV r){return valid_object(r)&&((MockObj*)r.ptr)->owned;}
static bool walk_threat(RV r){(void)r;return mock_threat;}
static bool br_location(void){return mock_safe_place;}

static RV get_member(RV r,const char* key){
    if(!valid_object(r))return invalid();
    MockObj* o=(MockObj*)r.ptr;
    if(!strcmp(key,"id"))return numeric(o->id);
    if(!strcmp(key,"state"))return str_rv(mock_idle?"idle":"move");
    if(!strcmp(key,"turn_available")||!strcmp(key,"movingIsDone"))return numeric(1);
    if(!strcmp(key,"is_sleeping"))return numeric(0);
    if(!strcmp(key,"HP"))return numeric(100);
    if(!strcmp(key,"equipped"))return numeric(o->equipped?1:0);
    if(!strcmp(key,"is_weapon"))return numeric(o->is_weapon?1:0);
    if(!strcmp(key,"is_quest")||!strcmp(key,"quest_item")||!strcmp(key,"is_quest_item"))return numeric(o->is_quest?1:0);
    if(!strcmp(key,"stack"))return numeric(o->stack);
    if(!strcmp(key,"data"))return numeric(o->id);
    if(!strcmp(key,"owner"))return o->trade_owned?numeric(objs[2].id):o->owned?numeric(objs[1].id):numeric(-4);
    return invalid();
}
static double member_number(RV r,const char* key){RV v=get_member(r,key);return number(v);}

static bool safe_map_valid(RV map){
    RV o=instance_from_id(map);
    return valid_object(o)&&!((MockObj*)o.ptr)->bad_map;
}
static RV safe_map_get(RV map,const char* key){
    if(!safe_map_valid(map))return invalid();
    MockObj* o=(MockObj*)instance_from_id(map).ptr;
    if(!strcmp(key,"identified"))return numeric(o->identified?1:0);
    if(!strcmp(key,"is_cursed"))return numeric(o->is_cursed?1:0);
    if(!strcmp(key,"quality"))return numeric(o->quality);
    if(!strcmp(key,"rarity"))return str_rv(o->rarity?o->rarity:"Common");
    if(!strcmp(key,"Metatype"))return str_rv(o->metatype);
    if(!strcmp(key,"key"))return str_rv(o->affix);
    if(!strcmp(key,"Suffix"))return str_rv(o->suffix);
    if(o->affix[0]&&!strcmp(key,o->affix))return numeric(o->affix_val);
    return invalid();
}
static RV call_script(uintptr_t addr,RV self,int count,RV* args){
    MockObj* o=valid_object(self)?(MockObj*)self.ptr:NULL;
    if(addr==0x132ba10){return str_rv(o&&o->loc_name?o->loc_name:"");}
    if(addr==0xb26c60){
        if(!o||count!=1||number(args[0])!=2){fprintf(stderr,"FAIL bad scr_rerrol_item_simple call\n");exit(2);}
        reroll_calls++;
        o->quality=2;
        o->is_cursed=force_curse_on_roll;
        if(hit_on_try>0&&reroll_calls==hit_on_try){
            snprintf(o->affix,sizeof(o->affix),"%s",roll_target);
            snprintf(o->suffix,sizeof(o->suffix),"of Target");
            o->affix_val=5.0;
        }else{
            snprintf(o->affix,sizeof(o->affix),"CRT");
            snprintf(o->suffix,sizeof(o->suffix),"of Precision");
            o->affix_val=3.0;
        }
        return invalid();
    }
    if(addr==0x1ce3050){refresh_cache_calls++;return invalid();}
    if(addr==0xb66380){recalc_calls++;return invalid();}
    if(addr==0x1b4cea0){
        if(!o||count!=2||number(args[1])!=1){fprintf(stderr,"FAIL bad scr_item_destroy call\n");exit(3);}
        destroy_calls++;
        if(!fail_destroy)o->alive=false;
        return invalid();
    }
    fprintf(stderr,"FAIL unexpected script 0x%llx\n",(unsigned long long)addr);exit(4);
}

#include "../Bridge/enchant.h"

static void check(bool ok,const char* label){
    if(!ok){fprintf(stderr,"FAIL %s\n",label);exit(1);}
    checks++;
}
static void reset_world(void){
    memset(objs,0,sizeof(objs));memset(shared,0,sizeof(*shared));
    obj_count=3;shared->scene_generation=4;mock_now=10000;
    mock_safe_place=true;mock_idle=true;mock_threat=false;forage_phase=0;
    mock_prologue_ok=true;reroll_calls=refresh_cache_calls=recalc_calls=destroy_calls=0;
    hit_on_try=5;fail_destroy=false;force_curse_on_roll=false;
    strcpy(roll_target,"Lifesteal");strcpy(br_place,"Osbrook");
    enchant_locked=false;enchant_mutated=false;
    objs[0]=(MockObj){.id=10,.type=1,.alive=true,.obj_name="o_player"};
    objs[1]=(MockObj){.id=20,.type=2,.alive=true,.obj_name="o_inventory"};
    objs[2]=(MockObj){.id=30,.type=3,.alive=true,.obj_name="o_trade_inventory"};
}
static MockObj* add_scroll(bool owned,double stack){
    MockObj* s=&objs[obj_count++];
    *s=(MockObj){.id=200+obj_count,.type=10,.alive=true,.owned=owned,.stack=stack,.obj_name="o_inv_scroll_enchant"};
    return s;
}
static MockObj* add_gear(const char* name,const char* meta,bool equipped,bool owned,bool identified,bool cursed,int quality){
    MockObj* g=&objs[obj_count++];
    *g=(MockObj){.id=500+obj_count,.type=20,.alive=true,.equipped=equipped,.owned=owned,.is_weapon=true,.stack=1,
                 .obj_name="o_inv_gear",.loc_name=name,.identified=identified,.is_cursed=cursed,.quality=quality,.rarity=quality==6?"Unique":"Common"};
    snprintf(g->metatype,sizeof(g->metatype),"%s",meta);
    return g;
}
static void extract_token(char* out){
    const char* p=strstr(shared->build_response,"\"token\":\"");
    check(p!=NULL,"token present in EnchantRead JSON");
    memcpy(out,p+9,16);out[16]=0;
}

int main(void){
    // 1. Pure catalog & slot rules (exact 45 vanilla affixes)
    int w_cnt=0,a_cnt=0,all_cnt=0;
    for(int i=0;i<ENCHANT_AFFIX_COUNT;i++){
        if(enchant_affix_legal("Weapon",enchant_affixes[i].key))w_cnt++;
        if(enchant_affix_legal("Armor",enchant_affixes[i].key))a_cnt++;
        if(!strcmp(enchant_affixes[i].slot,"all"))all_cnt++;
    }
    check(w_cnt==26,"Weapon pool has exactly 26 vanilla affixes (25 Weapon + Block_Power)");
    check(a_cnt==20,"Armor pool has exactly 20 vanilla affixes (19 Armor + Block_Power)");
    check(all_cnt==1&&enchant_affix_legal("Weapon","Block_Power")&&enchant_affix_legal("Armor","Block_Power"),"Block_Power is legal for both Weapon and Armor");
    check(enchant_affix_legal("Weapon","Lifesteal")&&!enchant_affix_legal("Armor","Lifesteal"),"Lifesteal legal on Weapon only");
    check(enchant_affix_legal("Armor","HP")&&!enchant_affix_legal("Weapon","HP"),"HP legal on Armor only");
    check(!enchant_affix_legal("Jewelry","HP")&&!enchant_affix_legal("Weapon","Fake_Affix"),"unknown metatype or affix rejected");

    // 2. Payload parser
    uint64_t tok=0;int64_t iid=0;char aff[48];
    check(enchant_parse_payload("0123456789abcdef|504|Lifesteal",&tok,&iid,aff,sizeof(aff))&&tok==0x0123456789abcdefULL&&iid==504&&!strcmp(aff,"Lifesteal"),"valid payload parsed");
    check(!enchant_parse_payload("short|504|Lifesteal",&tok,&iid,aff,sizeof(aff)),"short token rejected");
    check(!enchant_parse_payload("0123456789abcdef|0|Lifesteal",&tok,&iid,aff,sizeof(aff)),"zero itemId rejected");
    check(!enchant_parse_payload("0123456789abcdef|504|NotAnAffix",&tok,&iid,aff,sizeof(aff)),"unknown affix rejected");
    check(!enchant_parse_payload("0123456789abcdef|504|Lifesteal|extra",&tok,&iid,aff,sizeof(aff)),"trailing junk rejected");

    // 3. Eligibility reasons matching o_skill_enchantment_Other_20
    check(*enchant_item_reason(true,true,false,1,false,false,"Weapon")==0,"identified non-cursed common Weapon eligible");
    check(*enchant_item_reason(true,true,false,3,false,false,"Armor")==0,"identified non-cursed rare Armor eligible");
    check(*enchant_item_reason(true,false,false,2,false,false,"Weapon")!=0,"unidentified rejected");
    check(*enchant_item_reason(true,true,true,5,false,false,"Weapon")!=0,"cursed rejected");
    check(*enchant_item_reason(true,true,false,6,false,false,"Weapon")!=0,"quality 6 Unique rejected");
    check(*enchant_item_reason(true,true,false,2,true,false,"Weapon")!=0,"Unique rarity rejected");
    check(*enchant_item_reason(true,true,false,2,false,true,"Weapon")!=0,"quest item rejected");
    check(*enchant_item_reason(false,true,false,2,false,false,"Weapon")!=0,"non-weapon rejected");

    // 4. Full EnchantRead + EnchantApply happy path (consumes 2 scrolls, hits on try #5)
    reset_world();
    add_scroll(true,-4);add_scroll(true,1);add_scroll(true,0);add_scroll(false,1); // 3 carried + 1 unowned
    MockObj* sword=add_gear("Iron Sword","Weapon",true,false,true,false,1);
    MockObj* helm=add_gear("Barbute","Armor",false,true,true,false,2);
    MockObj* uniq=add_gear("Relic Blade","Weapon",false,true,true,false,6);
    MockObj* shop=add_gear("Shop Axe","Weapon",false,true,true,false,1);shop->trade_owned=true;
    enchant_read();
    check(strstr(shared->build_response,"\"scrolls\":3")!=NULL,"only main-bag scrolls counted");
    check(strstr(shared->build_response,"\"cost\":2")!=NULL,"cost is 2 scrolls");
    check(strstr(shared->build_response,"Iron Sword")!=NULL&&strstr(shared->build_response,"Barbute")!=NULL,"equipped & bag items listed");
    check(strstr(shared->build_response,"Relic Blade")!=NULL&&strstr(shared->build_response,"\"eligible\":false")!=NULL,"unique item marked ineligible with reason");
    check(strstr(shared->build_response,"Shop Axe")==NULL,"trade-owned item excluded");
    char token[24],payload[128];extract_token(token);

    // Pre-mutation guard checks (all must leave reroll_calls==0, destroy_calls==0, enchant_mutated==false)
    snprintf(payload,sizeof(payload),"%s|%d|HP",token,sword->id);
    check(enchant_apply(payload)!=NULL&&!enchant_mutated&&reroll_calls==0&&destroy_calls==0,"Armor affix on Weapon rejected pre-mutation");
    snprintf(payload,sizeof(payload),"%s|%d|Lifesteal",token,helm->id);
    check(enchant_apply(payload)!=NULL&&!enchant_mutated&&reroll_calls==0&&destroy_calls==0,"Weapon affix on Armor rejected pre-mutation");
    snprintf(payload,sizeof(payload),"%s|%d|Lifesteal",token,uniq->id);
    check(enchant_apply(payload)!=NULL&&!enchant_mutated&&reroll_calls==0&&destroy_calls==0,"Unique item rejected pre-mutation");
    snprintf(payload,sizeof(payload),"0000000000000000|%d|Lifesteal",sword->id);
    check(enchant_apply(payload)!=NULL&&!enchant_mutated&&reroll_calls==0&&destroy_calls==0,"stale token rejected pre-mutation");
    mock_safe_place=false;
    snprintf(payload,sizeof(payload),"%s|%d|Lifesteal",token,sword->id);
    check(enchant_apply(payload)!=NULL&&!enchant_mutated&&reroll_calls==0,"dungeon/unsafe place rejected pre-mutation");
    mock_safe_place=true;mock_threat=true;
    check(enchant_apply(payload)!=NULL&&!enchant_mutated&&reroll_calls==0,"combat threat rejected pre-mutation");
    mock_threat=false;mock_prologue_ok=false;
    check(enchant_apply(payload)!=NULL&&!enchant_mutated&&reroll_calls==0,"prologue mismatch rejected pre-mutation");
    mock_prologue_ok=true;

    // Now execute happy path!
    enchant_read();extract_token(token);
    snprintf(payload,sizeof(payload),"%s|%d|Lifesteal",token,sword->id);
    const char* err=enchant_apply(payload);
    check(err==NULL,"happy-path enchant succeeds");
    check(reroll_calls==5&&refresh_cache_calls==1&&recalc_calls==1&&destroy_calls==2,"called reroll 5x, refreshed stats once, destroyed exactly 2 scrolls");
    check(!strcmp(sword->affix,"Lifesteal")&&sword->quality==2,"sword received target vanilla affix");
    check(strstr(shared->build_response,"\"ok\":true")!=NULL&&strstr(shared->build_response,"\"scrollsRemaining\":1")!=NULL,"result JSON confirms 1 scroll left");

    // Second apply now has only 1 scroll left -> refused pre-mutation!
    enchant_read();extract_token(token);
    snprintf(payload,sizeof(payload),"%s|%d|Lifesteal",token,sword->id);
    reroll_calls=0;destroy_calls=0;
    check(enchant_apply(payload)!=NULL&&!enchant_mutated&&reroll_calls==0&&destroy_calls==0,"1 remaining scroll (< 2) rejected pre-mutation");

    // 5. Miss cap exhaustion: bounded to ENCHANT_MAX_TRIES, consumes 0 scrolls, refreshes stats, sets mutated=true
    reset_world();
    add_scroll(true,1);add_scroll(true,1);
    sword=add_gear("Iron Sword","Weapon",true,false,true,false,1);
    hit_on_try=0; // never hits
    enchant_read();extract_token(token);
    snprintf(payload,sizeof(payload),"%s|%d|Lifesteal",token,sword->id);
    check(enchant_apply(payload)!=NULL&&enchant_mutated&&reroll_calls==ENCHANT_MAX_TRIES&&destroy_calls==0&&refresh_cache_calls==1&&recalc_calls==1&&!enchant_locked,"miss cap stops at ENCHANT_MAX_TRIES without consuming scrolls");

    // 6. Scroll destruction failure locks enchanting until restart
    reset_world();
    add_scroll(true,1);add_scroll(true,1);
    sword=add_gear("Iron Sword","Weapon",true,false,true,false,1);
    hit_on_try=2;fail_destroy=true;
    enchant_read();extract_token(token);
    snprintf(payload,sizeof(payload),"%s|%d|Lifesteal",token,sword->id);
    check(enchant_apply(payload)!=NULL&&enchant_mutated&&enchant_locked,"unconfirmed scroll consume locks further enchanting");
    reroll_calls=0;
    check(enchant_apply(payload)!=NULL&&!enchant_mutated&&reroll_calls==0,"locked state blocks subsequent enchant calls before mutation");

    printf("%d native enchanting checks passed. GameMaker API is mocked; no game accessed.\n",checks);
    return 0;
}
