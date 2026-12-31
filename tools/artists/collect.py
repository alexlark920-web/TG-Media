"""Builds the list of artists: names, spellings, styles and countries from Wikidata, the order from ListenBrainz.

python -I collect.py <work folder>     asks the two services
python -I pick.py <work folder>        chooses names and photos, writes picked.json
python -I photos.py <work folder>      downloads the photos from Wikimedia Commons
pwsh shrink.ps1 -Work <work folder>    cuts them to small squares
python -I pack.py <work folder> <assets folder>
"""
import urllib.request,urllib.parse,json,sys,time
from concurrent.futures import ThreadPoolExecutor
D=sys.argv[1]; UA="TG-Media-catalog/1.0 (one-time build of a list of artists)"
def sparql(q):
    for a in range(3):
        try:
            r=urllib.request.Request("https://query.wikidata.org/sparql",data=urllib.parse.urlencode({"query":q,"format":"json"}).encode(),headers={"User-Agent":UA})
            return json.load(urllib.request.urlopen(r,timeout=70))["results"]["bindings"]
        except Exception as e: err=e; time.sleep(4)
    print("FAILED",err,q[:90]); return []
groups="wd:Q215380 wd:Q5741069 wd:Q2088357 wd:Q9212979 wd:Q216337 wd:Q641066 wd:Q56816954 wd:Q109940 wd:Q1400264 wd:Q7628270"
jobs=[("VALUES ?t {%s} ?i wdt:P31 ?t."%groups,8)]+[("?i wdt:P106 wd:%s."%o,m) for o,m in [("Q2252262",14),("Q130857",12),("Q183945",30),("Q488205",28),("Q177220",38),("Q15981151",22),("Q36834",55),("Q855091",40)]]
# Bands of core and metal genres are known to fewer Wikipedias.
q=["SELECT DISTINCT ?i ?l WHERE { %s ?i wdt:P136 ?g; wikibase:sitelinks ?l. FILTER(?l>=%d) }"%j for j in jobs]
ids={}
with ThreadPoolExecutor(3) as ex:
    for j,b in zip(jobs,ex.map(sparql,q)):
        print(j[0][:40],len(b))
        for x in b: ids[x["i"]["value"].rsplit("/",1)[1]]=int(x["l"]["value"])
json.dump(ids,open(D+"/ids.json","w")); print("all",len(ids))

# --- details ---
ids=list(ids)
from concurrent.futures import ThreadPoolExecutor
def det(c):
    return sparql("""SELECT ?i (SAMPLE(?en_) AS ?en) (SAMPLE(?ru_) AS ?ru) (SAMPLE(?uk_) AS ?uk) (SAMPLE(?mul_) AS ?mul) (GROUP_CONCAT(DISTINCT ?g_;separator=" ") AS ?g) (GROUP_CONCAT(DISTINCT ?c_;separator=" ") AS ?c) (SAMPLE(?p_) AS ?p) (GROUP_CONCAT(DISTINCT ?a_;separator="|") AS ?a) WHERE {
 VALUES ?i {%s}
 OPTIONAL{?i rdfs:label ?en_ FILTER(lang(?en_)="en")} OPTIONAL{?i rdfs:label ?ru_ FILTER(lang(?ru_)="ru")} OPTIONAL{?i rdfs:label ?uk_ FILTER(lang(?uk_)="uk")} OPTIONAL{?i rdfs:label ?mul_ FILTER(lang(?mul_)="mul")}
 OPTIONAL{?i wdt:P136 ?g_} OPTIONAL{?i wdt:P495|wdt:P27 ?c_} OPTIONAL{?i wdt:P18 ?p_} OPTIONAL{?i skos:altLabel ?a_ FILTER(lang(?a_)="en")}
} GROUP BY ?i"""%" ".join("wd:"+i for i in c))
chunks=[ids[i:i+150] for i in range(0,len(ids),150)]
out={}; t=time.time()
with ThreadPoolExecutor(4) as ex:
    for b in ex.map(det,chunks):
        for x in b: out[x["i"]["value"].rsplit("/",1)[1]]={k:v["value"] for k,v in x.items() if k!="i"}
json.dump(out,open(D+"/det.json","w",encoding="utf-8")); print(len(out),time.time()-t)
gs=sorted({g.rsplit("/",1)[1] for v in out.values() for g in v.get("g","").split()}); lab={}
for i in range(0,len(gs),400):
    for x in sparql('SELECT ?i ?l WHERE { VALUES ?i {%s} ?i rdfs:label ?l FILTER(lang(?l)="en") }'%" ".join("wd:"+g for g in gs[i:i+400])): lab[x["i"]["value"].rsplit("/",1)[1]]=x["l"]["value"]
json.dump(lab,open(D+"/genres.json","w")); print("genres",len(gs),len(lab))

# --- listeners ---
out={}
def f(c): return sparql("SELECT ?i (SAMPLE(?m_) AS ?m) WHERE { VALUES ?i {%s} ?i wdt:P434 ?m_ } GROUP BY ?i"%" ".join("wd:"+i for i in c))
with ThreadPoolExecutor(2) as ex:
    for b in ex.map(f,[ids[i:i+800] for i in range(0,len(ids),800)]):
        for x in b: out[x["i"]["value"].rsplit("/",1)[1]]=x["m"]["value"]
json.dump(out,open(D+"/mbid.json","w")); print("mbids",len(out))
m=list(out.values()); pop={}; t=time.time()
for i in range(0,len(m),500):
    for a in range(4):
        try:
            r=urllib.request.Request("https://api.listenbrainz.org/1/popularity/artist",data=json.dumps({"artist_mbids":m[i:i+500]}).encode(),headers={"User-Agent":UA,"Content-Type":"application/json"})
            with urllib.request.urlopen(r,timeout=40) as h: b=json.load(h)
            for x in b: pop[x["artist_mbid"]]=(x.get("total_user_count") or 0,x.get("total_listen_count") or 0)
            break
        except Exception as e:
            print("ERR",e, e.read()[:200] if hasattr(e,"read") else ""); time.sleep(3)
    time.sleep(1)
json.dump(pop,open(D+"/pop.json","w")); print("pop",len(pop),time.time()-t)
