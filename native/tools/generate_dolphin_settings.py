"""Generate references to Dolphin's actual compiled Config::Info definitions."""
import pathlib,re
root=pathlib.Path(__file__).resolve().parents[1]
headers=root.parent/'retro/third_party/dolphin/Source/Core/Core/Config'
selected=[]
for header in sorted(headers.glob('*.h')):
    content=header.read_text(encoding='utf-8')
    body=[]
    for line in content.splitlines():
        if re.match(r'\s*#\s*(if|ifdef|ifndef|elif|else|endif)\b',line):body.append(line)
        match=re.search(r'extern\s+const\s+Info<.+?>\s+(\w+)\s*;',line)
        array=re.search(r'extern\s+const\s+std::array<Info<.+?>,\s*\d+>\s+(\w+)\s*;',line)
        if match:body.append(f'    visit(Config::{match[1]});')
        if array:body.append(f'    for(const auto& info:Config::{array[1]})visit(info);')
    if any('visit(' in s for s in body):selected.append((header.name,body))
out=['// Generated from native Dolphin Config::Info declarations.']
out += [f'#include "Core/Config/{name}"' for name,_ in selected]
out += ['static void RhDolphinVisitSettings(auto&& visit) {']
out += [line for _,body in selected for line in body]
out += ['}']
target=root/'src/dolphin_settings_generated.inc'
target.write_text('\n'.join(out)+'\n',encoding='utf-8')
print(f'Generated native Dolphin settings from {len(selected)} configuration headers')
