import json,sys,os
p=os.environ.get('GLOWLINE_DATA_DIR','').replace(os.sep,'/')+'/settings.json'
s=json.load(open(p,encoding='utf-8'))
v=s['ActiveDesign']['Visualizer']
for kv in sys.argv[1:]:
    k,val=kv.split('=',1)
    try:
        v[k]=json.loads(val)
    except Exception:
        v[k]=val
json.dump(s,open(p,'w',encoding='utf-8'),indent=2)
print({k:v[k] for k in ('BackgroundFile','BackgroundSpeed','LyricsBackdrop')})
