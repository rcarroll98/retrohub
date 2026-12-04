"""Task-scoped RG Slide checks. Observe XML before each input; preserve user values."""
import argparse,json,re,sqlite3,subprocess,tempfile,time
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
ADB=str(Path.home()/'AppData/Local/Android/Sdk/platform-tools/adb.exe')
SERIAL='RGSLD005117697'
def adb(*args):
    result=subprocess.run([ADB,'-s',SERIAL,*args],capture_output=True,check=True)
    return result.stdout
def state():
    import xml.etree.ElementTree as ET
    adb('shell','uiautomator','dump','/sdcard/retrohub-settings-test.xml')
    data=adb('exec-out','cat','/sdcard/retrohub-settings-test.xml')
    (ROOT/'native/build/rg-settings-test.xml').write_bytes(data)
    return list(ET.fromstring(data).iter('node'))
def visible(node):
    bounds=list(map(int,re.findall(r'\d+',node.get('bounds',''))))
    return len(bounds)==4 and bounds[2]>bounds[0] and bounds[3]>bounds[1]
def click_node(node):
    bounds=list(map(int,re.findall(r'\d+',node['bounds'] if isinstance(node,dict) else node.get('bounds'))))
    adb('shell','input','tap',str((bounds[0]+bounds[2])//2),str((bounds[1]+bounds[3])//2))
def tap(text):
    nodes=state()
    found=[n for n in nodes if visible(n) and n.get('text')==text]
    if len(found)!=1:found=[n for n in nodes if visible(n) and text in n.get('text','')]
    if len(found)!=1:raise RuntimeError(f'Expected one visible {text!r}; found {len(found)}')
    click_node(found[0]);time.sleep(.5);after=state()
    # Android can report the outgoing page during a MAUI navigation animation.
    for _ in range(3):
        if [n.get('text') for n in after if n.get('text')]!=[n.get('text') for n in nodes if n.get('text')]:break
        after=state()
    return after
def brief(nodes):return [(n.get('text'),n.get('bounds')) for n in nodes if n.get('text')][:24]
def search(value):
    nodes=state();edit=[n for n in nodes if n.get('class') in ('android.widget.EditText','android.widget.AutoCompleteTextView') and visible(n)]
    if len(edit)!=1:raise RuntimeError('Expected one search input')
    click_node(edit[0]);adb('shell','input','keycombination','113','29');adb('shell','input','keyevent','67')
    if value:adb('shell','input','text',value)
    nodes=state()
    if not any(n.get('class') in ('android.widget.EditText','android.widget.AutoCompleteTextView') and n.get('text')==value for n in nodes):raise RuntimeError('Search did not retain the complete query: '+value)
    ime=adb('shell','dumpsys','input_method').decode(errors='replace')
    if 'mInputShown=true' in ime or 'isInputViewShown=true' in ime:adb('shell','input','keyevent','4')
    return state()
def settings_root():
    for _ in range(6):
        nodes=state();texts=[n.get('text') for n in nodes]
        if 'Settings' in texts and 'Dolphin' in texts:return
        if 'Settings' in texts and 'Library' in texts:tap('Settings');return
        adb('shell','input','gamepad','keyevent','97')
    raise RuntimeError('Could not return to Settings root')
def suite():
    baseline=json.loads((ROOT/'native/build/rg-settings-baseline.json').read_text())
    report=json.loads((ROOT/'native/build/rg-settings-matrix.json').read_text())
    cases=[('Dolphin','Dolphin',[('VSync','VSync','Graphics/Hardware/VSync'),('SkipIPL','SkipIPL','Dolphin/Core/SkipIPL')]),
      ('ArmsX2','ArmsX2',[('VsyncEnable','VsyncEnable','EmuCore/GS/VsyncEnable'),('EnablePatches','EnablePatches','EmuCore/EnablePatches')]),
      ('Ppsspp','Ppsspp',[('Smart','Smart 2D texture filtering','Graphics/Smart2DTexFiltering'),('SeparateSASThread','SeparateSASThread','CPU/SeparateSASThread')]),
      ('Xbox','Xbox',[('fxaa','fxaa','Graphics/fxaa'),('uncap','uncap','Advanced/uncap')])]
    for name,engine,tests in cases:
        if all(any(r['engine']==name and r['key']==key for r in report) for _,_,key in tests):continue
        settings_root();tap(name)
        for index,(query,label,key) in enumerate(tests):
            if index:tap('Standard settings')
            search(query);tap(label+' \u00b7')
            nodes=state();configured=next(n.get('text') for n in nodes if n.get('text','').startswith('Configured:'))
            original='true' in configured.split('\u00b7')[0].lower()
            tap('Off' if original else 'On')
            expected='false' if original else 'true'
            assert any(n.get('text','').lower().startswith('configured: '+expected) for n in state()),(name,key,'save')
            # Reopen the editor to verify the value comes back from SQLite.
            tap('Back to settings');tap(label+' \u00b7')
            assert any(n.get('text','').lower().startswith('configured: '+expected) for n in state()),(name,key,'reopen')
            own=json.loads(baseline.get('emulator-settings-v1-'+engine+'-defaults','{}'))
            if key in own:tap('On' if own[key].lower()=='true' else 'Off')
            else:tap('Use emulator default')
            assert any(n.get('text','').lower().startswith('configured: '+str(original).lower()) for n in state()),(name,key,'reset')
            report.append({'engine':name,'section':'advanced' if index else 'standard','key':key,'search':True,'save':True,'reopen':True,'reset':True})
            print(json.dumps(report[-1]),flush=True)
            (ROOT/'native/build/rg-settings-matrix.json').write_text(json.dumps(report,indent=2))
            tap('Back to settings')
    settings_root()
    after=snapshot()
    normalize=lambda rows:{k:json.loads(v) if k.startswith('emulator-settings-') else v for k,v in rows.items() if v not in ('{}','')}
    assert normalize(after)==normalize(baseline),'Preference baseline changed'
    print('All eight Android standard/advanced setting checks passed; baseline restored.',flush=True)
def snapshot():
    with tempfile.NamedTemporaryFile(dir=ROOT/'native/build',suffix='.db',delete=False) as temporary:
        temporary.write(adb('exec-out','run-as','local.retrohub.app','cat','files/retrohub.db'));path=Path(temporary.name)
    db=None
    try:
        db=sqlite3.connect('file:'+path.as_posix()+'?mode=ro',uri=True)
        return dict(db.execute("SELECT Key,Value FROM MetadataState WHERE Key LIKE 'emulator-settings-v1-%' OR Key LIKE 'graphics-resolution-%'"))
    finally:
        if db is not None:db.close()
        path.unlink()
parser=argparse.ArgumentParser();parser.add_argument('command',choices=['state','tap','back','search','baseline','settings','suite']);parser.add_argument('value',nargs='?');args=parser.parse_args()
if args.command=='state':print(json.dumps(brief(state()),ensure_ascii=True))
elif args.command=='tap':print(json.dumps(brief(tap(args.value)),ensure_ascii=True))
elif args.command=='back':adb('shell','input','gamepad','keyevent','97');print(json.dumps(brief(state()),ensure_ascii=True))
elif args.command=='search':
    print(json.dumps(brief(search(args.value)),ensure_ascii=True))
elif args.command=='baseline':
    path=ROOT/'native/build/rg-settings-baseline.json';path.write_text(json.dumps(snapshot(),indent=2),encoding='utf-8');print('Saved settings-only baseline:',path)
elif args.command=='settings':
    print(json.dumps(snapshot(),ensure_ascii=True))
elif args.command=='suite':suite()
