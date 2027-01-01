#!/usr/bin/env python3
"""Exact isolated INP #26 / TLfb42 generated-window probe marker and graph judge."""
import argparse
import hashlib
import json
import pathlib
import re
import sys

CASES = ("reuse","separate","consumed","reset")
PATHS = ("Probe/obj/project.assets.json","inp/src/Inp/obj/project.assets.json",
         "tl/src/Tl.Core/obj/project.assets.json","tl/tools/Tl.Gen.Tlb/obj/project.assets.json",
         "tl/src/Tl.Gen.CSharp/obj/project.assets.json")
ASSEMBLIES = ("Inp.dll","Tl.Core.dll","Tl.Gen.Tlb.dll","Inp.Tl.GroupProbe.dll")
class Hold(ValueError): pass
def need(ok, why):
    if not ok: raise Hold(why)
def digest(data): return hashlib.sha256(data).hexdigest()
def read(path, maxbytes=32*1024*1024):
    need(path.is_file() and not path.is_symlink(),"missing/linked evidence")
    data=path.read_bytes()
    need(len(data)<=maxbytes,"oversize evidence")
    return data

def step(c,p,t,n):
    return f"INP26_TL_STEP case={c} pass={p} tick={t} count={n}"
def gate(c,p,t,id=0,enter=0,start=0,act=0):
    pre=f"INP26_TL_GATE case={c} pass={p} next={t} count={int(id!=0)}"
    return pre+(f" row=0 slot=0 route=0 id={id} enter={enter} start={start} activation={act}" if id else "")
def signal(c,p,t,slot,id,act,action,phase,contact):
    return (f"INP26_TL_SIGNAL case={c} pass={p} tick={t} route=0 slot={slot} id={id} activation={act}"
        f" target=42 targetGeneration=7 seat=0 generation=1 order=0 action={action} phase={phase}"
        f" contact={contact} outcome=Action argument=0")

def expected(arm):
    for c in CASES:
        hit=c=="separate" or (c=="reuse" and arm=="fixed")
        exp=c in ("reuse","separate")
        yield step(c,"setup",0,0)
        yield gate(c,"setup",1)
        yield step(c,"setup",1,0)
        yield gate(c,"setup",2,10,1,2,3)
        yield step(c,"setup",2,1)
        yield signal(c,"setup",2,0,101,3,1,"Pulse",31)
        yield gate(c,"setup",3,10,0,2,3)
        for p in ("first","replay"):
            if p=="replay":
                yield f"INP26_TL_RESTORE case={c} tick=3 playback=2 pending=0 id=10 start=2 activation=3"
            yield step(c,p,3,0)
            yield gate(c,p,4)
            yield step(c,p,4,0)
            yield gate(c,p,5,20,1,5,6)
            yield step(c,p,5,int(hit))
            if hit: yield signal(c,p,5,2 if c=="separate" else 1,303,6,0,"Up",17)
            yield gate(c,p,6,20,0,5,6)
            yield step(c,p,6,0)
        yield f"INP26_TL_GENERATED case={c} first={hit} replay={hit} expected={exp} digest="+"<HEX>"
    yield f"INP26_TL_GENERATED_TOTAL {3 if arm=='stock' else 4}/4"

def markers(arm, raw, rc, stderr):
    need(arm in ("stock","fixed"),"wrong arm")
    need(rc==(b"1\n" if arm=="stock" else b"0\n"),"unexpected actual child exit "+arm)
    need(stderr==b"","unexpected actual child stderr "+arm)
    lines=raw.decode("utf-8").splitlines()
    want=list(expected(arm))
    need(len(lines)==len(want),"wrong marker count "+arm)
    finals=[]
    for i,(actual,pattern) in enumerate(zip(lines,want)):
        if pattern.endswith("<HEX>"):
            ok=re.fullmatch(re.escape(pattern[:-5])+r"[0-9a-f]{16}",actual) is not None
            if ok: finals.append(actual)
        else: ok=actual==pattern
        need(ok,f"wrong exact marker/order {arm} line {i+1}")
    need(len(finals)==4,"missing exact final rows")
    return dict(markers=lines,finals=finals,count=len(lines),actualExit=int(rc.strip()),passed=3 if arm=="stock" else 4,
        semanticSHA256=digest(raw),exitSHA256=digest(rc),stderrSHA256=digest(stderr))

def self_test():
    def sample(arm):
        return ("\n".join(x.replace("<HEX>","0123456789abcdef") for x in expected(arm))+"\n").encode()
    raw={a:sample(a) for a in ("stock","fixed")}
    for a in raw: markers(a,raw[a],b"1\n" if a=="stock" else b"0\n",b"")
    n=0
    def bad(a, data, rc=None, stderr=b""):
        nonlocal n
        try: markers(a,data,(b"1\n" if a=="stock" else b"0\n") if rc is None else rc,stderr)
        except (Hold,UnicodeError): n+=1
        else: raise Hold("synthetic false match")
    x=raw["fixed"]
    for old,new in ((b"route=0",b"route=1"),(b"order=0",b"order=1"),(b"activation=6",b"activation=7"),
                    (b"phase=Up",b"phase=Down"),(b"playback=2",b"playback=1"),(b"pending=0",b"pending=1"),
                    (b"case=reuse",b"case=separate"),(b"enter=1",b"enter=0"),(b"first=True",b"first=False"),
                    (b"GENERATED_TOTAL 4/4",b"GENERATED_TOTAL 3/4")):
        need(old in x,"bad synthetic test")
        bad("fixed",x.replace(old,new,1))
    lines=x.splitlines(keepends=True)
    bad("fixed",b"".join(lines[1:]))
    bad("fixed",b"".join([lines[1],lines[0],*lines[2:]]))
    bad("fixed",x+b"extra\n")
    bad("fixed",x,b"1\n")
    bad("stock",raw["stock"],b"0\n")
    bad("stock",raw["stock"],stderr=b"unexpected")
    return dict(status="SYNTHETIC_ONLY",positive=2,rejected=n)

def norm(v, replacements):
    if isinstance(v,str):
        for a,b in replacements: v=v.replace(a,b)
        return v
    if isinstance(v,list): return [norm(x,replacements) for x in v]
    if isinstance(v,dict):
        z={}
        for k,x in v.items():
            k=norm(k,replacements)
            need(k not in z,"graph normalization key collision")
            z[k]=norm(x,replacements)
        return z
    return v

def files_sha(items):
    return {key:digest(read(path,128*1024*1024)) for key,path in items}

def project_graph(arm):
    root=arm
    repl=[(str(root/"Probe"),"$PROBE"),(str(root/"inp"),"$INP"),(str(root/"tl"),"$TL"),
          (str(root/"packages"),"$PACKAGES"),(str(root),"$ARM")]
    graph={}
    raw={}
    for name in PATHS:
        data=read(root/name)
        raw[name]=digest(data)
        graph[name]=norm(json.loads(data),repl)
        # Restore may list more than one TFM, but all network sources must be actual pinned NuGet.Config.
        src=graph[name].get("project",{}).get("restore",{}).get("sources")
        need(isinstance(src,dict) and set(src)=={"https://api.nuget.org/v3/index.json"},"unapproved/missing restore source")
    archives=files_sha((str(x.relative_to(root/"packages")),x)
         for x in sorted((root/"packages").rglob("*.nupkg")) if x.is_file())
    need(bool(archives),"missing actual private archive cache")
    return graph,raw,archives

def images(root):
    b=root/"Probe/bin/Release/net10.0"
    source={"Inp.dll":root/"inp/src/Inp/bin/Release/net10.0/Inp.dll",
            "Tl.Core.dll":root/"tl/src/Tl.Core/bin/Release/net10.0/Tl.Core.dll",
            "Tl.Gen.Tlb.dll":root/"tl/tools/Tl.Gen.Tlb/bin/Release/net10.0/Tl.Gen.Tlb.dll"}
    result=files_sha((name,b/name) for name in ASSEMBLIES)
    for name,path in source.items(): need(result[name]==digest(read(path,128*1024*1024)),"nonfresh copied product "+name)
    for name in ("Inp.Tl.GroupProbe.deps.json","Inp.Tl.GroupProbe.runtimeconfig.json","Inp.Tl.GroupProbe.pdb"):
        result[name]=digest(read(b/name))
    result["Tl.Gen.CSharp.netstandard2.0.dll"]=digest(read(root/"tl/src/Tl.Gen.CSharp/bin/Release/netstandard2.0/Tl.Gen.CSharp.dll",128*1024*1024))
    return result

def generated(root):
    g=root/"Probe/obj/Release/net10.0/generated"
    cs=sorted(g.rglob("*.cs"))
    need(bool(cs),"missing emitted generated sources")
    strings=[(str(p.relative_to(g)),read(p)) for p in cs]
    auto=[(n,b) for n,b in strings if re.search(rb"\bstruct\s+TlAuto_Inp_Tl_GroupProbe\b",b) and b"WindowVisit" in b]
    need(len(auto)==1,"missing/duplicate actual generated event system")
    need(any(b"InputWindowTrack.ExecuteActive" in b for _,b in strings),"missing actual generated track callback")
    return {n:digest(b) for n,b in strings}

def build_log(root, evidence):
    data=read(evidence/"build.log",64*1024*1024)
    text=data.decode("utf-8")
    for field in ("Warning","Error"):
        count=re.findall(r"(?m)^\s*(\d+) "+field+r"\(s\)\s*$",text)
        need(count==["0"],"build diagnostics "+field)
    # Bind the real compiler invocation that includes the three linked probe sources and generated analyzer.
    lines=[l for l in text.splitlines() if "InputWindowTrack.cs" in l and "TlMenuEntriesAttribute.cs" in l and
           "Program.cs" in l and "/out:" in l and "/analyzer:" in l and "Tl.Gen.CSharp.dll" in l]
    need(len(lines)==1,"missing/ambiguous actual probe Csc line")
    line=lines[0]
    for leaf in (str(root/"inp/Packages/com.iafahim.inp.tl/Inp.Timeline/InputWindowTrack.cs"),
                 str(root/"tl/unity/com.tl.unity/Tl.Unity/Api/TlMenuEntriesAttribute.cs")):
        need(leaf in line,"wrong compiled linked source")
    analyzer=str(root/"tl/src/Tl.Gen.CSharp/bin/Release/netstandard2.0/Tl.Gen.CSharp.dll")
    need(analyzer in line,"wrong selected actual NS2.0 TL analyzer")
    relative="obj/Release/net10.0/Inp.Tl.GroupProbe.dll"
    need(("/out:"+relative) in line or ("/out:"+str(root/"Probe"/relative)) in line,
         "wrong actual Csc target output")
    need("/optimize+" in line and "RELEASE" in line and "NET10_0" in line,"wrong optimized target profile")
    return digest(data), digest(line.encode())

def runtime(root,evidence):
    trace=read(evidence/"hosttrace.log",32*1024*1024)
    text=trace.decode("utf-8")
    b=root/"Probe/bin/Release/net10.0"
    # Actual .NET10 host selects a full installed framework directory, not a bare patch number.
    tpa=[]
    for line in text.splitlines():
        m=re.fullmatch(r"Adding tpa entry: (.+?), AssemblyVersion:[^\r\n]*",line.strip())
        if m: tpa.append(m.group(1))
    for name in ASSEMBLIES:
        target=str(b/name)
        actual={p for p in tpa if pathlib.Path(p).name==name}
        need(actual=={target},"missing/ambiguous exact selected TPA candidate "+name)
    chosen=set()
    for line in text.splitlines():
        m=re.fullmatch(r"Chose FX version \[(/[^\]\r\n]+/shared/Microsoft\.NETCore\.App/(10\.0\.[0-9]+))\]",line.strip())
        if m: chosen.add((m.group(1),m.group(2)))
    need(len(chosen)==1,"missing/ambiguous selected framework directory")
    selected,version=chosen.pop()
    p=pathlib.Path(selected)
    need(p.is_dir(),"selected runtime not installed")
    inventory=read(evidence/"sdk.txt").decode("utf-8")
    installs=set()
    for line in inventory.splitlines():
        m=re.fullmatch(r"\s*Microsoft\.NETCore\.App (10\.0\.[0-9]+) \[(/[^\]\r\n]+)\]\s*",line)
        if m and m.group(1)==version:
            installs.add((pathlib.Path(m.group(2))/version).resolve(strict=True))
    need(installs=={p.resolve(strict=True)},"selected runtime differs from installed SDK inventory")
    return version,digest(trace)

def snapshot(root):
    graph,assets,archives=project_graph(root)
    gen=generated(root)
    ev=root/"evidence"
    build,csc=build_log(root,ev)
    restoreExit=read(ev/"restore.exit",16)
    buildExit=read(ev/"build.exit",16)
    need(restoreExit==b"0\n" and buildExit==b"0\n","restore/build not actual exit0")
    rec=dict(restoreSHA256=digest(read(ev/"restore.log",64*1024*1024)),sdkSHA256=digest(read(ev/"sdk.txt")),
        restoreExitSHA256=digest(restoreExit),buildExitSHA256=digest(buildExit),assetsSHA256=assets,archivesSHA256=digest(json.dumps(archives,sort_keys=True).encode()),
        images=images(root),generated=gen,buildSHA256=build,probeCscSHA256=csc)
    return rec,graph,archives

def arm_result(a,arm):
    ev=a/"evidence"
    result=markers(arm,read(ev/"run.stdout",65536),read(ev/"run.exit",16),read(ev/"run.stderr",65536))
    pre=json.loads(read(ev/"pre-custody.json",1024*1024))
    post,graph,archives=snapshot(a)
    need(pre==post,"build/source graph/image evidence changed after test")
    result.update(post)
    patch,tr=runtime(a,ev)
    result["hosttraceSHA256"]=tr
    return result,patch,graph,archives

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument("--self-test",action="store_true")
    ap.add_argument("--root")
    ap.add_argument("--pre-arm",choices=("stock","fixed"))
    ap.add_argument("--check-arm",choices=("stock","fixed"))
    args=ap.parse_args()
    if args.self_test:
        need(args.root is None and args.pre_arm is None and args.check_arm is None,"self-test is separate")
        print(json.dumps(self_test(),sort_keys=True));return
    need(args.root is not None and not (args.pre_arm and args.check_arm),"missing exact isolated root or conflicting mode")
    top=pathlib.Path(args.root)
    need(top.is_absolute() and top.resolve()==top,"invalid isolated root")
    if args.pre_arm:
        pre,_,_=snapshot(top/args.pre_arm)
        print(json.dumps(pre,sort_keys=True));return
    if args.check_arm:
        result,patch,_,_=arm_result(top/args.check_arm,args.check_arm)
        print(json.dumps(dict(status="ONE_ARM_MATCHED",arm=args.check_arm,selectedRuntime=patch,
            actualExit=result["actualExit"],passed=result["passed"],semanticSHA256=result["semanticSHA256"]),sort_keys=True))
        return
    output={};graphs={};archives={};patch={}
    for arm in ("stock","fixed"):
        output[arm],patch[arm],graphs[arm],archives[arm]=arm_result(top/arm,arm)
    need(graphs["stock"]==graphs["fixed"],"matched graph differs")
    need(archives["stock"]==archives["fixed"],"matched package archives differ")
    need(output["stock"]["generated"]==output["fixed"]["generated"],"actual generated source differs")
    need(patch["stock"]==patch["fixed"],"actual selected runtime differs")
    need(output["stock"]["images"]["Inp.dll"]!=output["fixed"]["images"]["Inp.dll"],"product images identical unexpectedly")
    for name in ("Tl.Core.dll","Tl.Gen.Tlb.dll","Tl.Gen.CSharp.netstandard2.0.dll"):
        need(output["stock"]["images"][name]==output["fixed"]["images"][name],"shared TL product/analyzer differs")
    print(json.dumps(dict(status="CURRENT_TL_GENERATED_GROUP_COMPARE_MATCHED",
        expectedExit={a:output[a]["actualExit"] for a in output},stockPassed=3,fixedPassed=4,deliberateRed=1,
        selectedRuntime=patch["stock"],stock=output["stock"],fixed=output["fixed"],
        notNativeTimingTransportOrMergeQualification=True),sort_keys=True))

if __name__=="__main__":
    try: main()
    except Exception as e:
        # Uncontrolled exception details may contain paths or bytes.
        why=str(e) if isinstance(e,Hold) else type(e).__name__
        print(json.dumps(dict(status="HOLD",reason=why),sort_keys=True))
        sys.exit(1)
