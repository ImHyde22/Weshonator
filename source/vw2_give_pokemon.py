#!/usr/bin/env python3
"""
vw2_give_pokemon.py – testing cheat: add a Pokemon to your party in a Volt White 2 Redux save.

    python vw2_give_pokemon.py "<save>.sav" "<rom>.nds"
        default: Arceus lv100, perfect IVs, 252 EVs everywhere, V-create / Bolt Strike /
        Close Combat / Earthquake, max PP, you as Original Trainer + event flag (so it always obeys).
    options: --species 150 --level 100 --moves 557,550,370,89 --slot 2
             --boost-moves   also edit the TEST ROM: those moves never miss, 60 base PP (96 with PP Ups)
    Field moves: Cut 15, Fly 19, Surf 57, Strength 70, Waterfall 127, Dive 291.

    python vw2_give_pokemon.py "<save>.sav" --item 1 --count 99
        adds items to the Items pocket instead (1 = Master Ball); no ROM needed.

Close the emulator first. The old save is kept as "<save>.bak" (not overwritten if it exists).
Base stats, growth rate, ability and PP are read from the ROM, so Redux changes are respected.
Both save copies (0x0 and 0x26000) and all their checksums are updated.
"""

import argparse
import os
import random
import shutil
import struct
import sys

from VW2_Static_Scanner_v2 import NDSRom, narc_members
from vw2_species import NAMES

PARTY_BLOCK, PARTY_LEN, SLOT = 0x18E00, 0x534, 0xDC
TABLE, TABLE_LEN = 0x25F00, 0x94                 # checksum table (holds every block's CRC)
TABLE_PARTY_ENTRY = 0x25F34                      # party block's CRC inside the table
TABLE_CRC = 0x25FA2                              # the table's own CRC
BAG_BLOCK, BAG_LEN, BAG_TABLE_ENTRY = 0x18400, 0x9EC, 0x25F32
ITEMS_POCKET_SLOTS = 310                         # Items pocket = first 310 (item u16, count u16) slots
COPIES = (0x0, 0x26000)                          # main save + backup save

EXP_AT_100 = {0: 1000000, 1: 600000, 2: 1640000, 3: 1059860, 4: 800000, 5: 1250000}
ORDERS = ["ABCD", "ABDC", "ACBD", "ACDB", "ADBC", "ADCB", "BACD", "BADC", "BCAD", "BCDA", "BDAC", "BDCA",
          "CABD", "CADB", "CBAD", "CBDA", "CDAB", "CDBA", "DABC", "DACB", "DBAC", "DBCA", "DCAB", "DCBA"]


def crc16(data):
    crc = 0xFFFF
    for b in data:
        crc ^= b << 8
        for _ in range(8):
            crc = ((crc << 1) ^ 0x1021) & 0xFFFF if crc & 0x8000 else (crc << 1) & 0xFFFF
    return crc


def prng_xor(data, seed):
    out = bytearray(data)
    for i in range(0, len(out), 2):
        seed = (seed * 0x41C64E6D + 0x6073) & 0xFFFFFFFF
        struct.pack_into("<H", out, i, struct.unpack_from("<H", out, i)[0] ^ (seed >> 16))
    return out


def decrypt(raw):
    pid, chk = struct.unpack_from("<I2xH", raw, 0)
    body = prng_xor(raw[8:0x88], chk)
    order = ORDERS[((pid >> 13) & 31) % 24]
    blocks = {order[i]: body[i * 32:(i + 1) * 32] for i in range(4)}
    return bytearray(raw[:8]) + b"".join(blocks[c] for c in "ABCD") + prng_xor(raw[0x88:SLOT], pid)


def encrypt(pk):
    pk = bytearray(pk)
    chk = sum(struct.unpack_from("<64H", pk, 8)) & 0xFFFF
    struct.pack_into("<H", pk, 6, chk)
    pid = struct.unpack_from("<I", pk, 0)[0]
    order = ORDERS[((pid >> 13) & 31) % 24]
    blocks = {c: pk[8 + i * 32:8 + (i + 1) * 32] for i, c in enumerate("ABCD")}
    body = b"".join(blocks[c] for c in order)
    return bytes(pk[:8]) + bytes(prng_xor(body, chk)) + bytes(prng_xor(pk[0x88:SLOT], pid))


def calc_stats(base, level, iv=31, ev=252):
    hp = (2 * base[0] + iv + ev // 4) * level // 100 + level + 10
    others = [(2 * b + iv + ev // 4) * level // 100 + 5 for b in base[1:]]   # neutral nature
    return [hp] + others


def build_pokemon(template, species, level, moves, personal, movedata, rng):
    """New decrypted party PKM; trainer / origin fields are copied from `template` (your own Pokemon)."""
    p = personal[species]
    base, growth, ability, gender_ratio = list(p[0:6]), p[0x15], p[0x18], p[0x12]
    pk = bytearray(template)
    struct.pack_into("<I", pk, 0, rng.getrandbits(32))                    # PID
    struct.pack_into("<HH", pk, 8, species, 0)                            # species, no held item
    exp = EXP_AT_100[growth] if level == 100 else struct.unpack_from("<I", pk, 0x10)[0]
    struct.pack_into("<I", pk, 0x10, exp)
    pk[0x14] = 255                                                        # friendship
    pk[0x15] = ability
    pk[0x16] = 0                                                          # markings
    pk[0x18:0x1E] = bytes([252] * 6)                                      # EVs
    pk[0x1E:0x24] = bytes(6)                                              # contest stats
    for i in range(4):
        mv = moves[i] if i < len(moves) else 0
        pp = movedata[mv][5] if mv else 0
        struct.pack_into("<H", pk, 0x28 + 2 * i, mv)
        pk[0x30 + i] = pp + 3 * pp // 5                                   # PP with 3 PP Ups
        pk[0x34 + i] = 3 if mv else 0
    struct.pack_into("<I", pk, 0x38, (31 | 31 << 5 | 31 << 10 | 31 << 15 | 31 << 20 | 31 << 25) | 1 << 31)
    gender = 4 if gender_ratio == 255 else (2 if gender_ratio == 254 else 0)
    # gender, form 0, fateful encounter (Mew/Arceus/Darkrai... disobey without it in Gen 4/5)
    pk[0x40] = gender | 1
    pk[0x41] = 0                                                          # nature Hardy (neutral)
    pk[0x42] = 0                                                          # no hidden ability flag
    name = NAMES[species][:10]
    nick = [ord(c) for c in name] + [0xFFFF] * (11 - len(name))
    struct.pack_into("<11H", pk, 0x48, *nick)                             # nickname (flag bit31 above)
    pk[0x84] = (pk[0x84] & 0x80) | min(level, 100)                        # met level, keep OT gender
    # party data
    stats = calc_stats(base, level)
    struct.pack_into("<I", pk, 0x88, 0)                                   # no status
    pk[0x8C] = level
    struct.pack_into("<7H", pk, 0x8E, stats[0], *stats)                   # current HP + 6 stats
    return pk


def update_checksums(sav, base, block, length, table_entry):
    c = crc16(sav[base + block: base + block + length])
    struct.pack_into("<H", sav, base + block + length + 2, c)          # block footer
    struct.pack_into("<H", sav, base + table_entry, c)                 # checksum table
    struct.pack_into("<H", sav, base + TABLE_CRC, crc16(sav[base + TABLE: base + TABLE + TABLE_LEN]))


def check_layout(sav):
    for base in COPIES:
        for block, length, entry in ((PARTY_BLOCK, PARTY_LEN, TABLE_PARTY_ENTRY), (BAG_BLOCK, BAG_LEN, BAG_TABLE_ENTRY)):
            c = crc16(sav[base + block: base + block + length])
            if c != struct.unpack_from("<H", sav, base + block + length + 2)[0] or \
                    c != struct.unpack_from("<H", sav, base + entry)[0]:
                sys.exit(f"Save copy at 0x{base:X} doesn't have the expected layout/checksums - not touching it.")
        if crc16(sav[base + TABLE: base + TABLE + TABLE_LEN]) != struct.unpack_from("<H", sav, base + TABLE_CRC)[0]:
            sys.exit(f"Save copy at 0x{base:X} has a bad checksum table - not touching it.")


def write_save(path, sav):
    backup = path + ".bak"
    if not os.path.exists(backup):
        shutil.copyfile(path, backup)
    with open(path, "wb") as f:
        f.write(sav)
    return backup


def give_item(save_path, item, count):
    sav = bytearray(open(save_path, "rb").read())
    check_layout(sav)
    for base in COPIES:
        pocket = base + BAG_BLOCK
        slots = [struct.unpack_from("<HH", sav, pocket + 4 * i) for i in range(ITEMS_POCKET_SLOTS)]
        idx = next((i for i, (it, _) in enumerate(slots) if it == item), None)
        if idx is None:
            idx = next((i for i, (it, _) in enumerate(slots) if it == 0), None)
            if idx is None:
                sys.exit("Items pocket is full.")
        new_count = min(999, (slots[idx][1] if slots[idx][0] == item else 0) + count)
        struct.pack_into("<HH", sav, pocket + 4 * idx, item, new_count)
        update_checksums(sav, base, BAG_BLOCK, BAG_LEN, BAG_TABLE_ENTRY)
    backup = write_save(save_path, sav)
    print(f"Items pocket: item {item} x{new_count}. Backup: {backup}")


def boost_moves(rom_path, moves, pp=60):
    """In a TEST ROM: make these moves never miss (accuracy 101) and give them `pp` base PP.
    Changes the move itself, so it applies to every Pokemon that uses it."""
    name = os.path.basename(rom_path).lower()
    if "randomized" not in name and "test" not in name:
        sys.exit("--boost-moves only edits test ROMs (file name must contain 'test' or 'randomized').")
    with open(rom_path, "r+b") as f:
        data = bytearray(f.read())
        rom = NDSRom(data)
        s, e = rom.file_range("a/0/2/1")
        members = narc_members(data, s, e)
        for mv in moves:
            ms, _ = members[mv]
            data[ms + 4] = 101                     # accuracy 101 = never misses
            data[ms + 5] = pp                      # base PP
            f.seek(ms + 4)
            f.write(bytes(data[ms + 4:ms + 6]))
    print(f"ROM: moves {moves} now never miss and have {pp} base PP ({pp + 3 * pp // 5} with PP Ups).")


def main():
    ap = argparse.ArgumentParser(description="Add a cheat Pokemon or items to a VW2 Redux save (for testing).")
    ap.add_argument("save")
    ap.add_argument("rom", nargs="?", help="the ROM this save belongs to (needed for Pokemon, not items)")
    ap.add_argument("--item", type=int, help="add this item id to the Items pocket instead (1 = Master Ball)")
    ap.add_argument("--count", type=int, default=99)
    ap.add_argument("--species", type=int, default=493)
    ap.add_argument("--level", type=int, default=100)
    ap.add_argument("--moves", default="557,550,370,89", help="move ids, comma separated")
    ap.add_argument("--slot", type=int, help="party slot 1-6 (default: first empty, else 6)")
    ap.add_argument("--boost-moves", action="store_true",
                    help="also edit the (test) ROM so these moves never miss and have 60 base PP")
    args = ap.parse_args()

    if args.item is not None:
        give_item(args.save, args.item, args.count)
        return
    if not args.rom:
        ap.error("the ROM is needed to add a Pokemon")
    if args.boost_moves:
        boost_moves(args.rom, [int(m) for m in args.moves.split(",") if m.strip()][:4])
    rom = NDSRom(open(args.rom, "rb").read())
    s, e = rom.file_range("a/0/1/6")
    personal = [rom.data[a:b] for a, b in narc_members(rom.data, s, e)]
    s, e = rom.file_range("a/0/2/1")
    movedata = [rom.data[a:b] for a, b in narc_members(rom.data, s, e)]
    moves = [int(m) for m in args.moves.split(",") if m.strip()][:4]

    sav = bytearray(open(args.save, "rb").read())
    check_layout(sav)

    main_party = sav[PARTY_BLOCK: PARTY_BLOCK + PARTY_LEN]
    count = struct.unpack_from("<I", main_party, 4)[0]
    if count < 1:
        sys.exit("Party is empty – need at least one of your own Pokemon to copy trainer data from.")
    template = decrypt(main_party[8:8 + SLOT])
    slot = (args.slot or (count + 1 if count < 6 else 6)) - 1
    new = encrypt(build_pokemon(template, args.species, args.level, moves, personal, movedata, random.Random()))

    for base in COPIES:
        off = base + PARTY_BLOCK
        sav[off + 8 + slot * SLOT: off + 8 + (slot + 1) * SLOT] = new
        struct.pack_into("<I", sav, off + 4, max(count, slot + 1))
        update_checksums(sav, base, PARTY_BLOCK, PARTY_LEN, TABLE_PARTY_ENTRY)

    backup = write_save(args.save, sav)
    print(f"Added {NAMES[args.species]} lv{args.level} to party slot {slot + 1} (moves {moves}). Backup: {backup}")


if __name__ == "__main__":
    main()
