"""Downloads the photos chosen in picked.json with their authors and licences. Goes on from where it stopped.

$env:CONTACT = a page or an address Wikimedia may write to; without it only 10 requests a minute are allowed, with it about two hours for 3000 photos.
python -I photos.py <work folder>
"""
import hashlib, html, itertools, json, os, re, sys, time, urllib.error, urllib.parse, urllib.request

work = sys.argv[1]
contact = os.environ.get("CONTACT", "")
AGENT = f"ArtistCatalogueBot/1.0 ({contact or 'one-time build of a list of artists'}) python-urllib/3"
PAUSE = 2.0 if contact else 6.5  # Between any two requests. Pictures at a faster pace are answered with 429.
last = 0.0

picked = json.load(open(f"{work}/picked.json", encoding="utf-8"))
wanted = set(picked["photos"])
files = {a["id"]: urllib.parse.unquote(a["photo"].rsplit("/", 1)[1]).replace("_", " ") for a in picked["all"] if a["id"] in wanted}
meta_path = f"{work}/meta.json"
meta = json.load(open(meta_path, encoding="utf-8")) if os.path.exists(meta_path) else {}
os.makedirs(f"{work}/img", exist_ok=True)


def get(url, data=None):
    global last
    for attempt in range(6):
        time.sleep(max(0, last + PAUSE - time.time()))
        last = time.time()
        try:
            return urllib.request.urlopen(urllib.request.Request(url, data=data, headers={"User-Agent": AGENT}), timeout=40).read()
        except urllib.error.HTTPError as error:
            if error.code not in (429, 500, 502, 503, 504):
                print(error.code, url[-90:], flush=True)
                return None
            wait = max(int(error.headers.get("Retry-After") or 0), 5 * (attempt + 1))
            print(error.code, "wait", wait, flush=True)
            time.sleep(wait)
        except OSError as error:
            print(error, flush=True)
            time.sleep(5)
    return None


def plain(text):
    return re.sub(r"\s+", " ", html.unescape(re.sub(r"<(style|script).*?</\1>|<[^>]+>", " ", text, flags=re.S))).strip()


todo = sorted(set(files.values()) - set(meta))
for at in range(0, len(todo), 50):
    answer = get("https://commons.wikimedia.org/w/api.php", urllib.parse.urlencode({
        "action": "query", "format": "json", "formatversion": 2, "prop": "imageinfo", "iiprop": "extmetadata",
        "iiextmetadatafilter": "Artist|LicenseShortName|LicenseUrl", "titles": "|".join("File:" + f for f in todo[at:at + 50])}).encode())
    for page in json.loads(answer or b"{}").get("query", {}).get("pages", []):
        if "imageinfo" in page:
            info = page["imageinfo"][0].get("extmetadata", {})
            value = lambda name: plain(str(info.get(name, {}).get("value", "")))
            meta[page["title"][5:]] = {"artist": value("Artist")[:160], "lic": value("LicenseShortName"), "licurl": value("LicenseUrl")}
    json.dump(meta, open(meta_path, "w", encoding="utf-8"), ensure_ascii=False)
print("descriptions", len(meta), flush=True)


def load(artist):
    path = f"{work}/img/{artist}"
    if os.path.exists(path):
        return
    name = files[artist].replace(" ", "_")
    code = hashlib.md5(name.encode()).hexdigest()
    quoted = urllib.parse.quote(name)
    size = {"svg": "250px-%s.png", "tif": "lossy-page1-250px-%s.jpg", "tiff": "lossy-page1-250px-%s.jpg"}.get(name.lower().rsplit(".", 1)[-1], "250px-%s")
    if picture := get(f"https://upload.wikimedia.org/wikipedia/commons/thumb/{code[0]}/{code[:2]}/{quoted}/{size % quoted}"):
        with open(path, "wb") as file:
            file.write(picture)


# The first of every genre in turn, so that a part of the work is already useful.
genres = {}
for artist in picked["all"]:
    if artist["id"] in wanted:
        genres.setdefault("own languages" if artist["cis"] else artist["group"], []).append(artist["id"])
for artist in filter(None, itertools.chain.from_iterable(itertools.zip_longest(*genres.values()))):
    load(artist)
print("photos", len(os.listdir(f"{work}/img")), flush=True)
