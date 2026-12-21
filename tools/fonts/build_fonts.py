"""Builds the fallback fonts that draw the translated words (Assets/AnimeSlingshot/Fonts/Fallback/).

Lilita One and Nunito only have Latin letters. When a word needs a letter they lack (Thai, Chinese, Japanese, Korean,
Russian, Vietnamese...), Unity takes it from these fonts, which their import settings list as fallbacks. Each one is
Noto Sans in an extra-bold weight, cut down to just the letters the translations use, so the download stays small.

Run it again after changing a translation in Assets/AnimeSlingshot/Resources/Loc/:
    python tools/fonts/build_fonts.py
Needs fontTools (pip install fonttools). The Noto fonts are downloaded once into tools/fonts/.cache/.
"""

import json
import re
import sys
import urllib.request
from pathlib import Path

from fontTools import subset
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer

ROOT = Path(__file__).resolve().parents[2]
LOC = ROOT / "Assets/AnimeSlingshot/Resources/Loc"
OUT = ROOT / "Assets/AnimeSlingshot/Fonts/Fallback"
CACHE = Path(__file__).resolve().parent / ".cache"
SOURCE = "https://github.com/google/fonts/raw/main/ofl/"
WEIGHT = 800  # like Nunito ExtraBold

# name in Unity, source file, the languages whose words it draws (None: every letter no other font takes)
FONTS = [
    ("FF Fallback Latin", "notosans/NotoSans[wdth,wght].ttf", None),
    ("FF Fallback Thai", "notosansthai/NotoSansThai[wdth,wght].ttf", ["th"]),
    ("FF Fallback JP", "notosansjp/NotoSansJP[wght].ttf", ["ja"]),
    ("FF Fallback SC", "notosanssc/NotoSansSC[wght].ttf", ["zh"]),
    ("FF Fallback KR", "notosanskr/NotoSansKR[wght].ttf", ["ko"]),
]


def words(code):
    return "".join(json.loads((LOC / f"{code}.json").read_text(encoding="utf-8")).values())


def language_names():
    """The names on the language buttons, from Loc.cs."""
    source = (ROOT / "Assets/AnimeSlingshot/Scripts/Loc.cs").read_text(encoding="utf-8")
    return "".join(re.findall(r'new Language\("\w+", "([^"]+)"\)', source))


def is_wide(ch):
    """Thai, CJK and Hangul letters and their punctuation: drawn by their own font."""
    o = ord(ch)
    return 0x0E00 <= o <= 0x0E7F or 0x2E80 <= o <= 0x9FFF or 0xAC00 <= o <= 0xD7AF or 0xF900 <= o <= 0xFAFF or 0xFF00 <= o <= 0xFFEF or 0x1100 <= o <= 0x11FF


def download(path):
    target = CACHE / path.split("/")[-1]
    if not target.exists():
        CACHE.mkdir(parents=True, exist_ok=True)
        print("downloading", path)
        urllib.request.urlretrieve(SOURCE + urllib.request.quote(path), target)
    return target


def build(name, path, codes, names):
    if codes is None:
        text = "".join(words(c.stem) for c in LOC.glob("*.json")) + names
        text = "".join(ch for ch in text if not is_wide(ch))
        text += "".join(chr(c) for c in range(0x20, 0x7F))
    else:
        text = "".join(words(c) for c in codes) + names
        text = "".join(ch for ch in text if is_wide(ch) or ch in "0123456789")
    wanted = sorted(set(ch for ch in text if ch not in "\n\r\t"))

    font = TTFont(download(path))
    has = font.getBestCmap()
    chars = [ch for ch in wanted if ord(ch) in has]  # language names in other scripts come from their own font
    lost = [ch for ch in wanted if ord(ch) not in has and (codes is None or ch not in names)]
    axes = {a.axisTag: a for a in font["fvar"].axes}
    pins = {"wght": min(max(WEIGHT, axes["wght"].minValue), axes["wght"].maxValue)}
    if "wdth" in axes:
        pins["wdth"] = 100
    font = instancer.instantiateVariableFont(font, pins)

    options = subset.Options()
    options.layout_features = []  # Unity's old text draws letter by letter
    options.hinting = False
    options.name_IDs = []
    options.notdef_outline = True
    sub = subset.Subsetter(options)
    sub.populate(text="".join(chars))
    sub.subset(font)

    table = font["name"]
    table.names = []
    for id_, value in ((1, name), (2, "Regular"), (4, name), (6, name.replace(" ", "")), (16, name), (17, "Regular")):
        table.setName(value, id_, 3, 1, 0x409)
        table.setName(value, id_, 1, 0, 0)

    OUT.mkdir(parents=True, exist_ok=True)
    out = OUT / (name.replace(" ", "") + ".ttf")
    font.save(out)
    print(f"{out.name}: {len(chars)} letters, {out.stat().st_size // 1024} KB" + (f", NOT IN THE FONT: {''.join(lost)!r}" if lost else ""))


def main():
    names = language_names()
    for name, path, codes in FONTS:
        build(name, path, codes, names)


if __name__ == "__main__":
    sys.exit(main())
