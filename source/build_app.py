#!/usr/bin/env python3
r"""Builds the app from app_template.html + the encounter table and species list:

  Weshonator 3000.html   the app as a single page (opens in any browser)
  Weshonator 3000.exe    the same page packed into a Windows app (opens in its own window)

    python build_app.py              build both
    python build_app.py --release    also prepare release\ for GitHub (bump APP_VERSION first!)
    python build_app.py --html       only the page (for dev/preview.html)

The .exe is compiled with the C# compiler that ships with Windows (.NET Framework 4); if it
isn't found, only the .html is built.

Releasing a new version for auto-update:
  1. raise APP_VERSION below (e.g. 1.1.0 -> 1.2.0) and write what changed in release\notes.txt
  2. python build_app.py --release
  3. on github.com/<REPO>/releases/new: tag = v<version>, title + text from release\RELEASE.md,
     attach release\Weshonator-3000.exe, publish. Running copies offer the update within 6 hours.
"""
import base64
import glob
import hashlib
import json
import math
import os
import shutil
import struct
import subprocess
import sys
import zlib

from vw2_encounters import ENCOUNTERS, iter_offsets
from vw2_species import NAMES, LEGENDARY

HERE = os.path.dirname(os.path.abspath(__file__))
APP_NAME = "Weshonator 3000"
APP_VERSION = "1.37.1"
REPO = "ImHyde22/Weshonator"
RELEASE_DIR = os.path.join(HERE, "release")
RELEASE_ASSET = "Weshonator-3000.exe"                     # no spaces: GitHub would rename it
VERSION_CS = os.path.join(HERE, "app_version.cs")         # generated
OUT_HTML = os.path.join(HERE, APP_NAME + ".html")
OUT_EXE = os.environ.get("WESH_OUT_EXE") or os.path.join(HERE, APP_NAME + ".exe")   # WESH_OUT_EXE: test builds elsewhere
ICON = os.path.join(HERE, "app_icon.ico")
DATA_JSON = os.path.join(HERE, "app_data.json")          # same data, embedded in the .exe for auto-patching
WV2 = os.path.join(HERE, "webview2")                      # Microsoft.Web.WebView2 1.0.4370.26 (NuGet): Core, WinForms, x64 loader
CLEAN_ROM =os.path.join(HERE, "Pokemon Volt White 2 Redux lol.nds")   # only read, to map the table to scripts


# --------------------------------------------------------------------------
# Icon: yellow rounded tile with a dark lightning bolt (drawn here, no image files needed)
# --------------------------------------------------------------------------
BOLT = [(0.58, 0.12), (0.26, 0.56), (0.47, 0.56), (0.40, 0.88), (0.74, 0.42), (0.53, 0.42), (0.62, 0.12)]


def _inside(poly, x, y):
    c = False
    for i in range(len(poly)):
        (x1, y1), (x2, y2) = poly[i], poly[i - 1]
        if (y1 > y) != (y2 > y) and x < (x2 - x1) * (y - y1) / (y2 - y1) + x1:
            c = not c
    return c


def _pixel(u, v):
    """RGBA of the icon at (u, v) in 0..1."""
    r = 0.2                                              # corner radius
    dx, dy = max(r - u, 0, u - (1 - r)), max(r - v, 0, v - (1 - r))
    if math.hypot(dx, dy) > r or not (0 <= u <= 1 and 0 <= v <= 1):
        return (0, 0, 0, 0)
    if _inside(BOLT, u, v):
        return (26, 26, 26, 255)
    return (245, 197, 66, 255)


def _png(size, ss=4):
    rows = []
    for y in range(size):
        row = bytearray([0])
        for x in range(size):
            acc = [0, 0, 0, 0]
            for sy in range(ss):
                for sx in range(ss):
                    p = _pixel((x + (sx + .5) / ss) / size, (y + (sy + .5) / ss) / size)
                    a = p[3]
                    acc[0] += p[0] * a; acc[1] += p[1] * a; acc[2] += p[2] * a; acc[3] += a
            a = acc[3]
            row += bytes([acc[0] // a, acc[1] // a, acc[2] // a, a // (ss * ss)] if a else [0, 0, 0, 0])
        rows.append(bytes(row))
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(b"".join(rows), 9)) + chunk(b"IEND", b""))


def make_icon():
    sizes = [256, 48, 32, 16]
    pngs = [_png(s) for s in sizes]
    ico = struct.pack("<HHH", 0, 1, len(sizes))
    offset = 6 + 16 * len(sizes)
    for s, p in zip(sizes, pngs):
        ico += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(p), offset)
        offset += len(p)
    with open(ICON, "wb") as f:
        f.write(ico + b"".join(pngs))
    return "data:image/png;base64," + base64.b64encode(_png(64)).decode()


# --------------------------------------------------------------------------
def app_data():
    """Encounter table with every offset as [script member, offset in member, original species], so the
    app can patch ROMs whose file layout differs (e.g. ROMs rebuilt by souldew / UPR)."""
    from VW2_Static_Scanner_v2 import NDSRom, narc_members
    with open(CLEAN_ROM, "rb") as f:
        rom = f.read()
    members = narc_members(rom, *NDSRom(rom).file_range("a/0/5/6"))
    def to_member(off):
        for i, (a, b) in enumerate(members):
            if a <= off < b:
                return i, off - a
        raise SystemExit(f"offset 0x{off:X} is not inside a script")
    encounters = []
    for e in ENCOUNTERS:
        offs = []
        for off, sp in iter_offsets(e):
            if struct.unpack_from("<H", rom, off)[0] != sp:
                raise SystemExit(f"{CLEAN_ROM} doesn't match the table ({e[0]}) - use the clean ROM")
            offs.append([*to_member(off), sp])
        encounters.append({"name": e[0], "kind": e[1], "group": e[5], "offsets": offs})
    return {"encounters": encounters, "names": NAMES, "legendary": sorted(LEGENDARY)}


def trainer_sprites():
    """small trainer pictures for the level cap card (trainer_sprites/*.png, from Pokémon Showdown) as data URIs"""
    import base64
    d = os.path.join(HERE, "trainer_sprites")
    out = {}
    if os.path.isdir(d):
        for n in sorted(os.listdir(d)):
            if n.endswith(".png"):
                with open(os.path.join(d, n), "rb") as f:
                    out[n[:-4]] = "data:image/png;base64," + base64.b64encode(f.read()).decode()
    return out


THEMES_DIR = os.path.join(HERE, "themes")


def theme_parts():
    """The Pokémon themes: themes/fonts (bundled OFL fonts, offline) + one CSS and one JS file per theme, put into the page."""
    css = []
    with open(os.path.join(THEMES_DIR, "fonts", "fonts.json"), encoding="utf-8") as f:
        for ft in json.load(f):
            with open(os.path.join(THEMES_DIR, "fonts", ft["file"]), "rb") as g:
                b64 = base64.b64encode(g.read()).decode()
            css.append(f"@font-face{{font-family:'{ft['family']}';font-style:{ft['style']};font-weight:{ft['weight']};font-display:swap;"
                       f"src:url(data:font/woff2;base64,{b64}) format('woff2')}}")
    for p in sorted(glob.glob(os.path.join(THEMES_DIR, "*.css"))):
        with open(p, encoding="utf-8") as f:
            css.append(f"/* themes/{os.path.basename(p)} */\n" + f.read())
    js = []
    for p in sorted(glob.glob(os.path.join(THEMES_DIR, "*.js"))):      # one <script> each: an error in one theme can't stop the others
        with open(p, encoding="utf-8") as f:
            js.append(f"<script>/* themes/{os.path.basename(p)} */\n" + f.read().replace("</script", "<\\/script") + "\n</script>")
    return "<style>\n" + "\n".join(css) + "\n</style>", "\n".join(js)


def build_html(icon_uri, data, dex):
    with open(os.path.join(HERE, "app_template.html"), encoding="utf-8") as f:
        html = f.read()
    # (data comes from app_data(): offsets are [script member, offset in member, species]; dex from vw2_dex)
    for placeholder in ("/*DATA*/null", "/*DEX*/null", "%%ICON%%", "%%VERSION%%", "<!--THEMES_CSS-->", "<!--THEMES_JS-->"):
        if placeholder not in html:
            raise SystemExit(f"placeholder {placeholder} missing in app_template.html")
    html = (html.replace("/*DATA*/null", json.dumps(data, separators=(",", ":")))
                .replace("/*DEX*/null", json.dumps(dex, separators=(",", ":"), ensure_ascii=False).replace("</", "<\\/"))
                .replace("%%ICON%%", icon_uri).replace("%%VERSION%%", APP_VERSION)
                .replace("/*TRAINERS*/null", json.dumps(trainer_sprites(), separators=(",", ":"))))
    tcss, tjs = theme_parts()
    html = html.replace("<!--THEMES_CSS-->", tcss, 1).replace("<!--THEMES_JS-->", tjs, 1)
    with open(OUT_HTML, "w", encoding="utf-8") as f:
        f.write(html)
    print(f"Wrote {OUT_HTML} ({len(html) // 1024} KB, {len(ENCOUNTERS)} encounters)")


WESHUPR_CLASS = os.path.join(HERE, "weshupr", "classes", "WeshUpr.class")
WESHGEN5_CLASS = os.path.join(HERE, "weshupr", "classes", "WeshGen5.class")   # its hack-safe Gen 5 handler (same source file)


def build_weshupr():
    """Our UPR ZX front end (weshupr/WeshUpr.java), compiled for Java 8+ when a JDK is in tools/ (else the
    checked-in .class is used). The app ships the .class; UPR itself is downloaded on the player's PC."""
    javac = sorted(glob.glob(os.path.join(HERE, "tools", "jdk-*", "bin", "javac.exe")))
    jar = os.path.join(HERE, "tools", "upr-dl", "PokeRandoZX.jar")
    src = os.path.join(HERE, "weshupr", "WeshUpr.java")
    if javac and os.path.exists(jar):
        for old in glob.glob(os.path.join(os.path.dirname(WESHUPR_CLASS), "*.class")):   # no stale classes shipped
            os.remove(old)
        r = subprocess.run([javac[-1], "--release", "8", "-nowarn", "-cp", jar, "-d", os.path.dirname(WESHUPR_CLASS), src],
                           capture_output=True, text=True)
        if r.returncode != 0:
            raise SystemExit("javac failed: " + r.stdout + r.stderr)
    if not os.path.exists(WESHUPR_CLASS) or not os.path.exists(WESHGEN5_CLASS):
        raise SystemExit("weshupr/classes/WeshUpr.class missing (needs a JDK in tools/ once)")


def build_exe():
    build_weshupr()
    compilers = sorted(glob.glob(r"C:\Windows\Microsoft.NET\Framework64\v4*\csc.exe"))
    if not compilers:
        print("C# compiler not found - skipped the .exe")
        return False
    with open(VERSION_CS, "w", encoding="utf-8") as f:
        f.write("// generated by build_app.py\n[assembly: System.Reflection.AssemblyVersion(\"%s.0\")]\n"
                "static class AppInfo\n{\n    public const string Version = \"%s\";\n"
                "    public const string Repo = \"%s\";\n}\n" % (APP_VERSION, APP_VERSION, REPO))
    cmd = [compilers[-1], "/nologo", "/target:winexe", "/platform:anycpu", "/optimize+",
           f"/out:{OUT_EXE}", f"/win32icon:{ICON}", f"/resource:{OUT_HTML},app.html",
           f"/resource:{DATA_JSON},data.json",
           "/reference:System.Windows.Forms.dll", "/reference:System.Drawing.dll",
           "/reference:System.Web.Extensions.dll", "/reference:System.Management.dll", os.path.join(HERE, "app_launcher.cs"),
           os.path.join(HERE, "dex_reader.cs"), os.path.join(HERE, "save_reader.cs"), os.path.join(HERE, "rom_patcher.cs"),
           os.path.join(HERE, "save_editor.cs"), os.path.join(HERE, "save_tables.cs"), os.path.join(HERE, "emulator.cs"), os.path.join(HERE, "emulator_input.cs"), os.path.join(HERE, "coop_battle.cs"), os.path.join(HERE, "live_reader.cs"), os.path.join(HERE, "live_reader7.cs"), os.path.join(HERE, "run_tracker.cs"), os.path.join(HERE, "mqtt.cs"), os.path.join(HERE, "ws_server.cs"), os.path.join(HERE, "soullink.cs"), os.path.join(HERE, "friends.cs"), os.path.join(HERE, "fast_sound.cs"), os.path.join(HERE, "ds_music.cs"), os.path.join(HERE, "aac_decoder.cs"), os.path.join(HERE, "gl_context.cs"), os.path.join(HERE, "vk_context.cs"), os.path.join(HERE, "randomizer.cs"), os.path.join(HERE, "bb2_randomizer.cs"), os.path.join(HERE, "bb2_pokemon.cs"), os.path.join(HERE, "bb2_items.cs"), os.path.join(HERE, "bb2_tweaks.cs"),
           # every class of our UPR front end (WeshUpr, WeshGen5, EasyEvos and their inner classes) as "weshupr/<name>.class"
           *[f"/resource:{c},weshupr/{os.path.basename(c)}" for c in sorted(glob.glob(os.path.join(os.path.dirname(WESHUPR_CLASS), "*.class")))],
           "/reference:System.Numerics.dll", "/reference:Microsoft.VisualBasic.dll", "/reference:System.IO.Compression.dll",
           "/reference:System.IO.Compression.FileSystem.dll", VERSION_CS,
           # the app's own window: WebView2 (Microsoft, from NuGet), packed into the .exe
           os.path.join(HERE, "app_window.cs"),
           f"/reference:{os.path.join(WV2, 'Microsoft.Web.WebView2.Core.dll')}",
           f"/reference:{os.path.join(WV2, 'Microsoft.Web.WebView2.WinForms.dll')}",
           f"/resource:{os.path.join(WV2, 'Microsoft.Web.WebView2.Core.dll')},wv2.core.dll",
           f"/resource:{os.path.join(WV2, 'Microsoft.Web.WebView2.WinForms.dll')},wv2.winforms.dll",
           f"/resource:{os.path.join(WV2, 'WebView2Loader.dll')},wv2.loader.dll"]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0:
        raise SystemExit("C# compile failed:\n" + r.stdout + r.stderr)
    print(f"Wrote {OUT_EXE} ({os.path.getsize(OUT_EXE) // 1024} KB)")


def make_release():
    """release\\Weshonator-3000.exe + release\\RELEASE.md (tag, title, text incl. SHA-256) for GitHub."""
    os.makedirs(RELEASE_DIR, exist_ok=True)
    asset = os.path.join(RELEASE_DIR, RELEASE_ASSET)
    shutil.copyfile(OUT_EXE, asset)
    sha = hashlib.sha256(open(asset, "rb").read()).hexdigest()
    notes_file = os.path.join(RELEASE_DIR, "notes.txt")
    notes = open(notes_file, encoding="utf-8").read().strip() if os.path.exists(notes_file) else "Bug fixes and improvements."
    md = (f"Tag:   v{APP_VERSION}\nTitle: Weshonator 3000 v{APP_VERSION}\nFile:  {RELEASE_ASSET}\n\n"
          f"----- release text (copy everything below) -----\n{notes}\n\nSHA-256: {sha}\n")
    with open(os.path.join(RELEASE_DIR, "RELEASE.md"), "w", encoding="utf-8") as f:
        f.write(md)
    print(f"Release v{APP_VERSION} ready in {RELEASE_DIR} (SHA-256 {sha})")


if __name__ == "__main__":
    data = app_data()
    with open(DATA_JSON, "w", encoding="utf-8") as f:
        json.dump(data, f, separators=(",", ":"))
    from vw2_dex import dex_data
    with open(CLEAN_ROM, "rb") as f:
        dex = dex_data(f.read())
    build_html(make_icon(), data, dex)
    if "--html" in sys.argv:                                # page only (for dev/preview.html), no exe
        sys.exit(0)
    built = build_exe()
    if "--release" in sys.argv:
        if built is False:                                  # never ship the exe from an earlier build under the new version
            sys.exit("release stopped: the .exe wasn't built in this run")
        make_release()
