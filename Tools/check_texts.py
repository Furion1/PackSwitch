"""Checks that every text used in the code exists in every language file, and that no file keeps unused texts.
Run from the project folder: python Tools/check_texts.py"""
import json,sys
import re,glob
def skip_str(s,i):
    """s[i] starts a string literal ($, @ prefix allowed). Returns the index after it."""
    interp=False; verb=False
    while s[i] in '$@': interp|=s[i]=='$'; verb|=s[i]=='@'; i+=1
    assert s[i]=='"'; i+=1
    while True:
        c=s[i]
        if c=='\\' and not verb: i+=2; continue
        if c=='"':
            if verb and s[i+1]=='"': i+=2; continue
            return i+1
        if interp and c=='{':
            if s[i+1]=='{': i+=2; continue
            i=skip_expr(s,i+1,'}'); i+=1; continue
        i+=1
def skip_expr(s,i,end):
    """Stops on the first char of `end` at depth 0."""
    d=0
    while True:
        c=s[i]
        if d==0 and c in end: return i
        if c=='"' or (c in '$@' and re.match(r'[$@]+"',s[i:i+3])): i=skip_str(s,i); continue
        if c=="'":
            i+= 4 if s[i+1]=='\\' else 3; continue
        if c in '([{': d+=1
        if c in ')]}': d-=1
        i+=1
def calls(s):
    for m in re.finditer(r'(?<![\w.<])T\(',s):
        if 'static string T(' in s[m.start()-14:m.end()]: continue
        i=m.end(); a=skip_expr(s,i,',)')
        if s[a]!=',': yield m.start(),a+1,[s[i:a].strip()]; continue
        b=skip_expr(s,a+1,',)'); yield m.start(),b+1,[s[i:a].strip(),s[a+1:b].strip()]
def files(): return [f for f in glob.glob('Core/*.cs')+glob.glob('App/*.cs') if not f.endswith(('Lang.cs','TExtension.cs'))]

def unescape(t): return re.sub(r'\\(.)',lambda m:{'n':'\n'}.get(m[1],m[1]),t)
def key(lit):
    if not lit.startswith('$'): return unescape(lit[1:-1])
    s=lit[2:-1]; out=''; i=n=0
    while i<len(s):
        if s[i]=='{': i=skip_expr(s,i+1,'}')+1; out+='{%d}'%n; n+=1
        elif s[i]=='\\': out+=s[i:i+2]; i+=2
        else: out+=s[i]; i+=1
    return unescape(out)
used={}
for f in files():
    s=open(f,encoding='utf-8').read()
    for a,b,x in calls(s):
        assert len(x)==1 and x[0][0] in '"$',(f,x); used[key(x[0])]=f
    for w in re.findall(r'Many\([^"()]*(?:\([^)]*\))?[^"()]*, "([^"]+)"\)',s): used['#'+w]=f
for t in re.findall(r"\{l:T '((?:[^'\\]|\\.)*)'\}",open('App/MainWindow.xaml',encoding='utf-8').read()): used[unescape(t)]='xaml'
bad=0
for p in sorted(glob.glob('Core/Lang/*.json')):
    have=json.load(open(p,encoding='utf-8')); code=''.join(open(f,encoding='utf-8').read() for f in files())
    missing=[k for k in used if k not in have]; extra=[k for k in have if k not in used and not (k[0]=='#' and '"'+k[1:]+'"' in code)]
    empty=[k for k,v in have.items() if not v.strip()]
    if missing or extra or empty: bad+=1; print(p,'missing',missing,'unused',extra,'empty',empty)
print(len(used),'texts,',len(glob.glob('Core/Lang/*.json')),'files,',bad,'with problems'); sys.exit(bad>0)
