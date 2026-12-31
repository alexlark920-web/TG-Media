"""Writes assets/artists.tsv and assets/artist-photos.tsv from picked.json, meta.json and the shrunk photos.

python -I pack.py <work folder> <assets folder>
"""
import json, os, re, sys

work, assets = sys.argv[1:3]
sys.stdout.reconfigure(encoding="utf-8")
picked = json.load(open(f"{work}/picked.json", encoding="utf-8"))
meta_path = f"{work}/meta.json"
meta = json.load(open(meta_path, encoding="utf-8")) if os.path.exists(meta_path) else {}

FREE = re.compile(r"^(CC0|CC BY( |-SA|$)|Public domain|PD|No restrictions|Attribution|KOGL Type 1|OGL)", re.I)
NEEDS_AUTHOR = re.compile(r"^(CC BY|Attribution|KOGL|OGL)", re.I)


def file_of(artist):
    from urllib.parse import unquote
    return unquote(artist["photo"].rsplit("/", 1)[1]).replace("_", " ")


def clean(text):
    return re.sub(r"\s+", " ", text or "").strip()


styles, rows, credits, start, refused = {}, [], [], 0, []
wanted = set(picked["photos"])
with open(f"{assets}/artist-photos.bin", "wb") as pack:
    for artist in picked["all"]:
        numbers = sorted({styles.setdefault(s, len(styles)) for s in artist["styles"] + artist["countries"]})
        place = ""
        small = f"{work}/small/{artist['id']}.jpg"
        if artist["id"] in wanted and os.path.exists(small):
            m = meta[file_of(artist)]
            if FREE.match(m["lic"]) and (m["artist"] or not NEEDS_AUTHOR.match(m["lic"])):
                data = open(small, "rb").read()
                pack.write(data)
                place, start = f"{start} {len(data)}", start + len(data)
                credits.append("\t".join(map(clean, [artist["name"], m["artist"], m["lic"], m["licurl"], file_of(artist)])))
            else:
                refused.append((artist["name"], m["lic"]))
        rows.append("\t".join([clean(artist["name"]), "|".join(map(clean, artist["spell"])), artist["group"], ",".join(map(str, numbers)), place]))

head = "# Name, other spellings, genre, styles and countries, place of the photo. Names and styles: Wikidata (CC0). Order: ListenBrainz.\n"
open(f"{assets}/artists.tsv", "w", encoding="utf-8", newline="\n").write(head + "\n".join(rows) + "\n")
open(f"{assets}/artist-photos.tsv", "w", encoding="utf-8", newline="\n").write("".join(c + "\n" for c in sorted(credits, key=str.lower)))
print(len(rows), "artists,", len(credits), "photos,", start // 1024, "KB; refused", len(refused), refused[:20])
