// Exercise the production adapter with actual-shaped transition instances.
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <math.h>
#include <string.h>
typedef struct RV {double real;int kind;} RV;
static struct {double map_w,map_h;char detail[512];} storage={2340,2340},*shared=&storage;
static struct {double gx,gy,dx,dy;} tiles[8];
static int count,queries,activations,checks;
static double px=507,py=39,query_result=1,occupant=-4,player_path=-1;
static bool has_controller=true,has_water_grid=true,has_sea_grid=true;
static double water_val_at(int gx,int gy);
static double sea_val_at(int gx,int gy);
static int water_gx=-1,water_gy=-1,sea_gx=-1,sea_gy=-1;
static double water_override=1.0,sea_override=0.0;
static double path_pts[16][2];static int path_len;
static RV numeric(double n){return (RV){n,0};}
static double number(RV r){return r.kind==5?NAN:r.real;}
static void release_value(RV* r){r->kind=5;}
static RV string_value(const char* name){return numeric(!strcmp(name,"o_unit")?3804:7877);}
static RV find_instance(const char* name){
    if(!strcmp(name,"o_controller"))return has_controller?(RV){999,6}:(RV){0,5};
    return (RV){0,5};
}
static RV get_member(RV r,const char* key){
    if(r.real==999){
        if(!strcmp(key,"waterGrid"))return has_water_grid?numeric(101):(RV){0,5};
        if(!strcmp(key,"seaGrid"))return has_sea_grid?numeric(102):(RV){0,5};
    }
    return (RV){0,5};
}
static double safe_grid_get(RV grid,int gx,int gy,double fallback){
    if(grid.kind==5)return fallback;
    if(grid.real==101)return (gx==water_gx&&gy==water_gy)?water_override:1.0;
    if(grid.real==102)return (gx==sea_gx&&gy==sea_gy)?sea_override:0.0;
    return fallback;
}
static RV call_builtin(uintptr_t address,int n,RV* args){
    if(address==0x5336680&&n==1)return args[0];
    if(address==0x51f2980&&n==2&&args[0].real==7877)return numeric(args[1].real<count?args[1].real+1:-4);
    if(address==0x5335df0&&n==1)return numeric(args[0].real>=0&&path_len>0?1:0);
    if(address==0x5335fc0&&n==1)return numeric(path_len);
    if(address==0x53360a0&&n==2){int i=(int)args[1].real;return (i>=0&&i<path_len)?numeric(path_pts[i][0]):(RV){0,5};}
    if(address==0x5336110&&n==2){int i=(int)args[1].real;return (i>=0&&i<path_len)?numeric(path_pts[i][1]):(RV){0,5};}
    exit(2);
}
static RV instance_from_id(RV id){return (RV){id.real,6};}
static bool valid_object(RV r){return r.kind==6;}
static RV call_instance_builtin(uintptr_t address,RV player,int count,RV* args){
    if(address!=0x51f14f0||player.real!=0||count!=5||args[2].real!=3804||args[3].real!=0||args[4].real!=1)exit(4);
    return numeric(occupant);
}
#include <string.h>
static double member_number(RV r,const char* key){
    if(r.real==0){if(!strcmp(key,"x"))return px;if(!strcmp(key,"y"))return py;if(!strcmp(key,"path"))return player_path;return NAN;}
    int i=(int)r.real-1;
    if(!strcmp(key,"grid_x"))return tiles[i].gx;if(!strcmp(key,"grid_y"))return tiles[i].gy;
    if(!strcmp(key,"dX"))return tiles[i].dx;if(!strcmp(key,"dY"))return tiles[i].dy;return NAN;
}
static RV call_script(uintptr_t address,RV self,int n,RV* args){
    if(address==0x17206a0&&self.real==0&&n==4&&args[0].real==floor(px/26)&&args[1].real==floor(py/26)&&args[2].real==45&&args[3].real==45){queries++;return numeric(query_result);}
    if(address==0x19b1e50&&self.real==0&&n==0&&args==NULL){activations++;return (RV){0,5};}
    exit(3);
}
#include "../Bridge/walk_native.h"
static void check(bool ok,const char* label){if(!ok){fprintf(stderr,"FAIL %s\n",label);exit(1);}checks++;printf("PASS %s\n",label);}
int main(void){
    double x,y;
    for(int d=1;d<=4;d++){
        px=d==3?39:d==4?2301:507;py=d==1?39:d==2?2301:767;
        count=1;tiles[0].gx=floor(px/26);tiles[0].gy=floor(py/26);tiles[0].dx=d==3?-1:d==4?1:0;tiles[0].dy=d==1?-1:d==2?1:0;
        check(native_exit_target(d+10,px,py,&x,&y)&&x==px&&y==py,"actual inner transition tile selected for all four directions");
        check(!native_exit_target((d%4)+11,px,py,&x,&y),"wrong outward direction is never used");
    }
    px=507;py=39;count=3;
    tiles[0]=(typeof(tiles[0])){19,0,0,1}; // wrong direction
    tiles[1]=(typeof(tiles[0])){18,1,0,-1}; // neighboring column
    tiles[2]=(typeof(tiles[0])){19,1,0,-1};
    check(native_exit_target(11,px,py,&x,&y)&&x==507&&y==39,"matching row and direction wins over nearer unrelated arrows");
    tiles[2].gx=NAN;check(!native_exit_target(11,px,py,&x,&y),"invalid tile metadata cannot trigger a transition");
    count=1;tiles[0]=(typeof(tiles[0])){19,0,0,-1};
    check(!native_exit_target(11,507,767,&x,&y),"distant transition cannot be activated from the map interior");
    check(!native_exit_target(11,NAN,39,&x,&y),"nonfinite character position fails closed");
    count=0;check(!native_exit_target(11,px,py,&x,&y),"missing transition instance is a failure, not arbitrary ground");
    RV player={0,6};check(native_center_reachable(player,1183,1183)&&queries==1,"path query passes grid cells; native script multiplies by 26 and adds 13");
    query_result=0;check(!native_center_reachable(player,1183,1183),"blocked path is rejected before movement");
    query_result=NAN;check(!native_center_reachable(player,1183,1183),"invalid path query result fails closed");
    query_result=1;occupant=123;int before=queries;
    check(!native_center_reachable(player,1183,1183)&&queries==before,"NPC or enemy on center cell is rejected even if path query would accept it");
    occupant=NAN;check(!native_center_reachable(player,1183,1183),"unknown occupancy cannot be treated as empty ground");
    occupant=-4;px=NAN;check(!native_center_reachable(player,1183,1183),"invalid character origin never enters the game's path query");px=507;
    native_activate_exit(player);check(activations==1,"exit activation calls original player transition routine with no coordinate writes");
    // Water / sea / path look-ahead safety tests
    water_gx=45;water_gy=45;water_override=-1.0;
    check(!native_center_reachable(player,1183,1183),"deep water cell (waterGrid < 0) rejected before path query");
    water_override=0.0;
    check(native_center_reachable(player,1183,1183),"shallow water cell (waterGrid == 0) remains walkable");
    sea_gx=45;sea_gy=45;sea_override=1.0;
    check(!native_center_reachable(player,1183,1183),"sea tile (seaGrid > 0) rejected before path query");
    has_controller=false;
    check(native_center_reachable(player,1183,1183),"missing o_controller in dungeons/interiors treated safely as dry land");
    has_controller=true;has_water_grid=false;has_sea_grid=false;
    check(native_center_reachable(player,1183,1183),"missing waterGrid/seaGrid treated safely as dry land");
    has_water_grid=true;has_sea_grid=true;water_override=1.0;sea_override=0.0;
    // Exit transition tile on deep water rejected
    px=507;py=39;count=1;tiles[0]=(typeof(tiles[0])){19,1,0,-1};
    water_gx=19;water_gy=1;water_override=-1.0;
    check(!native_exit_target(11,px,py,&x,&y),"exit transition tile on deep water rejected");
    water_override=1.0;
    // Fog-of-war safe path look-ahead: only inspects next 1-2 steps within <= 2 tiles
    px=507;py=507;player_path=7;path_len=5;
    path_pts[0][0]=481;path_pts[0][1]=507; // already walked behind player
    path_pts[1][0]=507;path_pts[1][1]=507; // current cell
    path_pts[2][0]=533;path_pts[2][1]=507; // +1 tile (gx=20, gy=19)
    path_pts[3][0]=559;path_pts[3][1]=507; // +2 tiles (gx=21, gy=19)
    path_pts[4][0]=585;path_pts[4][1]=507; // +3 tiles (gx=22, gy=19 - fog boundary)
    water_gx=22;water_gy=19;water_override=-1.0;
    check(!native_path_enters_deep_water(player),"deep water 3+ tiles ahead is NOT peeked (fog-of-war safe)");
    water_gx=21;water_gy=19;water_override=-1.0;
    check(native_path_enters_deep_water(player),"deep water 2 tiles ahead on mid-route path triggers stop");
    water_gx=20;water_gy=19;water_override=-1.0;
    check(native_path_enters_deep_water(player),"deep water 1 tile ahead on path triggers stop");
    water_override=1.0;
    check(!native_path_enters_deep_water(player),"dry path passes look-ahead cleanly");
    printf("%d native walk adapter checks passed. No game accessed.\n",checks);return 0;
}
