#!/usr/bin/env python3
"""Pokédex data for Weshonator's Pokédex tab, read straight from a Volt White 2 Redux ROM (so Redux's changed
stats, abilities, moves, TMs and tutors are what you see).

    python vw2_dex.py ["<rom>"]      self-check + summary (build_app.py calls dex_data())

Data layout (compact, for the page):
  mons:   [[name, [hp,atk,def,spa,spd,spe], [type1,type2], [ab1,ab2,hidden], levelup, tm_bits, tutor_bits], ...]
          index = personal entry (1..649 = species, higher = alternate forms, see forms)
          levelup = flat [level, move, level, move, ...]; tm_bits/tutor_bits = hex strings (bit i = TM list i)
  forms:  {species: [[form name suffix, personal index], ...]}
  moves:  [[name, type, category, power, accuracy, pp, priority], ...]   (category 0 status, 1 physical, 2 special)
  move_desc / ability_desc / item_desc: in-game description texts (same index as the names)
  tms:    [[label, move], ...]  (TM01..TM95, HM01..HM06)
  tutors: [[location, [move, ...]], ...]   (same order as tutor_bits)
"""
import os
import struct
import sys

from VW2_Static_Scanner_v2 import NDSRom, narc_members
from vw2_randomizer import blz_decompress

TYPES = ["Normal", "Fighting", "Flying", "Poison", "Ground", "Rock", "Bug", "Ghost", "Steel",
         "Fire", "Water", "Grass", "Electric", "Psychic", "Ice", "Dragon", "Dark"]
NATURES = ["Hardy", "Lonely", "Brave", "Adamant", "Naughty", "Bold", "Docile", "Relaxed", "Impish", "Lax",
           "Timid", "Hasty", "Serious", "Jolly", "Naive", "Modest", "Mild", "Quiet", "Bashful", "Rash",
           "Calm", "Gentle", "Sassy", "Careful", "Quirky"]
TEXT_SPECIES, TEXT_ITEMS, TEXT_ABILITIES, TEXT_MOVES = 90, 64, 374, 403
TEXT_ITEM_DESC, TEXT_ABILITY_DESC, TEXT_MOVE_DESC = 63, 375, 402
PERSONAL, LEARNSETS, MOVES = "a/0/1/6", "a/0/1/8", "a/0/2/1"
TUTOR_OVERLAY = 36
# personal tutor bit groups (0x3C + 4*g)
TUTOR_GROUPS = [("Driftveil City", 15), ("Lentimas Town", 17), ("Humilau City", 13), ("Nacrene City", 15)]
TUTOR_TABLE_ORDER = [2, 0, 3, 1]        # overlay table stores Humilau, Driftveil, Nacrene, Lentimas
SHARDS = ["Red Shard", "Blue Shard", "Yellow Shard", "Green Shard"]   # paid per town, same order as TUTOR_GROUPS
SPECIAL_TUTORS = [520, 519, 518, 338, 307, 308, 434]   # personal 0x38: Pledges, Frenzy Plant, Blast Burn, Hydro Cannon, Draco Meteor
FORM_NAMES = {386: ["Attack", "Defense", "Speed"], 413: ["Sandy", "Trash"], 487: ["Origin"],
              479: ["Heat", "Wash", "Frost", "Fan", "Mow"], 492: ["Sky"], 550: ["Blue-Striped"],
              555: ["Zen"], 641: ["Therian"], 642: ["Therian"], 645: ["Therian"], 646: ["White", "Black"],
              647: ["Resolute"], 648: ["Pirouette"]}
# vanilla anchors used to find the tables (Redux keeps them in place; contents may differ)
TM_ANCHOR = struct.pack("<HH", 473, 347)                 # TM03 Psyshock, TM04 Calm Mind
TUTOR_ANCHOR = (450, 343)                                # Bug Bite, Covet (first Driftveil tutor moves)


def text_lines(blob):
    """Gen 5 text archive member -> list of strings."""
    count = struct.unpack_from("<H", blob, 2)[0]
    sec = struct.unpack_from("<I", blob, 12)[0]
    out = []
    for i in range(count):
        off, n, _ = struct.unpack_from("<IHH", blob, sec + 4 + 8 * i)
        enc = struct.unpack_from("<%dH" % n, blob, sec + off)
        key = enc[-1] ^ 0xFFFF
        dec = [0] * n
        for j in range(n - 1, -1, -1):
            dec[j] = enc[j] ^ key
            key = ((key >> 3) | (key << 13)) & 0xFFFF
        s = []
        for c in dec:
            if c == 0xFFFF:
                break
            s.append(" " if c == 0xFFFE else "" if c >= 0xF000 else chr(c))
        out.append("".join(s))
    return out


def overlay(rom, nds, ov):
    y9o, y9s = struct.unpack_from("<II", rom, 0x50)
    for i in range(y9s // 32):
        ov_id, _, _, _, _, _, fid, flags = struct.unpack_from("<8I", rom, y9o + 32 * i)
        if ov_id == ov:
            s, e = nds.fat[fid]
            return bytes(blz_decompress(rom[s:e]) if flags & 0x01000000 else rom[s:e])
    raise SystemExit("overlay %d not found" % ov)


def type_chart(d, n):
    """Type effectiveness matrix (attacker rows, defender columns, 1 = neutral) found by its shape, or None."""
    for one in (4, 8, 10):
        normal = bytes([one] * 5 + [one // 2, one, 0, one // 2])           # Normal attacking Normal..Steel
        i = d.find(normal)
        while 0 <= i <= len(d) - n * n:
            m = d[i:i + n * n]
            if (not m[7 * n] and not m[12 * n + 4] and m[9 * n + 11] == one * 2 and m[10 * n + 9] == one * 2
                    and all(v == 0 or v * 2 == one or v == one or v == one * 2 for v in m)):
                return [[m[a * n + b] / one for b in range(n)] for a in range(n)]
            i = d.find(normal, i + 1)
    return None


def dex_data(rom):
    nds = NDSRom(rom)
    text = narc_members(rom, *nds.file_range("a/0/0/2"))
    def names(i):
        return text_lines(rom[text[i][0]:text[i][1]])
    species, items, abilities, move_names = names(TEXT_SPECIES), names(TEXT_ITEMS), names(TEXT_ABILITIES), names(TEXT_MOVES)

    # moves
    moves = []
    for i, (s, e) in enumerate(narc_members(rom, *nds.file_range(MOVES))):
        if i >= len(move_names):
            break
        t, _, cat, power, acc, pp, prio = rom[s:s + 7]
        b = rom[s:e]
        sb = lambda x: x - 256 if x > 127 else x
        # battle effect data, same fields as dex_reader.cs: quality, hits, inflict, chance, crit, flinch, drain, heal,
        # target, effect seq, stat ids x3, stat amounts x3, stat chances x3, turns min/max
        fx = [b[1], b[7], b[8] | b[9] << 8, b[10], b[14], b[15], sb(b[18]), sb(b[19]), b[20], b[16] | b[17] << 8,
              b[21], b[22], b[23], sb(b[24]), sb(b[25]), sb(b[26]), b[27], b[28], b[29], b[12], b[13]] if len(b) >= 30 else None
        moves.append([move_names[i], t, cat, power, acc, pp, sb(prio), fx])

    # TMs (arm9: TM01-92, HM01-06, TM93-95)
    a9o, _, _, a9s = struct.unpack_from("<IIII", rom, 0x20)
    arm9 = rom[a9o:a9o + a9s]
    at = arm9.find(TM_ANCHOR)
    if at < 4:
        raise SystemExit("TM table not found")
    # arm9 table is TM01-92, HM01-06, TM93-95; personal bits are TM01-95 then HM01-06 (checked against UPR's log)
    raw = struct.unpack_from("<101H", arm9, at - 4)
    labels = ["TM%02d" % (i + 1) for i in range(92)] + ["HM%02d" % (i + 1) for i in range(6)] + ["TM93", "TM94", "TM95"]
    tm_moves = dict(zip(labels, raw))
    order = ["TM%02d" % (i + 1) for i in range(95)] + ["HM%02d" % (i + 1) for i in range(6)]
    tms = [[l, tm_moves[l]] for l in order]
    if any(not 0 < m < len(moves) for _, m in tms):
        raise SystemExit("TM table looks wrong")

    # tutors (overlay 36, 12-byte entries: move, cost in shards, menu position)
    ov = overlay(rom, nds, TUTOR_OVERLAY)
    pos = -1
    i = ov.find(struct.pack("<H", TUTOR_ANCHOR[0]))
    while i >= 0:
        if struct.unpack_from("<H", ov, i + 12)[0] == TUTOR_ANCHOR[1]:
            pos = i - 12 * TUTOR_GROUPS[2][1]               # the Humilau group comes first
            break
        i = ov.find(struct.pack("<H", TUTOR_ANCHOR[0]), i + 1)
    tutors = []
    if pos >= 0:
        groups, costs = {}, {}
        for g in TUTOR_TABLE_ORDER:
            name, n = TUTOR_GROUPS[g]
            # bit k = k-th entry (checked: Tyranitar -> Low Kick/Uproar, Mewtwo -> Low Kick, not Dual Chop)
            groups[g] = [struct.unpack_from("<I", ov, pos + 12 * k)[0] for k in range(n)]
            costs[g] = [struct.unpack_from("<I", ov, pos + 12 * k + 4)[0] for k in range(n)]
            pos += 12 * n
        tutors = [[TUTOR_GROUPS[g][0], groups[g], costs[g], SHARDS[g]] for g in range(4)]
        if any(m is None or not 0 < m < len(moves) for t in tutors for m in t[1]):
            print("warning: tutor table not recognised - tutors left out")
            tutors = []
    tutors = [["Special tutor", SPECIAL_TUTORS, None, "Free"]] + tutors

    # personal + learnsets
    personal = narc_members(rom, *nds.file_range(PERSONAL))
    learn = narc_members(rom, *nds.file_range(LEARNSETS))
    mons, forms = [], {}
    for i, (s, e) in enumerate(personal):
        if e - s != 0x4C:
            mons.append(None)
            continue
        p = rom[s:e]
        lv = []
        if i < len(learn):
            ls, le = learn[i]
            for k in range(ls, le - 3, 4):
                m, l = struct.unpack_from("<HH", rom, k)
                if m == 0xFFFF:
                    break
                lv += [l, m]
        tm_flags = int.from_bytes(p[0x28:0x38], "little") & ((1 << 101) - 1)
        tutor_flags = struct.unpack_from("<I", p, 0x38)[0] & 0x7F         # special tutors first (7 bits)
        shift = 7
        if len(tutors) > 1:
            for g, (_, n) in enumerate(TUTOR_GROUPS):
                tutor_flags |= (struct.unpack_from("<I", p, 0x3C + 4 * g)[0] & ((1 << n) - 1)) << shift
                shift += n
        ab = [abilities[a] if a < len(abilities) and a else "" for a in p[0x18:0x1B]]
        name = species[i] if i < len(species) else ""
        stats = [p[0], p[1], p[2], p[4], p[5], p[3]]     # stored HP/Atk/Def/Spe/SpA/SpD
        mons.append([name, stats, [p[6], p[7]], ab, lv, "%x" % tm_flags, "%x" % tutor_flags,
                     p[8], struct.unpack_from("<H", p, 0x26)[0], p[0x15]])  # catch rate, weight (0.1 kg), growth rate
        form_start, form_count = struct.unpack_from("<H", p, 0x1C)[0], p[0x20]
        if 0 < i <= 649 and form_start and form_count > 1:
            forms[i] = [[k + 1, form_start + k] for k in range(form_count - 1)]
    for sp, fl in forms.items():                          # forms borrow the species name + a form label
        labels_ = FORM_NAMES.get(sp, [])
        for k, idx in fl:
            if idx < len(mons) and mons[idx]:
                mons[idx][0] = mons[sp][0] + " (" + (labels_[k - 1] if k - 1 < len(labels_) else "Form %d" % (k + 1)) + ")"
    forms = {sp: [idx for _, idx in fl] for sp, fl in forms.items()}
    types = TYPES + (["Fairy"] if any(m and 17 in m[2] for m in mons) else [])   # Redux adds Fairy
    # type chart (Redux keeps an 18-type chart with Fairy in a battle overlay); same search as dex_reader.cs
    chart = None
    y9o, y9s = struct.unpack_from("<II", rom, 0x50)
    ov_ids = [struct.unpack_from("<I", rom, y9o + 32 * i)[0] for i in range(y9s // 32)]
    for n in (18, 17):
        for ov in ov_ids:
            chart = chart or type_chart(overlay(rom, nds, ov), n)
    # evolutions: a/0/1/9, 7 x (method, value, target) -> {species: [[method, value, target, level]]}
    level_methods = {4, 9, 10, 11, 12, 13, 14, 15, 23, 24}
    evos = {}
    for sp, (s, e) in enumerate(narc_members(rom, *nds.file_range("a/0/1/9"))):
        if not 0 < sp <= 649:
            continue
        lst = []
        for k in range(min(7, (e - s) // 6)):
            method, value, target = struct.unpack_from("<3H", rom, s + 6 * k)
            if method and target:
                lst.append([method, value, target, value if method in level_methods else 0])
        if lst:
            evos[sp] = lst
    return {"mons": mons, "forms": forms, "moves": moves, "tms": tms, "tutors": tutors, "count": 649, "evos": evos,
            **({"typechart": chart} if chart else {}),
            "family": "Volt White 2 Redux", "game": "Volt White 2 Redux (built in)",
            "types": types, "natures": NATURES, "items": items, "abilities": abilities,
            "move_desc": names(TEXT_MOVE_DESC), "ability_desc": names(TEXT_ABILITY_DESC),
            "item_desc": names(TEXT_ITEM_DESC)}


if __name__ == "__main__":
    here = os.path.dirname(os.path.abspath(__file__))
    path = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "Pokemon Volt White 2 Redux lol.nds")
    d = dex_data(open(path, "rb").read())
    mv = d["moves"]
    for sp in (150, 495, 248):
        n, stats, types, ab, lv, tmb, tub = d["mons"][sp]
        print(f"#{sp} {n}: {stats} BST {sum(stats)} {[TYPES[t] for t in dict.fromkeys(types)]} {ab}")
        print("   level-up:", ", ".join(f"{lv[k]} {mv[lv[k + 1]][0]}" for k in range(0, len(lv), 2)))
        tb = int(tmb, 16)
        print("   TM/HM:", " ".join(l for j, (l, m) in enumerate(d["tms"]) if tb >> j & 1))
        ub = int(tub, 16)
        flat = [m for t in d["tutors"] for m in t[1]]
        print("   tutor:", ", ".join(mv[m][0] for j, m in enumerate(flat) if ub >> j & 1))
    print("TMs:", ", ".join(f"{l} {mv[m][0]}" for l, m in d["tms"][:10]), "...")
    print("tutors:", [(t[0], len(t[1])) for t in d["tutors"]])
    print("forms:", len(d["forms"]), "species with forms; entries:", len(d["mons"]))
