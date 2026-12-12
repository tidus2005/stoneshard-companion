#pragma once
// Vanilla-faithful targeted enchanting via scr_rerrol_item_simple(2) (0xb26c60).
// Strictly town/caravan safe place, idle, UI closed, no combat, legal vanilla
// slot affix only, and consumes 2x o_inv_scroll_enchant from main inventory.
#define ENCHANT_MAX_ITEMS 96
typedef struct EnchantItem {
    double id;
    bool equipped;
    bool eligible;
    int quality;
    double current_value;
    char key[80];
    char name[128];
    char metatype[24];
    char current_affix[48];
    char current_suffix[96];
    char reason[80];
} EnchantItem;

static EnchantItem enchant_items[ENCHANT_MAX_ITEMS];
static int enchant_item_count;
static double enchant_scroll_ids[128];
static int enchant_scroll_count;
static uint64_t enchant_hash;
static bool enchant_mutated,enchant_locked;

static void ench_hash_u64(uint64_t n){
    for(int i=0;i<8;i++){enchant_hash^=(unsigned char)(n>>(i*8));enchant_hash*=1099511628211ULL;}
}
static void ench_hash_str(const char* s){
    for(size_t i=0;s&&s[i];i++){enchant_hash^=(unsigned char)s[i];enchant_hash*=1099511628211ULL;}
    enchant_hash^=0xffu;enchant_hash*=1099511628211ULL;
}
static bool ench_prologue_valid(void){
#ifdef ENCHANT_PROLOGUE_MOCK_OK
    return ENCHANT_PROLOGUE_MOCK_OK;
#else
    static const BYTE reroll_prolog[]={0x55,0x41,0x57,0x41,0x56,0x41,0x55,0x41,0x54,0x56,0x57,0x53,0x48,0x81,0xec,0x68,0x02,0x00,0x00,0x48};
    return game&&memcmp(game+0xb26c60,reroll_prolog,sizeof(reroll_prolog))==0;
#endif
}
static bool enchant_capture_scrolls(void){
    enchant_scroll_count=0;
    for(int i=0;i<128;i++){
        RV item=indexed_instance("o_inv_scroll_enchant",i);
        if(!valid_object(item)){release_value(&item);break;}
        if(i==127){release_value(&item);return false;}
        RV name=object_name(item);bool exact=!strcmp(text_value(name),"o_inv_scroll_enchant");release_value(&name);
        if(exact&&inventory_owned(item)&&member_number(item,"equipped")!=1&&
           member_number(item,"is_quest")!=1&&member_number(item,"quest_item")!=1&&member_number(item,"is_quest_item")!=1){
            double stack=member_number(item,"stack");
            if(isfinite(stack)&&stack!=-4&&stack!=0&&stack!=1){release_value(&item);return false;}
            double id=member_number(item,"id");
            if(!isfinite(id)||id<=0){release_value(&item);return false;}
            enchant_scroll_ids[enchant_scroll_count++]=id;
            ench_hash_u64((uint64_t)id);
        }
        release_value(&item);
    }
    ench_hash_u64((uint64_t)enchant_scroll_count);
    return true;
}
static bool enchant_is_trade_owned(RV item){
    RV owner=get_member(item,"owner");
    RV obj=valid_object(owner)?owner:instance_from_id(owner);
    if(!valid_object(owner))release_value(&owner);
    bool trade=false;
    if(valid_object(obj)){
        RV oname=object_name(obj);
        trade=!strcmp(text_value(oname),"o_trade_inventory");
        release_value(&oname);
    }
    release_value(&obj);
    return trade;
}
static void enchant_localized_name(RV item,const char* fallback,char* out,size_t cap){
    out[0]=0;
    RV id=get_member(item,"id");
    RV label=call_script(0x132ba10,item,1,&id);
    const char* text=text_value(label);
    if(text&&*text)snprintf(out,cap,"%s",text);
    else snprintf(out,cap,"%s",fallback?fallback:"");
    release_value(&label);release_value(&id);
}
static bool enchant_capture(void){
    enchant_item_count=0;enchant_scroll_count=0;
    enchant_hash=14695981039346656037ULL;
    RV player=find_instance("o_player");
    if(!valid_object(player)){release_value(&player);return false;}
    ench_hash_u64((uint64_t)member_number(player,"id"));
    release_value(&player);
    ench_hash_u64(shared->scene_generation);
    br_safe_place=br_location();
    ench_hash_u64(br_safe_place?1:0);
    if(!enchant_capture_scrolls())return false;
    for(int i=0;i<512&&enchant_item_count<ENCHANT_MAX_ITEMS;i++){
        RV item=indexed_instance("o_inv_slot",i);
        if(!valid_object(item)){release_value(&item);break;}
        bool equipped=member_number(item,"equipped")==1;
        bool in_bag=!equipped&&inventory_owned(item);
        if((!equipped&&!in_bag)||enchant_is_trade_owned(item)){release_value(&item);continue;}
        if(member_number(item,"is_weapon")!=1){release_value(&item);continue;}
        RV data=get_member(item,"data");
        if(!safe_map_valid(data)){release_value(&data);release_value(&item);continue;}
        double id=member_number(item,"id");
        if(!isfinite(id)||id<=0){release_value(&data);release_value(&item);continue;}
        EnchantItem* e=&enchant_items[enchant_item_count++];
        memset(e,0,sizeof(*e));
        e->id=id;e->equipped=equipped;e->current_value=NAN;
        RV key_rv=object_name(item);snprintf(e->key,sizeof(e->key),"%s",text_value(key_rv));release_value(&key_rv);
        enchant_localized_name(item,e->key,e->name,sizeof(e->name));
        RV v_id=safe_map_get(data,"identified");
        RV v_cur=safe_map_get(data,"is_cursed");
        RV v_qual=safe_map_get(data,"quality");
        RV v_rar=safe_map_get(data,"rarity");
        RV v_meta=safe_map_get(data,"Metatype");
        RV v_aff=safe_map_get(data,"key");
        RV v_suf=safe_map_get(data,"Suffix");
        bool identified=number(v_id)==1;
        bool is_cursed=isfinite(number(v_cur))&&number(v_cur)!=0;
        double qn=number(v_qual);e->quality=isfinite(qn)?(int)qn:1;
        bool is_unique=!strcmp(text_value(v_rar),"Unique");
        snprintf(e->metatype,sizeof(e->metatype),"%s",text_value(v_meta));
        snprintf(e->current_affix,sizeof(e->current_affix),"%s",text_value(v_aff));
        snprintf(e->current_suffix,sizeof(e->current_suffix),"%s",text_value(v_suf));
        if(e->current_affix[0]){
            RV v_val=safe_map_get(data,e->current_affix);
            e->current_value=number(v_val);
            release_value(&v_val);
        }
        release_value(&v_id);release_value(&v_cur);release_value(&v_qual);
        release_value(&v_rar);release_value(&v_meta);release_value(&v_aff);release_value(&v_suf);
        release_value(&data);
        bool is_quest=member_number(item,"is_quest_item")==1||member_number(item,"is_quest")==1||member_number(item,"quest_item")==1;
        release_value(&item);
        const char* why=enchant_item_reason(true,identified,is_cursed,e->quality,is_unique,is_quest,e->metatype);
        snprintf(e->reason,sizeof(e->reason),"%s",why);
        e->eligible=(why[0]==0);
        ench_hash_u64((uint64_t)e->id);
        ench_hash_u64((uint64_t)(e->equipped?1:0));
        ench_hash_u64((uint64_t)e->quality);
        ench_hash_u64((uint64_t)(e->eligible?1:0));
        ench_hash_str(e->metatype);
        ench_hash_str(e->current_affix);
    }
    return true;
}
static void enchant_write_error_json(bool mutated,const char* message,int tries){
    br_at=0;br_full=false;shared->build_response[0]=0;
    bj("{\"ok\":false,\"mutated\":");bj(mutated?"true":"false");
    bj(",\"error\":");bq(message?message:"");
    if(tries>0){bj(",\"tries\":");bn(tries);}
    bj("}");
}
static void enchant_read(void){
    br_at=0;br_full=false;shared->build_response[0]=0;
    if(!enchant_capture()){bj("{\"error\":\"无法读取装备与附魔卷轴状态\"}");return;}
    char token[24];snprintf(token,sizeof(token),"%016llx",(unsigned long long)enchant_hash);
    bj("{\"token\":");bq(token);
    bj(",\"safePlace\":");bj(br_safe_place?"true":"false");
    bj(",\"place\":");bq(br_place);
    bj(",\"scrolls\":");bn(enchant_scroll_count);
    bj(",\"cost\":");bn(ENCHANT_SCROLL_COST);
    bj(",\"locked\":");bj(enchant_locked?"true":"false");
    bj(",\"items\":[");
    for(int i=0;i<enchant_item_count;i++){
        EnchantItem* e=&enchant_items[i];
        if(i)bj(",");
        bj("{\"id\":");bn(e->id);
        bj(",\"name\":");bq(e->name);
        bj(",\"key\":");bq(e->key);
        bj(",\"equipped\":");bj(e->equipped?"true":"false");
        bj(",\"metatype\":");bq(e->metatype);
        bj(",\"quality\":");bn(e->quality);
        bj(",\"currentAffix\":");bq(e->current_affix);
        bj(",\"currentSuffix\":");bq(e->current_suffix);
        bj(",\"currentValue\":");bn(e->current_value);
        bj(",\"eligible\":");bj(e->eligible?"true":"false");
        bj(",\"reason\":");bq(e->reason);
        bj(",\"legalAffixes\":[");
        bool first_affix=true;
        if(e->eligible){
            for(int a=0;a<ENCHANT_AFFIX_COUNT;a++){
                if(enchant_affix_legal(e->metatype,enchant_affixes[a].key)){
                    if(!first_affix)bj(",");
                    first_affix=false;
                    bq(enchant_affixes[a].key);
                }
            }
        }
        bj("]}");
    }
    bj("]}");
    if(br_full)strcpy(shared->build_response,"{\"error\":\"装备列表超出缓冲区上限\"}");
}
static const char* enchant_apply(const char* payload){
    enchant_mutated=false;
    if(enchant_locked){
        const char* msg="上次附魔核对异常，已锁定；请退出游戏并核对保险备份后再使用";
        enchant_write_error_json(false,msg,0);return msg;
    }
    uint64_t expected=0;int64_t target_id=0;char target_affix[48];
    if(!enchant_parse_payload(payload,&expected,&target_id,target_affix,sizeof(target_affix))){
        const char* msg="附魔请求无效，请刷新后重试";
        enchant_write_error_json(false,msg,0);return msg;
    }
    RV player=find_instance("o_player");
    RV state=get_member(player,"state");
    bool idle=!strcmp(text_value(state),"idle");release_value(&state);
    bool ready=valid_object(player)&&idle&&member_number(player,"turn_available")==1&&
               member_number(player,"movingIsDone")==1&&member_number(player,"is_sleeping")==0&&
               member_number(player,"HP")>0&&!walk_threat(player)&&
               shared->walk_state!=WALK_ACTIVE&&!forage_phase;
    if(!ready){
        release_value(&player);
        const char* msg="请停步、离开战斗并等待回合结束";
        enchant_write_error_json(false,msg,0);return msg;
    }
    if(!enchant_capture()){
        release_value(&player);
        const char* msg="当前装备或卷轴数据不可用";
        enchant_write_error_json(false,msg,0);return msg;
    }
    const char* err=NULL;int idx=-1;
    if(enchant_hash!=expected)err="装备、卷轴或位置已变化，请刷新后重新确认";
    else if(!br_safe_place)err="请回到城镇或马车营地再进行定向附魔";
    else if(enchant_scroll_count<ENCHANT_SCROLL_COST)err="主背包中需要至少 2 张附魔卷轴";
    else {
        for(int i=0;i<enchant_item_count;i++)if((int64_t)enchant_items[i].id==target_id){idx=i;break;}
        if(idx<0)err="未找到目标装备，请刷新列表";
        else if(!enchant_items[idx].eligible)err=enchant_items[idx].reason[0]?enchant_items[idx].reason:"该装备不可附魔";
        else if(!enchant_affix_legal(enchant_items[idx].metatype,target_affix))err="所选词条不属于该装备类型的原版合法词条池";
        else if(!ench_prologue_valid())err="附魔脚本入口校验未通过，未执行附魔";
    }
    if(err){release_value(&player);enchant_write_error_json(false,err,0);return err;}
    RV item=instance_from_id(numeric((double)target_id));
    bool item_ok=valid_object(item)&&(member_number(item,"equipped")==1||inventory_owned(item))&&!enchant_is_trade_owned(item);
    bool scrolls_ok=true;
    for(int s=0;s<ENCHANT_SCROLL_COST;s++){
        RV sc=instance_from_id(numeric(enchant_scroll_ids[s]));
        if(!valid_object(sc)||!inventory_owned(sc))scrolls_ok=false;
        release_value(&sc);
    }
    if(!item_ok||!scrolls_ok){
        release_value(&item);release_value(&player);
        const char* msg="装备或附魔卷轴状态已变更，请刷新后重试";
        enchant_write_error_json(false,msg,0);return msg;
    }
    int before_scrolls=enchant_scroll_count;
    // Bounded native reroll loop using vanilla scr_rerrol_item_simple(2) (0xb26c60).
    enchant_mutated=true;
    bool hit=false;int tries=0;uint64_t t0=GetTickCount64();
    while(tries<ENCHANT_MAX_TRIES&&(tries==0||GetTickCount64()-t0<ENCHANT_MAX_MS)){
        tries++;
        RV qarg=numeric(2),out=call_script(0xb26c60,item,1,&qarg);release_value(&out);
        RV data=get_member(item,"data");
        if(safe_map_valid(data)){
            RV k=safe_map_get(data,"key"),cur=safe_map_get(data,"is_cursed"),q=safe_map_get(data,"quality");
            bool cursed=isfinite(number(cur))&&number(cur)!=0;
            bool match=!cursed&&number(q)==2&&!strcmp(text_value(k),target_affix);
            release_value(&k);release_value(&cur);release_value(&q);
            release_value(&data);
            if(match){hit=true;break;}
        }else{release_value(&data);break;}
    }
    // Refresh native player stats & skill cache after item data changed.
    RV out=call_script(0x1ce3050,player,0,NULL);release_value(&out);
    RV recalc[2]={numeric(member_number(player,"id")),{.kind=5}};
    out=call_script(0xb66380,player,2,recalc);release_value(&out);
    release_value(&player);
    if(!hit){
        release_value(&item);
        const char* msg="未在限定次数内命中目标词条，未消耗卷轴；装备词条已变化，请查看结果或核对保险备份";
        enchant_write_error_json(true,msg,tries);return msg;
    }
    // Consume exactly 2x o_inv_scroll_enchant via native scr_item_destroy (0x1b4cea0).
    for(int s=0;s<ENCHANT_SCROLL_COST;s++){
        RV sid=numeric(enchant_scroll_ids[s]),sc=instance_from_id(sid);
        if(!valid_object(sc)||!inventory_owned(sc)){
            release_value(&sc);release_value(&item);enchant_locked=true;
            const char* msg="目标词条已生效，但卷轴扣除前核对异常；附魔已锁定，请勿重试并核对保险备份";
            enchant_write_error_json(true,msg,tries);return msg;
        }
        RV dargs[2]={sid,numeric(1)},dout=call_script(0x1b4cea0,sc,2,dargs);
        release_value(&dout);release_value(&sc);
        RV check=instance_from_id(sid);bool gone=!valid_object(check);release_value(&check);
        if(!gone){
            release_value(&item);enchant_locked=true;
            const char* msg="目标词条已生效，但卷轴扣除未确认；附魔已锁定，请勿重试并核对保险备份";
            enchant_write_error_json(true,msg,tries);return msg;
        }
    }
    // Final post-verification of item affix and remaining scroll count.
    RV data=get_member(item,"data");
    RV fk=safe_map_get(data,"key"),fsuf=safe_map_get(data,"Suffix"),fval=safe_map_get(data,target_affix);
    char final_suffix[96],final_name[128];
    snprintf(final_suffix,sizeof(final_suffix),"%s",text_value(fsuf));
    double final_value=number(fval);
    bool affix_ok=!strcmp(text_value(fk),target_affix);
    release_value(&fk);release_value(&fsuf);release_value(&fval);release_value(&data);
    enchant_localized_name(item,enchant_items[idx].name,final_name,sizeof(final_name));
    release_value(&item);
    bool count_ok=enchant_capture_scrolls()&&enchant_scroll_count==before_scrolls-ENCHANT_SCROLL_COST;
    if(!affix_ok||!count_ok){
        enchant_locked=true;
        const char* msg="附魔最终核对异常；附魔已锁定，请勿重试并核对保险备份";
        enchant_write_error_json(true,msg,tries);return msg;
    }
    br_at=0;br_full=false;shared->build_response[0]=0;
    bj("{\"ok\":true,\"itemId\":");bn((double)target_id);
    bj(",\"name\":");bq(final_name);
    bj(",\"affix\":");bq(target_affix);
    bj(",\"suffix\":");bq(final_suffix);
    bj(",\"value\":");bn(final_value);
    bj(",\"tries\":");bn(tries);
    bj(",\"scrollsRemaining\":");bn(enchant_scroll_count);
    bj("}");
    return NULL;
}
