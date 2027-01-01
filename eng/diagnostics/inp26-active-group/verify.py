#!/usr/bin/env python3
"""First-push INP26 full-group workload: correctness only, never timing."""
import hashlib,json,os,pathlib,re,resource,shlex,shutil,signal,stat,subprocess as sp,sys,time
P=pathlib.Path
BASE='d5c489f080b7f17c5cfe6a2a6afd038ef38ac3de'
BRANCH='ci/26-group-loss-untimed-r2'
HELPER='eng/diagnostics/inp26-active-group'
WORKFLOW='.github/workflows/inp26-group-loss-untimed.yml'
MANIFEST_SHA='548ce6c5ba20ca607112ee7350d6216ad6dcf190511601f3c3888a818d8d82c7'
SDKVER='10.0.405';RUNTIME='10.0.16'
ROLES=('stock','fixed')
MEM=5450000;DISK=8*1024**3;CAP=2*1024**3
LOG_MAX=32*1024**2;TRACE_MAX=16*1024**2;MAX_GAP=2.0;INTERVAL=.35;END={'Z','X'}
SDK_PINS={
'dotnet':'288647045e707e5f1bdb1123049f41bbbe676431ecfbcd42fe9ae7a6ec4e9faf',
'host/fxr/10.0.16/libhostfxr.so':'7657ed46d3566133d6f605ab53319750c7ef1fa33e40a14668981bf7fb5a31ae',
'sdk/10.0.405/Microsoft.NETCoreSdk.BundledVersions.props':'666fe1a2d25434baf2a2691c515e0dc52e542ab7f7210f268a77c2bb0bd1e601',
'sdk/10.0.405/Roslyn/bincore/Microsoft.CodeAnalysis.CSharp.dll':'20fffcb0c475a1347ecbf3bcd7bb98e449260699a63ac55d6d2e165bd7e16296',
'sdk/10.0.405/Roslyn/bincore/Microsoft.CodeAnalysis.dll':'6f4b791cc1f841c1dab5984db68fbefe21994f45ecb34595e6645ecda835393f',
'sdk/10.0.405/Roslyn/bincore/csc':'9bf359222c9b7f6476eb691319c6dc4db0d1a9f26bd5652e89d43ef78d7aeffd',
'sdk/10.0.405/Roslyn/bincore/csc.dll':'0136e1d934fb500b2390b3ebf4aaaf0758fcb69fd9ffacd11cabaa3aa16e46b8',
'sdk/10.0.405/Sdks/Microsoft.NET.Sdk/analyzers/Microsoft.CodeAnalysis.CSharp.NetAnalyzers.dll':'37c093619428775afb02af6537a72f169b8113a6ee1abd89c75b6b738fa1ab43',
'sdk/10.0.405/Sdks/Microsoft.NET.Sdk/analyzers/Microsoft.CodeAnalysis.NetAnalyzers.dll':'3cc98ec6f3808ccb89573baf684e6d50dc2f2707c8a5c5fc65338c69b0b69d7c',
'sdk/10.0.405/Sdks/Microsoft.NET.Sdk/targets/Microsoft.NET.Sdk.Analyzers.targets':'d5442ad54dbc954440fb344eceb5ae8b3c61cf76971c1b6943e14befcd00098e',
'shared/Microsoft.NETCore.App/10.0.16/libclrjit.so':'a4c59375c2736304a393746ee05cee5be56e4a06877194afda3f32b487322f70',
'shared/Microsoft.NETCore.App/10.0.16/libcoreclr.so':'c748a894a435e6665ede96cec5e25a4d1ab0be845adf74578ce93cf50c3934a3',
'shared/Microsoft.NETCore.App/10.0.16/libhostpolicy.so':'ea202d4c99f5127574abc728ef96c53260cea5a969ebe3dd93e63c7847cfe41e'}
def check(ok,msg):
    if not ok:raise RuntimeError(str(msg))
def sha(b):return hashlib.sha256(b).hexdigest()
def blob(b):return hashlib.sha1(b'blob '+str(len(b)).encode()+b'\0'+b).hexdigest()
def raw(p,h=None):
    p=P(p);st=p.lstat();check(p.resolve()==p and stat.S_ISREG(st.st_mode) and not p.is_symlink(),'canonical file')
    b=p.read_bytes();post=p.lstat();check((st.st_dev,st.st_ino,st.st_mode,st.st_size,st.st_mtime_ns,st.st_ctime_ns)==(post.st_dev,post.st_ino,post.st_mode,post.st_size,post.st_mtime_ns,post.st_ctime_ns) and len(b)==st.st_size and (h is None or sha(b)==h),'immutable file seal');return b
def digest(p):return sha(raw(p))
def jhash(x):return sha(json.dumps(x,sort_keys=True,separators=(',',':')).encode())
def doc(p,h=None):return json.loads(raw(p,h))
def write(p,x):
    with P(p).open('x',encoding='utf8') as f:
        json.dump(x,f,sort_keys=True,indent=2);f.write('\n');f.flush();os.fsync(f.fileno())
def exclusive(p,b,mode=0o644):
    fd=os.open(p,os.O_WRONLY|os.O_CREAT|os.O_EXCL|os.O_NOFOLLOW,mode)
    with os.fdopen(fd,'wb') as f:f.write(b);f.flush();os.fsync(f.fileno())
def absent(p):return not p.exists() and not p.is_symlink()
def folder(p):
    p.mkdir(mode=0o700);check(p.resolve()==p and p.stat().st_uid==os.getuid(),'fresh private directory');return p
def safe_rel(n):
    p=P(n);check(not p.is_absolute() and p.as_posix()==n and all(x not in ('.','..','') for x in p.parts),'safe relative leaf');return p
def git(cwd,*args,binary=False):
    e={'PATH':'/usr/bin:/bin','HOME':str(temp),'LANG':'C.UTF-8','LC_ALL':'C.UTF-8','GIT_CONFIG_NOSYSTEM':'1','GIT_CONFIG_GLOBAL':'/dev/null','GIT_TERMINAL_PROMPT':'0','GIT_OPTIONAL_LOCKS':'0'}
    b=sp.check_output(['/usr/bin/git','-c','core.autocrlf=false','-c','core.hooksPath=/dev/null',*map(str,args)],cwd=cwd,env=e,timeout=60,stderr=sp.PIPE)
    return b if binary else b.decode().strip()
def index(cwd):
    out={}
    for row in git(cwd,'ls-files','-s','-z',binary=True).split(b'\0'):
        if not row:continue
        a,b=row.split(b'\t',1);m,g,s=a.decode().split();n=b.decode()
        check(s=='0' and n not in out,'index stage');safe_rel(n);out[n]=(m,g)
    return out
def regular_tree(p):
    check(p.resolve()==p and p.is_dir() and not p.is_symlink(),'owned canonical tree')
    result={}
    for x in p.rglob('*'):
        st=x.lstat();check(not x.is_symlink() and st.st_uid==os.getuid() and st.st_dev==p.stat().st_dev,'owned tree leaf')
        if stat.S_ISDIR(st.st_mode):continue
        check(stat.S_ISREG(st.st_mode) and st.st_nlink==1,'private file');result[x.relative_to(p).as_posix()]=digest(x)
    return result
def process_info(pid):
    try:s=(P('/proc')/str(pid)/'stat').read_text()
    except (FileNotFoundError,ProcessLookupError):return None
    i=s.rfind(')');j=s.index('(');a=s[i+2:].split();check(i>j and len(a)>19,'proc stat')
    return a[0],int(a[1]),int(a[2]),int(a[3]),int(a[19])
def owned(i,pid,start):
    return i is not None and start is not None and pid>1 and pid not in (os.getpgrp(),os.getsid(0)) and i[1]==os.getpid() and i[2]==i[3]==pid and i[4]==start
def live_session(pid,known):
    group=[];other=[]
    for p in P('/proc').iterdir():
        if not p.name.isdecimal():continue
        n=int(p.name);i=process_info(n)
        if i is None or i[0] in END or i[3]!=pid:continue
        if i[2]!=pid:other.append(n);continue
        check(known.get(n,i[4])==i[4],'owned process reused');known[n]=i[4];group.append(n)
    return sorted(group),sorted(other)
def ipc_allowed(p,st,pid,known):
    if p.parent!=tmp or pid is None:return False
    match=re.fullmatch(r'dotnet-diagnostic-(\d+)-(\d+)-socket',p.name) if stat.S_ISSOCK(st.st_mode) else re.fullmatch(r'clr-debug-pipe-(\d+)-(\d+)-(?:in|out)',p.name) if stat.S_ISFIFO(st.st_mode) else None
    if not match:return False
    n,start=map(int,match.groups());i=process_info(n)
    if i is not None and i[0] not in END:
        if i[2]!=pid or i[3]!=pid or i[4]!=start or known.get(n,start)!=start:return False
        known[n]=start
    return known.get(n)==start
def stage_size(pid=None,known=None):
    known={} if known is None else known
    size=0;uid=os.getuid();dev=work.stat().st_dev
    for rootdir in (work,out):
        def onerror(e):
            if not isinstance(e,FileNotFoundError):raise e
        for d,dirs,files in os.walk(rootdir,followlinks=False,onerror=onerror):
            for name in dirs+files:
                p=P(d)/name
                try:st=p.lstat()
                except FileNotFoundError:continue
                check(st.st_dev==dev and st.st_uid==uid,'foreign stage entry')
                check(not stat.S_ISLNK(st.st_mode),'unexpected stage symlink')
                if not (stat.S_ISREG(st.st_mode) or stat.S_ISDIR(st.st_mode) or ipc_allowed(p,st,pid,known)):
                    try:p.lstat()
                    except FileNotFoundError:continue
                    raise RuntimeError('unowned or residual stage special file')
                size+=st.st_blocks*512
    return size
def cgroup_headroom():
    entries=[s[3:] for s in P('/proc/self/cgroup').read_text().splitlines() if s.startswith('0::')]
    check(len(entries)==1,'hosted cgroup v2 ownership')
    path=P('/sys/fs/cgroup')/entries[0].lstrip('/')
    check(path.resolve()==path and path.is_dir() and path.is_relative_to(P('/sys/fs/cgroup')),'actual cgroup path')
    current=path;values=[]
    while current.is_relative_to(P('/sys/fs/cgroup')):
        limit=current/'memory.max';usage=current/'memory.current'
        if limit.is_file() or usage.is_file():
            check(limit.is_file() and usage.is_file(),'cgroup memory pair')
            ceiling=limit.read_text().strip();used=int(usage.read_text())
            if ceiling!='max':values.append(int(ceiling)-used)
        if current==P('/sys/fs/cgroup'):break
        current=current.parent
    return min(values)//1024 if values else None
def no_foreign_private_process(pid):
    for d in P('/proc').iterdir():
        if not d.name.isdecimal():continue
        n=int(d.name)
        if n==os.getpid():continue
        i=process_info(n)
        if i is None or i[0] in END or (pid is not None and i[2]==i[3]==pid):continue
        for name in ('exe','cwd'):
            try:p=P(os.readlink(d/name))
            except (FileNotFoundError,ProcessLookupError,PermissionError):continue
            check(not (p.is_absolute() and (p.is_relative_to(work) or p.is_relative_to(sdk))),'unowned process in private comparison stage')
def resources(pid=None,known=None):
    mem=re.search(r'^MemAvailable:\s+(\d+) kB$',P('/proc/meminfo').read_text(),re.M)
    check(mem is not None,'memory availability')
    v=os.statvfs(temp);available=v.f_bavail*v.f_frsize
    n=stage_size(pid,known);headroom=cgroup_headroom();no_foreign_private_process(pid)
    check(sorted(os.sched_getaffinity(0))==affinity and all(p.is_dir() and p.resolve()==p and (p.stat().st_dev,p.stat().st_ino,p.stat().st_uid)==v for p,v in stage_id.items()),'stable machine and private stage identity')
    check(int(mem[1])>=MEM and (headroom is None or headroom>=MEM) and 0<=n<=CAP and available>=DISK and shutil.disk_usage(workspace).free>=DISK,'resource floor or private-stage cap')
    return {'memoryKiB':int(mem[1]),'cgroupHeadroomKiB':headroom,'freeBytes':available,'stageBytes':n}
def finish_session(p,start,known,before_reap=None):
    for k in range(2):
        a=process_info(p.pid);check(owned(a,p.pid,start),'unproven held child')
        group,other=live_session(p.pid,known)
        b=process_info(p.pid);check(owned(b,p.pid,start),'leader changed during census')
        if a[0] not in END or b[0] not in END or group or other:return False
        if k==0 and before_reap is not None:before_reap()
    p.wait(timeout=1);return True
def stop_owned(p,start,known):
    if p is None:return True
    for sig in (signal.SIGTERM,signal.SIGKILL):
        if not owned(process_info(p.pid),p.pid,start):return False
        if finish_session(p,start,known):return True
        group,other=live_session(p.pid,known)
        if not group and other:return False
        check(owned(process_info(p.pid),p.pid,start),'identity before signal')
        try:os.killpg(p.pid,sig)
        except ProcessLookupError:pass
        until=time.monotonic()+5
        while time.monotonic()<until:
            if not owned(process_info(p.pid),p.pid,start):return False
            if finish_session(p,start,known):return True
            group,other=live_session(p.pid,known)
            if not group and other:return False
            time.sleep(.1)
    return finish_session(p,start,known)
def limits():resource.setrlimit(resource.RLIMIT_CORE,(0,0))
def run(name,args,cwd,deadline=300,trace=None,expected=(0,),active_required=True):
    check(signal.getsignal(signal.SIGCHLD)==signal.SIG_DFL,'unreaped child disposition')
    check(re.fullmatch(r'[a-zA-Z0-9.-]+',name) and cwd.is_dir() and cwd.resolve()==cwd,'ordinary command identity')
    loc=rawdir/name;folder(loc);log=loc/'stdout.log';err=loc/'stderr.log'
    e=dict(env)
    if trace:
        check(trace.parent==loc and absent(trace),'fresh trace')
        e.update(DOTNET_HOST_TRACE='1',DOTNET_HOST_TRACEFILE=str(trace),DOTNET_HOST_TRACE_VERBOSITY='4')
    begin=time.monotonic();until=min(global_deadline,begin+deadline)
    old={s:signal.getsignal(s) for s in (signal.SIGINT,signal.SIGTERM)};pending=[]
    def defer(n,_):
        if not pending:pending.append(n)
    for s in old:signal.signal(s,defer)
    p=None;start=None;known={};reaped=False;identity=None;metrics=[];active=0;gap=0.;last=begin;status='HOLD'
    def sample():
        nonlocal last,gap
        check(owned(process_info(p.pid),p.pid,start),'leader before sample')
        v=resources(p.pid,known);now=time.monotonic();gap=max(gap,now-last);last=now
        check(owned(process_info(p.pid),p.pid,start),'leader after sample')
        check(gap<=MAX_GAP and now<until and not pending,'resource sampling gap/deadline/interruption')
        check(log.stat().st_size<=LOG_MAX and err.stat().st_size<=LOG_MAX and (not trace or absent(trace) or trace.stat().st_size<=TRACE_MAX),'bounded command evidence')
        metrics.append(v)
    try:
        admission=resources();check(not pending and time.monotonic()<until,'pre-admission')
        with log.open('xb') as f,err.open('xb') as ef:
            last=time.monotonic()
            p=sp.Popen([str(x) for x in args],cwd=cwd,env=e,stdin=sp.DEVNULL,stdout=f,stderr=ef,start_new_session=True,preexec_fn=limits)
            i=process_info(p.pid);check(i is not None,'actual child');start=i[4];check(owned(i,p.pid,start),'direct held session')
            identity={'pid':p.pid,'startTicks':start,'ppid':os.getpid(),'pgid':p.pid,'sid':p.pid}
            write(loc/'started.json',{'identity':identity,'admission':admission})
            while True:
                check(owned(process_info(p.pid),p.pid,start),'actual held leader')
                group,other=live_session(p.pid,known);check(not other,'foreign subgroup in held session')
                sample()
                after,other=live_session(p.pid,known);check(not other,'foreign subgroup after sample')
                active+=bool(set(group)&set(after))
                if finish_session(p,start,known,sample):
                    reaped=True;break
                time.sleep(INTERVAL)
        final=resources();now=time.monotonic();gap=max(gap,now-last)
        check(gap<=MAX_GAP and not pending and now<until and len(metrics)>=2 and (active>0 or not active_required) and p.returncode in expected,'complete expected process and final resource sample')
        status='OK';row={'status':status,'identity':identity,'exit':p.returncode,'terminal':True,'emptySessionScans':2,'samples':len(metrics),'activeSamples':active,'maxSampleGap':gap,'minMemoryKiB':min(x['memoryKiB'] for x in metrics),'minCgroupHeadroomKiB':min((x['cgroupHeadroomKiB'] for x in metrics if x['cgroupHeadroomKiB'] is not None),default=None),'minFreeBytes':min(x['freeBytes'] for x in metrics),'peakStageBytes':max(x['stageBytes'] for x in metrics),'final':final,'stdoutSHA256':digest(log),'stderrSHA256':digest(err)}
        if trace:row['hosttraceSHA256']=digest(trace)
        write(loc/'terminal.json',row)
        return row,log,err
    except BaseException:
        if p is not None and not reaped:
            try:reaped=stop_owned(p,start,known)
            except BaseException:reaped=False
        try:write(loc/'HOLD.json',{'status':'HOLD','identity':identity,'leaderReaped':reaped,'noRetry':True,'signal':pending})
        except BaseException:pass
        raise
    finally:
        if p is not None and not reaped:
            try:write(out/'unresolved-HOLD.json',{'status':'HOLD','identity':identity,'retainSession':True,'noRetry':True})
            except BaseException:pass
            try:print('INP26_HOLD_UNRESOLVED_OWNED_SESSION',flush=True)
            finally:os._exit(79)
        for s,v in old.items():signal.signal(s,v)

BUILD_BARRIERS={
    'Directory.Build.props':b'<Project />\n',
    'Directory.Build.targets':b'<Project />\n',
    'Directory.Packages.props':b'<Project />\n',
    '.editorconfig':b'root = true\n',
    'NuGet.Config':b'<?xml version="1.0" encoding="utf-8"?>\n<configuration><packageSources><clear/></packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>\n',
    'global.json':b'{"sdk":{"version":"10.0.405","rollForward":"disable","allowPrerelease":false}}\n'}
def barrier_check():
    files={n:sha(raw(work/n,sha(b))) for n,b in BUILD_BARRIERS.items()}
    user=work/'msbuild-user';check(user.is_dir() and user.resolve()==user and not user.is_symlink() and not any(user.iterdir()),'empty isolated MSBuild user extensions')
    nested={work/'driver',*(work/r for r in ROLES),*(work/r/'src' for r in ROLES),*(work/r/'src/Inp' for r in ROLES)}
    for d in nested:
        check(all(absent(d/n) for n in BUILD_BARRIERS),'no nearer unreviewed build/config imports')
    for d in {work,*work.parents,sdk,sdk/'sdk'/SDKVER,*nested}:
        check(all(absent(d/n) for n in ('MSBuild.rsp','MSBuild.dll.rsp','Directory.Build.rsp')),'no unreviewed automatic response file')
    return files
def helper_check():
    h=workspace/'helper';check(h.resolve()==h and git(h,'rev-parse','HEAD')==os.environ['GITHUB_SHA'],'helper HEAD')
    check(git(h,'show','-s','--format=%P','HEAD')==BASE and git(h,'rev-parse','HEAD^1^{tree}')=='a287936e23bfcaa238865477f91b95f67056648a','helper parent')
    names=[WORKFLOW,*[HELPER+'/'+n for n in ('Program.cs','GroupLossBench.csproj','manifest.json','verify.py')]]
    check(set(git(h,'diff-tree','--no-commit-id','--name-status','-r','HEAD').splitlines())=={'A\t'+n for n in names},'helper-only exact additions')
    check(not git(h,'status','--porcelain=v1','--untracked-files=all'),'clean helper')
    hp=manifest['driver'];check(blob(raw(helper/'Program.cs',hp['sha256']))==hp['git'] and len(raw(helper/'Program.cs'))==hp['bytes'],'exact driver')
    check(blob(raw(helper/'GroupLossBench.csproj',hp['projectSHA256']))==hp['projectGit'],'exact project')
    raw(helper/'manifest.json',MANIFEST_SHA)
    return {n:digest(h/n) for n in names}
def verify_checkout(role):
    root=workspace/'work'/role;pin=manifest['roles'][role];rows=pin['rows']
    check(root.resolve()==root and root.is_dir() and not root.is_symlink(),'canonical checkout')
    check(git(root,'rev-parse','HEAD')==pin['commit'] and git(root,'rev-parse','HEAD^{tree}')==pin['tree'] and not git(root,'status','--porcelain=v1','--untracked-files=all'),'exact source checkout')
    table={n:(m,g) for n,m,g,s in rows};check(len(table)==len(rows)==(142 if role=='stock' else 146) and index(root)==table,'complete tracked index')
    files={}
    for n,m,g,s in rows:
        p=root/safe_rel(n);b=raw(p);check(m=='100644' and len(b)==s and blob(b)==g and stat.S_IMODE(p.stat().st_mode)==0o644,'exact public source leaf')
        files[n]=sha(b)
    return root,files
def source_seal(source,role):
    pin=manifest['roles'][role];rows=pin['rows'];seen={};expected={n for n,m,g,s in rows}
    for n,m,g,s in rows:
        b=raw(source/safe_rel(n));check(len(b)==s and blob(b)==g,'exact copied product source');seen[n]=sha(b)
    for p in source.rglob('*'):
        check(not p.is_symlink(),'unexpected source symlink')
        if p.is_dir():continue
        rel=p.relative_to(source).as_posix();check(rel in expected or rel.startswith(('src/Inp/bin/','src/Inp/obj/')),'unexpected source leaf')
    actual={p.relative_to(source).as_posix() for p in (source/'Packages/com.iafahim.inp/Inp').rglob('*.cs')}
    check(actual=={n for n in expected if n.startswith('Packages/com.iafahim.inp/Inp/') and n.endswith('.cs')},'full compiler input closure')
    return seen
def stage_source(role):
    root,files=verify_checkout(role);source=folder(work/role)
    for n,h in files.items():
        p=source/safe_rel(n);p.parent.mkdir(parents=True,exist_ok=True);exclusive(p,raw(root/n,h))
    check(source_seal(source,role)==files,'source materialization');return source
def sdk_seal():
    actual={n:digest(sdk/n) for n in SDK_PINS};check(actual==SDK_PINS,'exact previous official Linux SDK/runtime binary identity')
    return actual
def sdk_check():
    result={}
    for name,arg in (('version','--version'),('sdks','--list-sdks'),('runtimes','--list-runtimes')):
        rec,log,err=run('sdk-'+name,[dot,arg],work,deadline=30,active_required=False);check(raw(err)==b'','SDK stderr')
        records['sdk-'+name]=rec;result[name]=raw(log).decode().strip()
    check(result['version']==SDKVER and result['sdks'].splitlines()==[f'{SDKVER} [{sdk}/sdk]'],'selected isolated SDK')
    expected={f'Microsoft.NETCore.App {RUNTIME} [{sdk}/shared/Microsoft.NETCore.App]',f'Microsoft.AspNetCore.App {RUNTIME} [{sdk}/shared/Microsoft.AspNetCore.App]'}
    check(set(result['runtimes'].splitlines())==expected and len(result['runtimes'].splitlines())==2,'actual isolated runtime inventory')
    return {'sdk':SDKVER,'runtime':RUNTIME,'pins':sdk_seal(),'inventorySHA256':jhash(result)}
def normalize(x,root):
    if isinstance(x,str):return x.replace(str(root),'<PROJECT>')
    if isinstance(x,list):return [normalize(y,root) for y in x]
    if isinstance(x,dict):
        out={normalize(k,root):normalize(v,root) for k,v in x.items()};check(len(out)==len(x),'normalization collision');return out
    return x
def graph(project):
    p=project.parent/'obj/project.assets.json';data=doc(p);r=data['project']['restore'];f=data['project']['frameworks']
    check(data['targets']=={'net10.0':{}} and data['libraries']=={} and data['projectFileDependencyGroups']=={'net10.0':[]},'only actual net10 empty package graph')
    check(len(data['packageFolders'])==1 and next(iter(data['packageFolders'])).rstrip('/')==str(feed) and list(data['packageFolders'].values())==[{}] and set(f)=={'net10.0'} and not f['net10.0'].get('dependencies') and not f['net10.0'].get('downloadDependencies'),'no package downloads or other target')
    check(r['projectPath']==r['projectUniqueName']==str(project) and r['outputPath'].rstrip('/')==str(project.parent/'obj') and r['packagesPath'].rstrip('/')==str(feed) and not r.get('fallbackFolders') and not r.get('sources') and r['configFilePaths']==[str(config)],'exact isolated restore roots')
    check(set(r['frameworks'])=={'net10.0'} and r['frameworks']['net10.0']['projectReferences']=={} and f['net10.0']['frameworkReferences']=={'Microsoft.NETCore.App':{'privateAssets':'all'}},'actual framework reference only')
    check(not any(feed.rglob('*.nupkg')),'no NuGet carrier')
    return {'sha256':digest(p),'normalizedSHA256':jhash(normalize(data,project.parent.parent.parent if project.name=='Inp.csproj' else project.parent))}
def compiler(project,log,role=None,reference=None):
    text=raw(log).decode();lines=text.splitlines()
    for word in ('Warning','Error'):
        check(re.findall(r'(?m)^\s*(\d+) '+word+r'\(s\)\s*$',text)==['0'],'clean compiler diagnostics')
    csc=sdk/'sdk'/SDKVER/'Roslyn/bincore/csc';commands=[]
    for line in lines:
        if not line.lstrip().startswith(str(csc)+' '):continue
        args=shlex.split(line.strip());check(args[0]==str(csc),'exact native Csc executable');commands.append(args)
    check(len(commands)==1,'one actual native Csc command');args=commands[0];cwd=project.parent;obj=cwd/'obj/Release/net10.0'
    def path(s):return (cwd/P(s)).resolve(strict=True)
    check('/noconfig' in args and '/optimize+' in args and any(x.startswith('/define:') and {'RELEASE','NET10_0'}<=set(x[len('/define:'):].split(';')) for x in args),'Release NET10 compiler profile')
    outs=[x[5:] for x in args if x.startswith('/out:')]
    check(len(outs)==1 and path(outs[0])==obj/(project.stem+'.dll'),'exact actual compiler output')
    check('/target:'+('library' if role else 'exe') in args,'actual compiler target')
    sc=[path(x) for x in args if x.endswith('.cs') and not x.startswith(('/analyzer:','/reference:','/additionalfile:'))]
    check(len(sc)==len(set(sc)),'duplicate compiler source')
    src=set(sc);generated={p for p in src if p.is_relative_to(obj)}
    known={'.NETCoreApp,Version=v10.0.AssemblyAttributes.cs',project.stem+'.AssemblyInfo.cs',project.stem+'.GlobalUsings.g.cs'}
    check({p.name for p in generated}<=(known) and {'.NETCoreApp,Version=v10.0.AssemblyAttributes.cs',project.stem+'.AssemblyInfo.cs'}<={p.name for p in generated} and all(p.parent==obj for p in generated),'exact generated source kinds')
    if role:
        root=cwd.parent.parent;want={root/n for n,m,g,s in manifest['roles'][role]['rows'] if n.startswith('Packages/com.iafahim.inp/Inp/') and n.endswith('.cs')}
    else:want={cwd/'Program.cs'}
    check(src-generated==want,'actual complete product/driver source input')
    refs=[path(x[len('/reference:'):]) for x in args if x.startswith('/reference:')]
    refroot=sdk/'packs/Microsoft.NETCore.App.Ref'/RUNTIME/'ref/net10.0'
    check(refs and len(refs)==len(set(refs)) and all(p.parent==refroot or p==reference for p in refs) and ((reference in refs) if reference else True),'only installed net10 references and exact requested product')
    analyzers=[path(x[len('/analyzer:'):]) for x in args if x.startswith('/analyzer:')]
    check(analyzers and all(p.is_relative_to(sdk) for p in analyzers) and len(analyzers)==len(set(analyzers)),'SDK-owned analyzers only')
    check(not any(x.casefold().startswith(('@','/additionalfile','-additionalfile')) for x in args),'no unexpanded compiler response or additional input')
    configs=[path(x.split(':',1)[1]) for x in args if x.casefold().startswith(('/analyzerconfig:','-analyzerconfig:'))]
    expected_configs={obj/(project.stem+'.GeneratedMSBuildEditorConfig.editorconfig'),sdk/'sdk'/SDKVER/'Sdks/Microsoft.NET.Sdk/analyzers/build/config/analysislevel_10_default.globalconfig'}
    check(len(configs)==len(set(configs)) and expected_configs<=set(configs)<=expected_configs|{work/'.editorconfig'},'only ordinary generated/SDK and isolated root analyzer configs')
    root=cwd.parent.parent if role else cwd
    config_names={p:str(p.relative_to(root)) if p.is_relative_to(root) else str(p.relative_to(sdk)) if p.is_relative_to(sdk) else 'root/.editorconfig' for p in configs}
    config_hashes={n:digest(p) for p,n in config_names.items()}
    normalized_config_hashes={n:sha(raw(p).replace(str(root).encode(),b'<PROJECT>')) if p.is_relative_to(obj) else config_hashes[n] for p,n in config_names.items()}
    return {'commandSHA256':jhash(args),'normalizedSHA256':jhash(normalize(args,root)),
            'sourceSHA256':jhash({str(p.relative_to(root)):digest(p) for p in src}),
            'referencesSHA256':jhash({str(p.relative_to(sdk)) if p.is_relative_to(sdk) else 'Inp.dll':digest(p) for p in refs}),
            'analyzersSHA256':jhash({str(p.relative_to(sdk)):digest(p) for p in analyzers}),
            'analyzerConfigsSHA256':jhash(config_hashes),'normalizedAnalyzerConfigsSHA256':jhash(normalized_config_hashes),
            'buildLogSHA256':digest(log),'sources':len(want),'generated':len(generated)}
def command(name,args,cwd,active_required=True,trace=None):
    rec,log,err=run(name,args,cwd,deadline=240,trace=trace,active_required=active_required)
    check(raw(err)==b'','unexpected command stderr')
    records[name]=rec
    return log
def build(project,name,role=None,reference=None):
    check(barrier_check()==barriers,'exact isolated build imports before command')
    for leaf in ('bin','obj'):check(absent(project.parent/leaf),'fresh build output')
    props=['-p:TargetFrameworks=net10.0'] if role else ['-p:InpAssembly='+str(reference)]
    props+=['-p:MSBuildUserExtensionsPath='+str(work/'msbuild-user'),
        '-p:ImportUserLocationsByWildcardBeforeMicrosoftCommonProps=false','-p:ImportUserLocationsByWildcardAfterMicrosoftCommonProps=false',
        '-p:ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets=false','-p:ImportUserLocationsByWildcardAfterMicrosoftCommonTargets=false']
    rest=command(name+'-restore',[dot,'restore',project,'--configfile',config,'--disable-parallel','--disable-build-servers','-m:1','-nr:false',*props],project.parent)
    check(not re.search(r'(?im)\b(?:warning|error)\s+[A-Z]+\d+\s*:',raw(rest).decode()),'clean restore')
    g=graph(project);check(barrier_check()==barriers,'unchanged isolated imports after restore')
    log=command(name+'-build',[dot,'build',project,'-c','Release','-f','net10.0','--no-restore','--disable-build-servers','-warnaserror','-m:1','-nr:false','-p:UseSharedCompilation=false','-v:normal',*props],project.parent)
    check(graph(project)==g and barrier_check()==barriers,'unchanged restore graph and isolated imports')
    c=compiler(project,log,role,reference)
    return g,c,log
def runtime_trace(trace,host):
    s=raw(trace).decode();tpa=[];chosen=set()
    for line in s.splitlines():
        m=re.fullmatch(r'Adding tpa entry: (.+?), AssemblyVersion:[^\r\n]*',line.strip())
        if m:tpa.append(m.group(1))
        m=re.fullmatch(r'Chose FX version \[([^\]\r\n]+)\]',line.strip())
        if m:chosen.add(m.group(1))
    check(chosen=={str(sdk/'shared/Microsoft.NETCore.App'/RUNTIME)},'exact loaded runtime')
    for n in ('Inp.dll','GroupLossBench.dll'):
        check({x for x in tpa if P(x).name==n}=={str(host/n)},'exact actual TPA '+n)
    launches=[x for x in s.splitlines() if x.startswith('Launch host:') and 'app: '+str(host/'GroupLossBench.dll')+', argc:' in x]
    check(len(launches)==1 and launches[0].startswith('Launch host: '+str(dot)+', app: '),'actual managed entry launch')
    return {'selectedRuntime':RUNTIME,'traceSHA256':digest(trace)}
def judge(text,role,host,product):
    lines=text.splitlines();check(text.endswith('\n') and len(lines)==10,'exact stdout row census')
    ident=rf'IDENTITY role={role} mode=qualify assembly={re.escape(str(host/"Inp.dll"))} sha256={product} runtime=\.NET 10\.0\.16 arch=X64 cpu=([1-9][0-9]*) serverGC=False clockFrequency=([1-9][0-9]*)'
    m=re.fullmatch(ident,lines[0]);check(m is not None,'actual identity row')
    expected=[('Plain',16,0,16),('Active',16,0,16),('Reuse',16,0,16),('Separate',16,0,16),('Reset',16,0,16),('Plain',1024,32,240),('Active',1024,32,240)]
    rows={}
    for i,(cohort,routes,warm,ticks) in enumerate(expected):
        line=lines[i+1 if i<5 else i+2]
        regex=rf'RESULT role={role} cohort={cohort} timed=False routes={routes} warm={warm} ticks={ticks} signals=(\d+) semantic=([0-9A-F]{{16}}) world_B=([1-9]\d*) snapshot_B=([1-9]\d*) warm_managed_B=-1 freshPerCycle=(\d+) replay=equal replayState=([0-9A-F]{{16}}) clockFrequency=([1-9]\d*)'
        r=re.fullmatch(regex,line);check(r is not None,'exact untimed result')
        n=cohort+('-full' if routes==1024 else '-'+role);e=manifest['expected'][n]
        fresh=routes if cohort in ('Plain','Active','Separate') or (cohort=='Reuse' and role=='fixed') else 0
        check(int(r[1])==e['count'] and r[2]==e['semantic'] and int(r[5])==fresh and r[7]==m[2],'exact semantic counts, fingerprint, fresh identity')
        rows[cohort+str(routes)]={'count':int(r[1]),'semantic':r[2],'worldBytes':int(r[3]),'snapshotBytes':int(r[4]),'freshPerCycle':int(r[5]),'replayState':r[6]}
    outcome='CORRECTED' if role=='fixed' else 'KNOWN_STOCK_LOSS'
    check(lines[6]==f'SEMANTICS role={role} sameSlotOldRelease={outcome} default=matched active=matched separateSlot=matched explicitReset=matched','exact expected red/control marker')
    check(lines[9]==f'TERMINAL role={role} mode=qualify verified=true','exact terminal')
    return {'rows':rows,'cpu':int(m[1]),'clockFrequency':int(m[2]),'knownReuseOutcome':outcome,'timing':False,'allocationMeasured':False}
def check_pair(a,b):
    check(a['cpu']==b['cpu'] and a['clockFrequency']==b['clockFrequency'] and set(a['rows'])==set(b['rows']),'same actual profile/cases')
    for key in a['rows']:
        x,y=a['rows'][key],b['rows'][key]
        check((x['worldBytes'],x['snapshotBytes'])==(y['worldBytes'],y['snapshotBytes']),'matching allocation sizes only')
        if key!='Reuse16':check((x['count'],x['semantic'],x['freshPerCycle'])==(y['count'],y['semantic'],y['freshPerCycle']),'matched public output')
        else:check(x['count']==128 and y['count']==160 and x['freshPerCycle']==0 and y['freshPerCycle']==16,'deliberate known stock loss')
def main():
    global workspace,temp,helper,manifest,sdk,dot,work,out,home,rawdir,feed,tmp,config,env,affinity,stage_id,global_deadline,records,stage_owned,barriers
    check(__debug__ and len(sys.argv)==1 and sys.platform=='linux' and os.uname().machine=='x86_64' and os.getuid()!=0,'Linux x64 ordinary gate')
    workspace=P(os.environ['GITHUB_WORKSPACE']);temp=P(os.environ['RUNNER_TEMP']);helper=workspace/'helper'/HELPER
    check(workspace.resolve()==workspace and temp.resolve()==temp and helper==P(__file__).absolute().parent and helper.resolve()==helper,'canonical owned paths')
    check(workspace.stat().st_uid==temp.stat().st_uid==os.getuid() and workspace.stat().st_dev==temp.stat().st_dev,'same-volume hosted roots')
    check(os.environ.get('GITHUB_REPOSITORY')=='IAFahim/inp' and os.environ.get('GITHUB_EVENT_NAME')=='push' and os.environ.get('GITHUB_RUN_ATTEMPT')=='1' and os.environ.get('GITHUB_REF')=='refs/heads/'+BRANCH,'exact first push identity')
    event=json.loads(P(os.environ['GITHUB_EVENT_PATH']).read_text());ghsha=os.environ['GITHUB_SHA'];runid=os.environ['GITHUB_RUN_ID']
    check(re.fullmatch(r'[0-9a-f]{40}',ghsha) and re.fullmatch(r'[1-9]\d*',runid) and event['created'] is True and event['deleted'] is False and event['forced'] is False and event['before']=='0'*40 and event['after']==ghsha and event['ref']==os.environ['GITHUB_REF'],'first created branch only')
    manifest=doc(helper/'manifest.json',MANIFEST_SHA);check(manifest['scope']=='untimed-full-public-group-loss' and manifest['sdk']==SDKVER and manifest['runtime']==RUNTIME,'exact manifest scope')
    helper_seal=helper_check()
    sdk=temp/'inp26-group-sdk';dot=sdk/'dotnet';check(sdk.resolve()==sdk and sdk.is_dir(),'isolated SDK')
    work=temp/'inp26-group-work';out=temp/'inp26-group-proof';check(absent(work) and absent(out),'fresh stage only')
    folder(work);folder(out);stage_owned=True;stage_id={p:(p.stat().st_dev,p.stat().st_ino,p.stat().st_uid) for p in (temp,work,out)}
    owner={'schema':1,'head':ghsha,'parent':BASE,'runId':runid,'attempt':1,'workInode':stage_id[work][1],'outInode':stage_id[out][1],'device':stage_id[out][0],'uid':os.getuid()}
    write(out/'owner.json',owner);owner_hash=digest(out/'owner.json')
    home=folder(work/'home');rawdir=folder(work/'raw');feed=folder(work/'packages');tmp=folder(work/'tmp')
    for n in ('cli-home','http-cache','scratch','plugins','msbuild-user'):folder(work/n)
    config=work/'NuGet.Config'
    for n,data in BUILD_BARRIERS.items():exclusive(work/n,data)
    barriers=barrier_check()
    env={'PATH':str(sdk)+':/usr/bin:/bin','DOTNET_ROOT':str(sdk),'DOTNET_ROOT_X64':str(sdk),'DOTNET_HOST_PATH':str(dot),'DOTNET_MULTILEVEL_LOOKUP':'0','HOME':str(home),'DOTNET_CLI_HOME':str(work/'cli-home'),'TMPDIR':str(tmp),'NUGET_PACKAGES':str(feed),'NUGET_HTTP_CACHE_PATH':str(work/'http-cache'),'NUGET_SCRATCH':str(work/'scratch'),'NUGET_PLUGINS_CACHE_PATH':str(work/'plugins'),'DOTNET_CLI_TELEMETRY_OPTOUT':'1','DOTNET_NOLOGO':'1','DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE':'true','DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER':'1','MSBUILDDISABLENODEREUSE':'1','UseSharedCompilation':'false','DOTNET_CLI_UI_LANGUAGE':'en-US','LANG':'C.UTF-8','LC_ALL':'C.UTF-8'}
    affinity=sorted(os.sched_getaffinity(0));global_deadline=time.monotonic()+15*60;records={};resources()
    sdk_row=sdk_check();write(out/'sdk.json',sdk_row)
    products={};source_meta={};graphs={};compilers={};logs={}
    for role in ROLES:
        source=stage_source(role);project=source/'src/Inp/Inp.csproj';source_meta[role]=source_seal(source,role)
        g,c,l=build(project,role,role);graphs[role]=g;compilers[role]=c;logs[role]=l
        product=project.parent/'bin/Release/net10.0/Inp.dll';check(b'.NETCoreApp,Version=v10.0' in raw(product),'actual net10 build')
        products[role]=(product,digest(product));check(source_seal(source,role)==source_meta[role],'source after product build')
    check(products['stock'][1]!=products['fixed'][1] and graphs['stock']['normalizedSHA256']==graphs['fixed']['normalizedSHA256']
          and compilers['stock']['normalizedSHA256']==compilers['fixed']['normalizedSHA256']
          and compilers['stock']['referencesSHA256']==compilers['fixed']['referencesSHA256']
          and compilers['stock']['analyzersSHA256']==compilers['fixed']['analyzersSHA256']
          and compilers['stock']['normalizedAnalyzerConfigsSHA256']==compilers['fixed']['normalizedAnalyzerConfigsSHA256'],'distinct product same actual graph/profile')
    driver=folder(work/'driver');hp=manifest['driver']
    exclusive(driver/'Program.cs',raw(helper/'Program.cs',hp['sha256']))
    exclusive(driver/'GroupLossBench.csproj',raw(helper/'GroupLossBench.csproj',hp['projectSHA256']))
    dp=driver/'GroupLossBench.csproj';dg,dc,dl=build(dp,'driver',reference=products['stock'][0])
    carrier=driver/'bin/Release/net10.0';common=regular_tree(carrier)
    check(common['Inp.dll']==products['stock'][1] and 'GroupLossBench.dll' in common and 'GroupLossBench.deps.json' in common and 'GroupLossBench.runtimeconfig.json' in common,'actual common driver and stock reference')
    rc=doc(carrier/'GroupLossBench.runtimeconfig.json')['runtimeOptions'];props=rc.get('configProperties',{})
    check(rc['tfm']=='net10.0' and rc['framework']['name']=='Microsoft.NETCore.App' and props.get('System.Runtime.TieredCompilation') is False and props.get('System.GC.Server',False) is False,'exact ordinary runtimeconfig')
    common_only={n:h for n,h in common.items() if n not in ('Inp.dll','Inp.pdb')};hosts={};results={};arm_meta={}
    for role in ROLES:
        host=folder(work/('host-'+role));hosts[role]=host
        for n,h in common_only.items():
            d=host/safe_rel(n);d.parent.mkdir(parents=True,exist_ok=True);exclusive(d,raw(carrier/n,h))
        exclusive(host/'Inp.dll',raw(products[role][0],products[role][1]))
        image={**common_only,'Inp.dll':products[role][1]};check(regular_tree(host)==image,'exact common host image')
        trace=rawdir/('qualify-'+role)/'hosttrace.log'
        log=command('qualify-'+role,[dot,host/'GroupLossBench.dll',role,products[role][1],'qualify'],host,active_required=False,trace=trace)
        verdict=judge(raw(log).decode(),role,host,products[role][1]);results[role]=verdict
        rt=runtime_trace(trace,host)
        check(regular_tree(host)==image and digest(products[role][0])==products[role][1] and sdk_seal()==sdk_row['pins'],'actual arm postflight')
        arm_meta[role]={'role':role,'commit':manifest['roles'][role]['commit'],'tree':manifest['roles'][role]['tree'],
            'productSHA256':products[role][1],'driverSHA256':common_only['GroupLossBench.dll'],'commonImageSHA256':jhash(common_only),
            'sourceSHA256':jhash(source_meta[role]),'graph':graphs[role],'compiler':compilers[role],'runtimeTrace':rt,
            'stdoutSHA256':digest(log),'stdoutBytes':log.stat().st_size,'rows':verdict['rows'],'knownReuseOutcome':verdict['knownReuseOutcome'],
            'actualExit':records['qualify-'+role]['exit'],'timing':False,'allocationMeasured':False}
        write(out/(role+'-arm.json'),arm_meta[role])
    check_pair(results['stock'],results['fixed'])
    for role in ROLES:
        source=work/role;project=source/'src/Inp/Inp.csproj';host=hosts[role];trace=rawdir/('qualify-'+role)/'hosttrace.log';log=rawdir/('qualify-'+role)/'stdout.log'
        check(verify_checkout(role)[1]==source_meta[role] and source_seal(source,role)==source_meta[role] and graph(project)==graphs[role] and compiler(project,logs[role],role)==compilers[role],
              'terminal source/compiler/graph recheck')
        check(regular_tree(host)=={**common_only,'Inp.dll':products[role][1]} and digest(products[role][0])==products[role][1]
              and judge(raw(log).decode(),role,host,products[role][1])==results[role] and runtime_trace(trace,host)==arm_meta[role]['runtimeTrace']
              and doc(out/(role+'-arm.json'))==arm_meta[role],'terminal actual arm custody')
    for n,r in records.items():
        loc=rawdir/n;check(doc(loc/'terminal.json')==r and digest(loc/'stdout.log')==r['stdoutSHA256'] and digest(loc/'stderr.log')==r['stderrSHA256'],'immutable actual command receipt')
    check(graph(dp)==dg and compiler(dp,dl,reference=products['stock'][0])==dc and regular_tree(carrier)==common and raw(driver/'Program.cs',hp['sha256'])==raw(helper/'Program.cs') and raw(driver/'GroupLossBench.csproj',hp['projectSHA256'])==raw(helper/'GroupLossBench.csproj'),'terminal common driver custody')
    check(helper_check()==helper_seal and sdk_seal()==sdk_row['pins'] and doc(out/'owner.json',owner_hash)==owner and doc(out/'sdk.json')==sdk_row and barrier_check()==barriers,'terminal helper/SDK/build barrier custody')
    write(out/'terminal.json',{'status':'UNTIMED_GROUP_COMPARE_MATCHED','head':ghsha,'parent':BASE,'runId':runid,'attempt':1,'ownerSHA256':owner_hash,
        'manifestSHA256':MANIFEST_SHA,'helperSHA256':helper_seal,'sdk':SDKVER,'runtime':RUNTIME,'driverGraph':dg,'driverCompiler':dc,
        'arms':{r:digest(out/(r+'-arm.json')) for r in ROLES},'commandReceipts':{n:digest(rawdir/n/'terminal.json') for n in records},'buildBarriers':barriers,
        'timing':False,'allocationMeasured':False,'resource':resources()})
    print('INP26_UNTIMED_GROUP_COMPARE_MATCHED',flush=True)
stage_owned=False
if __name__=='__main__':
    try:main()
    except BaseException as e:
        if stage_owned:
            try:write(out/'HOLD.json',{'status':'HOLD','errorType':type(e).__name__,'noRetry':True})
            except BaseException:pass
        print('INP26_HOLD '+type(e).__name__+' '+str(e),file=sys.stderr,flush=True)
        raise SystemExit(1)
