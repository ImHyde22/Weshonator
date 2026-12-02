#!/usr/bin/env python3
"""
vw2_encounters.py
=================
Encounter table for Pokemon Volt White 2 Redux: every legendary / static / starter /
gift / egg encounter we have located, with the ROM offset of each species value.

Each encounter is ONE event in the game. Its `offsets` are all copies of the
species value that must be changed together (two script paths, difficulty
variants, old + new Redux versions of the same legendary, menu value + compare...).
For "choice" events (pick one of several Pokemon) every option is its own encounter
with the same `group`; options in a group must stay distinct.

Run it to check the table against your ROM (read only):
    python vw2_encounters.py "Pokemon Volt White 2 Redux lol.nds"
Build a test copy where everything is Magikarp:
    python vw2_encounters.py "<rom>" --test-rom test.nds [--kinds legendary,starter]

Script commands involved (all little-endian u16):
    0x0174 wild battle        74 01 | species | level | flag/var
    0x0297 wild battle (new)  97 02 | species | level | ? | ?        (most Redux legendaries)
    0x010C give Pokemon       0C 01 | resultvar | species | form | level | ...
    0x010E give Pokemon       0E 01 | resultvar | species | ? | level | ...
    0x010F give egg           0F 01 | resultvar | species | 0
    0x02EA give N's Pokemon   EA 02 | resultvar | species | level | ...
    0x00AF menu option        AF 00 | text | resultvar | value     (jugglers: value = species)
    0x0028 set var            28 00 | var | value
    0x0057 name to buffer     57 00 | u8 buffer | species
"""

import struct
import sys

# (name, kind, level, species, offsets, group, confirmed_in_game)
#   kind:    "legendary" | "static" | "starter" | "gift" | "egg"
#   level:   as found in the script (None = egg / set elsewhere); copies may differ, see comments
#   offsets: ROM offsets holding `species`; an entry (offset, other_species) holds a different
#            original species but belongs to the same event (random egg lists)
#   group:   events where the player picks one option share a group name
ENCOUNTERS = [
    # ---- legendaries ----  (cmd 0x0174 = older scripts, 0x0297 = newer Redux scripts;
    # where a species has both, both are kept so the replacement is the same whichever runs)
    ("Articuno",   "legendary", 70, 144, [0xB999CCA, 0xB9967B7, 0xB9967C5], None, False),  # 297 lv70; 174 lv50 x2
    ("Zapdos",     "legendary", 70, 145, [0xB99615C, 0xB995BF7, 0xB995C05], None, False),  # 297 lv70; 174 lv50 x2
    ("Moltres",    "legendary", 70, 146, [0xB9C2CD9], None, False),
    ("Mewtwo",     "legendary", 85, 150, [0xB9A4BB8], None, False),
    ("Mew",        "legendary", 70, 151, [0xBA0972E, 0xB9ACD2A, 0xB9ACD38], None, False),  # 297 lv70; 174 lv65 x2
    ("Raikou",     "legendary", 75, 243, [0xB9963FE, 0xB9AC986, 0xB9AC994], None, False),  # 297 lv75; 174 lv50 x2
    ("Entei",      "legendary", 70, 244, [0xB9C6F43], None, False),
    ("Suicune",    "legendary", 70, 245, [0xB9AB591], None, False),
    ("Lugia",      "legendary", 80, 249, [0xB9B5695, 0xB99CE09, 0xB99CE17], None, False),  # 297 lv80; 174 lv75 x2
    ("Ho-Oh",      "legendary", 80, 250, [0xB9B8471, 0xB9A93AC, 0xB9A93BA], None, False),  # 297 lv80; 174 lv75 x2
    ("Celebi",     "legendary", 70, 251, [0xB9A332E], None, False),
    ("Regirock",   "legendary", 65, 377, [0xB9E0FC5], None, False),
    ("Regice",     "legendary", 65, 378, [0xB9E11DD], None, False),
    ("Registeel",  "legendary", 65, 379, [0xB9E13D5], None, False),
    ("Latias",     "legendary", 75, 380, [0xB9AC511], None, False),
    ("Latios",     "legendary", 75, 381, [0xB9AD02F], None, False),
    ("Kyogre",     "legendary", 85, 382, [0xB99DEF6, 0xB99CEC6, 0xB99CED4], None, False),  # 297 lv85; 174 lv75 x2
    ("Groudon",    "legendary", 85, 383, [0xB993D6C, 0xB9D0393, 0xB9D03A1, 0xB9D11C4, 0xB9D11D2], None, False),
    ("Rayquaza",   "legendary", 85, 384, [0xB9A918D, 0xB998AAB, 0xB998ACB], None, False),  # 297 lv85; 174 lv75 x2
    ("Jirachi",    "legendary", 65, 385, [0xB992EC3, 0xB992EE2], None, False),
    ("Deoxys",     "legendary", 75, 386, [0xB99A108], None, False),
    ("Uxie",       "legendary", 65, 480, [0xB9618B9], None, False),
    ("Mesprit",    "legendary", 65, 481, [0xB9A92DC], None, False),
    ("Azelf",      "legendary", 65, 482, [0xB9C6E8A], None, False),
    ("Dialga",     "legendary", 85, 483, [0xB9A8267, 0xB9987B7, 0xB9987D7], None, False),  # 297 lv85; 174 lv75 x2
    ("Palkia",     "legendary", 85, 484, [0xB9ADA75, 0xB9988AB, 0xB9988CB], None, False),  # 297 lv85; 174 lv75 x2
    ("Heatran",    "legendary", 68, 485, [0xB9D0257, 0xB9D1088], None, False),
    ("Regigigas",  "legendary", 68, 486, [0xB9CCAA1], None, False),
    ("Giratina",   "legendary", 85, 487, [0xB9910E8, 0xB9989B7, 0xB9989D7], None, False),  # 297 lv85; 174 lv75 x2
    ("Cresselia",  "legendary", 68, 488, [0xB9A13C1], None, False),
    ("Darkrai",    "legendary", 75, 491, [0xB9CD7B1], None, False),
    ("Shaymin",    "legendary", 70, 492, [0xB993AB0, 0xB9AB8E0, 0xB9AB8EE], None, False),  # 297 lv70; 174 lv65 x2
    ("Arceus",     "legendary", 90, 493, [0xB9D9EF1], None, False),
    ("Victini",    "legendary", 15, 494, [0xB99B76B, 0xB99B779], None, False),
    ("Cobalion",   "legendary", 80, 638, [0xB9AB2C9, 0xB9AB2E9], None, False),   # lv80 + lv65 copy
    ("Terrakion",  "legendary", 80, 639, [0xB9C6A50, 0xB9C6A70], None, False),   # lv80 + lv65 copy
    ("Virizion",   "legendary", 80, 640, [0xB9AAC9C, 0xB9AACBC], None, False),   # lv80 + lv65 copy
    ("Tornadus",   "legendary", 70, 641, [0xB9A9D69, 0xB9A70C5], None, False),   # 297 lv70 + lv50 (file 662)
    ("Thundurus",  "legendary", 70, 642, [0xB998274, 0xB9A9F65], None, False),   # 297 lv70 + lv50 (file 696)
    ("Reshiram",   "legendary", 75, 643, [0xB99909F, 0xB999701], None, False),
    ("Zekrom",     "legendary", 75, 644, [0xB999080, 0xB9996E2], None, False),
    ("Landorus",   "legendary", 75, 645, [0xB9AC2E9, 0xB9ABF0F], None, False),   # 297 lv75 + lv70 (both file 752)
    ("Kyurem",     "legendary", 70, 646, [0xB9DFF7A, 0xB9DFDC3, 0xB9DFDEE], None, False),  # 174 + 297 x2, all lv70
    ("Keldeo",     "legendary", 75, 647, [0xB9E1B24], None, False),
    ("Meloetta",   "legendary", 75, 648, [0xB9B062F, 0xB97DC7F, 0xB97DC8D], None, False),  # 297 lv75; 174 lv65 x2
    ("Genesect",   "legendary", 75, 649, [0xB99C386], None, False),

    # ---- other static battles ----
    ("Volcarona",  "static", 40, 637, [0xB994242, 0xB994250], None, False),     # copies are lv40 and lv65
    ("Lapras",     "static", 50, 131, [0xB9A0318, 0xB9A0326], None, False),
    ("Jellicent",  "static", 45, 593, [0xB99C534, 0xB99C584], None, False),
    ("Mandibuzz",  "static", 30, 630, [0xB9A522E], None, False),
    ("Braviary",   "static", 30, 628, [0xB9D219B], None, False),
    ("Rotom",      "static", 50, 479, [0xB9AA9BD, 0xB9AA9CB], None, False),
    ("Crustle",    "static", 50, 558, [0xB9CDEAD], None, False),
    ("Darmanitan (Pledge Grove)", "static", 75, 555, [0xB9BC291], None, False),  # cmd 0x297, file 878
    ("Foongus (item disguise)",   "static", None, 590, [0xB9F91ED], None, False),  # level from var 0x8020
    ("Amoonguss (item disguise)", "static", None, 591, [0xB9F926F], None, False),  # level from var 0x8021

    # ---- Bianca's starters (file 854) ----
    # Per choice: 28 00 25 80 <sp> (set var 0x8025), 57 00 01 <sp>, 57 00 02 <sp> (name buffers);
    # then 0x010E gives var 0x8025 at lv5. 0x4030 = 0/1/2 records the choice.
    # Later 57 00 02/03 <sp> refs in file 854 (0x7E2, 0x800, 0x80B, 0xB45...) are dialogue only: untouched.
    ("Snivy",      "starter", 5, 495, [0xB9B6940, 0xB9B6945, 0xB9B694A], "starter", False),
    ("Tepig",      "starter", 5, 498, [0xB9B6975, 0xB9B697A, 0xB9B697F], "starter", False),
    ("Oshawott",   "starter", 5, 501, [0xB9B6997, 0xB9B699C, 0xB9B69A1], "starter", False),

    # ---- juggler starter trios (menu value + compare constant; 0x010C gives var 0x8023 at lv5) ----
    ("Juggler Bulbasaur",  "gift", 5, 1,   [0xB9C11EA, 0xB9C120C], "juggler kanto", False),   # file 902, Virbank
    ("Juggler Charmander", "gift", 5, 4,   [0xB9C11F2, 0xB9C1225], "juggler kanto", False),
    ("Juggler Squirtle",   "gift", 5, 7,   [0xB9C11FA, 0xB9C123E], "juggler kanto", False),
    ("Juggler Chikorita",  "gift", 5, 152, [0xB97163B, 0xB97165D], "juggler johto", False),   # file 92, Battle Company
    ("Juggler Cyndaquil",  "gift", 5, 155, [0xB971643, 0xB971676], "juggler johto", False),
    ("Juggler Totodile",   "gift", 5, 158, [0xB97164B, 0xB97168F], "juggler johto", False),
    ("Juggler Treecko",    "gift", 5, 252, [0xB9B5334, 0xB9B5356], "juggler hoenn", False),   # file 842, Anville
    ("Juggler Torchic",    "gift", 5, 255, [0xB9B533C, 0xB9B536F], "juggler hoenn", False),
    ("Juggler Mudkip",     "gift", 5, 258, [0xB9B5344, 0xB9B5388], "juggler hoenn", False),
    ("Juggler Turtwig",    "gift", 5, 387, [0xB9D16DD, 0xB9D16FF], "juggler sinnoh", False),  # file 1090, Driftveil
    ("Juggler Chimchar",   "gift", 5, 390, [0xB9D16E5, 0xB9D1718], "juggler sinnoh", False),
    ("Juggler Piplup",     "gift", 5, 393, [0xB9D16ED, 0xB9D1731], "juggler sinnoh", False),
    ("Juggler Snivy",      "gift", 5, 495, [0xB9AE6B6, 0xB9AE6D8], "juggler unova", False),   # file 792, not in v1.4.1 docs
    ("Juggler Tepig",      "gift", 5, 498, [0xB9AE6BE, 0xB9AE6F1], "juggler unova", False),
    ("Juggler Oshawott",   "gift", 5, 501, [0xB9AE6C6, 0xB9AE70A], "juggler unova", False),

    # ---- other gifts ----
    ("Panpour",         "gift", 5,  515, [0xB9BC159], "monkey", False),   # elemental monkey, file 878 (0x010C)
    ("Pansage",         "gift", 5,  511, [0xB9BC18A], "monkey", False),   # which one you get follows var 0x4030
    ("Pansear",         "gift", 5,  513, [0xB9BC1A8], "monkey", False),
    ("Eevee",           "gift", 10, 133, [0xB9C9E8C], None, False),       # file 988 (0x010E)
    ("Corsola",         "gift", 30, 222, [0xB9A7506, 0xB9A7533, 0xB9A7560, 0xB9A758D], None, False),  # file 664
    ("N's Zorua",       "gift", 25, 570, [0xB983BDA], None, False),       # file 208 (0x02EA)
    ("Magikarp gift",   "gift", 5,  129, [0xB9A111C], None, False),       # file 526, not in docs
    ("Gible",           "gift", 1,  443, [0xB9BCE0F], "dragon", False),   # file 880 (0x010E), not in docs
    ("Dratini",         "gift", 1,  147, [0xB9BCE2E], "dragon", False),
    ("File-100 Turtwig",   "gift", 10, 387, [0xB9725D1], "file 100", False),  # 0x010E lv10, event unknown
    ("File-100 Mudkip",    "gift", 10, 258, [0xB9725FE], "file 100", False),
    ("File-100 Chimchar",  "gift", 10, 390, [0xB97262B], "file 100", False),
    ("File-100 Chikorita", "gift", 10, 152, [0xB972658], "file 100", False),

    # ---- fossil revival (file 1253: 28 00 23 80 <sp> per fossil item, given lv25 via 0x010C) ----
    ("Fossil Cranidos",   "gift", 25, 408, [0xB9EF5AC], "fossil", False),
    ("Fossil Shieldon",   "gift", 25, 410, [0xB9EF5CB], "fossil", False),
    ("Fossil Omanyte",    "gift", 25, 138, [0xB9EF5EA], "fossil", False),
    ("Fossil Kabuto",     "gift", 25, 140, [0xB9EF609], "fossil", False),
    ("Fossil Aerodactyl", "gift", 25, 142, [0xB9EF628], "fossil", False),
    ("Fossil Anorith",    "gift", 25, 347, [0xB9EF647], "fossil", False),
    ("Fossil Lileep",     "gift", 25, 345, [0xB9EF666], "fossil", False),
    ("Fossil Tirtouga",   "gift", 25, 564, [0xB9EF685], "fossil", False),
    ("Fossil Archen",     "gift", 25, 566, [0xB9EF6A4], "fossil", False),

    # ---- eggs (0x010F). Random-egg NPCs: all slots get the SAME new species, so the egg
    # becomes fixed – needed so every SoulLink player gets a known, distinct species. ----
    ("Manaphy egg",     "egg", None, 490, [0xB9647A1], None, False),      # file 54, Route 3 gate
    ("Meditite egg",    "egg", None, 307, [0xB9C0D25], None, False),      # file 896, Brawly
    ("Ranch egg",       "egg", None, 172, [                               # file 890, Floccesy Ranch
        0xB9BE39F, (0xB9BE3C0, 174), (0xB9BE3E1, 218), (0xB9BE402, 236), (0xB9BE423, 238),
        (0xB9BE444, 239), (0xB9BE465, 240), (0xB9BE486, 216), (0xB9BE4A7, 318), (0xB9BE4C8, 363),
        (0xB9BE4E9, 406), (0xB9BE50A, 517), (0xB9BE52B, 607), (0xB9BE54C, 582), (0xB9BE56D, 522),
        (0xB9BE58E, 605), (0xB9BE5AF, 613), (0xB9BE5BD, 363)], None, False),
    ("Battle Company egg", "egg", None, 438, [                            # file 92, janitor
        0xB971927, 0xB971948, 0xB971969, 0xB97198A,
        (0xB9719AB, 439), (0xB9719CC, 439), (0xB9719ED, 439), (0xB971A0E, 439),
        (0xB971A2F, 434), (0xB971A50, 434), (0xB971A71, 434), (0xB971A92, 434),
        (0xB971AB3, 431), (0xB971AD4, 431), (0xB971AF5, 431), (0xB971B16, 431),
        0xB971B37, 0xB971B45], None, False),
]

# Not covered: the 0x0297 call with all-variable args in file 1036 (generic routine, unknown
# use), the Route 5 grotto Stantler, and Roark's random fossil item (it's an item, not a Pokemon).


def iter_offsets(encounter):
    """(offset, original species) for every copy in an encounter."""
    species, offsets = encounter[3], encounter[4]
    for o in offsets:
        yield o if isinstance(o, tuple) else (o, species)


def verify(rom_path):
    with open(rom_path, "rb") as f:
        data = f.read()
    bad = total = 0
    for enc in ENCOUNTERS:
        for off, species in iter_offsets(enc):
            total += 1
            got = struct.unpack_from("<H", data, off)[0]
            if got != species:
                bad += 1
                print(f"MISMATCH {enc[0]}: 0x{off:08X} has {got}, expected {species}")
    print(f"{len(ENCOUNTERS)} encounters, {total} offsets, {bad} mismatches")
    return bad == 0


def make_test_rom(rom_path, out_path, species=129, kinds=None):
    """Copy of the ROM where every encounter in the table becomes `species` (default Magikarp).
    Encounters that already are that species get Bidoof (399) so they still show a change."""
    import os
    if os.path.abspath(out_path) == os.path.abspath(rom_path):
        raise ValueError("Output must be a new file; the original ROM is never overwritten.")
    with open(rom_path, "rb") as f:
        buf = bytearray(f.read())
    n = 0
    for enc in ENCOUNTERS:
        name, kind, orig = enc[0], enc[1], enc[3]
        if kinds and kind not in kinds:
            continue
        new = 399 if orig == species else species
        for off, old in iter_offsets(enc):
            if struct.unpack_from("<H", buf, off)[0] != old:
                raise ValueError(f"{name}: 0x{off:08X} doesn't hold {old} - wrong ROM?")
            struct.pack_into("<H", buf, off, new)
            n += 1
    with open(out_path, "wb") as f:
        f.write(buf)
    print(f"Wrote {out_path}: {n} offsets changed")


if __name__ == "__main__":
    import argparse
    ap = argparse.ArgumentParser(description="Check the encounter table, or build a test ROM.")
    ap.add_argument("rom")
    ap.add_argument("--test-rom", metavar="OUT",
                    help="write a copy where every encounter is Magikarp (Magikarp gift -> Bidoof)")
    ap.add_argument("--kinds", help="limit --test-rom to these kinds, e.g. legendary,starter")
    args = ap.parse_args()
    if args.test_rom:
        make_test_rom(args.rom, args.test_rom,
                      kinds=set(args.kinds.split(",")) if args.kinds else None)
        sys.exit(0)
    sys.exit(0 if verify(args.rom) else 1)
