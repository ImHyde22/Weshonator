// Boundless Black 2 randomizer: items on the ground, hidden items, what people give, TMs, Mega Stones and shops.
// Hidden items: var 0x8000 = item, 0x8001 = amount, 0x8002 = flag, std 0x0AFB. People who give items with their own words:
// 0x8000-0x8005 (item, amount, flag, texts), cmd 0xCC, std 0x0AF0. Left alone: std 0x277E and 0x2928 (lists, not one gift each).
// Mega Stones (also G / Z stones) are like TMs: one shuffled pool everywhere, never made up by "Random".
// Item balls are scripts in a/0/5/6 (most in file 1240, the rest in the maps' own scripts): "set var 0x800C = item, set var
// 0x800D = amount", then call the pick-up script (04 00 = call, or std 0x1CE8). People who give an item: "var 0x8000 = item,
// var 0x8001 = amount", then a give std (1C 00 …); only their TMs change. Shops are a/2/8/2 (one file per shop): the game's own
// shops 0-31 are plain item lists (normal prices); the hack's shops (80-102) end the list with FFFF, then a u32 price per item.
// TMs always stay TMs and HMs stay where they are: every TM on the ground, from people and in the TM shops is one pool, shuffled
// (each TM moves somewhere else, none is lost). The original game's TM shops (Poké Mart side counters, picked per town by the
// game's code, so no script names them) are still used: Calm Mind, Hail, Sunny Day and Flash are sold there and nowhere else. Shops that only sell the basics (Poké Balls, Potions, Repels…) stay.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

static partial class Bb2Randomizer
{
    static readonly string[] BasicShopItems = { "Poké Ball", "Great Ball", "Ultra Ball", "Potion", "Super Potion", "Hyper Potion", "Max Potion",
        "Full Restore", "Revive", "Antidote", "Parlyz Heal", "Awakening", "Burn Heal", "Ice Heal", "Full Heal", "Escape Rope", "Repel",
        "Super Repel", "Max Repel", "Poké Doll", "Poké Toy", "Greet Mail", "Favored Mail", "RSVP Mail", "Thanks Mail", "Inquiry Mail",
        "Like Mail", "Reply Mail" };
    static readonly string[] EvolutionItems = { "Fire Stone", "Water Stone", "Thunderstone", "Leaf Stone", "Moon Stone", "Sun Stone", "Shiny Stone",
        "Dusk Stone", "Dawn Stone", "Ice Stone", "Oval Stone", "King's Rock", "Metal Coat", "Dragon Scale", "Up-Grade", "Dubious Disc", "Protector",
        "Electirizer", "Magmarizer", "Reaper Cloth", "Prism Scale", "DeepSeaTooth", "DeepSeaScale", "Razor Claw", "Razor Fang", "Sachet",
        "Whipped Dream", "Tart Apple", "Sweet Apple", "Syrupy Apple", "Cracked Pot", "Unremarkable Cup", "Strawberry Sweet", "Metal Alloy",
        "Auspicious Armor", "Malicious Armor", "Black Augurite", "Peat Block", "Gimmighoul Coin", "Galarica Cuff", "Galarica Wreath", "Linking Cord" };
    static readonly string[] XItems = { "X Attack", "X Defend", "X Speed", "X Special", "X Sp. Def", "X Accuracy", "Dire Hit", "Guard Spec." };
    static readonly string[] OverpoweredShopItems = { "Rare Candy", "Master Ball", "Leftovers", "PP Up", "PP Max", "Lucky Egg" };

    class Shop { public int Nr, PriceAt = -1; public List<int> Slots = new List<int>(); public bool Hack; }

    // the shops' names in the spoiler log (the Pokédex's Shops tab unlocks a shop once you've been to the place its name starts with):
    // 0-31 as Universal Pokemon Randomizer ZX names Black 2's; the hack's own (80-102) by their town where a script opens them
    // directly (cmd 0x149), else by what they sell in the original game
    static readonly string[] ShopNames = { "Primary 0 Badges", "Primary 1 Badges", "Primary 3 Badges", "Primary 5 Badges", "Primary 7 Badges",
        "Primary 8 Badges", "Accumula Secondary", "Striaton Secondary (TMs)", "Nacrene Secondary", "Castelia Secondary", "Nimbasa Secondary (TMs)",
        "Driftveil Secondary", "Mistralton Secondary (TMs)", "Icirrus Secondary", "Opelucid Secondary", "Victory Road Secondary",
        "Pokémon League Secondary", "Lacunosa Secondary (TMs)", "Undella Secondary", "Black City/White Forest Secondary",
        "Nacrene/Shopping Mall 9 X Items", "Driftveil Herb Salesman", "Driftveil Incense Salesman", "Shopping Mall 9 F1", "Shopping Mall 9 TMs",
        "Shopping Mall 9 F2", "Shopping Mall 9 F3 Left", "Aspertia Secondary", "Virbank Secondary", "Humilau Secondary", "Floccesy Secondary",
        "Lentimas Secondary" };
    static readonly Dictionary<int, string> HackShopNames = new Dictionary<int, string> {
        { 80, "Driftveil Mints & Ability items" }, { 81, "Icirrus Medicine" }, { 82, "Basic goods" }, { 83, "Route 10 Battle items" },
        { 84, "Vitamins" }, { 85, "TM shop (the hack's)" }, { 86, "Evolution items" }, { 87, "Herbs" }, { 88, "Mega Stones (Abomasite…)" },
        { 89, "Snacks & supplies" }, { 90, "Driftveil Ball counter" }, { 91, "Ball counter (Heal / Net Ball)" }, { 92, "Driftveil Ball counter 2" },
        { 93, "Ball counter 2 (Heal / Net Ball)" }, { 94, "Shopping Mall 9 Ball counter" }, { 95, "PWT Ball counter" },
        { 96, "PWT Kalos Mega Stones" }, { 97, "Advanced supplies" }, { 98, "Memories" }, { 99, "Ball counter (Nest / Dusk / Quick Ball)" },
        { 100, "G-Stones (Orbeetlite G…)" }, { 101, "Vitamins & EV berries" }, { 102, "Held battle items" } };
    internal static string ShopName(int nr)
    {
        string n;
        return nr < ShopNames.Length ? ShopNames[nr] : HackShopNames.TryGetValue(nr, out n) ? n : "Shop " + nr;
    }

    // "Fair shop prices": Universal Pokemon Randomizer ZX's balanced prices for Black 2's items (item id: price / 10); items 1-638 are
    // the same in the hack. The hack's own items keep the price its shops ask for them.
    const string BalancedPrices =
        "1:300,2:120,3:60,4:20,5:50,6:100,7:100,8:100,9:100,10:100,11:100,12:20,13:100,14:30,15:100,16:20,17:30,18:10,19:25,20:25,21:25," +
        "22:20,23:300,24:250,25:120,26:70,27:60,28:150,29:400,30:40,31:60,32:70,33:80,34:40,35:110,36:45,37:280,38:300,39:450,40:1500," +
        "41:1800,42:45,43:10,44:1000,45:980,46:980,47:980,48:980,49:980,50:1000,51:980,52:980,53:2490,54:45,55:70,56:65,57:50,58:55,59:35," +
        "60:95,61:35,62:35,63:100,64:100,65:2,66:2,67:2,68:2,69:2,70:2,71:2,72:40,73:40,74:40,75:40,76:50,77:70,78:55,79:35,80:300,81:300," +
        "82:300,83:300,84:300,85:300,86:50,87:500,88:140,89:750,90:200,91:980,92:1000,93:500,94:50,95:20,96:20,97:20,98:20,99:500,100:500," +
        "101:500,102:500,103:800,104:500,105:500,106:1000,107:300,108:300,109:300,110:300,111:210,112:1000,116:100,117:100,118:100,119:100," +
        "134:15,135:1000,136:1000,137:5,138:5,139:5,140:5,141:5,142:5,143:5,144:5,145:5,146:5,147:5,148:5,149:20,150:25,151:10,152:25," +
        "153:25,154:300,155:5,156:20,157:50,158:50,159:10,160:10,161:10,162:10,163:10,164:50,165:50,166:50,167:50,168:50,169:50,170:50," +
        "171:50,172:50,173:50,174:50,175:50,176:50,177:50,178:50,179:50,180:50,181:50,182:50,183:50,184:100,185:100,186:100,187:100,188:100," +
        "189:100,190:100,191:100,192:100,193:100,194:100,195:100,196:100,197:100,198:100,199:100,200:100,201:100,202:100,203:100,204:100," +
        "205:100,206:100,207:100,208:100,209:100,210:100,211:100,212:100,213:300,214:100,215:300,216:600,217:450,218:100,219:100,220:1000," +
        "221:500,222:200,223:1500,224:100,225:20,226:300,227:300,228:20,229:20,230:300,231:1000,232:500,233:300,234:1000,235:300,236:10," +
        "237:200,238:200,239:200,240:200,241:200,242:200,243:200,244:200,245:200,246:200,247:200,248:200,249:200,250:200,251:200,252:300," +
        "253:600,254:200,255:300,256:1,257:1,258:50,259:20,260:10,261:10,262:10,263:10,264:10,265:150,266:200,267:200,268:600,269:150," +
        "270:1000,271:100,272:150,273:150,274:1,275:200,276:150,277:300,278:100,279:100,280:150,281:500,282:20,283:20,284:20,285:20,286:150," +
        "287:1000,288:150,289:300,290:300,291:300,292:300,293:300,294:300,295:50,296:150,297:1000,298:200,299:200,300:200,301:200,302:200," +
        "303:200,304:200,305:200,306:200,307:200,308:200,309:200,310:200,311:200,312:200,313:200,314:200,315:200,316:100,317:200,318:200," +
        "319:1500,320:100,321:300,322:300,323:300,324:300,325:300,326:500,327:500,328:1000,329:1000,330:1000,331:1000,332:1000,333:1000," +
        "334:2000,335:1000,336:1000,337:1000,338:2000,339:1000,340:1000,341:2000,342:2000,343:2000,344:1000,345:2000,346:1000,347:2000," +
        "348:1000,349:1000,350:1000,351:1000,352:2000,353:1000,354:1000,355:1000,356:1000,357:1000,358:1000,359:1000,360:2000,361:1000," +
        "362:1000,363:1000,364:2000,365:2000,366:1000,367:1000,368:1000,369:1000,370:1000,371:1000,372:1000,373:1000,374:1000,375:1000," +
        "376:1000,377:1000,378:1000,379:1000,380:1000,381:1000,382:1000,383:1000,384:1000,385:1000,386:1000,387:1000,388:1000,389:1000," +
        "390:1000,391:1000,392:1000,393:1000,394:1000,395:2000,396:1000,397:1000,398:1000,399:1000,400:1000,401:1000,402:1000,403:1000," +
        "404:1000,405:1000,406:1000,407:1000,408:1000,409:1000,410:1000,411:1000,412:1000,413:1000,414:1000,415:1000,416:1000,417:1000," +
        "418:1000,419:1000,485:2,486:2,487:2,488:2,489:2,490:2,491:2,492:30,493:30,494:30,495:30,496:30,497:30,498:30,499:30,504:1500," +
        "537:300,538:1000,539:100,540:600,541:100,542:100,543:100,544:200,545:100,546:100,547:100,548:100,549:100,550:100,551:100,552:100," +
        "553:100,554:100,555:100,556:100,557:100,558:100,559:100,560:100,561:100,562:100,563:100,564:100,565:300,566:300,567:300,568:300," +
        "569:300,570:300,571:20,572:500,573:500,575:20,576:100,577:100,591:45,618:1000,619:1000,620:1000";

    static string Items(byte[] rom, Nds nds, Func<string, string> str, Func<string, bool, bool> flag, string[] items, List<object[]> tms,
                        Random rng, Dictionary<int, byte[]> writes, StringBuilder log)
    {
        string mode = str("fieldItemsMod") ?? "UNCHANGED", shopMode = str("shopItemsMod") ?? "UNCHANGED";
        if (mode == "UNCHANGED" && shopMode == "UNCHANGED") return null;
        int[] data = nds.NarcMembers("a/0/2/4"), scripts = nds.NarcMembers("a/0/5/6");
        // item data (36 bytes): price u16; u16 at 8: bits 7-10 bag pocket (0 items, 1 medicine, 2 TMs, 3 berries, 4 key items)
        Func<int, bool> known = i => i > 0 && i < items.Length && i < data.Length / 2 && items[i] != "" && items[i] != "???" &&
                                     Enumerable.Range(data[2 * i], 36).Any(k => k < data[2 * i + 1] && rom[k] != 0);
        Func<int, int> pocket = i => (BitConverter.ToUInt16(rom, data[2 * i] + 8) >> 7) & 0xF;
        Func<int, int> heldEffect = i => rom[data[2 * i] + 2];
        Func<int, int> price = i => BitConverter.ToUInt16(rom, data[2 * i]) * 10;                  // stored as a tenth of the price
        Func<int, bool> bad = i =>
        {
            string nm = items[i];
            if (nm.EndsWith(" Mail") || nm.StartsWith("BridgeMail") || nm.EndsWith(" Mulch") || nm.EndsWith(" Shard") || nm.EndsWith(" Flute") ||
                nm == "Honey" || nm.StartsWith("Shoal ") || nm == "Red Scarf" || nm == "Blue Scarf" || nm == "Pink Scarf" || nm == "Green Scarf" ||
                nm == "Yellow Scarf" || nm.StartsWith("Data Card") || nm == "Dropped Item" || nm == "Poké Doll" || nm == "Fluffy Tail") return true;
            return pocket(i) == 3 && heldEffect(i) == 0;                       // berries that do nothing in battle
        };
        Func<int, int> tmNr = i => { int nr; return items[i].StartsWith("TM") && int.TryParse(items[i].Substring(2), out nr) ? nr : 0; };
        Func<int, bool> isTm = i => known(i) && pocket(i) == 2 && tmNr(i) >= 1;                       // TM01-95 and the hack's TM96+
        Func<string, int> byName = nm => Array.IndexOf(items, nm);
        Func<int, int> itemAt = at => BitConverter.ToUInt16(rom, at);
        List<string> said = new List<string>();

        // Mega Stones (and the hack's G / Z stones): like TMs, only ever shuffled – each kind becomes another kind everywhere it is
        System.Text.RegularExpressions.Regex megaName = new System.Text.RegularExpressions.Regex(@"(ite( [XYZG])?|ium Z)$");
        Func<int, bool> isMega = i => known(i) && pocket(i) == 0 && items[i] != "Eviolite" && items[i] != "Black Augurite" && megaName.IsMatch(items[i]);
        // a set var: 28 00 (value) or 2A 00 (value or var), then the var's two bytes
        Func<int, int, bool> setVar = (k, v) => (rom[k] == 0x28 || rom[k] == 0x2A) && rom[k + 1] == 0 && rom[k + 2] == v && rom[k + 3] == 0x80;

        // ---- where the items are
        List<int> ground = new List<int>(), gifts = new List<int>();
        List<int> hidden = new List<int>(), given = new List<int>();         // hidden items; other items people give (not TMs)
        for (int f = 0; f < scripts.Length / 2; f++)
        {
            int s = scripts[2 * f], e = scripts[2 * f + 1];
            for (int k = s; k + 16 <= e; k++)
            {
                if (rom[k] != 0x28 && rom[k] != 0x2A) continue;
                int room = e - k, it0 = itemAt(k + 4);
                Func<bool> keepF = () => !known(it0) || pocket(it0) == 4 || (pocket(it0) == 2 && !isTm(it0)) || items[it0] == "Inf. Rare Candy";   // key items, HMs and the hack's Inf. Rare Candy stay
                // a hidden item: var 0x8000 = item, 0x8001 = amount, 0x8002 = its flag, then std 0x0AFB
                if (room >= 22 && setVar(k, 0) && setVar(k + 6, 1) && setVar(k + 12, 2) && rom[k + 18] == 0x1C && rom[k + 19] == 0 &&
                    rom[k + 20] == 0xFB && rom[k + 21] == 0x0A && !keepF() && !isTm(it0))
                    hidden.Add(k + 4);
                // a person gives an item with their own words: 0x8000 = item, 0x8001 = amount, 0x8002-0x8005, cmd 0xCC, then std 0x0AF0
                // (TM35, TM42-45, TM49, TM57, TM94, Destiny Knot…)
                bool talk = room >= 44 && setVar(k, 0) && setVar(k + 6, 1) && setVar(k + 12, 2) && setVar(k + 18, 3) && setVar(k + 24, 4) &&
                            setVar(k + 30, 5) && rom[k + 36] == 0xCC && rom[k + 37] == 0 && rom[k + 40] == 0x1C && rom[k + 41] == 0 &&
                            rom[k + 42] == 0xF0 && rom[k + 43] == 0x0A;
                // or the usual way: var 0x8000 = item, var 0x8001 = amount, then a give std (0x0AF1, 0x0AF2, 0x0AF5, 0x0AF6, 0x0AF7, 0x0AFE)
                bool give = rom[k] == 0x2A && rom[k + 1] == 0 && rom[k + 2] == 0 && rom[k + 3] == 0x80 &&
                            rom[k + 6] == 0x2A && rom[k + 7] == 0 && rom[k + 8] == 1 && rom[k + 9] == 0x80 &&
                            rom[k + 12] == 0x1C && rom[k + 13] == 0 && rom[k + 15] == 0x0A;
                if ((talk || give) && isTm(it0)) gifts.Add(k + 4);
                else if ((talk || (give && new[] { 0xF1, 0xF2, 0xF5, 0xF6, 0xF7, 0xFE }.Contains(rom[k + 14]))) && !keepF()) given.Add(k + 4);
                if (rom[k] == 0x28 && rom[k + 1] == 0 && rom[k + 2] == 0x0C && rom[k + 3] == 0x80 &&
                    rom[k + 6] == 0x28 && rom[k + 7] == 0 && rom[k + 8] == 0x0D && rom[k + 9] == 0x80)
                {
                    bool call = rom[k + 12] == 0x04 && rom[k + 13] == 0;
                    bool std = rom[k + 12] == 0x1C && rom[k + 13] == 0 && rom[k + 14] == 0xE8 && rom[k + 15] == 0x1C;
                    if (call || std) ground.Add(k + 4);
                }
            }
        }
        if (ground.Count < 100) return "items unchanged (item balls not found)";

        List<Shop> shops = new List<Shop>();
        try
        {
            int[] sh = nds.NarcMembers("a/2/8/2");
            for (int f = 0; f < sh.Length / 2; f++)
            {
                int s = sh[2 * f], e = sh[2 * f + 1];
                Shop shop = new Shop { Nr = f };
                int k = s;
                for (; k + 2 <= e; k += 2)
                {
                    int v = itemAt(k);
                    if (v == 0xFFFF) { shop.Hack = true; break; }
                    shop.Slots.Add(k);
                }
                if (shop.Hack)
                {   // the prices follow at the next 4-byte boundary (from the file's start)
                    int at = s + ((k + 2 - s + 3) & ~3);
                    if (at + 4 * shop.Slots.Count > e) continue;
                    shop.PriceAt = at;
                }
                if (shop.Slots.Count == 0 || shop.Slots.Any(at => !known(itemAt(at)))) continue;
                shops.Add(shop);
            }
        }
        catch (Exception) { shops.Clear(); }
        Func<Shop, int, int> shopPrice = (sh, k) => sh.PriceAt < 0 ? 0 : (int)BitConverter.ToUInt32(rom, sh.PriceAt + 4 * k);
        HashSet<int> basic = new HashSet<int>(BasicShopItems.Select(byName).Where(i => i > 0));
        Func<Shop, bool> tmShop = sh => sh.Slots.All(at => isTm(itemAt(at)));
        Func<Shop, bool> basicShop = sh => sh.Slots.All(at => basic.Contains(itemAt(at)));
        bool doShops = shopMode != "UNCHANGED" && shops.Count > 0;

        // ---- TMs: one shuffled pool (ground, people, every TM shop)
        Dictionary<int, int> now = new Dictionary<int, int>();            // item offset -> new item
        List<int> tmSlots = new List<int>();
        if (mode != "UNCHANGED") { tmSlots.AddRange(ground.Where(at => isTm(itemAt(at)))); tmSlots.AddRange(gifts); }
        if (doShops)
            foreach (Shop sh in shops.Where(tmShop)) tmSlots.AddRange(sh.Slots);
        // each kind of TM becomes another kind everywhere it is (a TM sold in two shops stays sold in two shops)
        List<int> tmKinds = tmSlots.Select(itemAt).Distinct().OrderBy(x => x).ToList();
        List<int> tmTo = tmKinds.OrderBy(x => rng.Next()).ToList();
        Dictionary<int, int> tmMap = new Dictionary<int, int>();
        for (int k = 0; k < tmKinds.Count; k++) tmMap[tmKinds[k]] = tmTo[k];
        foreach (int at in tmSlots) now[at] = tmMap[itemAt(at)];
        if (tmKinds.Count > 0) said.Add(tmKinds.Count + " TMs shuffled");

        // ---- Mega Stones: the same, one pool (on the ground, hidden, from people, in the shops that get random items) – none are
        // made up or lost, they're only moved
        List<int> megaSlots = new List<int>();
        if (mode != "UNCHANGED") megaSlots.AddRange(ground.Concat(hidden).Concat(given).Where(at => isMega(itemAt(at))));
        if (doShops)
            foreach (Shop sh in shops.Where(sh => !tmShop(sh) && !basicShop(sh))) megaSlots.AddRange(sh.Slots.Where(at => isMega(itemAt(at))));
        HashSet<int> megaSet = new HashSet<int>(megaSlots);
        List<int> megaKinds = megaSlots.Select(itemAt).Distinct().OrderBy(x => x).ToList();
        List<int> megaTo = megaKinds.OrderBy(x => rng.Next()).ToList();
        Dictionary<int, int> megaMap = new Dictionary<int, int>();
        for (int k = 0; k < megaKinds.Count; k++) megaMap[megaKinds[k]] = megaTo[k];
        foreach (int at in megaSlots) now[at] = megaMap[itemAt(at)];
        if (megaKinds.Count > 0) said.Add(megaKinds.Count + " Mega Stones shuffled");

        // ---- items on the ground, hidden items and what people give (not TMs, Mega Stones, key items or HMs)
        if (mode != "UNCHANGED")
        {
            bool noBad = flag("banBadRandomFieldItems", true);
            List<int> pool = Enumerable.Range(1, items.Length - 1).Where(i => known(i) && (pocket(i) == 0 || pocket(i) == 1 || pocket(i) == 3) && !isMega(i) && items[i] != "Inf. Rare Candy" &&
                                                                       !(noBad && bad(i))).ToList();
            List<int> normal = ground.Concat(hidden).Concat(given).Where(at => known(itemAt(at)) && pocket(itemAt(at)) != 4 && pocket(itemAt(at)) != 2 &&
                                                                         !megaSet.Contains(at) && items[itemAt(at)] != "Inf. Rare Candy").ToList();
            if (pool.Count >= 50)
            {
                if (mode == "SHUFFLE")
                {
                    List<int> got = normal.Select(itemAt).OrderBy(x => rng.Next()).ToList();
                    for (int k = 0; k < normal.Count; k++)
                        now[normal[k]] = noBad && bad(got[k]) ? pool[rng.Next(pool.Count)] : got[k];
                }
                else
                {
                    List<int> bag = new List<int>();
                    foreach (int at in normal)
                    {
                        int pick;
                        if (mode == "RANDOM_EVEN") { if (bag.Count == 0) bag.AddRange(pool); pick = bag[rng.Next(bag.Count)]; bag.Remove(pick); }
                        else pick = pool[rng.Next(pool.Count)];
                        now[at] = pick;
                    }
                }
                said.Add(normal.Count(at => now.ContainsKey(at) && now[at] != itemAt(at)) + " items on the ground, hidden and from people changed");
            }
        }

        // ---- shops: the ones that sell more than the basics and aren't TM shops
        Dictionary<int, int> newPrice = new Dictionary<int, int>();       // price offset -> price
        List<Shop> special = doShops ? shops.Where(sh => !tmShop(sh) && !basicShop(sh)).ToList() : new List<Shop>();
        if (special.Count > 0)
        {
            bool noBad = flag("banBadRandomShopItems", true), noBasic = flag("banRegularShopItems", true), noOp = flag("banOPShopItems", true);
            bool fair = flag("balanceShopPrices", true);
            Dictionary<int, int> balanced = new Dictionary<int, int>();
            foreach (string kv in BalancedPrices.Split(','))
            {
                string[] p2 = kv.Split(':');
                balanced[int.Parse(p2[0])] = int.Parse(p2[1]) * 10;
            }
            HashSet<int> op = new HashSet<int>(OverpoweredShopItems.Select(byName).Where(i => i > 0));
            // what each item costs: its price in one of the hack's shops, else its normal price
            Dictionary<int, int> cost = new Dictionary<int, int>();
            foreach (Shop sh in shops)
                for (int k = 0; k < sh.Slots.Count; k++)
                {
                    int p = shopPrice(sh, k), it = itemAt(sh.Slots[k]);
                    if (p > 0 && !cost.ContainsKey(it)) cost[it] = p;
                }
            // fair prices: else UPR's balanced price (berries ₽200-1,000 instead of ₽20)
            // (at least ₽100: Apricorns are ₽20 in both; an item without any price stays unsold)
            Func<int, int> fairPrice = i => { int p = balanced.ContainsKey(i) ? balanced[i] : price(i); return p > 0 ? Math.Max(100, p) : 0; };
            Func<int, int> costOf = i => cost.ContainsKey(i) ? cost[i] : fair ? fairPrice(i) : price(i);
            Func<int, bool> sellable = i => known(i) && (pocket(i) == 0 || pocket(i) == 1 || pocket(i) == 3) && costOf(i) > 0 && !isMega(i) &&
                                            !(noBad && bad(i)) && !(noBasic && basic.Contains(i)) && !(noOp && op.Contains(i));
            List<int> pool = Enumerable.Range(1, items.Length - 1).Where(sellable).ToList();
            // an item fits a slot if the shop can price it: the original game's shops always charge the item's normal price, so they
            // don't get items the hack sells for much more (Ability Patch: ₽100,000 in its shop, ₽20 normally) or that have no price
            // With fair prices the item's own price is set to what it costs (below), so any item fits.
            Func<Shop, int, bool> fits = (sh, i) => sh.Hack || fair || (price(i) > 0 && price(i) * 2 >= costOf(i));
            if (pool.Count >= 30)
            {
                Dictionary<Shop, List<int>> got = special.ToDictionary(sh => sh, sh => new List<int>());
                List<int> bag;
                if (shopMode == "SHUFFLE")
                    bag = special.SelectMany(sh => sh.Slots.Select(itemAt)).Where(i => !(noBad && bad(i)) && !isMega(i)).Distinct().OrderBy(x => rng.Next()).ToList();
                else bag = new List<int>();
                // the hack's shops first: some items (Mega Stones…) only have a price there
                foreach (Shop sh in special.OrderBy(sh => sh.Hack ? 0 : 1).ThenBy(x => rng.Next()))
                    foreach (int at in sh.Slots)
                    {
                        if (megaSet.Contains(at)) { got[sh].Add(now[at]); continue; }      // a Mega Stone: shuffled above
                        int pick = -1;
                        for (int k = 0; k < bag.Count; k++)
                            if (fits(sh, bag[k]) && !got[sh].Contains(bag[k])) { pick = bag[k]; bag.RemoveAt(k); break; }
                        if (pick < 0)
                        {
                            List<int> can = pool.Where(i => fits(sh, i) && !got[sh].Contains(i)).ToList();
                            pick = can.Count > 0 ? can[rng.Next(can.Count)] : itemAt(at);
                        }
                        got[sh].Add(pick);
                    }
                // guarantees: every evolution item / X item is sold somewhere
                List<int> sure = new List<int>();
                if (flag("guaranteeEvolutionItems", false)) sure.AddRange(EvolutionItems.Select(byName).Where(i => i > 0 && known(i) && costOf(i) > 0));
                if (flag("guaranteeXItems", false)) sure.AddRange(XItems.Select(byName).Where(i => i > 0 && known(i) && costOf(i) > 0));
                HashSet<int> sureSet = new HashSet<int>(sure);
                foreach (int need in sure.OrderBy(x => rng.Next()))
                {
                    if (got.Values.Any(l => l.Contains(need))) continue;
                    List<Tuple<Shop, int>> free = special.Where(sh => fits(sh, need) && !got[sh].Contains(need))
                        .SelectMany(sh => Enumerable.Range(0, got[sh].Count).Where(k => !sureSet.Contains(got[sh][k]) && !megaSet.Contains(sh.Slots[k])).Select(k => Tuple.Create(sh, k))).ToList();
                    if (free.Count == 0) continue;
                    Tuple<Shop, int> t = free[rng.Next(free.Count)];
                    got[t.Item1][t.Item2] = need;
                }
                int shopChanged = 0;
                Dictionary<int, int> itemPrice = new Dictionary<int, int>();
                foreach (Shop sh in special)
                    for (int k = 0; k < sh.Slots.Count; k++)
                    {
                        int it = got[sh][k];
                        if (it != itemAt(sh.Slots[k])) { now[sh.Slots[k]] = it; shopChanged++; }
                        if (sh.PriceAt >= 0 && costOf(it) != shopPrice(sh, k)) newPrice[sh.PriceAt + 4 * k] = costOf(it);
                        // the original game's shops charge the item's own price: with fair prices it becomes what the item costs
                        // (its selling price, half of it, follows)
                        if (fair && sh.PriceAt < 0 && price(it) != costOf(it)) itemPrice[it] = Math.Min(65535, costOf(it) / 10);
                    }
                foreach (KeyValuePair<int, int> kv in itemPrice)
                    Put(rom, writes, data[2 * kv.Key], new[] { (byte)kv.Value, (byte)(kv.Value >> 8) });
                if (itemPrice.Count > 0) said.Add(itemPrice.Count + " item prices made fair");
                said.Add(shopChanged + " shop items changed");
            }
        }

        // ---- write and log
        Func<int, string> where = at =>
        {
            Shop sh = shops.FirstOrDefault(x => x.Slots.Contains(at));
            if (sh != null) return ShopName(sh.Nr);
            return gifts.Contains(at) || given.Contains(at) ? "from someone" : hidden.Contains(at) ? "hidden" : "on the ground";
        };
        Dictionary<int, int> olds = now.Keys.ToDictionary(at => at, itemAt);
        foreach (KeyValuePair<int, int> kv in now)
            if (olds[kv.Key] != kv.Value) Put(rom, writes, kv.Key, new[] { (byte)kv.Value, (byte)(kv.Value >> 8) });
        foreach (KeyValuePair<int, int> kv in newPrice) Put(rom, writes, kv.Key, BitConverter.GetBytes((uint)kv.Value));
        List<KeyValuePair<int, int>> moved = now.Where(kv => olds[kv.Key] != kv.Value).OrderBy(kv => kv.Key).ToList();
        if (moved.Count > 0)
        {
            log.Append("\r\n--TMs (on the ground, from people, in shops)--\r\n");
            foreach (KeyValuePair<int, int> kv in moved.Where(kv => isTm(kv.Value)))
                log.Append(where(kv.Key)).Append(": ").Append(items[olds[kv.Key]]).Append(" → ").Append(items[kv.Value]).Append("\r\n");
            if (moved.Any(kv => megaSet.Contains(kv.Key)))
            {
                log.Append("\r\n--Mega Stones (on the ground, hidden, from people, in shops)--\r\n");
                foreach (KeyValuePair<int, int> kv in moved.Where(kv => megaSet.Contains(kv.Key)))
                    log.Append(where(kv.Key)).Append(": ").Append(items[olds[kv.Key]]).Append(" → ").Append(items[kv.Value]).Append("\r\n");
            }
            log.Append("\r\n--Items (on the ground, hidden, from people)--\r\n");
            foreach (KeyValuePair<int, int> kv in moved.Where(kv => !isTm(kv.Value) && !megaSet.Contains(kv.Key) && !shops.Any(x => x.Slots.Contains(kv.Key))))
                log.Append(where(kv.Key)).Append(": ").Append(items[olds[kv.Key]]).Append(" → ").Append(items[kv.Value]).Append("\r\n");
        }
        if (special.Count > 0 && said.Any(x => x.EndsWith("shop items changed")))
        {
            // as UPR writes it (the Pokédex's Shops tab reads it): the shop's name, then "- item" lines
            log.Append("\r\n--Shops--\r\n");
            foreach (Shop sh in shops.Where(sh => !basicShop(sh)))
            {
                log.Append(ShopName(sh.Nr)).Append("\r\n");
                foreach (int at in sh.Slots) log.Append("- ").Append(items[itemAt(at)]).Append("\r\n");
                log.Append("\r\n");
            }
        }
        return said.Count > 0 ? string.Join(", ", said) : null;
    }
}
