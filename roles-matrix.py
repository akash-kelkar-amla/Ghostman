import urllib.request,json,itertools,sys,re
B='http://127.0.0.1:5099/v1'
ids={}
def call(u,m,p,b=None):
    r=urllib.request.Request(B+p,method=m,data=None if b is None else json.dumps(b).encode(),headers={'Authorization':'Bearer '+u,'Content-Type':'application/json','X-Ghostman-Client-Version':'1.3.0'})
    try:
        with urllib.request.urlopen(r,timeout=15) as x: s,t=x.status,x.read().decode()
    except urllib.error.HTTPError as e: s,t=e.code,e.read().decode()
    return s,t
def san(t):
    for k,v in ids.items(): t=t.replace(k,v)
    t=re.sub(r'[0-9a-f]{32}','ID',t); return re.sub(r'\d{4}-\d\d-\d\dT[^"]*','T',t)
out=[]
def L(label,u,m,p,b=None):
    s,t=call(u,m,p,b); out.append(f'{label}|{u}|{m} {san(p)} {json.dumps(b)}|{s}|{san(t)[:300]}'); return s,t
E=lambda n:n+'<test domain>'
who=['alice','bob','carol','ed','cust','inv','dave']
roles={'bob':'admin','carol':'member','ed':'member','cust':'reviewer'}
for u in who: L('list0',u,'GET','/teams')
PERMS=['team:read','team:share','member:invite','member:remove_member','role:manage_roles','collection:share']
def setup(tag,perms):
    s,t=call('alice','POST','/teams',{'name':'T'+tag}); team=json.loads(t); tid=team.get('id') or team.get('Id'); ids[tid]='TEAM'
    L('role',  'alice','PUT',f'/teams/{tid}/roles/reviewer',{'permissions':perms})
    for u,r in roles.items(): L('invite','alice','POST',f'/teams/{tid}/invites',{'email':E(u),'role':r}); L('accept',u,'POST',f'/teams/{tid}/invites/accept')
    L('invite','alice','POST',f'/teams/{tid}/invites',{'email':E('inv'),'role':'admin'})
    return tid
def ops(tid,cid,u):
    n=u
    return [('GET',f'/teams/{tid}/members',None),('GET',f'/teams/{tid}/roles',None),('POST',f'/teams/{tid}/invites',{'email':E('new'+n)}),('POST',f'/teams/{tid}/invites',{'email':E('new2'+n),'role':'admin'}),('POST',f'/teams/{tid}/invites',{'email':E('new3'+n),'role':'owner'}),
     ('PATCH',f'/teams/{tid}/members/{E("carol")}',{'role':'reviewer'}),('PATCH',f'/teams/{tid}/members/{E("alice")}',{'role':'member'}),('PATCH',f'/teams/{tid}/members/{E(n)}',{'role':'owner'}),('PATCH',f'/teams/{tid}/members/{E("carol")}',{'role':'nosuch'}),
     ('PUT',f'/teams/{tid}/roles/x{n}',{'permissions':['team:read','member:invite']}),('PUT',f'/teams/{tid}/roles/owner',{'permissions':[]}),('PUT',f'/teams/{tid}/roles/Admin',{'permissions':['team:read','member:invite']}),('DELETE',f'/teams/{tid}/roles/x{n}',None),('DELETE',f'/teams/{tid}/roles/member',None),
     ('PATCH',f'/teams/{tid}',{'name':'R'+n}),('POST',f'/teams/{tid}/transfer-ownership',{'newOwnerEmail':E(n)}) if n!='alice' else ('GET',f'/teams',None),
     ('GET',f'/collections/{cid}/teams',None),('GET',f'/collections/{cid}/members',None),('GET',f'/collections/{cid}/changes?since=0',None),
     ('POST',f'/collections/{cid}/changes',[{'id':'r-'+n,'baseRevision':0,'request':{'id':'r-'+n,'name':n,'method':'GET','url':'http://x'}}]),('POST',f'/collections/{cid}/members',{'email':E('z'+n)}),('POST',f'/collections/{cid}/teams',{'teamId':tid,'role':'viewer'}),('POST',f'/collections/{cid}/teams',{'teamId':tid,'role':'editor'}),
     ('DELETE',f'/teams/{tid}/members/{E("carol")}',None),('POST',f'/teams/{tid}/invites',{'email':E('carol'),'role':'member'}),('DELETE',f'/collections/{cid}',None),('DELETE',f'/teams/{tid}',None)]
k=0
for share in ('editor','viewer'):
  for perms in [PERMS,['team:read']]+[['team:read',x] for x in PERMS[1:]]:
    for u in who:
        k+=1; tid=setup(str(k),perms); s,t=call('alice','POST','/collections',{'name':'C'}); cid=json.loads(t)['id']; ids[cid]='COL'
        L('share','alice','POST',f'/collections/{cid}/teams',{'teamId':tid,'role':share})
        for m,p,b in ops(tid,cid,u): L(f'{share}/{perms[-1]}/{len(perms)}',u,m,p,b)
        call('alice','DELETE',f'/collections/{cid}'); call('alice','DELETE',f'/teams/{tid}')
        for x in who: call(x,'DELETE',f'/teams/{tid}/members/me')
for p in ('/status','/teams','/collections'):
  s=0
  try: s=urllib.request.urlopen('http://127.0.0.1:5099'+p,timeout=5).status
  except urllib.error.HTTPError as e: s=e.code
  out.append(f'unversioned|-|GET {p}|{s}|')
open(sys.argv[1],'w',encoding='utf8').write('\n'.join(out)); 
import collections; print(len(out),collections.Counter(l.split('|')[3] for l in out))
