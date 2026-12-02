#!/usr/bin/env python3
"""
vw2_randomizer.py
=================
Randomizes the legendary encounters, static battles, starters, gifts, fossils and eggs in
Pokemon Volt White 2 Redux (the ones souldew's randomizer can't touch).

  * Legendary encounters -> a random legendary/mythical (any of the 48; repeats possible).
  * Static battles (Volcarona, Lapras, Rotom, ...), starters, gifts, fossil revivals, eggs ->
    fully random from all 649 species (legendaries included), no species twice among them.
  * Nothing keeps its original species.
  * Every copy of an encounter gets the same species: a fossil type always revives into
    the same Pokemon, the random-egg NPCs always give the same egg.

HOW TO USE (needs Python 3, no extra packages)
  Keep these four files together in one folder:
      vw2_randomizer.py   vw2_encounters.py   vw2_species.py   VW2_Static_Scanner_v2.py
  Put your Volt White 2 Redux ROM in that folder too, then in that folder run:
      python vw2_randomizer.py
  or name the ROM yourself:
      python vw2_randomizer.py "Pokemon Volt White 2 Redux.nds"

  Output (next to the ROM, the original is never changed):
      <rom name> - randomized <seed>.nds     play this one
      <rom name> - spoiler <seed>.txt        what every encounter became (spoilers!)

Options:
  --seed WORD   same seed + same ROM = same result (random if left out)
  --no-statics  leave Volcarona, Lapras, Rotom and the other static battles as they are
  --slow-eggs   keep normal hatch times (default: gift eggs hatch within a few steps)
  --no-starter-screen  don't put the new starters on the selection screen
  --rare-candies  get 999 Rare Candies right after receiving your starter
  --max-friendship  every Pokemon starts with max friendship when caught or received
  --bps       write a .bps patch instead of a full randomized ROM
"""

import argparse
import glob
import os
import random
import secrets
import struct
import sys
import zlib

from VW2_Static_Scanner_v2 import NDSRom, narc_members
from vw2_encounters import ENCOUNTERS, iter_offsets
from vw2_species import NAMES, MAX_SPECIES, LEGENDARY

DEFAULT_KINDS = ("legendary", "static", "starter", "gift", "egg")


# --------------------------------------------------------------------------
# Species choice
# --------------------------------------------------------------------------
def originals(enc):
    return {sp for _, sp in iter_offsets(enc)}


def randomize(encounters, rng):
    """{encounter name: new species}."""
    picks = {}
    legendaries = sorted(LEGENDARY)
    others = list(range(1, MAX_SPECIES + 1))
    rng.shuffle(others)
    used = set()
    for enc in encounters:
        if enc[1] == "legendary":
            picks[enc[0]] = rng.choice([sp for sp in legendaries if sp not in originals(enc)])
        else:
            sp = next(s for s in others if s not in used and s not in originals(enc))
            used.add(sp)
            picks[enc[0]] = sp
    return picks


# --------------------------------------------------------------------------
# Extra ROM changes: fast-hatching eggs, starter selection screen
# --------------------------------------------------------------------------
PERSONAL_NARC = "a/0/1/6"           # base data, 0x4C bytes per species; byte 0x13 = egg cycles
EGG_CYCLES = 0x13
FAST_EGG_CYCLES = 0                 # 0 cycles: the per-step hatch check sees 0 right away -> hatches within a few steps
STARTER_OVERLAY_FILE = 316          # overlay with the selection screen's species table (BLZ compressed)
STARTERS = ("Snivy", "Tepig", "Oshawott")


# --------------------------------------------------------------------------
# 999 Rare Candies: hook into the starter event (script 854) right after the starter is given.
# The 6-byte "set var 0x8025 = 0" there becomes a jump to new code appended to that script; the new
# code does the original instruction, gives the items with the game's own give-item routine
# (std script 0x0AF5, item in 0x8000, amount in 0x8001) and jumps back. The script archive grows, so
# it is rebuilt and moved to free space at the end of the ROM (file table + header updated).
# --------------------------------------------------------------------------
SCRIPT_NARC = "a/0/5/6"
GIFT_SCRIPT, GIFT_HOOK = 854, 0x621
GIFT_HOOK_BYTES = bytes.fromhex("2800 2580 0000")          # set var 0x8025 = 0 (after the starter is given)
RARE_CANDY, GIFT_AMOUNT = 50, 999


def gift_code(item, amount, hook, code_at):
    """Script bytes appended at `code_at`: original instruction, give item, jump back after the hook."""
    body = (GIFT_HOOK_BYTES
            + bytes.fromhex("0900 0080 0900 0180")                       # push 0x8000, 0x8001
            + b"\x2A\x00\x00\x80" + struct.pack("<H", item)              # 0x8000 = item
            + b"\x2A\x00\x01\x80" + struct.pack("<H", amount)            # 0x8001 = amount
            + bytes.fromhex("1C00 F50A")                                 # call std 0x0AF5 (give item)
            + bytes.fromhex("0A00 0180 0A00 0080"))                      # pop 0x8001, 0x8000
    back = (hook + 6) - (code_at + len(body) + 6)                        # jumps are relative to their end
    return body + b"\x1E\x00" + struct.pack("<i", back)


def rebuild_narc(narc, members):
    """New NARC bytes with the given member contents (same order, 4-byte aligned)."""
    btaf_size = struct.unpack_from("<I", narc, 0x14)[0]
    btnf = 0x10 + btaf_size
    btnf_bytes = narc[btnf:btnf + struct.unpack_from("<I", narc, btnf + 4)[0]]
    data, entries = bytearray(), []
    for m in members:
        entries.append((len(data), len(data) + len(m)))
        data += m
        data += b"\xFF" * (-len(data) % 4)
    btaf = b"BTAF" + struct.pack("<IHH", 12 + 8 * len(members), len(members), 0) + \
        b"".join(struct.pack("<II", s, e) for s, e in entries)
    gmif = b"GMIF" + struct.pack("<I", 8 + len(data)) + data
    body = btaf + btnf_bytes + gmif
    return narc[:8] + struct.pack("<I", 0x10 + len(body)) + narc[12:16] + body


def crc16(data):
    crc = 0xFFFF
    for b in data:
        crc ^= b
        for _ in range(8):
            crc = (crc >> 1) ^ 0xA001 if crc & 1 else crc >> 1
    return crc


def add_item_gift(buf, item=RARE_CANDY, amount=GIFT_AMOUNT):
    """Give `amount` x `item` right after the starter. Works on the (already patched) ROM bytearray `buf`
    and returns the new, slightly bigger ROM, or None if the starter script doesn't look as expected."""
    nds = NDSRom(bytes(buf))
    fid = nds.paths[SCRIPT_NARC]
    start, end = nds.fat[fid]
    narc = bytes(buf[start:end])
    members = narc_members(narc, 0, len(narc))
    blobs = [bytearray(narc[s:e]) for s, e in members]
    script = blobs[GIFT_SCRIPT]
    if bytes(script[GIFT_HOOK:GIFT_HOOK + 6]) != GIFT_HOOK_BYTES:
        return None
    code_at = len(script)
    script += gift_code(item, amount, GIFT_HOOK, code_at)
    script[GIFT_HOOK:GIFT_HOOK + 6] = b"\x1E\x00" + struct.pack("<i", code_at - (GIFT_HOOK + 6))
    new_narc = rebuild_narc(narc, blobs)
    # place it after the last file (aligned), growing the file if needed
    used = max(max(e for _, e in nds.fat), struct.unpack_from("<I", buf, 0x80)[0])
    new_start = (used + 0x1FF) & ~0x1FF
    new_end = new_start + len(new_narc)
    capacity = (128 * 1024) << buf[0x14]
    if new_end > capacity:
        return None
    out = bytearray(buf)
    if len(out) < new_end:
        out += b"\xFF" * (new_end - len(out))
    out[new_start:new_end] = new_narc
    fat = struct.unpack_from("<I", out, 0x48)[0]
    struct.pack_into("<II", out, fat + 8 * fid, new_start, new_end)
    struct.pack_into("<I", out, 0x80, max(struct.unpack_from("<I", out, 0x80)[0], new_end))
    struct.pack_into("<H", out, 0x15E, crc16(out[:0x15E]))
    return out


def blz_decompress(data):
    """Nintendo DS overlay (backward LZ) decompression."""
    end_info, inc_len = struct.unpack_from("<II", data, len(data) - 8)
    if inc_len == 0:
        return bytearray(data)
    header_len, enc_len = end_info >> 24, end_info & 0xFFFFFF
    out = bytearray(data) + bytearray(inc_len)
    src, dst, stop = len(data) - header_len, len(out), len(data) - enc_len
    while src > stop:
        src -= 1
        flags = out[src]
        for _ in range(8):
            if src <= stop:
                break
            if flags & 0x80:
                b1, b2 = out[src - 1], out[src - 2]
                src -= 2
                disp = (((b1 & 0xF) << 8) | b2) + 3
                for _ in range((b1 >> 4) + 3):
                    dst -= 1
                    out[dst] = out[dst + disp]
            else:
                src -= 1
                dst -= 1
                out[dst] = out[src]
            flags = (flags << 1) & 0xFF
    return out


def lz_decompress(data):
    """Nintendo LZ10 / LZ11 decompression (used by the Pokemon graphics archive)."""
    kind, size = data[0], data[1] | data[2] << 8 | data[3] << 16
    pos = 4
    if size == 0:
        size, pos = struct.unpack_from("<I", data, 4)[0], 8
    if kind not in (0x10, 0x11):
        return bytes(data)
    out = bytearray()
    while len(out) < size:
        flags = data[pos]
        pos += 1
        for bit in range(8):
            if len(out) >= size:
                break
            if not flags & (0x80 >> bit):
                out.append(data[pos])
                pos += 1
                continue
            b0 = data[pos]
            if kind == 0x10:
                length, disp = (b0 >> 4) + 3, (((b0 & 0xF) << 8) | data[pos + 1]) + 1
                pos += 2
            elif b0 >> 4 == 0:
                length = (((b0 & 0xF) << 4) | (data[pos + 1] >> 4)) + 0x11
                disp = (((data[pos + 1] & 0xF) << 8) | data[pos + 2]) + 1
                pos += 3
            elif b0 >> 4 == 1:
                length = (((b0 & 0xF) << 12) | (data[pos + 1] << 4) | (data[pos + 2] >> 4)) + 0x111
                disp = (((data[pos + 2] & 0xF) << 8) | data[pos + 3]) + 1
                pos += 4
            else:
                length, disp = (b0 >> 4) + 1, (((b0 & 0xF) << 8) | data[pos + 1]) + 1
                pos += 2
            for _ in range(length):
                out.append(out[-disp])
    return bytes(out[:size])


POKEMON_GRAPHICS = "a/0/0/4"        # 20 files per species: +0 front picture (LZ), +18 normal palette
STARTER_GRAPHICS = "a/2/0/2"        # starter screen: files 0/2/4 palettes, 1/3/5 darkened palettes, 12-14 pictures
PIC_SIZE, PIC_DATA, PAL_SIZE = 4656, 0x1200, 552


def darken(colour):
    """The starter screen's darkened palettes are ~1/8 brightness per channel."""
    r, g, b = colour & 31, (colour >> 5) & 31, (colour >> 10) & 31
    r, g, b = ((c * 10 + 32) // 80 for c in (r, g, b))
    return r | g << 5 | b << 10


def starter_graphics_changes(rom, new_starters):
    """Put the new starters' pictures and colours on the selection screen (shown when hovering a ball).
    Everything is written in place (same sizes); returns {} if the files don't look as expected."""
    nds = NDSRom(rom)
    pokes = narc_members(rom, *nds.file_range(POKEMON_GRAPHICS))
    screen = narc_members(rom, *nds.file_range(STARTER_GRAPHICS))
    changes = {}
    for slot, sp in enumerate(new_starters):
        pic = lz_decompress(rom[pokes[sp * 20][0]:pokes[sp * 20][1]])
        pal_s, pal_e = pokes[sp * 20 + 18]
        tgt_pic = screen[12 + slot]
        tgt_pal, tgt_dark = screen[2 * slot], screen[2 * slot + 1]
        if (len(pic) != PIC_SIZE or pic[:4] != b"RGCN" or tgt_pic[1] - tgt_pic[0] != PIC_SIZE
                or rom[pal_s:pal_s + 4] != b"RLCN" or pal_e - pal_s < 0x28 + 32
                or tgt_pal[1] - tgt_pal[0] != PAL_SIZE or tgt_dark[1] - tgt_dark[0] != PAL_SIZE):
            return {}
        changes[tgt_pic[0] + 0x30] = pic[0x30:0x30 + PIC_DATA]           # pixels; keep the screen's header
        colours = struct.unpack_from("<16H", rom, pal_s + 0x28)[1:]       # colour 0 = background, keep it
        normal = struct.pack("<15H", *colours)
        dark = struct.pack("<15H", *(darken(c) for c in colours))
        for target, row_data in ((tgt_pal, normal), (tgt_dark, dark)):
            changes[target[0] + 0x28 + 2] = row_data                         # row 0, colours 1-15
            row1 = target[0] + 0x28 + 32
            if any(rom[row1:row1 + 32]):                                     # a second row is in use (slot 0)
                changes[row1 + 2] = normal
    return changes


BASE_FRIENDSHIP, MAX_FRIENDSHIP, PERSONAL_SIZE = 0x14, 255, 0x4C


def max_friendship_changes(rom):
    """Every species (and form) starts with max friendship when caught or received."""
    nds = NDSRom(rom)
    members = narc_members(rom, *nds.file_range(PERSONAL_NARC))
    return {s + BASE_FRIENDSHIP: bytes([MAX_FRIENDSHIP])
            for i, (s, e) in enumerate(members) if i > 0 and e - s == PERSONAL_SIZE}


def fast_egg_changes(rom, egg_species):
    """Set egg cycles of these species to the minimum."""
    nds = NDSRom(rom)
    s, e = nds.file_range(PERSONAL_NARC)
    members = narc_members(rom, s, e)
    return {members[sp][0] + EGG_CYCLES: bytes([FAST_EGG_CYCLES]) for sp in egg_species}


def starter_screen_changes(rom, new_starters):
    """Patch the selection screen's Snivy/Tepig/Oshawott table. The table bytes are stored as
    literals inside the compressed overlay, so they can be replaced in place; this is verified by
    decompressing before and after. Returns {} if the overlay doesn't look as expected."""
    nds = NDSRom(rom)
    s, e = nds.fat[STARTER_OVERLAY_FILE]
    raw = bytearray(rom[s:e])
    old_table = struct.pack("<3H", 495, 498, 501)
    pos = raw.find(old_table)
    if pos < 0:
        return {}
    new_table = struct.pack("<3H", *new_starters)
    before = blz_decompress(raw)
    patched = bytearray(raw)
    patched[pos:pos + 6] = new_table
    after = blz_decompress(patched)
    at = before.find(old_table)
    expected = bytearray(before)
    expected[at:at + 6] = new_table
    if at < 0 or after != expected:
        return {}
    return {s + pos: new_table}


# --------------------------------------------------------------------------
# BPS patch writer (optional output)
# --------------------------------------------------------------------------
def bps_number(n):
    out = bytearray()
    while True:
        x = n & 0x7F
        n >>= 7
        if n == 0:
            out.append(0x80 | x)
            return bytes(out)
        out.append(x)
        n -= 1


def make_bps(source, target):
    """BPS patch turning `source` into `target` (target may be longer)."""
    spans, pos, block = [], 0, 1 << 16
    common = min(len(source), len(target))
    while pos < common:                                  # find differing spans, fast on equal blocks
        end = min(pos + block, common)
        if source[pos:end] == target[pos:end]:
            pos = end
            continue
        for i in range(pos, end):
            if source[i] != target[i]:
                if spans and spans[-1][1] >= i - 8:      # merge close changes
                    spans[-1][1] = i + 1
                else:
                    spans.append([i, i + 1])
        pos = end
    if len(target) > common:
        if spans and spans[-1][1] >= common - 8:
            spans[-1][1] = len(target)
        else:
            spans.append([common, len(target)])
    patch = bytearray(b"BPS1") + bps_number(len(source)) + bps_number(len(target)) + bps_number(0)
    pos = 0
    for start, end in spans:
        if start > pos:                                  # SourceRead: unchanged bytes
            patch += bps_number(((start - pos - 1) << 2) | 0)
        patch += bps_number(((end - start - 1) << 2) | 1) + bytes(target[start:end])   # TargetRead
        pos = end
    if pos < len(target):
        patch += bps_number(((len(target) - pos - 1) << 2) | 0)
    patch += struct.pack("<II", zlib.crc32(source), zlib.crc32(target))
    patch += struct.pack("<I", zlib.crc32(patch))
    return bytes(patch)


# --------------------------------------------------------------------------
def find_rom():
    here = os.path.dirname(os.path.abspath(__file__))
    roms = [p for p in glob.glob(os.path.join(here, "*.nds"))
            if " - randomized " not in os.path.basename(p) and not os.path.basename(p).startswith("test_")]
    if len(roms) == 1:
        return roms[0]
    if not roms:
        sys.exit("No .nds file found next to this script. Run:  python vw2_randomizer.py \"<your rom>.nds\"")
    sys.exit("Several .nds files found; say which one:  python vw2_randomizer.py \"<your rom>.nds\"\n  "
             + "\n  ".join(os.path.basename(r) for r in roms))


def main(argv=None):
    ap = argparse.ArgumentParser(description="Randomize VW2 Redux legendaries, starters, gifts and eggs.")
    ap.add_argument("rom", nargs="?", help="clean Volt White 2 Redux ROM (default: the .nds next to this script)")
    ap.add_argument("--seed", help="any word; same seed + same ROM = same result")
    ap.add_argument("--no-statics", action="store_true", help="don't randomize the non-legendary static battles")
    ap.add_argument("--bps", action="store_true", help="write a .bps patch instead of a randomized ROM")
    ap.add_argument("--slow-eggs", action="store_true", help="keep normal egg hatching times")
    ap.add_argument("--no-starter-screen", action="store_true",
                    help="don't show the new starters on the selection screen")
    ap.add_argument("--rare-candies", action="store_true",
                    help="get 999 Rare Candies right after receiving your starter")
    ap.add_argument("--max-friendship", action="store_true",
                    help="every Pokemon starts with max friendship when caught or received")
    args = ap.parse_args(argv)

    rom_path = args.rom or find_rom()
    seed = args.seed or secrets.token_hex(3)
    kinds = set(DEFAULT_KINDS) - ({"static"} if args.no_statics else set())
    encounters = [e for e in ENCOUNTERS if e[1] in kinds]

    print(f"Reading {rom_path} ...")
    with open(rom_path, "rb") as f:
        rom = f.read()
    for enc in ENCOUNTERS:                        # refuse a ROM that doesn't match the table
        for off, sp in iter_offsets(enc):
            if off + 2 > len(rom) or struct.unpack_from("<H", rom, off)[0] != sp:
                sys.exit(f"This ROM doesn't match ({enc[0]} at 0x{off:X}). It needs a clean, unrandomized "
                         "copy of the same Volt White 2 Redux version this tool was made for.")

    picks = randomize(encounters, random.Random(f"vw2-redux:{seed}"))
    changes = {}
    for enc in encounters:
        new = struct.pack("<H", picks[enc[0]])
        for off, _ in iter_offsets(enc):
            changes[off] = new

    notes = []
    if "egg" in kinds and not args.slow_eggs:
        changes.update(fast_egg_changes(rom, [picks[e[0]] for e in encounters if e[1] == "egg"]))
        notes.append("Gift eggs hatch within a few steps.")
    if "starter" in kinds and not args.no_starter_screen:
        new_starters = [picks[name] for name in STARTERS]
        screen = starter_screen_changes(rom, new_starters)
        graphics = starter_graphics_changes(rom, new_starters)
        if screen and graphics:
            changes.update(screen)
            changes.update(graphics)
            notes.append("Starter selection screen shows the new starters (names, cries and pictures).")
        else:
            print("Warning: couldn't update the starter selection screen (unexpected data) - left as is.")

    if args.max_friendship:
        changes.update(max_friendship_changes(rom))
        notes.append("Every Pokemon starts with max friendship when caught or received.")

    buf = bytearray(rom)
    for off, data in changes.items():
        buf[off:off + len(data)] = data
    if args.rare_candies:                          # last: it moves the script archive
        with_gift = add_item_gift(buf)
        if with_gift is None:
            print("Warning: couldn't add the Rare Candies (unexpected starter script) - left out.")
        else:
            buf = with_gift
            notes.append(f"{GIFT_AMOUNT} Rare Candies right after receiving your starter.")

    base = os.path.splitext(rom_path)[0]
    if args.bps:
        out_path = f"{base} - randomized {seed}.bps"
        with open(out_path, "wb") as f:
            f.write(make_bps(rom, buf))
    else:
        out_path = f"{base} - randomized {seed}.nds"
        with open(out_path, "wb") as f:
            f.write(buf)

    spoiler_path = f"{base} - spoiler {seed}.txt"
    with open(spoiler_path, "w", encoding="utf-8") as f:
        f.write(f"Volt White 2 Redux randomizer - seed {seed}\n")
        f.write(f"Randomized: {', '.join(sorted(kinds))}\n")
        for n in notes:
            f.write(n + "\n")
        f.write("\n")
        for enc in encounters:
            group = f"  [{enc[5]}]" if enc[5] else ""
            f.write(f"{enc[1]:<10} {enc[0]:<28} -> {NAMES[picks[enc[0]]]}{group}\n")

    print(f"Seed: {seed}")
    print(f"Wrote {out_path}")
    print(f"Wrote {spoiler_path}  (spoilers!)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
