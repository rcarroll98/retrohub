import ctypes, json, os, sys
from pathlib import Path
root=Path(__file__).resolve().parents[2]
directory=root/'dotnet/RetroHub.App/Platforms/Windows/libs/x64'
handles=[os.add_dll_directory(str(directory)),os.add_dll_directory(str(directory/'pcsx2'))]
file,symbol=sys.argv[1:]
module=ctypes.CDLL(str(directory/file))
call=getattr(module,symbol);call.argtypes=[ctypes.c_void_p,ctypes.c_int];call.restype=ctypes.c_int
size=call(None,0)
assert 2<size<=2097152,size
buffer=ctypes.create_string_buffer(size)
assert call(buffer,size)==size
rows=json.loads(buffer.value)
keys=[r['key'] for r in rows]
duplicates=sorted({k for k in keys if keys.count(k)>1})
print(json.dumps({'module':file,'count':len(rows),'editable':sum(not r['readOnly'] for r in rows),'advanced':sum(r['advanced'] for r in rows),'duplicates':duplicates}))
out=root/'native/build'/('settings-'+Path(file).stem+'.json')
out.write_text(json.dumps(rows,indent=2),encoding='utf-8')
