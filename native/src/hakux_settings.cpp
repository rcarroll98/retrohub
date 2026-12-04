#include "rh_settings_profile.h"
extern "C" {
#include "native/core/options.h"
void nc_present_set_aspect(int);
void nc_present_set_fxaa(bool);
void nc_present_set_upscale(int);
}
static std::vector<rhsettings::Row> rows() {
    std::vector<rhsettings::Row> out;
    auto add=[&](const char* section,const char* key,const char* type,const char* value,double min=0,double max=0) {
        rhsettings::Row r;r.section=section;r.label=key;r.key=std::string(section)+"/"+key;r.type=type;r.value=r.defaultValue=value;r.minimum=min;r.maximum=max;r.step=1;out.push_back(r);
    };
    add("Graphics","scale","int","1",1,4);
    add("Graphics","aspect","int","0",0,3);out.back().choices={"Automatic","4:3","16:9","Stretch"};
    add("Graphics","fxaa","bool","false");
    add("Graphics","upscale","int","0",0,1);out.back().choices={"Bilinear","SGSR"};
    add("Advanced","uncap","bool","false");
    add("Advanced","asyncpipe","bool","true");
    add("Advanced","prebuild","bool","true");
    add("Advanced","devtime","bool","true");
    add("Console","lang","int","1",1,9);
    add("Console","video","string",""); // Empty preserves the core's automatic video flags.
    add("Console","avpack","string","hdtv");out.back().choices={"hdtv","standard","svideo","scart","vga"};
    add("Console","clock","int","0");add("Console","tz","int","0",-840,840);
    add("Network","net","string","off");out.back().choices={"off","nat","lan","kai"};
    for(auto key:{"dns","lanbcast","lanpeers","kai"})add("Network",key,"string","");
    add("Network","lanport","int","0",0,65535);
    return out;
}
extern "C" __attribute__((visibility("default"))) int rh_hakux_settings_json(char* output,int capacity) {return rhsettings::copy(rhsettings::json(rows()),output,capacity);}
extern "C" void rh_hakux_settings_profile(const char* directory) {
    auto values=rhsettings::profile(directory);NcOptions options;nc_options_init(&options);
    for(auto& row:rows()) {auto it=values.find(row.key);if(it==values.end())continue;const auto& value=it->second;
        if(row.label=="aspect")nc_present_set_aspect(std::atoi(value.c_str()));
        else if(row.label=="fxaa")nc_present_set_fxaa(value=="true");
        else if(row.label=="upscale")nc_present_set_upscale(std::atoi(value.c_str()));
        else if(row.label=="uncap") {if(value=="true")nc_option(&options,"uncap");}
        else if(!value.empty()) {auto argument=row.label+"="+(row.type=="bool"?(value=="true"?"1":"0"):value);nc_option(&options,argument.c_str());}
    }
    nc_options_apply(&options);
}
