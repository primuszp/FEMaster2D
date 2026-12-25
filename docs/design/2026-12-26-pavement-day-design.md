# Pályaszerkezet egy napja: besugárzás és tengelysorozatok – terv

Állapot: jóváhagyva; mindhárom szakasz elkészült.

## Cél

1. Látszódjon, hogyan melegszik fel és hűl le a szerkezet egy napon belül a levegő, a napsugárzás és a szél hatására, végeselemmel.
2. Eltérő terhelésű tengelyek haladjanak át egymás után, valódi távolsággal és sebességgel, és látszódjon, mit okoznak együtt.
3. A kettő együtt: mikor (melyik órában) és mely járművek okozzák a kárt.

A program általános marad: a hőátadás bármely alkatrészre megadható, a járművek és a „napos nap" csak erre épülő segédek.

## Amit a próbaszámítások mutattak

Eldobható próbakóddal, a `pavement-year` minta szerkezetén (20 cm aszfalt). Az anyag- és időjárási adatok egy része feltételezett.

**Hő** (levegő 17–33 °C, besugárzás csúcsa 900 W/m², elnyelés 0,9, hőátadás 15 W/m²K):

| Mélység | Legmelegebb | Mikor | Leghidegebb |
|---|---|---|---|
| felszín | 54,6 °C | 14:10 | 21,0 °C |
| 5 cm | 48,6 °C | 15:40 | 24,7 °C |
| 10 cm | 44,3 °C | 17:00 | 27,6 °C |
| 20 cm | 39,0 °C | 19:40 | 31,0 °C |

- 30%-os besugárzással a felszín csak 35 °C: a besugárzás nélkülözhetetlen bemenet.
- A sugárzásos hőleadás egyenessel közelítve minden csúcsértékben 1 °C-on belül marad, így a gyors lineáris megoldó elég.

**Tengelysorozat** (kormányzott 0,6 – hajtott 1,0 – hármas 0,7; hármason belül 1,3 m; 60 km/h). Nyúlás az aszfalt alján, mikrostrain, 10 °C-on:

| Tengely | Hosszirány: egyedül → sorban | Keresztirány: egyedül → sorban |
|---|---|---|
| kormányzott | 40,9 → 40,1 | 44,1 → 44,3 |
| hajtott | 68,1 → 67,6 | 73,5 → 74,8 |
| hármas 1. | 47,7 → 40,4 | 51,5 → 57,8 |
| hármas 2. | 47,7 → 36,9 | 51,5 → 63,7 |
| hármas 3. | 47,7 → 39,8 | 51,5 → 61,3 |

- A közeli tengelyek hosszirányban enyhítik, keresztirányban erősítik egymást. A középső +24%-a k2 = 5 mellett közel háromszoros fáradási kár.
- A mozgó kerék keresztirányú nyúlása 7–11%-kal nagyobb, mint a mostani, egy helyben álló impulzusé.
- Az eljárás hőmérsékletenként egy, legfeljebb 1 másodperces futás; utána egy jármű néhány ezredmásodperc.

**Maradó süllyedés** 35 °C-on, a szabványos kerékhez (1,0) képest:

| Eset | Süllyedés |
|---|---|
| 0,6-os / 0,7-es / 1,3-as kerék | 0,09 / 0,22 / 2,5 |
| 0,6 majd 1,3, illetve fordítva | 2,54 / 2,50 |
| két 1,0-s kerék 1,3 m-re / 100 m-re | 1,52 / 1,89 |
| a teljes tehergépkocsi; tengelyei külön összeadva | 1,16; 1,74 |

- A túlterhelt tengely számít a legtöbbet; a sorrend itt csak 1–2%.
- A közeli tengelyeket nem szabad külön összeadni: együtt kell őket futtatni.

## Megoldások és a választás

**Hő**
- *Választott:* hőátadás a peremen, `q = h (T_környezet – T)`, ahol a környezeti hőmérséklet időgörbét követhet, h pedig állandó (egy napon belül egyféle szél). A besugárzás és az égbolt felé kisugárzás egyenértékű környezeti hőmérsékletté számolható: `T_e = (h_c T_levegő + h_r T_égbolt + elnyelés · besugárzás) / (h_c + h_r)`. Egyetlen új peremfeltétel, minden feladattípusban.
- *Elvetve:* negyedik hatványos sugárzás iterációval: lassabb, a haszna itt 1 °C alatt van.
- *Már van:* mért felszíni hőmérséklet görbéje. Megmarad.

**Tengelyek**
- *Választott:* két külön út.
  - Fáradás: egy ráhelyezett kerék válasza minden távolságban és időben, ebből szuperpozícióval a mozgó járművek. Lineáris viszkoelasztikus anyagra ez az elv pontos.
  - Nyomvály: nem lineáris, ezért a jármű tengelyei egymás utáni impulzusként futnak a képlékeny modellen.
- *Elvetve:* teljes 3D modell mozgó kerékkel: más program lenne, állapotonként várhatóan nagyságrendekkel lassabb.
- *Elvetve:* csak egymás utáni impulzusok a fáradásra is: nem látja a közeledő kerék és a szomszéd tengely hatását.

## Szakaszok

### 1. Napi felmelegedés
- Új peremfeltétel: *Heat exchange* (eszköz: *Air*; hőátadási tényező, környezeti hőmérséklet, időgörbe), rajzolás, mentés, visszavonás.
- *Weather of a day…* segéd a perem ablakában: levegő minimuma és maximuma, napkelte, napnyugta, besugárzás csúcsa, elnyelés, szél. Mért, óránkénti adat beilleszthető.
- A nap addig ismétlődik, amíg az egymást követő napok azonosak.
- Eredmény: hőmérséklet színezve az időcsúszkával, és új ábra: hőmérséklet a mélységben több órában.
- Elfogadás: elméleti megoldás hőátadással fűtött féltérre 1%-on belül; állandó állapot fala pontosan; energiamérleg; mindhárom feladattípus, három- és hatcsomópontos elemek.

### 2. Járművek és fáradás
- Járműtábla: név, darab naponta, tengelyek távolsága és kerékterhelése, sebesség, iker kerék távolsága. Kész minták, szerkeszthetők.
- Nehezebb kerék: azonos nyomás, nagyobb felület. Kerékméretenként egy futás.
- Nyúlás hossz- és keresztirányban az idő függvényében; minden csúcs az előtte lévő visszaeséssel számít (rainflow), majd Miner-összegzés.
- Elfogadás: rugalmas esetben ismert összegzés; igen távoli tengelyek = külön tengelyek; igen lassú kerék = álló terhelés; egyetlen kerék = a mostani eredmény a fenti eltéréssel.

### 3. A nap összegzése
- A nap 24 órája, óránként saját hőmérsékleti profillal és a járművek napi eloszlásával.
- Nyomvály: járművenként egy sorozat a képlékeny modellen, a nyomvály 90 %-át adó órákra, a többire a legnagyobb kerékéből becsülve; a darabszám hatása a meglévő b kitevővel.
- Eredmény: kár óránként és járműfajtánként, egy túlterhelt jármű hány szabványossal ér fel, melyik órában érdemes korlátozni.
- Végül ugyanez a felszíni hőmérleg és járműtábla az éves számításba is bekerül.

## Korlátok

- A nyomvályhoz a folyási küszöb (nem a törőszilárdság) kell: súrlódási szöggel az aszfalt a kerék alatt melegben sem folyik, és rossz órák jönnek ki.
- A nyomvályúnál a kerék egy helyben nyom, ezért a gördülés irányt váltó nyírása és a szomszéd tengely oldalhatása kimarad.
- Nincs eső, párolgás, árnyék, felhőváltozás (hacsak nem mért adatból), öregedés.
- A napi hőmozgás saját feszültsége és a hidegrepedés külön lépés lenne; a hőtágulás a programban ehhez megvan.
- A hőátadási és elnyelési értékek irodalmi ellenőrzése az 1. szakasz része; a fentiek szokásos nagyságrendű feltevések.
