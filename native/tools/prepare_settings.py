import pathlib,subprocess,sys
root=pathlib.Path(__file__).resolve().parents[1]
subprocess.run([sys.executable,str(root/'tools/generate_dolphin_settings.py')],check=True)
config=root.parent/'retro/third_party/ppsspp/Core/Config.cpp'
include='#include "../../../../native/src/ppsspp_settings_impl.inc"'
text=config.read_text(encoding='utf-8')
if include not in text: config.write_text(text.rstrip()+'\n\n'+include+'\n',encoding='utf-8')
