// Included by native Config.cpp so the real ConfigSectionMeta tables stay the
// single source of truth, including types, ranges and choices.
#include "../include/rh_settings_profile.h"

static std::string RhPspReadOnly(const ConfigSectionMeta& meta,const ConfigSetting& setting)
{
    std::string key(setting.IniKey());auto reason=rhsettings::hosted(std::string(meta.section),key);
    if(!reason.empty())return reason;
    if(setting.Flags()&CfgFlag::DONT_SAVE)return "Internal transient setting, not a saved emulator option.";
    using Type=ConfigSetting::Type;
    if(setting.type_==Type::TYPE_PATH||setting.type_==Type::TYPE_TOUCH_POS||setting.type_==Type::TYPE_CUSTOM_BUTTON||setting.type_==Type::TYPE_STRING_VECTOR)
        return "Managed by RetroHub's paths or controller/touch interface.";
    for(auto locked:{"GraphicsBackend","DisabledGraphicsBackends","SoftwareRenderer","MultiThreading","InflightFrames","AndroidHwScale","AndroidAudioBackend","EnablePlugins","EnableFileHandlerPlugins"})
        if(key==locked)return "Fixed by this embedded graphics/frontend build.";
    return "";
}
static std::unique_ptr<ConfigBlock> RhPspDefaultBlock(const ConfigSectionMeta& meta)
{
    auto block=meta.configBlock->NewDefault(meta.section);
    if(!block)block=std::make_unique<Config>();
    if(!block->ResetToDefault(meta.section))for(size_t i=0;i<meta.settingsCount;i++)meta.settings[i].ReadFromIniSection(block.get(),nullptr,true);
    if(meta.configBlock==&g_Config&&std::string_view(meta.section)=="Sound")
    {
        // PPSSPP's legacy-volume default callbacks read g_Config. Schema
        // discovery can run before that live config is initialized, so derive
        // these defaults from the reset copy instead of exporting mute (0).
        auto* sound=static_cast<Config*>(block.get());
        sound->iGameVolume=LegacyVolumeToNewVolume(sound->iLegacyGameVolume,100);
        sound->iReverbVolume=LegacyVolumeToNewVolume(sound->iLegacyReverbVolume,200);
        sound->iAchievementVolume=MultiplierToVolume100(static_cast<float>(sound->iLegacyAchievementVolume)/10.f);
        sound->iGamePreviewVolume=sound->iUIVolume;
    }
    return block;
}
static std::string RhPspValue(const ConfigSetting& setting,ConfigBlock* block)
{
    IniFile ini;auto* section=ini.GetOrCreateSection("value");setting.WriteToIniSection(block,section);
    std::string value;section->Get(setting.IniKey(),&value);return value;
}
extern "C" int rh_ppsspp_config_json(char* output,int capacity)
{
    try {
        std::vector<rhsettings::Row> rows;
        for(const auto& meta:g_sectionMeta) {
            auto defaults=RhPspDefaultBlock(meta);
            for(size_t i=0;i<meta.settingsCount;i++) {
                const auto& setting=meta.settings[i];if(setting.IniKey().empty())continue;
                rhsettings::Row row;row.section=std::string(meta.section);row.label=std::string(setting.IniKey());row.key=row.section+"/"+row.label;
                row.value=row.defaultValue=RhPspValue(setting,defaults.get());row.type=rhsettings::infer(row.defaultValue);row.readOnly=RhPspReadOnly(meta,setting);
                const auto& info=setting.Info();if(info.labelDefault)row.label=info.labelDefault;else if(info.label)row.label=info.label;
                row.minimum=info.minValue;row.maximum=info.maxValue;row.step=info.step;row.choiceMin=info.choiceMin;
                if(info.choices&&setting.type_==ConfigSetting::Type::TYPE_INT) {
                    auto* value=const_cast<int*>(static_cast<const int*>(setting.GetVoidPtr(defaults.get())));int original=*value;
                    for(int n=0;n<info.choiceCount;n++){*value=info.choiceMin+n;row.choices.emplace_back(info.choices[n]);row.choiceValues.push_back(RhPspValue(setting,defaults.get()));}*value=original;
                }
                rows.push_back(std::move(row));
            }
        }return rhsettings::copy(rhsettings::json(rows),output,capacity);
    }catch(...){return 0;}
}
extern "C" void rh_ppsspp_config_defaults()
{
    for(const auto& meta:g_sectionMeta)if(!meta.configBlock->ResetToDefault(meta.section))
        for(size_t i=0;i<meta.settingsCount;i++)meta.settings[i].ReadFromIniSection(meta.configBlock,nullptr,true);
}
extern "C" void rh_ppsspp_config_profile(const char* directory)
{
    auto profile=rhsettings::profile(directory);
    for(const auto& meta:g_sectionMeta)for(size_t i=0;i<meta.settingsCount;i++) {
        const auto& setting=meta.settings[i];if(!RhPspReadOnly(meta,setting).empty())continue;
        auto value=profile.find(std::string(meta.section)+"/"+std::string(setting.IniKey()));if(value==profile.end())continue;
        IniFile ini;auto* section=ini.GetOrCreateSection(meta.section);section->Set(setting.IniKey(),value->second);
        setting.ReadFromIniSection(meta.configBlock,section,false);
    }
}
