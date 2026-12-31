"""Chooses the artists and the photos. See collect.py."""
import json,sys,re,collections,unicodedata
D=sys.argv[1]; d=json.load(open(D+"/det.json",encoding="utf-8")); G=json.load(open(D+"/genres.json")); ids=json.load(open(D+"/ids.json"))
rules=[("Classical",r"classical|opera|symphon(y|ies)|baroque music|chamber|sonata|concerto|minimal(ism| music)|film score|ballet|romantic music|choral|soundtrack|lied\b|oratorio|art music|film music|new-age|new age"),
("Metal",r"metal|core\b(?<!hardcore)|grindcore|djent|screamo|deathgrind|sludge"),
("HipHop",r"hip.?hop|\brap|trap music|g-funk|crunk|drill|horrorcore|grime|phonk|boom bap"),
("Jazz",r"jazz|swing|bebop|bop\b|blues|big band|ragtime|boogie|bossa"),
("Electronic",r"house|techno|trance|electro(?!n?ic rock|nic rock)|drum and bass|dubstep|ambient|trip.?hop|idm|downtempo|eurodance|breakbeat|synthwave|dance music|disco|big beat|rave|hardstyle|chill|industrial music|jungle|garage house|uk garage|gabber|edm"),
("Indie",r"indie|alternative rock|dream pop|shoegaz|post-punk|post-rock|lo-fi|britpop|garage rock|noise|slowcore|art pop|new wave|dark ?wave|synth-pop|folk"),
("Rock",r"rock|punk|grunge|emo\b|beat music|psychobilly|ska|reggae|hardcore"),
("Pop",r"pop|r&b|rhythm and blues|soul|funk|gospel|chanson|schlager|variété|variety|rhythm and blues|ballad|country|vocal|latin|romani|reggaeton|dancehall|singer|bolero|salsa|world|fado|flamenco|estrada|music")]
rules=[(n,re.compile(r,re.I)) for n,r in rules]
def group(names):
    v=collections.Counter()
    for i,n in enumerate(names):
        for g,r in rules:
            if g=='Classical' and re.search('rock|pop|metal|wave|punk|crossover',n): continue
            if g=='Electronic' and re.search('electropop|electronic rock|dance-pop|pop$',n): continue
            if g=='Jazz' and re.search('rock|rhythm and',n): continue
            if r.search(n):
                if g=="Metal" and re.fullmatch(r"hardcore punk|post-hardcore",n): v["Rock"]+=1; break
                v[g]+=1; break
    return max(v,key=lambda g:(v[g],-[n for n,_ in rules].index(g))) if v else None
def key(s): return "".join(c for c in unicodedata.normalize("NFKC",s).lower() if c.isalnum())
CIS={"Q159":"RU","Q15180":"SU","Q212":"UA","Q184":"BY","Q232":"KZ"}
def build():
    out={}
    for k,v in d.items():
        gs=[G[x.rsplit("/",1)[1]] for x in v.get("g","").split() if x.rsplit("/",1)[1] in G]
        if any("porn" in g for g in gs): continue
        en=v.get("en") or v.get("mul") or v.get("ru") or v.get("uk")
        if not en: continue
        clean=lambda s:re.sub(r"\s*\([^)]*\)\s*$","",s).strip()
        cs=[c.rsplit("/",1)[1] for c in v.get("c","").split()]
        g=group(gs)
        if not g: continue
        out[k]=dict(id=k,en=clean(en),ru=clean(v.get("ru","")),uk=clean(v.get("uk","")),alias=v.get("a","").split("|"),styles=gs,countries=cs,group=g,links=ids[k],photo=v.get("p"))
    return out
mb=json.load(open(D+"/mbid.json")); pop=json.load(open(D+"/pop.json"))
def ranked():
    best={}
    for x in build().values():
        u,l=pop.get(mb.get(x["id"],""),(0,0)); x["users"],x["listens"]=u,l
        ks={key(x["en"])}
        k=key(x["en"]); 
        if k and (k not in best or best[k]["listens"]<l): best[k]=x
    return sorted(best.values(),key=lambda x:-x["listens"])
sys.stdout.reconfigure(encoding="utf-8")
CORE=re.compile(r"metalcore|deathcore|post-hardcore|djent|nu metal|screamo|melodic hardcore",re.I)
CYR=re.compile("[а-яёіїєґ]",re.I)
FIX={"[AMATORY]":"Amatory","Amatory":"Amatory","Billie Eillish":"Billie Eilish","Miley":"Miley Cyrus","Tupac Shakur":"2Pac","Kiss":"KISS","Pink":"P!nk"}
FOREIGN={"Steven Seagal","Regina Spektor","Katie Melua","Zedd","Natalia Oreiro","DJ Lethal","Shavo Odadjian","Vladimir Horowitz"}
DROP={"Lostprophets","Roy Jones Jr.","Pavel Volya","Kolovrat","Temnozor","Skrewdriver","Landser","Absurd","Graveland","Steven Seagal"}
NAMES={"[AMATORY]":"Amatory","Лижичко Руслана":"Руслана","Лобода Світлана":"Світлана Лобода","Яремчук Марія":"Марія Яремчук","Приходько Анастасія":"Анастасія Приходько","Соловій Христина":"Христина Соловій","Скрипка Олег":"Олег Скрипка","Потапенко Олексій":"Потап","Софiя Ротару":"Софія Ротару","Капітал бра":"Capital Bra","Врємя і Стєкло":"Время и Стекло","Вітас":"Витас","Віра Брежнєва":"Вера Брежнева","Анна Виктория Герман":"Анна Герман","Мстислав":"Мстислав Ростропович","Гадина Елена":""}
def person(s):
    if "," in s:
        a,b=[p.strip() for p in s.split(",",1)]; s=b+" "+a
    w=s.split()
    return w[0]+" "+w[2] if len(w)==3 and re.search(r"(ович|евич|ьич|овна|евна|ична|йович|івна|ївна)$",w[1]) else s
r=ranked(); out=[]
for x in r:
    cis=bool(set(x["countries"])&set(CIS))
    l=x["listens"]
    if x["en"] in DROP: continue
    if x["en"] in FOREIGN: cis=False
    if cis: l=max(l*8,x["links"]*3000 if CYR.search(x["ru"]) else 0)
    elif x["links"]>45 and l/x["links"]<1500 or l<20000: continue
    if any(CORE.search(s) for s in x["styles"]): l*=4
    ru,uk=person(x["ru"]),person(x["uk"]); en=FIX.get(x["en"],x["en"])
    ru,uk=NAMES.get(ru,ru),NAMES.get(uk,uk)
    ua="Q212" in x["countries"]
    x["name"]=(uk if ua and CYR.search(uk) else ru if cis and CYR.search(ru) else en); x["score"]=l; x["cis"]=cis
    sp=[en,x["en"],ru,uk]+[a for a in x["alias"] if 4<=len(a)<=25][:4]
    x["spell"]=[]; seen={key(x["name"])}
    for s in sp:
        s=s.replace("|","/").replace("\t"," ").strip()
        if s and key(s) and key(s) not in seen: seen.add(key(s)); x["spell"].append(s)
    out.append(x)
out.sort(key=lambda x:-x["score"])
# one owner for a name; the more popular one wins, main names before other spellings
own={}; res=[]
for x in out:
    k=key(x["name"])
    if not k or k in own or len(x["name"])>40: continue
    own[k]=x; res.append(x)
for x in res:
    keep=[]
    for s in x["spell"]:
        if own.setdefault(key(s),x) is x: keep.append(s)
    x["spell"]=keep
ph=[x for x in res if x["photo"]]; chosen={x["id"]:x for x in ph[:2300]}
for g in ["Metal","HipHop","Electronic","Pop","Rock","Indie","Jazz","Classical"]:
    n=sum(x["group"]==g for x in chosen.values())
    for x in [x for x in ph if x["group"]==g and x["id"] not in chosen][:max(0,(180 if g=="Classical" else 380)-n)]: chosen[x["id"]]=x
for x in [x for x in ph if x["cis"]][:220]: chosen[x["id"]]=x
json.dump({"all":res,"photos":list(chosen)},open(D+"/picked.json","w",encoding="utf-8"),ensure_ascii=False)
print(len(res),"photos",len(chosen),collections.Counter(x["group"] for x in chosen.values()))
pos={x["name"]:i for i,x in enumerate(res)}
print({n:(pos.get(n),res[pos[n]]["id"] in chosen,res[pos[n]]["spell"][:4]) if n in pos else None for n in ["Bring Me the Horizon","Wage War","Architects","Bad Omens","Земфира","Баста","Океан Ельзи","Кино","Сплин","2Pac","Скриптонит","Король и Шут","Каста","Виктор Цой","Johnny Depp","Miyagi & Andy Panda","Sleep Token","Knocked Loose"]})
print("CIS","; ".join(x["name"] for x in res if x["cis"])[:3500])
for g in ["Rock","Metal","Pop","Indie","HipHop","Electronic","Jazz","Classical"]: print("\n##",g,"; ".join(x["name"] for x in res if x["group"]==g)[:900])
