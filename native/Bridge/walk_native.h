#pragma once
#define WALK_WATER_DEFINED
// Build 24780451: o_controller exposes waterGrid (<0 deep water, 0 shallow, >0 dry)
// and seaGrid (>0 sea). Missing grids in dungeons/interiors default to dry land.
#ifndef WALK_WATER_MOCK_DEFINED
static bool native_cell_is_deep_water(double x,double y){
    if(!isfinite(x)||!isfinite(y)||x<0||y<0)return false;
    int gx=(int)floor(x/26),gy=(int)floor(y/26);
    RV ctrl=find_instance("o_controller");
    if(!valid_object(ctrl)){release_value(&ctrl);return false;}
    RV wg=get_member(ctrl,"waterGrid"),sg=get_member(ctrl,"seaGrid");
    double w=safe_grid_get(wg,gx,gy,1.0),s=safe_grid_get(sg,gx,gy,0.0);
    release_value(&wg);release_value(&sg);release_value(&ctrl);
    return w<0.0||s>0.0;
}
// Fog-of-war safe look-ahead: inspect ONLY the next 1-2 path points within <= 2 tiles
// of the player (54 px Chebyshev) so deep water is aborted before stepping off dry land.
static bool native_path_enters_deep_water(RV player){
    double pid=member_number(player,"path");
    if(!isfinite(pid)||pid<0||floor(pid)!=pid)return false;
    RV pv=numeric(pid),ex=call_builtin(0x5335df0,1,&pv);
    bool ok=number(ex)==1;release_value(&ex);
    if(!ok)return false;
    RV rn=call_builtin(0x5335fc0,1,&pv);
    double count=number(rn);release_value(&rn);
    if(!isfinite(count)||count<=0)return false;
    double px=member_number(player,"x"),py=member_number(player,"y");
    if(!isfinite(px)||!isfinite(py))return false;
    int n=(int)count;if(n>256)n=256;
    int cur=0;double best=INFINITY;
    for(int i=0;i<n;i++){
        RV a[2]={pv,numeric(i)};
        RV rx=call_builtin(0x53360a0,2,a),ry=call_builtin(0x5336110,2,a);
        double tx=number(rx),ty=number(ry);release_value(&rx);release_value(&ry);
        if(!isfinite(tx)||!isfinite(ty))continue;
        double d=fabs(tx-px)+fabs(ty-py);
        if(d<best){best=d;cur=i;}
    }
    int checked=0;
    for(int i=cur;i<n&&checked<2;i++){
        RV a[2]={pv,numeric(i)};
        RV rx=call_builtin(0x53360a0,2,a),ry=call_builtin(0x5336110,2,a);
        double tx=number(rx),ty=number(ry);release_value(&rx);release_value(&ry);
        if(!isfinite(tx)||!isfinite(ty))continue;
        if(fabs(tx-px)<6&&fabs(ty-py)<6)continue;
        if(fabs(tx-px)>54||fabs(ty-py)>54)break;
        checked++;
        if(native_cell_is_deep_water(tx,ty))return true;
    }
    return false;
}
#endif
// Build 24780451: o_tile_transition exposes grid_x/y and outward dX/dY.
// Read actual transition instances; their playable cells need not be row 0.
static bool native_exit_target(int direction,double px,double py,double* x,double* y){
    int d=direction>=11&&direction<=14?direction-10:direction;
    if(d<1||d>4||!isfinite(px)||!isfinite(py))return false;
    RV name=string_value("o_tile_transition"),asset=call_builtin(0x5336680,1,&name);
    double index=number(asset);release_value(&asset);if(!isfinite(index)||index<0)return false;
    bool found=false;double best=INFINITY;
    for(int i=0;i<4096;i++){
        RV args[2]={numeric(index),numeric(i)},id=call_builtin(0x51f2980,2,args);
        double n=number(id);if(!isfinite(n)||n<0){release_value(&id);break;}
        RV tile=instance_from_id(id);release_value(&id);if(!valid_object(tile)){release_value(&tile);continue;}
        double gx=member_number(tile,"grid_x"),gy=member_number(tile,"grid_y");
        double dx=member_number(tile,"dX"),dy=member_number(tile,"dY");release_value(&tile);
        if(!isfinite(gx)||!isfinite(gy)||floor(gx)!=gx||floor(gy)!=gy||gx<0||gy<0||gx>=floor(shared->map_w/26)||gy>=floor(shared->map_h/26))continue;
        if(!((d==1&&dx==0&&dy==-1)||(d==2&&dx==0&&dy==1)||(d==3&&dx==-1&&dy==0)||(d==4&&dx==1&&dy==0)))continue;
        double tx=gx*26+13,ty=gy*26+13;
        if(native_cell_is_deep_water(tx,ty))continue;
        double forward=d==1?py-ty:d==2?ty-py:d==3?px-tx:tx-px;
        double lateral=d<=2?fabs(tx-(floor(px/26)*26+13)):fabs(ty-(floor(py/26)*26+13));
        if(lateral>2||forward < -2||forward>52.5)continue;
        double distance=fabs(tx-px)+fabs(ty-py);
        if(distance<best){best=distance;*x=tx;*y=ty;found=true;}
    }
    return found;
}
static bool native_center_reachable(RV player,double x,double y){
    double px=member_number(player,"x"),py=member_number(player,"y");
    if(!isfinite(px)||!isfinite(py)||!isfinite(x)||!isfinite(y)||px<0||py<0||px>=shared->map_w||py>=shared->map_h)return false;
    if(native_cell_is_deep_water(x,y))return false;
    RV unit_name=string_value("o_unit"),unit=call_builtin(0x5336680,1,&unit_name);
    double unit_index=number(unit);release_value(&unit);if(!isfinite(unit_index)||unit_index<0)return false;
    RV collision_args[5]={numeric(x),numeric(y),numeric(unit_index),numeric(0),numeric(1)};
    RV collision=call_instance_builtin(0x51f14f0,player,5,collision_args);
    double occupied=number(collision);release_value(&collision);
    if(!isfinite(occupied)||occupied!=-4)return false; // noone, excluding self
    // The native query uses newgrid.temp_path, never player.path.
    // Its default fifth argument multiplies GRID coordinates by 26, then adds 13.
    RV args[4]={numeric(floor(px/26)),numeric(floor(py/26)),numeric(floor(x/26)),numeric(floor(y/26))};
    RV result=call_script(0x17206a0,player,4,args);bool ok=number(result)==1;
    release_value(&result);return ok;
}
static void native_activate_exit(RV player){
    // The same routine called by o_player.Other_17 on native arrival. It checks
    // the player's grid against real transition tiles and lets the game load.
    RV result=call_script(0x19b1e50,player,0,NULL);release_value(&result);
}
