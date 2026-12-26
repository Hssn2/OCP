# Mouse protokolleri

OCP'nin mouse'larla konuşurken kullandığı komutların tamamı. Başka bir projenin sayfasına ihtiyaç kalmasın diye burada. Bütün sayılar onaltılık, aksi yazmadıkça.

## Razer, Bluetooth (`OCP.cs`, `RazerMouse`)

DeathAdder V2 X HyperSpeed ile denendi.

| | GATT kimliği |
|---|---|
| Servis | `52401523-F97C-7F90-0E7F-6C6F4E36DB1C` |
| Yazma | `52401524-…` (devamı aynı) |
| Bildirim | `52401525-…` (devamı aynı) |

Önce bildirim açılır, sonra yazma özelliğine 8 baytlık başlık, ardından en çok 20'şer baytlık parçalarla veri yazılır.

```
istek:  [sıra no] [veri uzunluğu] 00 00 [4 baytlık komut]
cevap:  [sıra no] [veri uzunluğu] .. .. .. .. .. [durum]   sonra veri, ayrı bildirimlerde
durum:  02 tamam, 03 ve 05 reddedildi
```

| Komut | Ne yapar | Veri |
|---|---|---|
| `0B 84 01 00` | DPI tablosunu okur | cevapta tablo |
| `0B 04 01 00` | DPI tablosunu yazar | tablo, her zaman 38 bayt (5 kademe) |
| `05 81 00 01` | Pili okur | 1 bayt, 0–255 (yüzde = değer × 100 / 255) |

```
tablo:   [etkin kademenin numarası] [kademe sayısı] sonra her kademe 7 bayt
kademe:  [numara] [X düşük] [X yüksek] [Y düşük] [Y yüksek] 00 [işaret]
```

Son kademenin işaret baytı bazen gelmez. Mouse kullanılmayan kademeleri söylemez ama yazarken beşini de ister: eksikler, sonuncunun kopyası ve boş numaralarla doldurulur.

## SteelSeries, kabloyla (`Mice.cs`, `SteelSeriesMouse`)

Rival 5 ile denendi. USB üretici numarası `1038`, kullanım sayfası `FFC0`, kullanım `1`. Desteklenen modellerin numaraları ve USB arabirimleri `Models` listesinde.

| Komut | Ne yapar |
|---|---|
| `2D [adet] [seçili sıra, 0'dan] [kodlar…]` | DPI tuşunun gezdiği listeyi (en çok 5 değer) ve etkin olanı yazar |
| `11 00` | Ayarı mouse'un belleğine kaydeder |

Raporun ilk baytı rapor numarasıdır (`00`), komut ondan sonra gelir. İki komut arasında 50 ms beklenir. Mouse'un DPI'ı okunamaz.

DPI kodu 100, 200, 300… için sırayla artar, ama algılayıcı bazı sayıları atlar; atlananlar `Codes` satırındadır. Örnekler: 100 → `00`, 300 → `03`, 800 → `09`, 1600 → `12`, 2000 → `17`, 3200 → `26`, 18000 → `D6`.

## Logitech, HID++ 2.0 (`Logitech.cs`, `HidPp`)

Gerçek bir mouse'ta denenmedi. USB üretici numarası `046D`.

| Kullanım sayfası | Uzun mesaj | Kısa mesaj |
|---|---|---|
| `FF00` (alıcı, kablo) | `0002` | `0001` |
| `FF43` (Bluetooth, yeni modeller) | `0202`, `0302`, `0602`, `0702` | `0101`, `0301`, `0701` |

```
uzun mesaj (20 bayt):  11 [cihaz] [özelliğin yeri] [işlev << 4 | işaret] [16 bayt veri]
hata:                  .. [cihaz] FF ya da 8F [özelliğin yeri] [işlev << 4 | işaret] [hata]
```

`cihaz`, alıcının (ürün numarası `C5xx`) arkasında 1–6, doğrudan bağlıysa `FF`. `işaret` 1–15 arası bir sayıdır, cevapta aynen döner; 0, cihazın kendiliğinden söylediklerine ayrılmıştır.

Özelliklerin yeri her modelde başkadır, önce sorulur: yer `00`, işlev 0, veri özelliğin numarası. Cevabın ilk baytı yeridir, `00` ise özellik yoktur.

| Özellik | İşlev | Cevap |
|---|---|---|
| `0005` ad ve tür | 0 | adın uzunluğu |
| | 1, veri: kaçıncı harften | adın 16 baytı |
| | 2 | tür: 0 klavye, 3 mouse, 5 iz topu |
| `2201` DPI | 1, veri: algılayıcı (0) | `[algılayıcı]` sonra 2 baytlık değerler, 0'a kadar |
| | 2, veri: algılayıcı | `[algılayıcı] [DPI, 2 bayt] [varsayılan, 2 bayt]` |
| | 3, veri: algılayıcı, DPI (2 bayt) | aynısı |
| `1004` pil | 1 | `[yüzde] [düzey: 8 dolu, 4 iyi, 2 az, 1 kritik]`; yüzde 0 ise yalnızca düzey bilinir |
| `1000` pil, eski | 0 | `[yüzde]`, şarj olurken 0 |

İki baytlık sayılarda yüksek bayt öndedir. DPI listesinde `E000`'dan büyük bir değer adımdır: `00C8 E032 1F40`, 200'den 8000'e 50'şer demektir.
