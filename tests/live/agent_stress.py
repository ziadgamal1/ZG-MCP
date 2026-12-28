"""Three agents edit non-stop. Run only on a throwaway model named ZGTEST_agents, with Full permission.
Usage: agent_stress.py <zg-mcp.exe> <seconds> <label>. Prints freezes, memory and results as JSON.
"""
import ctypes,json,random,subprocess,sys,threading,time,collections
from ctypes import wintypes as w
shim,secs,label=sys.argv[1],int(sys.argv[2]),sys.argv[3]
u=ctypes.WinDLL('user32'); k=ctypes.WinDLL('kernel32'); ps=ctypes.WinDLL('psapi')
u.SendMessageTimeoutW.argtypes=[w.HWND,w.UINT,w.WPARAM,w.LPARAM,w.UINT,w.UINT,ctypes.POINTER(ctypes.c_size_t)]
k.OpenProcess.restype=w.HANDLE; u.GetGuiResources.argtypes=[w.HANDLE,w.DWORD]
class PMC(ctypes.Structure): _fields_=[('cb',w.DWORD),('pf',w.DWORD)]+[(n,ctypes.c_size_t) for n in ('pws','ws','a','b','c','d','pagefile','peak','private')]
ps.GetProcessMemoryInfo.argtypes=[w.HANDLE,ctypes.c_void_p,w.DWORD]
class Agent:
    def __init__(s,name):
        s.name=name; s.p=subprocess.Popen([shim],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL); s.n=0; s.codes=collections.Counter(); s.lat=[]; s.dead=None
        s.rpc('initialize',dict(protocolVersion='2025-06-18',capabilities={},clientInfo=dict(name=name,version='1')))
    def rpc(s,m,p):
        s.n+=1; s.p.stdin.write(json.dumps(dict(jsonrpc='2.0',id=s.n,method=m,params=p)).encode()+b'\n'); s.p.stdin.flush()
        l=s.p.stdout.readline()
        if not l: raise EOFError('shim closed (exit %s)'%s.p.wait())
        return json.loads(l)
    def call(s,tool,**a):
        t=time.time(); r=s.rpc('tools/call',dict(name=tool,arguments=a))['result']; b=r.get('structuredContent') or json.loads(r['content'][0]['text'])
        s.lat.append(time.time()-t); s.codes[tool+':'+('ok' if b.get('ok') else b.get('code','?'))]+=1; return b
def ids(b):
    out=[]
    def walk(x,key=''):
        if isinstance(x,dict): [walk(v,q) for q,v in x.items()]
        elif isinstance(x,list): [walk(v,key) for v in x]
        elif isinstance(x,int) and key in ('id','elementId','elementIds','createdIds','ids','wallIds','pipeIds'): out.append(x)
    walk(b.get('data') or {}); return list(dict.fromkeys(out))
A=[Agent(n) for n in ('claude-sim','agy-sim','codex-sim')]
st=A[0].call('revit_status')['data']; assert 'ZGTEST_agents' in st['activeDocument'],st; pid=st['pid']
H=k.OpenProcess(0x0410,False,pid); hw=[]
@ctypes.WINFUNCTYPE(w.BOOL,w.HWND,w.LPARAM)
def cb(h,l):
    p=w.DWORD(); u.GetWindowThreadProcessId(h,ctypes.byref(p)); b=ctypes.create_unicode_buffer(300); u.GetWindowTextW(h,b,300)
    if p.value==pid and u.IsWindowVisible(h) and 'Autodesk Revit' in b.value: hw.append(h)
    return True
u.EnumWindows(cb,0)
lv=[l for l in A[0].call('model_summary')['data']['levels']]; level=lv[0]['id']
views=[v['id'] for v in A[0].call('list_views')['data'].get('views',[]) or []] or [i for i in ids(A[0].call('list_views'))]
views=views[:8]; shared=ids(A[0].call('create_walls',pointsMm=[[300000,0,0],[306000,0,0]],levelId=level))[:1]
print('views',len(views),'shared',shared)
stop=time.time()+secs; mon=[]; freeze=[]
def monitor():
    while time.time()<stop+3:
        m=PMC(); m.cb=ctypes.sizeof(m); ps.GetProcessMemoryInfo(H,ctypes.byref(m),m.cb); mon.append((u.GetGuiResources(H,0),u.GetGuiResources(H,1),m.private>>20))
        t=time.time(); r=ctypes.c_size_t()
        if hw: u.SendMessageTimeoutW(hw[0],0,0,0,0,60000,ctypes.byref(r)); freeze.append(time.time()-t)
        time.sleep(.05)
def run(a,i):
    R=random.Random(i); own=[]; y=0
    try:
        while time.time()<stop:
            c=R.random(); x=100000+i*60000; y=(y+700)%100000
            if c<.3 or not own: own+=ids(a.call('create_walls',pointsMm=[[x,y,0],[x+4000,y,0]],levelId=level))[:1]
            elif c<.45: a.call('create_pipes',pointsMm=[[x+10000,y,2800],[x+14000,y,2800]],levelId=level)
            elif c<.6: a.call('set_parameters',updates=[dict(id=own[-1],name='ALL_MODEL_INSTANCE_COMMENTS',value='%s %d'%(a.name,a.n))])
            elif c<.7: a.call('set_parameters',updates=[dict(id=shared[0],name='ALL_MODEL_INSTANCE_COMMENTS',value=a.name)])
            elif c<.8: a.call('delete_elements',elementIds=[own.pop(0)],dry_run=False)
            elif c<.87 and views: a.call('open_view',id=R.choice(views))
            elif c<.94: a.call('view_capture',widthPx=1024)
            else: a.call('find_elements',category='OST_Walls')
    except Exception as e: a.dead=repr(e)[:200]
T=[threading.Thread(target=run,args=(a,i)) for i,a in enumerate(A)]+[threading.Thread(target=monitor)]
[t.start() for t in T]; [t.join() for t in T]
alive=k.WaitForSingleObject(H,0)!=0
out=dict(label=label,revit_alive=alive,windows=len(hw),gdi=[mon[0][0],max(m[0] for m in mon),mon[-1][0]],user=[mon[0][1],max(m[1] for m in mon)],private_mb=[mon[0][2],max(m[2] for m in mon),mon[-1][2]],longest_freeze_s=round(max(freeze or [0]),2),freezes_over_1s=sum(f>1 for f in freeze),pings=len(freeze))
for a in A: out[a.name]=dict(calls=a.n,dead=a.dead,slowest_s=round(max(a.lat),2),median_ms=round(sorted(a.lat)[len(a.lat)//2]*1000))
tot=collections.Counter(); [tot.update(a.codes) for a in A]; out['results']=dict(sorted(tot.items()))
print(json.dumps(out,indent=1)); [a.p.kill() for a in A]
