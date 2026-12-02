#!/usr/bin/env python3
"""
vw2_static_scanner.py
=====================
Finds where legendary / static / gift encounters are stored in a
Pokemon Black 2 / White 2 ROM - including Blaze Black 2 / Volt White 2 Redux.

No extra packages needed: plain Python 3.8 or newer.

How it works
------------
Event scripts store an encounter as the species number followed by its
level (both 16-bit little-endian). The scanner opens the DS file system,
unpacks the script archive (NARC) and searches every script for
"species, then a level right after it". Every hit gets an exact offset
in the ROM, so you can test it by changing that one value.

Typical use
-----------
1) Scan for all legendaries (default list, any level 5-100):
       python vw2_static_scanner.py VoltWhite2Redux.nds

2) Scan for specific encounters from the Redux docs (gifts etc.):
       python vw2_static_scanner.py VoltWhite2Redux.nds --targets targets.csv
   targets.csv lines:  name,species,level   e.g.  Corsola,222,25
   (level may be left empty = any level 5-100)

3) If the scripts aren't where vanilla B2W2 keeps them (a/0/5/6),
   find the right archive:
       python vw2_static_scanner.py VoltWhite2Redux.nds --discover

4) Test a hit: write a different species at its ROM offset into a COPY:
       python vw2_static_scanner.py VoltWhite2Redux.nds --set 0x1A2B3C=129 --out test.nds
   (129 = Magikarp). Play to that event in melonDS: if Magikarp shows up,
   the hit is real.

Results are also written to hits.csv (change with --csv).
Your original ROM is never modified.
"""

import argparse
import csv
import os
import struct
import sys
from collections import Counter

# National Dex numbers of every legendary / mythical up to Gen 5.
LEGENDARIES = {
    144: "Articuno", 145: "Zapdos", 146: "Moltres", 150: "Mewtwo", 151: "Mew",
    243: "Raikou", 244: "Entei", 245: "Suicune", 249: "Lugia", 250: "Ho-Oh",
    251: "Celebi", 377: "Regirock", 378: "Regice", 379: "Registeel",
    380: "Latias", 381: "Latios", 382: "Kyogre", 383: "Groudon",
    384: "Rayquaza", 385: "Jirachi", 386: "Deoxys", 480: "Uxie",
    481: "Mesprit", 482: "Azelf", 483: "Dialga", 484: "Palkia",
    485: "Heatran", 486: "Regigigas", 487: "Giratina", 488: "Cresselia",
    489: "Phione", 490: "Manaphy", 491: "Darkrai", 492: "Shaymin",
    493: "Arceus", 494: "Victini", 638: "Cobalion", 639: "Terrakion",
    640: "Virizion", 641: "Tornadus", 642: "Thundurus", 643: "Reshiram",
    644: "Zekrom", 645: "Landorus", 646: "Kyurem", 647: "Keldeo",
    648: "Meloetta", 649: "Genesect",
}

DEFAULT_SCRIPT_NARC = "a/0/5/6"   # where vanilla Black 2 / White 2 keep event scripts
MIN_LEVEL, MAX_LEVEL = 5, 100


# --------------------------------------------------------------------------
# DS ROM file system (FNT + FAT)
# --------------------------------------------------------------------------
class NDSRom:
    def __init__(self, data):
        if len(data) < 0x200:
            raise ValueError("File is too small to be a DS ROM.")
        self.data = data
        self.title = data[0x00:0x0C].rstrip(b"\0").decode("ascii", "replace")
        self.code = data[0x0C:0x10].decode("ascii", "replace")
        fnt_off, fnt_size, fat_off, fat_size = struct.unpack_from("<IIII", data, 0x40)
        if fnt_off + fnt_size > len(data) or fat_off + fat_size > len(data):
            raise ValueError("ROM header points outside the file - is this a DS ROM?")
        self.fat = [struct.unpack_from("<II", data, fat_off + 8 * i)
                    for i in range(fat_size // 8)]
        self.paths = {}                       # "a/0/5/6" -> file id
        self._walk(fnt_off, 0xF000, "", depth=0)

    def _walk(self, fnt_off, dir_id, prefix, depth):
        if depth > 32:
            raise ValueError("File name table is nested too deeply - damaged ROM?")
        sub_off, first_id = struct.unpack_from("<IH", self.data, fnt_off + (dir_id & 0x0FFF) * 8)
        pos = fnt_off + sub_off
        file_id = first_id
        while True:
            length = self.data[pos]
            pos += 1
            if length == 0:
                break
            name_len = length & 0x7F
            name = self.data[pos:pos + name_len].decode("ascii", "replace")
            pos += name_len
            if length & 0x80:                 # sub-directory
                sub_id = struct.unpack_from("<H", self.data, pos)[0]
                pos += 2
                self._walk(fnt_off, sub_id, prefix + name + "/", depth + 1)
            else:                             # file
                self.paths[prefix + name] = file_id
                file_id += 1

    def file_range(self, path):
        start, end = self.fat[self.paths[path]]
        return start, end


def narc_members(data, start, end):
    """Absolute (start, end) of every member of the NARC stored at data[start:end],
    or None if it isn't a NARC."""
    if end - start < 0x10 or data[start:start + 4] != b"NARC":
        return None
    pos = start + struct.unpack_from("<H", data, start + 0x0C)[0]
    if data[pos:pos + 4] != b"BTAF":
        return None
    btaf_size, count = struct.unpack_from("<IH", data, pos + 4)
    entries = [struct.unpack_from("<II", data, pos + 12 + 8 * i) for i in range(count)]
    pos += btaf_size
    if data[pos:pos + 4] != b"BTNF":
        return None
    pos += struct.unpack_from("<I", data, pos + 4)[0]
    if data[pos:pos + 4] != b"GMIF":
        return None
    base = pos + 8
    return [(base + s, base + e) for s, e in entries]


# --------------------------------------------------------------------------
# Scanning
# --------------------------------------------------------------------------
def load_targets(path):
    targets = []
    with open(path, newline="", encoding="utf-8-sig") as f:
        for row in csv.reader(f):
            if not row or row[0].strip().startswith("#"):
                continue
            if row[0].strip().lower() == "name":      # header line
                continue
            name = row[0].strip()
            species = int(row[1].strip(), 0)
            level = int(row[2].strip(), 0) if len(row) > 2 and row[2].strip() else None
            targets.append((name, species, level))
    if not targets:
        raise ValueError(f"No targets found in {path}")
    return targets


def scan_blob(data, start, end, targets, window):
    """Yield (offset_in_member, species_name, species, level, gap) for each hit."""
    blob = data[start:end]
    for name, species, want_level in targets:
        needle = struct.pack("<H", species)
        i = blob.find(needle)
        while i != -1:
            for gap in range(2, window + 1, 2):
                p = i + gap
                if p + 2 > len(blob):
                    break
                level = struct.unpack_from("<H", blob, p)[0]
                if (level == want_level) if want_level else (MIN_LEVEL <= level <= MAX_LEVEL):
                    yield i, name, species, level, gap
                    break
            i = blob.find(needle, i + 1)


def hexdump(data, a, b):
    a, b = max(a, 0), min(b, len(data))
    return " ".join(f"{x:02X}" for x in data[a:b])


def collect_hits(rom, narc_path, targets, window, prev_filter):
    start, end = rom.file_range(narc_path)
    members = narc_members(rom.data, start, end)
    if members is None:
        raise ValueError(f"{narc_path} is not a NARC archive.")
    hits = []
    for idx, (ms, me) in enumerate(members):
        for off, name, species, level, gap in scan_blob(rom.data, ms, me, targets, window):
            abs_off = ms + off
            w1 = struct.unpack_from("<H", rom.data, abs_off - 2)[0] if off >= 2 else None
            w2 = struct.unpack_from("<H", rom.data, abs_off - 4)[0] if off >= 4 else None
            if prev_filter is not None and prev_filter not in (w1, w2):
                continue
            hits.append({
                "narc": narc_path, "file": idx, "offset": off,
                "rom_offset": abs_off, "level_rom_offset": abs_off + gap,
                "name": name, "species": species, "level": level, "gap": gap,
                "word_before": w1, "word_before2": w2,
                "context": hexdump(rom.data, max(abs_off - 6, ms), min(abs_off + 10, me)),
            })
    hits.sort(key=lambda h: (h["file"], h["offset"]))
    for n, h in enumerate(hits, 1):
        h["hit"] = n
    return hits


def fmt_word(w):
    return "-" if w is None else f"0x{w:04X}"


def print_hits(hits):
    if not hits:
        print("No hits. Try --window 6, --discover, or a --targets file.")
        return
    print(f"{'hit':>4}  {'file':>5}  {'offset':>7}  {'ROM offset':>10}  "
          f"{'species':<12} {'lv':>3}  {'before':>6}  {'before2':>7}  context")
    for h in hits:
        print(f"{h['hit']:>4}  {h['file']:>5}  0x{h['offset']:05X}  0x{h['rom_offset']:08X}  "
              f"{h['name'][:12]:<12} {h['level']:>3}  {fmt_word(h['word_before']):>6}  "
              f"{fmt_word(h['word_before2']):>7}  {h['context']}")

    # The script command (opcode) usually sits right before the species, or one
    # word earlier for "give Pokemon" commands. The most common values here are
    # the best candidates for the wild-battle / gift opcodes.
    counts = Counter()
    for h in hits:
        for w in (h["word_before"], h["word_before2"]):
            if w is not None:
                counts[w] += 1
    print("\nMost common words right before the species (likely script commands):")
    for w, c in counts.most_common(8):
        print(f"  0x{w:04X}  x{c}")
    print("Re-run with --prev 0xXXXX to keep only hits next to one of them.")


def write_csv(hits, path):
    cols = ["hit", "name", "species", "level", "narc", "file", "offset",
            "rom_offset", "level_rom_offset", "gap", "word_before", "word_before2", "context"]
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(cols)
        for h in hits:
            row = []
            for c in cols:
                v = h[c]
                if c in ("offset", "rom_offset", "level_rom_offset"):
                    v = f"0x{v:X}"
                elif c in ("word_before", "word_before2"):
                    v = fmt_word(v)
                row.append(v)
            w.writerow(row)


def discover(rom, targets, window, top=10):
    """Rank every NARC in the ROM by how many encounter-like hits it contains."""
    results = []
    narcs = sorted(rom.paths)
    for n, path in enumerate(narcs, 1):
        start, end = rom.file_range(path)
        members = narc_members(rom.data, start, end)
        if members is None:
            continue
        if n % 50 == 0:
            print(f"  ...checked {n}/{len(narcs)} files", file=sys.stderr)
        count = 0
        files_with_hits = set()
        for idx, (ms, me) in enumerate(members):
            for _ in scan_blob(rom.data, ms, me, targets, window):
                count += 1
                files_with_hits.add(idx)
        if count:
            results.append((count, len(files_with_hits), len(members), path))
    results.sort(reverse=True)
    print(f"\nArchives with the most hits (top {top}):")
    print(f"{'hits':>6}  {'in files':>8}  {'files':>6}  archive")
    for count, nfiles, total, path in results[:top]:
        print(f"{count:>6}  {nfiles:>8}  {total:>6}  {path}")
    print("\nThe script archive usually has many hits spread over many small files.")
    print("Scan it with:  --narc <archive>")


# --------------------------------------------------------------------------
# Test patch
# --------------------------------------------------------------------------
def apply_sets(rom_path, data, sets, out_path):
    if os.path.abspath(out_path) == os.path.abspath(rom_path):
        raise ValueError("--out must be a new file; the original ROM is never overwritten.")
    buf = bytearray(data)
    for spec in sets:
        off_s, _, val_s = spec.partition("=")
        off, val = int(off_s, 0), int(val_s, 0)
        if not 0 <= off <= len(buf) - 2:
            raise ValueError(f"Offset {off_s} is outside the ROM.")
        if not 0 <= val <= 0xFFFF:
            raise ValueError(f"Value {val_s} doesn't fit in 16 bits.")
        old = struct.unpack_from("<H", buf, off)[0]
        struct.pack_into("<H", buf, off, val)
        print(f"0x{off:08X}: {old} -> {val}")
    with open(out_path, "wb") as f:
        f.write(buf)
    print(f"Wrote test ROM: {out_path}")


# --------------------------------------------------------------------------
def describe_arg(w, kind):
    """Readable form of a script argument: a variable, a legendary name, or a number."""
    if w >= 0x4000:
        return f"var 0x{w:04X}"
    if kind == "species":
        return LEGENDARIES.get(w, f"#{w}")
    return str(w)


def collect_command_hits(rom, narc_path, opcode):
    """Every place a script command (e.g. 0x0174, start wild battle) is followed by a
    plausible species and level - literal numbers or script variables."""
    start, end = rom.file_range(narc_path)
    members = narc_members(rom.data, start, end)
    if members is None:
        raise ValueError(f"{narc_path} is not a NARC archive.")
    needle = struct.pack("<H", opcode)
    hits = []
    for idx, (ms, me) in enumerate(members):
        blob = rom.data[ms:me]
        i = blob.find(needle)
        while i != -1:
            if i + 8 <= len(blob):
                species, level, extra = struct.unpack_from("<HHH", blob, i + 2)
                species_ok = 1 <= species <= 649 or 0x4000 <= species <= 0x80FF
                level_ok = 1 <= level <= 100 or 0x4000 <= level <= 0x80FF
                if species_ok and level_ok:
                    abs_off = ms + i
                    hits.append({
                        "file": idx, "offset": i, "rom_offset": abs_off,
                        "species_rom_offset": abs_off + 2, "level_rom_offset": abs_off + 4,
                        "species": species, "level": level, "extra": extra,
                        "species_text": describe_arg(species, "species"),
                        "level_text": describe_arg(level, "level"),
                        "context": hexdump(rom.data, max(abs_off - 4, ms), min(abs_off + 14, me)),
                    })
            i = blob.find(needle, i + 1)
    for n, h in enumerate(hits, 1):
        h["hit"] = n
    return hits


def print_and_save_command_hits(hits, opcode, path):
    print(f"Command 0x{opcode:04X}: {len(hits)} places\n")
    print(f"{'hit':>4}  {'file':>5}  {'offset':>7}  {'species @':>10}  {'species':<12} {'level':<11} "
          f"{'extra':>6}  context")
    for h in hits:
        print(f"{h['hit']:>4}  {h['file']:>5}  0x{h['offset']:05X}  0x{h['species_rom_offset']:08X}  "
              f"{h['species_text'][:12]:<12} {h['level_text']:<11} 0x{h['extra']:04X}  {h['context']}")
    cols = ["hit", "species_text", "species", "level_text", "level", "extra", "file", "offset",
            "rom_offset", "species_rom_offset", "level_rom_offset", "context"]
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(cols)
        for h in hits:
            w.writerow([f"0x{h[c]:X}" if c in ("offset", "rom_offset", "species_rom_offset",
                                                 "level_rom_offset", "extra") else h[c] for c in cols])
    print(f"\nSaved to {path}")


def main(argv=None):
    ap = argparse.ArgumentParser(
        description="Find static / gift / legendary encounters in a Black 2 / White 2 (Redux) ROM.")
    ap.add_argument("rom", help="path to your .nds file (it is only read, never changed)")
    ap.add_argument("--narc", default=DEFAULT_SCRIPT_NARC,
                    help=f"archive to scan (default {DEFAULT_SCRIPT_NARC}, the B2W2 scripts)")
    ap.add_argument("--targets", help="CSV of name,species,level to search for instead of all legendaries")
    ap.add_argument("--window", type=int, default=2,
                    help="max bytes between species and level (default 2 = right after)")
    ap.add_argument("--prev", type=lambda s: int(s, 0),
                    help="only keep hits with this 16-bit word right before the species (or one word earlier)")
    ap.add_argument("--discover", action="store_true",
                    help="rank all archives to find where the scripts are")
    ap.add_argument("--command", type=lambda s: int(s, 0),
                    help="list every use of this script command with a species and level after it "
                         "(e.g. 0x174), including ones that use variables")
    ap.add_argument("--csv", default="hits.csv", help="where to save the results (default hits.csv)")
    ap.add_argument("--set", action="append", metavar="OFFSET=VALUE",
                    help="write a 16-bit value at a ROM offset (use with --out), e.g. 0x1A2B3C=129")
    ap.add_argument("--out", help="output file for --set")
    args = ap.parse_args(argv)

    with open(args.rom, "rb") as f:
        data = f.read()
    rom = NDSRom(data)
    print(f"ROM: {rom.title}  [{rom.code}]  {len(data) / 2**20:.0f} MB, {len(rom.paths)} files")
    if not rom.code.startswith(("IRE", "IRD")):
        print("Warning: this doesn't look like Black 2 (IRE*) or White 2 (IRD*).")

    if args.set:
        if not args.out:
            ap.error("--set needs --out")
        apply_sets(args.rom, data, args.set, args.out)
        return 0

    if args.targets:
        targets = load_targets(args.targets)
    else:
        targets = [(name, sp, None) for sp, name in LEGENDARIES.items()]

    if args.discover:
        discover(rom, targets, args.window)
        return 0

    if args.narc not in rom.paths:
        print(f"{args.narc} doesn't exist in this ROM. Run with --discover to find the scripts.")
        return 1

    if args.command is not None:
        path = args.csv if args.csv != "hits.csv" else "commands.csv"
        print_and_save_command_hits(collect_command_hits(rom, args.narc, args.command),
                                    args.command, path)
        return 0

    hits = collect_hits(rom, args.narc, targets, args.window, args.prev)
    print(f"Scanned {args.narc}: {len(hits)} hits\n")
    print_hits(hits)
    write_csv(hits, args.csv)
    print(f"\nSaved to {args.csv}")
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (ValueError, OSError, struct.error, IndexError, KeyError) as e:
        print(f"Error: {e}", file=sys.stderr)
        sys.exit(1)
