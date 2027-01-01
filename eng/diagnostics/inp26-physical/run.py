#!/usr/bin/env python3
"""INP #26 physical Linux comparison; explicit local execution only."""
import argparse, hashlib, json, math, os, pathlib, re, shutil, signal, stat, statistics, subprocess, sys, time, types

P = pathlib.Path
HERE = P(__file__).resolve().parent
HELPER = "83ee2fe3f4a8fb6abd7954c7d69849947d968dc9"
FILES = {
    "verify.py": "f94564bd9c0b7a181fa8211201987929411206ae38079b4582f6195d332905b5",
    "manifest.json": "548ce6c5ba20ca607112ee7350d6216ad6dcf190511601f3c3888a818d8d82c7",
    "Program.cs": "0915463fbeed8167f08aedeec701bdceaab2c7263721cba71b95c18be0757bba",
    "GroupLossBench.csproj": "d12bc0f96644e5207c1da49ae3a965775cf98ffdf02c00cd08827633f1f09689",
}
PINS = {
    "stock": ("d5c489f080b7f17c5cfe6a2a6afd038ef38ac3de", "a287936e23bfcaa238865477f91b95f67056648a"),
    "fixed": ("0d6f3349a86020a3dce171a5c9cbf8ec01495837", "46bc5981a7428228f87332c193becd4a2d1d99eb"),
}
ORDER = ("stock", "fixed", "fixed", "stock", "stock", "fixed", "fixed", "stock", "stock", "fixed")
ROWS = {
    "Plain16": (192, "E6769FFB7D83FF85", "CD8A81961BAE8045", "CD8A81961BAE8045"),
    "Active16": (160, "D1F9E9335D2DA945", "50AC3207D7441375", "51C080A9AD8EA155"),
    "Reuse16": ((128,160), ("4AF5BC8735D5B485","ED6B3DC57C396AC5"), "DE74A8E59FC626E5", "C05BFF2CA44FC5A5"),
    "Separate16": (160, "D6511FD0464CEDA5", "6AAEC41AB790E175", "F5BC14D0F2731855"),
    "Reset16": (128, "4AF5BC8735D5B485", "DE74A8E59FC626E5", "DE74A8E59FC626E5"),
    "Plain1024": (184320,"3E8855F11ECB46C5","AA6F5DF314E212C5","AA6F5DF314E212C5"),
    "Active1024": (153600,"F738A34B969446C5","1C659D73882706C5","42E954422DFA66C5"),
}
ORDINARY = (
    ("independent",16,1,16,60288,28688,0,0,0,3840),
    ("independent",1024,1,1024,3858432,1830992,0,0,0,245760),
    ("independent",1,100,100,311064,146408,0,0,0,24000),
    ("independent",1024,100,102400,318529536,149839952,0,0,0,24576000),
    ("shared",1024,100,1024,3858432,1830992,16384,819200,16384000,24576000),
)
PROPS = ("-p:TargetFrameworks=net10.0",)
NUM = r"(\d+\.\d{3})"
STAGES = ("codec+tape","checkpoint","read+advance","total")

def need(ok, why):
    if not ok: raise RuntimeError(why)

def digest(b): return hashlib.sha256(b).hexdigest()

def expected_group(role, name):
    count, sem, a, b = ROWS[name]
    i = int(role == "fixed")
    return (count[i] if isinstance(count, tuple) else count,
            sem[i] if isinstance(sem, tuple) else sem, (a,b)[i])

def timing_stats(a, freq):
    need(len(a) > 0 and all(type(n) is int and n >= 0 for n in a) and sum(a)>0, "invalid stopwatch samples")
    b=sorted(a); f=1e6/freq
    return {"mean_us": sum(a)*f/len(a), "p50_us": b[(len(b)*50+99)//100-1]*f,
            "p95_us": b[(len(b)*95+99)//100-1]*f,"p99_us": b[(len(b)*99+99)//100-1]*f,
            "total_ticks":sum(a),"samples":len(a)}

def group_judge(s, role, host, product):
    a=s.splitlines();need(s.endswith("\n") and len(a)==490,"exact timed group stdout census")
    m=re.fullmatch(rf"IDENTITY role={role} mode=timed assembly={re.escape(str(host/'Inp.dll'))} sha256={product} runtime=\.NET 10\.0\.16 arch=X64 cpu=([1-9]\d*) serverGC=False clockFrequency=([1-9]\d*)",a[0])
    need(m is not None,"actual group identity")
    cpu,freq=map(int,m.groups()); result={};at=1
    for name in ROWS:
        full=name.endswith("1024");routes=1024 if full else 16
        cohort=name.removesuffix(str(routes))
        if name=="Plain1024":
            need(a[at]==f"SEMANTICS role={role} sameSlotOldRelease="+("CORRECTED" if role=="fixed" else "KNOWN_STOCK_LOSS")+" default=matched active=matched separateSlot=matched explicitReset=matched","semantic marker"); at+=1
        count,sem,replay=expected_group(role,name)
        world,snap=(3952640,1880136) if full else (61760,29448)
        fresh=0 if cohort=="Reset" or cohort=="Reuse" and role=="stock" else routes
        want=(f"RESULT role={role} cohort={cohort} timed={full} routes={routes} warm={32 if full else 0} ticks={240 if full else 16} "
              f"signals={count} semantic={sem} world_B={world} snapshot_B={snap} warm_managed_B={0 if full else -1} "
              f"freshPerCycle={fresh} replay=equal replayState={replay} clockFrequency={freq}")
        need(a[at]==want,"group exact row "+name);at+=1
        result[name]={"signals":count,"semantic":sem,"replayState":replay,"worldBytes":world,"snapshotBytes":snap,"freshPerCycle":fresh}
        if full:
            samples=[]
            for i in range(240):
                k=re.fullmatch(rf"TICK cohort={cohort} i={i} phase={i%8} elapsed=(\d+)",a[at]);need(k is not None,"group tick identity")
                samples.append(int(k[1]));at+=1
            parts={"all":samples,"age":[t for i,t in enumerate(samples) if i%8 in (3,4,5)],"fresh":[t for i,t in enumerate(samples) if i%8==6]}
            result[name]["timing"]={k:timing_stats(v,freq) for k,v in parts.items()};result[name]["rawTicks"]=samples
    need(at==489 and a[at]==f"TERMINAL role={role} mode=timed verified=true","exact group terminal")
    return {"cpu":cpu,"frequency":freq,"rows":result}

def times(groups):
    a=list(map(float,groups));need(len(a)==4 and all(math.isfinite(x) and x>=0 for x in a) and a[0]>0 and a[1]<=a[2]<=a[3],"invalid reported benchmark time")
    return dict(zip(("mean_us","p50_us","p95_us","p99_us"),a))

def plain_judge(s):
    a=s.splitlines();need(s.endswith("\n") and len(a)==10,"official recognition census")
    need(a[:5]==[".NET 10.0.16 X64, one thread, 32 warmup ticks, 240 measured ticks, 8 replay ticks",
        "World.Advance in microseconds, including Fanout.Expand for shared routes.",
        "Each seat repeats press, hold, release, idle.",
        "8 actions, 4 rules including double press, 12 ticks of history, 8 events per route.",
        "mode seats targets/seat routes mean_us p50_us p95_us p99_us world_B checkpoint_B audiences_B recipients_B expanded_B warm_managed_B signals digest"],"official recognition headers")
    out={}
    for i,(mode,seats,targets,routes,world,checkpoint,aud,rec,exp,count) in enumerate(ORDINARY):
        m=re.fullmatch(rf"{mode} {seats} {targets} {routes} {NUM} {NUM} {NUM} {NUM} {world} {checkpoint} {aud} {rec} {exp} 0 {count} ([0-9A-F]{{16}})",a[5+i])
        need(m is not None,"official recognition row "+str(i))
        out[f"{mode}-{seats}x{targets}"]={"timing":times(m.groups()[:4]),"replayDigest":m[5],"signals":count,"worldBytes":world,"checkpointBytes":checkpoint,"auxiliaryBytes":[aud,rec,exp],"warmManagedBytes":0}
    return out

def network_judge(s):
    a=s.splitlines();need(s.endswith("\n") and len(a)==8,"official network census")
    need(a[:2]==["1024 seats, 4096 edges per tick, reverse arrival, 32 warmup, 240 measured",
        "world_B 3719168 ring_B 13468288 tape_B 983096 scratch_B 131072"],"official network layout")
    m=re.fullmatch(r"packet_B/tick 143360 warm_managed_B 0 replay_digest ([0-9A-F]{16})",a[2])
    need(m is not None and a[3]=="stage mean_us p50_us p95_us p99_us","official network header")
    out={"replayDigest":m[1],"worldBytes":3719168,"ringBytes":13468288,"tapeBytes":983096,"scratchBytes":131072,"packetBytesPerTick":143360,"warmManagedBytes":0,"stages":{}}
    for i,n in enumerate(STAGES):
        q=re.fullmatch(re.escape(n)+rf" {NUM} {NUM} {NUM} {NUM}",a[i+4]);need(q is not None,"official network stage")
        out["stages"][n]=times(q.groups())
    return out

def comparable(plain,net):
    return {"plain":{k:{n:x for n,x in r.items() if n!="timing"} for k,r in plain.items()},
            "network":{k:x for k,x in net.items() if k!="stages"}}

def trace_judge(v, trace, host, entry):
    s=v.raw(trace).decode();tp=[];fx=set()
    for l in s.splitlines():
        m=re.fullmatch(r"Adding tpa entry: (.+?), AssemblyVersion:[^\r\n]*",l.strip())
        if m:tp.append(m[1])
        m=re.fullmatch(r"Chose FX version \[([^\]\r\n]+)\]",l.strip())
        if m:fx.add(m[1])
    need(fx=={str(v.sdk/"shared/Microsoft.NETCore.App"/v.RUNTIME)},"runtime trace selected .NET")
    for name in ("Inp.dll",entry):need({x for x in tp if P(x).name==name}=={str(host/name)},"actual TPA "+name)
    launches=[l for l in s.splitlines() if l.startswith("Launch host:") and "app: "+str(host/entry)+", argc:" in l]
    need(len(launches)==1 and launches[0].startswith("Launch host: "+str(v.dot)+", app: "),"actual app/runtime launch")
    return v.digest(trace)

def read_packet():
    bodies={}
    for n,h in FILES.items():
        p=HERE/n;need(p.is_file() and p.resolve()==p and not p.is_symlink(),"missing regular input "+n)
        b=p.read_bytes();need(digest(b)==h,"input SHA "+n);bodies[n]=b
    v=types.ModuleType("pinned_inp26_verify")
    exec(compile(bodies["verify.py"],str(HERE/"verify.py"),"exec"),v.__dict__)
    v.manifest=json.loads(bodies["manifest.json"]);need(v.manifest["sdk"]=="10.0.405" and v.manifest["runtime"]=="10.0.16","manifest SDK")
    need(all((v.manifest["roles"][r]["commit"],v.manifest["roles"][r]["tree"])==PINS[r] for r in PINS),"manifest arm identity")
    return v,bodies

def canonical(s, existing=True):
    p=P(s);need(p.is_absolute() and p==p.resolve() and (p.is_dir() if existing else not p.exists() and not p.is_symlink() and p.parent.is_dir()),"canonical directory or new output required")
    return p

def physical():
    need(sys.platform=="linux" and os.uname().machine=="x86_64" and os.getuid()!=0,"ordinary Linux x64 user")
    tool=P("/usr/bin/systemd-detect-virt");need(tool.is_file(),"physical host classifier missing")
    e={"PATH":"/usr/bin:/bin","LANG":"C","LC_ALL":"C"}
    for arg in ("--vm","--container"):
        p=subprocess.run([tool,arg,"--quiet"],env=e,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=10)
        need(p.returncode==1,"VM/container or unproven physical host")
    s=P("/proc/cpuinfo").read_text();need(not re.search(r"^flags\s*:.*\bhypervisor\b",s,re.M),"hypervisor flag")
    model=sorted(set(re.findall(r"^model name\s*:\s*(.+)$",s,re.M)));need(model,"CPU model unavailable")
    affinity=sorted(os.sched_getaffinity(0));need(affinity,"CPU affinity")
    gov={str(i):(P(f"/sys/devices/system/cpu/cpu{i}/cpufreq/scaling_governor").read_text().strip() if P(f"/sys/devices/system/cpu/cpu{i}/cpufreq/scaling_governor").is_file() else None) for i in affinity}
    online=P("/sys/devices/system/cpu/online").read_text().strip()
    return {"kernel":os.uname().release,"model":model,"affinity":affinity,"online":online,"governors":gov}

def proc_cpu(affinity):
    out={}
    for l in P("/proc/stat").read_text().splitlines():
        m=re.fullmatch(r"cpu(\d+)\s+(.+)",l)
        if m and int(m[1]) in affinity:
            a=list(map(int,m[2].split()));need(len(a)>=8,"CPU counters");out[int(m[1])]=(sum(a[:8]),a[3],a[7])
    need(set(out)==set(affinity),"CPU counters changed");return out

def idle(v,machine):
    need(physical()==machine,"physical host/affinity/governor changed")
    a=proc_cpu(v.affinity);v.resources();time.sleep(2);b=proc_cpu(v.affinity);v.resources()
    ratios=[]
    for k,(n,t,s) in a.items():
        dn,di,ds=(b[k][i]-x for i,x in enumerate((n,t,s)))
        need(dn>0 and 0<=di<=dn and ds==0,"unproven quiet CPU interval");ratios.append(di/dn)
    need(min(ratios)>=.90,"hold for idle physical machine (no retry)")
    return min(ratios)

def guard_other(v, original):
    def resources(pid=None,known=None):
        row=original(pid,known)
        for d in P("/proc").iterdir():
            if not d.name.isdecimal() or int(d.name)==os.getpid():continue
            n=int(d.name);i=v.process_info(n)
            if i is None or i[0] in v.END or pid is not None and i[2]==i[3]==pid:continue
            try:comm=(d/"comm").read_text().strip().lower()
            except (FileNotFoundError,ProcessLookupError,PermissionError):continue
            need(not (comm.startswith(("unity","dotnet","msbuild","inp.bench","grouplossbench"))),"other Editor/.NET/benchmark process present")
        return row
    v.resources=resources

def source_from_objects(v, objects, role):
    commit,tree=PINS[role];rows=v.manifest["roles"][role]["rows"]
    need(v.git(objects,"rev-parse",commit+"^{commit}")==commit and v.git(objects,"rev-parse",commit+"^{tree}")==tree,"exact product object/tree")
    actual={}
    for line in v.git(objects,"ls-tree","-r","-z",commit,binary=True).split(b"\0"):
        if not line: continue
        a,n=line.split(b"\t",1);mode,kind,g=a.decode().split();name=n.decode();need(kind=="blob" and mode=="100644" and name not in actual,"ordinary unique Git leaf")
        actual[name]=(mode,g)
    need(actual=={n:(m,g) for n,m,g,s in rows},"exact complete product tree")
    d=v.folder(v.work/role)
    for n,m,g,s in rows:
        b=v.git(objects,"cat-file","blob",g,binary=True);need(len(b)==s and v.blob(b)==g,"exact public blob")
        p=d/v.safe_rel(n);p.parent.mkdir(parents=True,exist_ok=True);v.exclusive(p,b)
    return d,v.source_seal(d,role)

def flags(v):
    return ["-p:MSBuildUserExtensionsPath="+str(v.work/"msbuild-user"),
            "-p:ImportUserLocationsByWildcardBeforeMicrosoftCommonProps=false","-p:ImportUserLocationsByWildcardAfterMicrosoftCommonProps=false",
            "-p:ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets=false","-p:ImportUserLocationsByWildcardAfterMicrosoftCommonTargets=false"]

def ordinary_graph(v, project, core):
    p=project.parent/"obj/project.assets.json";x=v.doc(p);r=x["project"]["restore"];f=x["project"]["frameworks"]
    need(set(x["targets"])=={"net10.0"} and set(x["targets"]["net10.0"])==set(x["libraries"])=={"Inp/1.0.0"},"only actual direct Inp project in benchmark graph")
    n=x["targets"]["net10.0"]["Inp/1.0.0"];lib=x["libraries"]["Inp/1.0.0"]
    need(n["type"]==lib["type"]=="project" and n["framework"]==".NETCoreApp,Version=v10.0" and n.get("compile")==n.get("runtime")=={"bin/placeholder/Inp.dll":{}} and not n.get("dependencies") and (project.parent/lib["path"]).resolve()==core and (project.parent/lib["msbuildProject"]).resolve()==core and x["projectFileDependencyGroups"]=={"net10.0":["Inp >= 1.0.0"]},"exact benchmark project dependency")
    need(len(x["packageFolders"])==1 and next(iter(x["packageFolders"])).rstrip("/")==str(v.feed) and list(x["packageFolders"].values())==[{}] and not r.get("sources") and not r.get("fallbackFolders") and r["configFilePaths"]==[str(v.config)],"exact isolated ordinary restore")
    need(set(f)=={"net10.0"} and f["net10.0"]["frameworkReferences"]=={"Microsoft.NETCore.App":{"privateAssets":"all"}} and not f["net10.0"].get("dependencies") and not f["net10.0"].get("downloadDependencies"),"only framework and local project")
    need(r["projectPath"]==r["projectUniqueName"]==str(project) and r["packagesPath"].rstrip("/")==str(v.feed) and r["outputPath"].rstrip("/")==str(project.parent/"obj"),"ordinary graph roots")
    need(set(r["frameworks"])=={"net10.0"} and r["frameworks"]["net10.0"]["projectReferences"]=={str(core):{"projectPath":str(core)}},"exact direct project reference")
    need(not any(v.feed.rglob("*.nupkg")),"unexpected package")
    return v.digest(p)

def ordinary_compiler(v, project, log, product):
    text=v.raw(log).decode()
    for word in ("Warning","Error"):need(re.findall(r"(?m)^\s*(\d+) "+word+r"\(s\)\s*$",text)==["0"],"clean ordinary benchmark build")
    csc=v.sdk/"sdk"/v.SDKVER/"Roslyn/bincore/csc"
    import shlex
    cmds=[shlex.split(l.strip()) for l in text.splitlines() if l.lstrip().startswith(str(csc)+" ")]
    need(len(cmds)==1,"one actual ordinary Csc command (no product recompilation)")
    a=cmds[0];cwd=project.parent;obj=cwd/"obj/Release/net10.0"
    def path(s):return (cwd/P(s)).resolve(strict=True)
    need(a[0]==str(csc) and "/noconfig" in a and "/optimize+" in a and "/target:exe" in a and any(k.startswith("/define:") and {"RELEASE","NET10_0"}<=set(k[8:].split(";")) for k in a),"actual ordinary Release Csc")
    outs=[path(x[5:]) for x in a if x.startswith("/out:")];need(outs==[obj/"Inp.Bench.dll"],"actual ordinary compiler output")
    src=[path(x) for x in a if x.endswith(".cs") and not x.startswith(("/analyzer:","/reference:","/additionalfile:"))]
    gen={p for p in src if p.is_relative_to(obj)};known={".NETCoreApp,Version=v10.0.AssemblyAttributes.cs","Inp.Bench.AssemblyInfo.cs","Inp.Bench.GlobalUsings.g.cs"}
    need(len(src)==len(set(src)) and set(src)-gen=={cwd/"Program.cs",cwd/"NetworkBench.cs"} and all(p.parent==obj for p in gen) and {".NETCoreApp,Version=v10.0.AssemblyAttributes.cs","Inp.Bench.AssemblyInfo.cs"}<={p.name for p in gen}<=known,"exact ordinary sources")
    refs=[path(x[11:]) for x in a if x.startswith("/reference:")];root=v.sdk/"packs/Microsoft.NETCore.App.Ref"/v.RUNTIME/"ref/net10.0"
    non=[p for p in refs if p.parent!=root];ref=product.parents[3]/"obj/Release/net10.0/ref/Inp.dll"
    need(len(refs)==len(set(refs)) and len(non)==1 and non[0] in (ref,product) and set(p for p in refs if p.parent==root)==set(root.glob("*.dll")),"only exact SDK refs and actual stock project ref")
    analyzers=[path(x[10:]) for x in a if x.startswith("/analyzer:")];need(analyzers and len(analyzers)==len(set(analyzers)) and all(p.is_relative_to(v.sdk) for p in analyzers),"SDK analyzers only")
    cfg=[path(x.split(":",1)[1]) for x in a if x.casefold().startswith(("/analyzerconfig:","-analyzerconfig:"))]
    want={obj/"Inp.Bench.GeneratedMSBuildEditorConfig.editorconfig",v.sdk/"sdk"/v.SDKVER/"Sdks/Microsoft.NET.Sdk/analyzers/build/config/analysislevel_10_default.globalconfig"}
    need(len(cfg)==len(set(cfg)) and want<=set(cfg)<=want|{v.work/".editorconfig"} and not any(x.casefold().startswith(("@","/additionalfile","-additionalfile")) for x in a),"only ordinary analyzer configs/no response or extras")
    return {"commandSHA256":v.jhash(a),"sources":{str(p):v.digest(p) for p in src},"references":{str(p):v.digest(p) for p in refs},"analyzers":{str(p):v.digest(p) for p in analyzers},"configs":{str(p):v.digest(p) for p in cfg},"buildLogSHA256":v.digest(log)}

def runtimeconfig(v, p):
    r=v.doc(p)["runtimeOptions"];props=r.get("configProperties",{})
    need(r["tfm"]=="net10.0" and r["framework"]["name"]=="Microsoft.NETCore.App" and props.get("System.Runtime.TieredCompilation") is False and props.get("System.GC.Server",False) is False,"ordinary tiering off/workstation runtimeconfig")

def make_hosts(v, carrier, entry, products, prefix):
    common=v.regular_tree(carrier)
    need(common["Inp.dll"]==products["stock"][1] and entry in common,"common driver exact stock reference")
    runtimeconfig(v,carrier/(P(entry).stem+".runtimeconfig.json"))
    only={n:h for n,h in common.items() if n not in ("Inp.dll","Inp.pdb")};out={}
    for r in PINS:
        h=v.folder(v.work/(prefix+"-"+r))
        for n,hash_ in only.items():
            p=h/v.safe_rel(n);p.parent.mkdir(parents=True,exist_ok=True);v.exclusive(p,v.raw(carrier/n,hash_))
        v.exclusive(h/"Inp.dll",v.raw(products[r][0],products[r][1]))
        seal={**only,"Inp.dll":products[r][1]};need(v.regular_tree(h)==seal,"actual common driver host")
        out[r]=(h,seal)
    return out

def execute(a):
    v,bodies=read_packet();operator=P(__file__).resolve();operator_hash=v.digest(operator);machine=physical();sdk=canonical(a.sdk);stage=canonical(a.output,False)
    need(a.physical_idle and stage.parent.stat().st_uid==os.getuid() and not stage.parent.is_relative_to(sdk) and not HERE.is_relative_to(stage),"explicit quiet physical admission/new owned output")
    need(not stage.is_relative_to(HERE) and all(not stage.is_relative_to(d) for d in (HERE,*HERE.parents) if (d/".git").exists() or (d/".git").is_symlink()),"output outside packet/source checkout")
    need(len(os.fsencode(stage/"work/tmp"))+1+64<=107,"choose a short output directory for ordinary Linux IPC")
    need(shutil.disk_usage(stage.parent).free>=v.DISK and int(re.search(r"^MemAvailable:\s+(\d+) kB$",P("/proc/meminfo").read_text(),re.M)[1])>=v.MEM,"pre-admission disk/memory floor")
    lock=stage.parent/".inp26-physical-study.lock";lock.mkdir(mode=0o700)
    v.write(lock/"owner.json",{"pid":os.getpid(),"output":str(stage),"noRetry":True})
    lockid=(lock.stat().st_dev,lock.stat().st_ino,lock.stat().st_uid);lockhash=v.digest(lock/"owner.json")
    v.folder(stage);v.temp=v.workspace=stage;v.work=v.folder(stage/"work");v.out=v.folder(stage/"receipts")
    v.sdk=sdk;v.dot=sdk/"dotnet";v.affinity=machine["affinity"];v.stage_id={p:(p.stat().st_dev,p.stat().st_ino,p.stat().st_uid) for p in (stage,v.work,v.out)}
    v.rawdir=v.folder(v.work/"raw");v.home=v.folder(v.work/"home");v.feed=v.folder(v.work/"packages");v.tmp=v.folder(v.work/"tmp")
    for n in ("cli-home","http-cache","scratch","plugins","msbuild-user"):v.folder(v.work/n)
    v.config=v.work/"NuGet.Config"
    for n,b in v.BUILD_BARRIERS.items():v.exclusive(v.work/n,b)
    v.records={};v.global_deadline=time.monotonic()+45*60
    v.env={"PATH":str(sdk)+":/usr/bin:/bin","DOTNET_ROOT":str(sdk),"DOTNET_ROOT_X64":str(sdk),"DOTNET_HOST_PATH":str(v.dot),"DOTNET_MULTILEVEL_LOOKUP":"0","HOME":str(v.home),"DOTNET_CLI_HOME":str(v.work/"cli-home"),"TMPDIR":str(v.tmp),"NUGET_PACKAGES":str(v.feed),"NUGET_HTTP_CACHE_PATH":str(v.work/"http-cache"),"NUGET_SCRATCH":str(v.work/"scratch"),"NUGET_PLUGINS_CACHE_PATH":str(v.work/"plugins"),"DOTNET_CLI_TELEMETRY_OPTOUT":"1","DOTNET_NOLOGO":"1","DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE":"true","DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER":"1","MSBUILDDISABLENODEREUSE":"1","UseSharedCompilation":"false","DOTNET_CLI_UI_LANGUAGE":"en-US","LANG":"C.UTF-8","LC_ALL":"C.UTF-8"}
    guard_other(v,v.resources)
    try:
        owner={"physicalAttestation":True,"machine":machine,"packetSHA256":FILES,"operatorSHA256":operator_hash,"pins":{r:list(x) for r,x in PINS.items()},"order":list(ORDER),"noRetry":True,"lockDevice":lockid[0],"lockInode":lockid[1]}
        v.write(v.out/"owner.json",owner)
        v.resources();sr=v.sdk_check();v.write(v.out/"sdk.json",sr)
        objects=v.folder(v.work/"objects")
        env=v.env;v.env={**env,"PATH":"/usr/bin:/bin","GIT_CONFIG_NOSYSTEM":"1","GIT_CONFIG_GLOBAL":"/dev/null","GIT_TERMINAL_PROMPT":"0","GIT_OPTIONAL_LOCKS":"0","GIT_NO_LAZY_FETCH":"1","GIT_CONFIG_COUNT":"2","GIT_CONFIG_KEY_0":"credential.helper","GIT_CONFIG_VALUE_0":"","GIT_CONFIG_KEY_1":"core.hooksPath","GIT_CONFIG_VALUE_1":"/dev/null"}
        try:
            r,_,_=v.run("git-init",["/usr/bin/git","init","--bare","--template=",objects],objects,active_required=False);v.records["git-init"]=r
            for role,(c,t) in PINS.items():
                r,_,_=v.run("git-"+role,["/usr/bin/git","-c","protocol.allow=never","-c","protocol.https.allow=always","fetch","--no-tags","--depth=1","https://github.com/IAFahim/inp.git",c],objects);v.records["git-"+role]=r
        finally:v.env=env
        def isolated_objects():
            settings=v.git(objects,"config","--local","--list").splitlines()
            config=dict(x.split("=",1) for x in settings)
            need(len(config)==len(settings) and set(config)=={"core.repositoryformatversion","core.filemode","core.bare"} and config["core.repositoryformatversion"]=="0" and config["core.bare"]=="true" and config["core.filemode"] in ("true","false"),"only fresh bare repository configuration; no remote or promisor")
            od=objects/"objects";need(not any(od.rglob("*.promisor")) and v.absent(od/"info/alternates") and v.absent(od/"info/http-alternates"),"no partial or alternate object source")
            return v.digest(objects/"config")
        object_config=isolated_objects()
        sources={};sm={};products={}
        for role in PINS:
            d,m=source_from_objects(v,objects,role);sources[role]=d;sm[role]=m
        driver=v.folder(v.work/"driver")
        for n in ("Program.cs","GroupLossBench.csproj"):v.exclusive(driver/n,bodies[n])
        v.barriers=v.barrier_check()
        graphs={};compilers={};buildlogs={}
        for role in PINS:
            p=sources[role]/"src/Inp/Inp.csproj";g,c,l=v.build(p,role,role)
            dll=p.parent/"bin/Release/net10.0/Inp.dll";need(b".NETCoreApp,Version=v10.0" in v.raw(dll),"actual net10 Inp")
            products[role]=(dll,v.digest(dll));graphs[role]=g;compilers[role]=c;buildlogs[role]=l
        need(products["stock"][1]!=products["fixed"][1] and graphs["stock"]["normalizedSHA256"]==graphs["fixed"]["normalizedSHA256"] and all(compilers["stock"][k]==compilers["fixed"][k] for k in ("normalizedSHA256","referencesSHA256","analyzersSHA256","normalizedAnalyzerConfigsSHA256")),"actual matched product graph/compiler")
        need(compilers["stock"]["referencesSHA256"]=="8cf2d2c2752e03428f0e2b41ae16112aa2eea894a989ce77fa059e1bb672796c" and compilers["stock"]["analyzersSHA256"]=="c687ce610fd6800deb74c812b51621e616f3e6d576f5a24b6a7c9345dae95829","exact previously qualified .405 reference and analyzer set")
        dp=driver/"GroupLossBench.csproj";dg,dc,dl=v.build(dp,"group",reference=products["stock"][0])
        grouped=make_hosts(v,driver/"bin/Release/net10.0","GroupLossBench.dll",products,"group")
        bp=sources["stock"]/"benchmarks/Inp.Bench/Inp.Bench.csproj";cp=sources["stock"]/"src/Inp/Inp.csproj";props=[*PROPS,*flags(v)]
        need(not any((bp.parent/n).exists() for n in ("bin","obj")) and all(not (d/n).exists() for d in (bp.parent,bp.parent.parent) for n in v.BUILD_BARRIERS),"fresh official benchmark inputs")
        l=v.command("ordinary-restore",[v.dot,"restore",bp,"--configfile",v.config,"--disable-parallel","--disable-build-servers","-m:1","-nr:false",*props],bp.parent)
        need(not re.search(r"(?im)\b(?:warning|error)\s+[A-Z]+\d+\s*:",v.raw(l).decode()),"clean ordinary restore")
        bg=ordinary_graph(v,bp,cp)
        l=v.command("ordinary-build",[v.dot,"build",bp,"-c","Release","-f","net10.0","--no-restore","--disable-build-servers","-warnaserror","-m:1","-nr:false","-p:UseSharedCompilation=false","-p:BuildProjectReferences=false","-v:normal",*props],bp.parent)
        bc=ordinary_compiler(v,bp,l,products["stock"][0]);need(ordinary_graph(v,bp,cp)==bg and v.graph(cp)==graphs["stock"],"ordinary unchanged restore graphs")
        ordinary=make_hosts(v,bp.parent/"bin/Release/net10.0","Inp.Bench.dll",products,"ordinary")
        cap=v.folder(v.work/"ordinary-capture")
        for n in ("bin","obj"):os.rename(bp.parent/n,cap/n)
        archive=v.regular_tree(cap)
        def seal():
            need(lock.resolve()==lock and (lock.stat().st_dev,lock.stat().st_ino,lock.stat().st_uid)==lockid and v.digest(lock/"owner.json")==lockhash,"stable physical study lock")
            need(v.doc(v.out/"owner.json")==owner and v.doc(v.out/"sdk.json")==sr and v.digest(operator)==operator_hash and isolated_objects()==object_config and all(v.raw(HERE/n,h)==bodies[n] for n,h in FILES.items()),"immutable operator packet, isolated object configuration and owner/SDK receipts")
            for role in PINS:
                need(v.source_seal(sources[role],role)==sm[role] and v.digest(products[role][0])==products[role][1] and v.graph(sources[role]/"src/Inp/Inp.csproj")==graphs[role] and v.compiler(sources[role]/"src/Inp/Inp.csproj",buildlogs[role],role)==compilers[role],"immutable source and product compiler")
                for h,img in (ordinary[role],grouped[role]):need(v.regular_tree(h)==img,"immutable host image")
            need(v.barrier_check()==v.barriers and v.sdk_seal()==sr["pins"] and v.regular_tree(cap)==archive and v.graph(dp)==dg and v.compiler(dp,dl,reference=products["stock"][0])==dc and v.raw(driver/"Program.cs")==bodies["Program.cs"] and v.raw(dp)==bodies["GroupLossBench.csproj"],"immutable toolchain and captured driver")
        seal()
        build={"sources":sm,"objectConfigSHA256":object_config,"products":{r:products[r][1] for r in PINS},"graphs":graphs,"compilers":compilers,"group":{"graph":dg,"compiler":dc},"ordinary":{"graph":bg,"compiler":bc,"capture":archive},"hosts":{n:{r:x[r][1] for r in PINS} for n,x in (("ordinary",ordinary),("group",grouped))}}
        v.write(v.out/"build.json",build)
        arms=[];semantic=None;freq=None;proc_cpu0=proc_cpu(v.affinity)
        for i,role in enumerate(ORDER,1):
            arm={"index":i,"pair":(i+1)//2,"role":role,"idleBefore":{},"receipts":{}}
            prod=products[role][1]
            for label,hostspec,entry,args in (
                ("recognition",ordinary,"Inp.Bench.dll",[]),("network",ordinary,"Inp.Bench.dll",["--network"]),
                ("group",grouped,"GroupLossBench.dll",[role,prod,"timed"])):
                arm["idleBefore"][label]=idle(v,machine);h,img=hostspec[role];name=f"pair-{i:02d}-{role}-{label}"
                need(v.regular_tree(h)==img and v.sdk_seal()==sr["pins"] and v.digest(lock/"owner.json")==lockhash,"prelaunch actual immutable image/lock")
                trace=v.rawdir/name/"hosttrace.log"
                rec,log,err=v.run(name,[v.dot,h/entry,*args],h,deadline=240,trace=trace,active_required=False)
                v.records[name]=rec;need(v.raw(err)==b"" and trace_judge(v,trace,h,entry)==rec["hosttraceSHA256"] and v.regular_tree(h)==img,"exact process/trace/image")
                s=v.raw(log).decode();arm["receipts"][label]={"terminal":v.digest(v.rawdir/name/"terminal.json"),"stdoutSHA256":v.digest(log),"hosttraceSHA256":v.digest(trace)}
                arm[label]=plain_judge(s) if label=="recognition" else network_judge(s) if label=="network" else group_judge(s,role,h,prod)
            sem=comparable(arm["recognition"],arm["network"]);need(semantic is None or sem==semantic,"ordinary public size/replay digest mismatch")
            semantic=sem;clock=(arm["group"]["cpu"],arm["group"]["frequency"]);need(freq is None or clock==freq,"clock/CPU changed");freq=clock
            need(all(proc_cpu(v.affinity)[k][2]==s for k,(n,t,s) in proc_cpu0.items()),"steal during physical study")
            seal();v.write(v.out/(f"arm-{i:02d}.json"),arm);arms.append(arm)
            print(f"ARM {i:02d} {role} complete (cost not yet adjudicated)",flush=True)
        seal();need(physical()==machine and len(arms)==10 and v.doc(v.out/"build.json")==build,"complete physical study and immutable build receipt")
        for n,row in v.records.items():
            loc=v.rawdir/n;need(v.doc(loc/"terminal.json")==row and v.digest(loc/"stdout.log")==row["stdoutSHA256"] and v.digest(loc/"stderr.log")==row["stderrSHA256"],"terminal raw receipt custody")
            if "hosttraceSHA256" in row:need(v.digest(loc/"hosttrace.log")==row["hosttraceSHA256"],"terminal trace custody")
        for i,arm in enumerate(arms,1):need(v.doc(v.out/(f"arm-{i:02d}.json"))==arm,"immutable arm")
        def all_cost(x):
            z={("recognition/"+k):r["timing"] for k,r in x["recognition"].items()}
            z.update({("network/"+k):r for k,r in x["network"]["stages"].items()})
            for n in ("Plain1024","Active1024"):
                for p,q in x["group"]["rows"][n]["timing"].items():z["group/"+n+"/"+p]=q
            return z
        deltas=[]
        for i in range(0,10,2):
            d={x["role"]:all_cost(x) for x in arms[i:i+2]};need(set(d)==set(PINS),"pair order")
            rows={}
            for n in d["stock"]:
                a0=d["stock"][n];b0=d["fixed"][n];rows[n]={k:{"stock":a0[k],"fixed":b0[k],"percent":(100*(b0[k]/a0[k]-1) if a0[k]>0 else None)} for k in ("mean_us","p50_us","p95_us","p99_us")}
            deltas.append({"pair":i//2+1,"order":[x["role"] for x in arms[i:i+2]],"rows":rows})
        v.write(v.out/"study.json",{"status":"PHYSICAL_CONTENT_MATCHED_COST_NOT_ADJUDICATED","pairs":deltas,"medianPairPercent":{n:{k:(statistics.median(x["rows"][n][k]["percent"] for x in deltas) if all(x["rows"][n][k]["percent"] is not None for x in deltas) else None) for k in ("mean_us","p50_us","p95_us","p99_us")} for n in deltas[0]["rows"]},"armSHA256":{str(i):v.digest(v.out/(f"arm-{i:02d}.json")) for i in range(1,11)},"buildSHA256":v.digest(v.out/"build.json"),"ownerSHA256":v.digest(v.out/"owner.json"),"sdkSHA256":v.digest(v.out/"sdk.json"),"operatorSHA256":operator_hash,"commandReceipts":{n:v.digest(v.rawdir/n/"terminal.json") for n in v.records},"resource":v.resources()})
        try:
            (lock/"owner.json").unlink();lock.rmdir()
        except OSError:
            print("INP26_VALID_STUDY_LOCK_RETAINED",flush=True)
        print("INP26_PHYSICAL_CONTENT_MATCHED_COST_NOT_ADJUDICATED",flush=True)
    except BaseException as e:
        try:v.write(v.out/"HOLD.json",{"status":"HOLD","reason":str(e),"noRetry":True,"retainLock":str(lock)})
        except BaseException:pass
        raise

def selftest():
    h=P("/owned/host");sha="a"*64;freq=1000000000
    role="stock";lines=[f"IDENTITY role={role} mode=timed assembly={h/'Inp.dll'} sha256={sha} runtime=.NET 10.0.16 arch=X64 cpu=8 serverGC=False clockFrequency={freq}"]
    for name in ROWS:
        full=name.endswith("1024");r=1024 if full else 16;c=name.removesuffix(str(r));count,sem,rep=expected_group(role,name)
        if name=="Plain1024":lines.append("SEMANTICS role=stock sameSlotOldRelease=KNOWN_STOCK_LOSS default=matched active=matched separateSlot=matched explicitReset=matched")
        lines.append(f"RESULT role={role} cohort={c} timed={full} routes={r} warm={32 if full else 0} ticks={240 if full else 16} signals={count} semantic={sem} world_B={3952640 if full else 61760} snapshot_B={1880136 if full else 29448} warm_managed_B={0 if full else -1} freshPerCycle={0 if c in ('Reset','Reuse') else r} replay=equal replayState={rep} clockFrequency={freq}")
        if full:lines.extend(f"TICK cohort={c} i={i} phase={i%8} elapsed=100" for i in range(240))
    lines.append("TERMINAL role=stock mode=timed verified=true");g="\n".join(lines)+"\n";group_judge(g,role,h,sha)
    fixed=[]
    for line in lines:
        line=line.replace("role=stock","role=fixed").replace("KNOWN_STOCK_LOSS","CORRECTED")
        if line.startswith("RESULT "):
            m=re.search(r"cohort=(\w+) timed=(True|False) routes=(\d+)",line);name=m[1]+m[3];count,sem,rep=expected_group("fixed",name)
            line=re.sub(r"signals=\d+",f"signals={count}",line);line=re.sub(r"semantic=[0-9A-F]{16}",f"semantic={sem}",line);line=re.sub(r"replayState=[0-9A-F]{16}",f"replayState={rep}",line)
            if name=="Reuse16":line=line.replace("freshPerCycle=0","freshPerCycle=16")
        fixed.append(line)
    gf="\n".join(fixed)+"\n";group_judge(gf,"fixed",h,sha)
    header=[".NET 10.0.16 X64, one thread, 32 warmup ticks, 240 measured ticks, 8 replay ticks","World.Advance in microseconds, including Fanout.Expand for shared routes.","Each seat repeats press, hold, release, idle.","8 actions, 4 rules including double press, 12 ticks of history, 8 events per route.","mode seats targets/seat routes mean_us p50_us p95_us p99_us world_B checkpoint_B audiences_B recipients_B expanded_B warm_managed_B signals digest"]
    header.extend(f"{m} {s} {t} {r} 1.000 1.000 1.000 1.000 {w} {ch} {au} {re} {ex} 0 {cnt} ABCDEF0123456789" for m,s,t,r,w,ch,au,re,ex,cnt in ORDINARY)
    p="\n".join(header)+"\n";plain_judge(p)
    n="\n".join(["1024 seats, 4096 edges per tick, reverse arrival, 32 warmup, 240 measured","world_B 3719168 ring_B 13468288 tape_B 983096 scratch_B 131072","packet_B/tick 143360 warm_managed_B 0 replay_digest ABCDEF0123456789","stage mean_us p50_us p95_us p99_us",*(x+" 1.000 1.000 1.000 1.000" for x in STAGES)])+"\n";network_judge(n)
    bad=[(lambda x:group_judge(x,role,h,sha),g.replace("signals=128","signals=160",1)),(lambda x:group_judge(x,role,h,sha),g.replace("warm_managed_B=0","warm_managed_B=1",1)),(lambda x:group_judge(x,role,h,sha),g.replace("i=239 phase=7","i=238 phase=7",1)),(lambda x:group_judge(x,role,h,sha),g+"extra\n"),(lambda x:group_judge(x,role,h,sha),g.replace("replayState=DE74A8E59FC626E5","replayState=0000000000000000",1)),(plain_judge,p.replace("24576000","24576001",1)),(plain_judge,p.replace("1.000 1.000 1.000 1.000","1.000 2.000 1.000 1.000",1)),(network_judge,n.replace("warm_managed_B 0","warm_managed_B 1")),(network_judge,n.replace("codec+tape","total",1)),(lambda x:group_judge(x,"fixed",h,sha),gf.replace("signals=160 semantic=ED6B3DC57C396AC5","signals=128 semantic=4AF5BC8735D5B485",1)),(lambda x:group_judge(x,role,h,sha),g.replace(str(h),"/foreign",1)),(lambda x:group_judge(x,role,h,sha),g.replace("clockFrequency=1000000000","clockFrequency=1000000001",1)),(plain_judge,p.replace("60288","60289",1))]
    for judge,x in bad:
        try:judge(x)
        except RuntimeError:continue
        raise RuntimeError("negative parser accepted")
    print("DRY_PARSER_SELFTEST 4 positive / 13 rejected; no managed process")

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("--self-test",action="store_true");p.add_argument("--sdk");p.add_argument("--output");p.add_argument("--physical-idle",action="store_true");a=p.parse_args()
    if a.self_test:
        need(not any((a.sdk,a.output,a.physical_idle)),"self-test only");selftest();return
    need(a.sdk and a.output and a.physical_idle,"required --sdk --output --physical-idle")
    execute(a)

if __name__=="__main__":
    try:main()
    except (Exception,KeyboardInterrupt) as e:
        print("INP26_HOLD "+type(e).__name__+": "+str(e),file=sys.stderr,flush=True);sys.exit(1)
