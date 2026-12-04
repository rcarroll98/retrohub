import pathlib,sys,json
root=pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0,str(root/'build/settings-python'))
import yaml
schema=yaml.safe_load((root.parent/'retro/third_party/xemu/config_spec.yml').read_text())
rows=[]
def walk(node,path):
    if isinstance(node,str):node={'type':node}
    if not isinstance(node,dict):return
    if 'type' not in node:
        for key,value in node.items():walk(value,path+[key])
        return
    kind=node['type'];name=path[-1];section='.'.join(path[:-1]);key='/'.join(path)
    default=node.get('default',False if kind=='bool' else 0 if kind in ('integer','number','float') else '')
    choices=[str(v) for v in node.get('values',[])]
    if kind=='enum' and not default:default=choices[0] if choices else ''
    value=str(default).lower() if isinstance(default,bool) else str(default)
    reason=''
    text=key.lower()
    if any(w in text for w in ('token','password','path','directory','_dir','window/last','gamepad_mappings','bindings','peripherals','sys/files','snapshot','welcome','update','setup_nvidia_profile','last_viewed')):reason='Managed by RetroHub or the standalone frontend.'
    if kind=='array':reason='Structured device mappings require the standalone frontend.'
    if 'debug' in text:reason='Standalone debug windows are unavailable in the embedded player.'
    if key=='input/background_input_capture':reason='Required by RetroHub controller routing.'
    advanced=not (path[0] in ('display','audio','input')) or any(w in text for w in ('debug','jit','renderer','worker','skip'))
    rows.append(dict(key=key,section=section,label=name,type='bool' if kind=='bool' else 'int' if kind=='integer' else 'float' if kind in ('number','float') else 'string',value=value,defaultValue=value,readOnly=reason,advanced=advanced,restart=True,choices=choices,choiceValues=choices,choiceMin=0,minimum=0,maximum=0,step=0))
walk(schema,[])
encoded=json.dumps(rows,separators=(',',':'))
(root/'src/xemu_settings_generated.inc').write_text('/* Generated from xemu/config_spec.yml */\nstatic const char rh_xemu_schema[] = '+json.dumps(encoded)+';\n')
print('Generated',len(rows),'native xemu settings')
