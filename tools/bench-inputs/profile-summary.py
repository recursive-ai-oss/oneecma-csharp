#!/usr/bin/env python3
# Groups the per-method self times that profile.sh writes into areas of the engine and prints a markdown table.
# usage: profile-summary.py [dir]   (default out/prof)
import collections, glob, os, re, sys
D = sys.argv[1] if len(sys.argv) > 1 else 'out/prof'
def cat(dso,sym):
    if 'CopiedWriteBarriers' in sym or 'WriteBarrier' in sym: return 'barrier'
    if 'libclrjit' in dso: return 'netjit'
    if 'libcoreclr' in dso or 'libclrgc' in dso: 
        return 'gc' if re.search(r'gc_heap|WKS::|SVR::|mark_|plan_phase|relocate|compact|sweep',sym) else 'runtime'
    if 'libc.so' in dso: return 'gc' if 'memset' in sym else 'libc/memcpy'
    if 'RecursiveAI.OneEcma' not in sym:
        if 'CastHelpers' in sym: return 'casts'
        if 'kallsyms' in dso or dso.startswith('[k'): return 'kernel'
        if 'Dictionary' in sym and 'PropertyKey' in sym: return 'property'
        if 'SpanHelpers::Clear' in sym: return 'calls'
        return 'bcl'
    s=sym
    if 'RegExp' in s: return 'regexp'
    if re.search(r'OneEcma\.(Syntax\.)?(Parser|Lexer|Compiler|ScopeAnaly|FunctionCompiler|TokenScan)|\.Syntax\.\w*(Parser|Lexer|Analy)|OneEcma\.(Parser|Lexer|Compiler)',s): return 'compile'
    if re.search(r'Vm::(Run|RunCold)\(',s): return 'dispatch'
    if re.search(r'PrepareFrame|Frame::|Vm::\w*(Call|Invoke|Construct|Return|Env|Closure|Arguments)|Environment|ScriptFunction::|BoundFunction|Scope::',s): return 'calls'
    if re.search(r'Shape|GetElem|SetElem|GetProp|SetProp|JsObject::|LoadGlobal|StoreGlobal|PropertyKey|JsArray::|PropCache|ArrayObject|PropertyStore|Descriptor|DefineOwn|HasProperty|GetOwn',s): return 'property'
    if re.search(r'Ops::|JsValue::|NumberToText|Conver',s): return 'operators'
    if re.search(r'ElementIo|TypedArray|DataView|ArrayBuffer',s): return 'typedarray'
    if re.search(r'Builtin|ArrayAlgo|Json|Temporal|Intl|Date|Math|Promise|Collection|Iterator|Map|Set',s): return 'builtins'
    if re.search(r'Rope|String|Text|Unicode',s): return 'builtins'
    return 'other'
out={}
top={}
for f in sorted(glob.glob(D+'/*.txt')):
    w=os.path.basename(f)[:-4]; c=collections.Counter(); syms=[]
    for l in open(f):
        m=re.match(r'\s*([\d.]+)% (.*?) \[[.k]\] (.*)',l)
        if not m: continue
        p=float(m[1]); dso=m[2].strip(); sym=m[3].rstrip(' -')
        c[cat(dso,sym)]+=p
        short=re.sub(r'.*?RecursiveAI\.OneEcma\] RecursiveAI\.OneEcma\.','',sym)
        short=re.sub(r'\(.*','',short)[:60]
        if 'CopiedWriteBarriers' in sym: short='GC write barrier'
        syms.append((p,short))
    out[w]=c; top[w]=syms
cols=['dispatch','calls','property','operators','typedarray','builtins','regexp','barrier','gc','compile','netjit','runtime']
print('| workload | '+' | '.join(cols)+' | listed |'); print('|---|'+'---:|'*(len(cols)+1))
for w,c in out.items(): print('| '+w+' | '+' | '.join(f'{c[k]:.0f}' for k in cols)+f' | {sum(c.values()):.0f} |')
n=len(out)
print('| **mean** | '+' | '.join(f'{sum(c[k] for c in out.values())/n:.1f}' for k in cols)+f' | {sum(sum(c.values()) for c in out.values())/n:.0f} |')
print()
for w,s in top.items(): print(f'- **{w}**: '+', '.join(f'{n} {p:.0f}' for p,n in sorted(s,reverse=True)[:5]))
