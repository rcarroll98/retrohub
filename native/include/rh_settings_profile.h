#pragma once
#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstring>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <map>
#include <sstream>
#include <string>
#include <type_traits>
#include <vector>

namespace rhsettings {
inline std::string lower(std::string s) { for(auto& c:s)c=static_cast<char>(std::tolower(static_cast<unsigned char>(c))); return s; }
inline bool contains(const std::string& s,const char* part) { return lower(s).find(lower(part))!=std::string::npos; }
inline std::string quote(const std::string& s) {
    std::string out="\""; const char* hex="0123456789abcdef";
    for(unsigned char c:s) { if(c=='"'||c=='\\') {out+='\\';out+=c;} else if(c<32) {out+="\\u00";out+=hex[c>>4];out+=hex[c&15];} else out+=c; }
    return out+'"';
}
template<class T> std::string text(const T& value) {
    if constexpr(std::is_same_v<T,std::string>) return value;
    else if constexpr(std::is_same_v<T,bool>) return value?"true":"false";
    else if constexpr(std::is_enum_v<T>) return text(static_cast<std::underlying_type_t<T>>(value));
    else if constexpr(std::is_integral_v<T>) return std::to_string(value);
    else { std::ostringstream out; out.precision(17);out<<value;return out.str(); }
}
inline std::string infer(const std::string& s) {
    if(lower(s)=="true"||lower(s)=="false")return "bool";
    if(s.empty())return "string";
    if(s.size()>2 && s[0]=='0' && (s[1]=='x'||s[1]=='X'))return "string";
    char* end=nullptr; std::strtoll(s.c_str(),&end,10); if(end==s.c_str()+s.size())return "int";
    double f=std::strtod(s.c_str(),&end); if(end==s.c_str()+s.size()&&std::isfinite(f))return "float";
    return "string";
}
inline bool advanced(const std::string& section,const std::string& key) {
    std::string s=lower(section+"/"+key);
    for(auto word:{"hack","skip","debug","jit","recompil","cpu","speed","unsafe","fastmem","cheat","network","netplay","systemparam","log","vr","achievement","plugin"}) if(s.find(word)!=std::string::npos)return true;
    return !(contains(section,"graphic")||contains(section,"gfx")||contains(section,"gs")||contains(section,"sound")||contains(section,"spu")||contains(section,"audio")||contains(section,"display")||contains(section,"control")||contains(section,"input"));
}
inline std::string hosted(const std::string& section,const std::string& key) {
    std::string s=lower(section+"/"+key);
    for(auto word:{"password","token","secret","username","account","analytics","telemetry","update","directory","folder","filename","path","window","fullscreen","hotkey","memstick","savestate","autoboot","bootiso","bios"}) if(s.find(word)!=std::string::npos)return "Managed by RetroHub or the standalone frontend.";
    return "";
}
struct Row {
    std::string key,section,label,type,value,defaultValue,readOnly;
    std::vector<std::string> choices,choiceValues; int choiceMin=0; double minimum=0,maximum=0,step=0;
};
inline std::string json(const std::vector<Row>& rows) {
    std::string out="[";bool first=true;
    for(auto& r:rows) { if(!first)out+=',';first=false;
        out+="{\"key\":"+quote(r.key)+",\"section\":"+quote(r.section)+",\"label\":"+quote(r.label)+",\"type\":"+quote(r.type)+",\"value\":"+quote(r.value)+",\"defaultValue\":"+quote(r.defaultValue)+",\"readOnly\":"+quote(r.readOnly)+",\"advanced\":"+(advanced(r.section,r.label)?"true":"false")+",\"restart\":true,\"choiceMin\":"+std::to_string(r.choiceMin)+",\"minimum\":"+text(r.minimum)+",\"maximum\":"+text(r.maximum)+",\"step\":"+text(r.step)+",\"choices\":[";
        for(size_t i=0;i<r.choices.size();i++){if(i)out+=',';out+=quote(r.choices[i]);}out+="],\"choiceValues\":[";
        for(size_t i=0;i<r.choiceValues.size();i++){if(i)out+=',';out+=quote(r.choiceValues[i]);}out+="]}";
    }return out+"]";
}
inline int copy(const std::string& s,char* output,int capacity) {
    if(s.size()>2*1024*1024)return 0;
    if(output&&capacity>static_cast<int>(s.size()))std::memcpy(output,s.c_str(),s.size()+1);
    return static_cast<int>(s.size()+1);
}
inline bool decode(const std::string& input,std::string& output) {
    auto digit=[](char c)->int {if(c>='0'&&c<='9')return c-'0';if(c>='A'&&c<='F')return c-'A'+10;if(c>='a'&&c<='f')return c-'a'+10;return -1;};
    output.clear();for(size_t i=0;i<input.size();i++){unsigned char c=input[i];if(c=='%'){if(i+2>=input.size())return false;int a=digit(input[++i]),b=digit(input[++i]);if(a<0||b<0)return false;c=static_cast<unsigned char>((a<<4)|b);}if(!c||c=='\n'||c=='\r')return false;output+=c;}return true;
}
inline std::map<std::string,std::string> profile(const char* directory) {
    std::map<std::string,std::string> result;if(!directory)return result;
    std::ifstream input(std::filesystem::u8path(std::string(directory)+"/retrohub-settings.profile"),std::ios::binary);
    std::string line;size_t total=0;
    while(std::getline(input,line)) {total+=line.size();if(total>1024*1024||result.size()>4096)return {};if(!line.empty()&&line.back()=='\r')line.pop_back();size_t tab=line.find('\t');if(tab==std::string::npos)continue;std::string key,value;if(decode(line.substr(0,tab),key)&&decode(line.substr(tab+1),value)&&key.size()<=512&&value.size()<=16384)result[key]=value;}
    return result;
}
}
