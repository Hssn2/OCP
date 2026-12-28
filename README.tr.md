# OCP – Office Control Panel

[English](README.md) · **Türkçe**

Mouse, klavye, ekran, ses ve kısayolları tek yerden yöneten, bilgisayarın ve ağın durumunu gösteren, tarayıcıdaki videoyu ayrı bir pencerede uçuran, aynı ağdaki bilgisayarlarla yazışan, Windows 10/11 sistem tepsisinde duran küçük bir panel. Tek bir `.exe`, ek program gerekmez.

<p>
  <img src="docs/panel-dark-tr.png" width="49%" alt="OCP paneli koyu temada: mouse, klavye, uçan video ve sistem; ekran, ses, ağ ve kısayollar">
  <img src="docs/panel-light-tr.png" width="49%" alt="Aynı panel açık temada">
</p>

## Kurulum

PowerShell'i aç, yapıştır, Enter'a bas:

```powershell
irm https://hssn2.github.io/OCP/install.ps1 | iex
```

Yönetici izni gerekmez. OCP `%LOCALAPPDATA%\Programs\OCP` klasörüne kurulur ve Windows açılışında başlar.

**Güncelleme:** OCP günde bir kez GitHub'a bakar. Yeni sürüm varsa bir bildirim gösterir ve panelin üstünde bir şerit açar; **Şimdi güncelle**'ye basınca indirir ve kendini yeniden başlatır, basmadan hiçbir şey indirmez. Panelin üstündeki yenileme simgesiyle istediğin an da denetleyebilirsin.

**Kaldırma:**

```powershell
Get-Process OCP -ErrorAction SilentlyContinue | Stop-Process -PassThru | Wait-Process
Remove-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Run -Name OCP
Remove-Item "$env:LOCALAPPDATA\Programs\OCP", HKCU:\Software\OCP -Recurse
if ([Security.Cryptography.CngKey]::Exists('OCP chat')) { [Security.Cryptography.CngKey]::Open('OCP chat').Delete() }
```

## Neler yapar

- **Mouse (her marka):** takılı mouse'un adı, işaretçi hızı ve hızlandırma, kaydırma satırı, çift tıklama süresi
- **DPI:** Bluetooth ile bağlı Razer (pil de görünür) ve kabloyla bağlı SteelSeries Rival 5, Aerox 3/5/9 Wireless, Aerox 5, Prime Wireless; Logitech ofis mouse'ları (MX Master gibi; alıcı, Bluetooth ya da kabloyla, pil de görünür)
- **Klavye (her marka):** takılı klavyenin adı, tekrar hızı ve gecikmesi, Bluetooth ise pili
- **Kısayollar:** bir tuş kombinasyonuna ya da mouse'un orta, geri, ileri tuşuna iş bağlama
- **Ekran:** her ekranın parlaklığı ayrı ayrı, yansıtma/genişletme (Win+P seçenekleri), Windows Gece ışığı ve gücü
- **Ses:** çıkış aygıtı seçimi (hoparlör, kulaklık, HDMI TV), ses düzeyi, mikrofon; istersen giriş aygıtı seçimi ve uygulama başına ses
- **Sistem:** işlemci, bellek, ekran kartı, disk ve ağ kullanımı, son bir dakikanın grafiğiyle; her sürücüde kalan yer
- **Ağ:** gelen ve giden hız grafiği, toplam veri, yerel IP; göz simgesine basınca internet IP'si
- **Uçan video:** tarayıcıda oynayan videoyu her pencerenin üstünde duran çerçevesiz küçük bir pencereye alma; boyutu, köşesi, opaklığı
- **Mesaj:** aynı ağdaki bilgisayarlarla yazışma ve dosya gönderme; başta kapalıdır, aşağıda anlatılıyor

Panel Windows'la eşittir: burada yapılan değişiklik Windows'a uygulanır, panel açıkken Windows'ta yapılan değişiklik panele yansır. Renkler Windows temasını ve vurgu rengini izler, istersen açık, koyu ya da kendi temanı seçersin.

### Paneli düzenlemek

Panelin üstündeki dişli simgesi düzenleme penceresini açar. Her değişiklik panelde hemen görünür.

- Modülleri sürükleyerek sırala, sütun değiştir, aç ya da kapat
- Bir modülü köşesinden ya da kenarından tutup genişlet, daralt. Panel 2, 3 ya da 4 sütun olur, modül 1 sütundan panelin tamamına kadar yer kaplar (Kısayollar ve Mesaj en az 2)
- Sistem, Ağ ve Mesaj'ı köşesinden aşağı çekince grafikler ve yazışma alanı uzar; öbür modüllerin yüksekliğini içindekiler belirler
- Klavyeyle: **Ctrl + yön tuşları** taşır, **Ctrl + Shift + yön tuşları** boyutlandırır
- Tema: Windows'unki, açık, koyu ya da arka planını, kutularını, yazısını ve vurgusunu kendin seçtiğin tema
- Dil: Türkçe, İngilizce, İspanyolca, Çince, Almanca, Rusça. Seçince OCP yeniden açılır
- Her modülün rengini ve içinde nelerin görüneceğini seç (örneğin DPI ayarını gizle)
- Sistem, Ağ ve Mesaj modüllerini masaüstüne sabitle, grafikleri çizgi ya da çubuk yap. Masaüstündeki modül diğer pencerelerin altında durur, tutup sürükleyerek taşınır

Kaydırma satırı, çift tıklama, hızlandırma, gece ışığı gücü, giriş aygıtı ve uygulama sesleri başta gizlidir; buradan açılır.

<p>
  <img src="docs/settings-dark-tr.png" width="49%" alt="Düzenleme penceresi koyu temada: solda modüller, tema ve dil; ortada sürüklenen yerleşim; sağda seçili modülün rengi, genişliği ve içindekiler">
  <img src="docs/settings-light-tr.png" width="49%" alt="Aynı pencere açık temada">
</p>

### Uçan video

Tarayıcıda videoyu başlat, panelde **Videoyu uçur**'a bas. Aynı düğme videoyu sayfasına döndürür. Pencere sürüklenerek taşınır, kenarından ya da panelden büyütülür; panelden ekranın tamamına kadar, kenarından tarayıcı en çok %80'ine izin verir. Köşe düğmesi videoyu o köşeye koyar, sonra yine elle taşıyabilirsin. OCP videoyu döndürürkenki boyutunu, yerini ve opaklığını hatırlar. **Kısayol tuşu ata** ile panel açılmadan da çalışır.

- Chrome, Edge, Helium gibi Chromium tabanlı tarayıcılarda çalışır, eklenti gerekmez: OCP tarayıcının kendi mini oynatıcısını açar. Firefox desteklenmez.
- Uçururken tarayıcı penceresi simge durumunda olmamalı, medya düğmesi araç çubuğunda durmalı (kaldırdıysan geri ekle). Tarayıcı simge durumundayken döndürürsen video duraklar.
- Aynı anda birkaç video oynuyorsa tarayıcının medya listesindeki ilki uçar.

### Yerel ağda mesaj ve dosya

İki bilgisayarda da OCP kurulu olmalı. Sunucu, hesap ya da internet gerekmez.

1. İki bilgisayarda da dişli simgesinden **Mesaj** modülünü aç. Windows Güvenlik Duvarı sorarsa izin ver.
2. İkisinde de **Bilgisayar ekle**'ye bas, birinde öbürünün adına tıkla.
3. İki ekranda aynı kod görünür. Aynıysa ikisinde de **Evet, aynı** de. Bu bir kez yapılır.

<img src="docs/chat-tr.png" width="600" alt="Solda koyu temada eşleşme kodu, sağda açık temada yazışma ve gönderilen bir dosya">

- Mesajlar ve dosyalar iki bilgisayar arasında doğrudan ve şifreli gider (TLS 1.2). Ne eşleştiğin ne de aynı grupta olduğun bir bilgisayar sana yazamaz, dosya gönderemez.
- **Grup kur** ile eşleştiğin bilgisayarlardan bir grup yaparsın (en çok 20 bilgisayar, hepsinde OCP 1.3 veya üstü). Üyeleri kuran bilgisayar birbirine tanıtır, kendi aralarında eşleşmeleri gerekmez ama yalnızca o grupta yazışabilirler. Üyeleri kuran ekler ve çıkarır, herkes gruptan ayrılabilir, kuran kapatırsa grup herkes için biter.
- Sunucu yoktur: gruba yazılan mesaj her üyeye ayrı ayrı gider, henüz almayan varsa altında "2/3 ulaştı" gibi yazar. Dosyayı her üye kendisi kabul eder.
- Her dosya için sana sorulur, 2 dakika cevap vermezsen alınmaz. Alınanlar `İndirilenler\OCP` klasörüne iner, var olan bir dosyanın üstüne yazılmaz.
- Yazışma diske kaydedilmez, OCP kapanınca silinir. Karşı bilgisayar kapalıyken yazdığın mesaj, sende OCP açık kaldığı sürece bekler ve o ağa gelince sırayla gönderilir. Dosyalar bekletilmez.
- Bilgisayarının adı ağa yalnızca **Bilgisayar ekle** açıkken duyurulur (en çok 2 dakika). Mesaj modülü açıkken OCP'nin kimlik numarası 5 saniyede bir duyurulur, eşleşen bilgisayarlar IP'leri değişse de birbirini böyle bulur. Son bilinen adrese ayrıca doğrudan sorulur, çünkü bazı ağlar duyuruları iletmez. Eşleşmiş bir bilgisayar yine bulunamazsa açılışta, IP değişince ve saatte bir, yakındaki adreslere (en çok 1022) tek tek sorulur. Eski IP'yi başka bir bilgisayar almışsa kimliği tutmaz, ona hiçbir şey gönderilmez.
- Ağı dinleyen biri (örneğin Wireshark ile) yazdıklarını ve dosyalarını okuyamaz. Hangi iki bilgisayarın ne zaman, aşağı yukarı ne kadar veri gönderdiğini görür.

**Birbirini görmüyorlarsa:** ikisi aynı ağda olmalı (misafir Wi-Fi'si ve bazı ofis ağları bilgisayarları birbirinden ayırır). **Bilgisayar ekle** açıkken öbürünün yerel IP'sini de yazabilirsin, daha önce eşleşmiş ama birbirini kaybetmiş iki bilgisayar için de olur. Güvenlik duvarında izin yoksa yönetici PowerShell'inde:

```powershell
New-NetFirewallRule -DisplayName OCP -Direction Inbound -Action Allow -RemoteAddress LocalSubnet -Program "$env:LOCALAPPDATA\Programs\OCP\OCP.exe"
```

Kapıyı elle açmak isteyen yöneticiler için: UDP ve TCP 47815.

### Kısayola ne bağlanabilir

| Ne | Basınca |
|---|---|
| Site, program, klasör | Açılır |
| Video, belge, diğer dosyalar | Varsayılan programında açılır |
| PowerShell scripti (`.ps1`) | Kendi klasöründe çalışır, bitince penceresi kapanır |
| `ocp:video` | Oynayan videoyu uçurur, aynı tuş sayfasına döndürür |
| Ses (`mp3`, `wav`, `m4a`, `aac`, `wma`, `flac`) | Pencere açılmadan çalar, aynı tuş durdurur |

Bağlanan scriptler Windows'un script çalıştırma kısıtlamasına takılmaz. Yalnızca güvendiğin dosyaları bağla.

## Sınırlar

- DPI her markada, çoğu zaman her modelde ayrı bir komut ister; listede olmayan mouse'ta DPI bölümü görünmez. DeathAdder V2 X HyperSpeed ile denendi, SteelSeries Rival 5 ile denendi, diğer modeller belgelere göre yazıldı.
- **Logitech desteği gerçek bir mouse'ta denenmedi**, yalnızca taklit edilen bir cihazla sınandı. DPI'ı sabit modellerde yalnızca ad ve pil görünür. Bazı modeller pili yaklaşık söyler (90, 50, 20, 5). Logi Options+ açıksa DPI'ı kendi ayarına geri alabilir.
- SteelSeries mouse kendi DPI'ını söylemez: panel son ayarladığını gösterir. DPI ayarlayınca mouse'un DPI tuşundaki liste 800, 1600, 2000, 3200 ve seçtiğin değer olur.
- Harici ekranın parlaklığı için ekranda DDC/CI açık olmalıdır; TV'lerin çoğu desteklemez.
- Harici ekranın kendi tuşlarıyla ve mouse'un DPI tuşuyla yapılan değişiklikler panel yeniden açılınca görünür.
- İnternet IP'ni yalnızca dışarıdaki bir sunucu söyleyebilir: göz simgesine basınca OCP Cloudflare'e (`1.1.1.1`) sorar, basmadıkça sormaz.
- Ağdaki toplam, bağdaştırıcı açıldığından beri geçen veridir; bilgisayar yeniden başlayınca sıfırlanır.
- Sıcaklıklar gösterilmez, Windows bunun için yönetici izni ve ek sürücü ister.
- Gece ışığı ve çıkış aygıtı seçimi için Windows'un resmî bir arayüzü yoktur. Büyük bir Windows güncellemesi bunları bozabilir.
- Uçan video tarayıcının düğmelerini ekran okuyucuların kullandığı arayüzle bulur. Bir tarayıcı güncellemesi bunu bozabilir.
- Türkçe dışındaki çeviriler ana dili o olan biri tarafından gözden geçirilmedi. Kurulum betiği ve `docs/protokoller.md` yalnızca Türkçedir.
- `OCP.exe` dijital olarak imzalı değildir. Tarayıcıdan indirirsen Windows SmartScreen uyarı gösterebilir.

## Geliştirme

Windows'la gelen .NET Framework derleyicisi ve Windows 10/11 SDK (`Windows.winmd`) yeterlidir.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1     # OCP.exe üretir
powershell -ExecutionPolicy Bypass -File .\test.ps1      # veri biçimi testleri, hiçbir ayara dokunmaz
powershell -ExecutionPolicy Bypass -File .\install.ps1   # derlediğin OCP.exe'yi kurar
```

| Dosya | İçerik |
|---|---|
| `OCP.cs` | Razer protokolü, Windows mouse ayarları, panel, tepsi simgesi |
| `Mice.cs` | DPI ayarlanabilen markalar, SteelSeries protokolü |
| `Logitech.cs` | Logitech protokolü (HID++ 2.0) |
| `Keyboard.cs` | Tuş tekrarı, takılı mouse ve klavyeyi tanıma |
| `Shortcuts.cs` | Kısayollar |
| `Screen.cs` | Parlaklık (DDC/CI ve WMI), Gece ışığı |
| `Audio.cs` | Ses düzeyi ve çıkış aygıtı (Core Audio) |
| `Update.cs` | Sürüm numarası, GitHub'dan güncelleme |
| `Video.cs` | Tarayıcının mini oynatıcısını açma ve yerleştirme |
| `Modules.cs` | Modüller, sıraları ve genişlikleri |
| `Panels.cs` | Sütunlu yerleşim, dar modüle sığan satırlar |
| `Theme.cs` | Renkler, hazır temalar ve kullanıcının teması |
| `Lang.cs`, `Languages.txt` | Diller |
| `Meters.cs` | Sistem ve ağ ölçümleri, grafikler |
| `Desktop.cs` | Masaüstüne sabitlenen modüller |
| `Lan.cs` | Yerel ağda bulma, eşleşme, şifreli mesaj ve dosya |
| `Groups.cs` | Gruplar: üyeleri tanıtma, grup mesajları |
| `Chat.cs` | Mesaj modülü |
| `Settings.cs`, `Settings.xaml` | Düzenleme penceresi |
| `Popup.xaml` | Panelin görünümü |

**Yeni marka eklemek:** `Mice.cs` içindeki `DpiMouse` sınıfından türet ve `Brands` listesine ekle; panel gerisini halleder. Komutları `docs/protokoller.md` dosyasına da yaz.

**Yeni modül eklemek:** `Popup.xaml` içine `<ad>Module` adlı bir kutu, içine `<ad>Item<parça>` adlı gizlenebilir parçalar koy ve `Modules.cs` içindeki `Known` listesine bir satır ekle.

**Yeni yazı eklemek:** kodda Türkçesini `Lang.T("…")` içine yaz (XAML'de olduğu gibi), `Languages.txt` dosyasına altı dilde bir satır ekle. Eksik kalırsa `test.ps1` söyler.

**Yeni sürüm çıkarmak:** `Update.cs` içindeki sürümü artır, commit et, aynı numarayla etiketle ve gönder. Gerisini GitHub Actions yapar.

```powershell
git tag v1.0.0
git push origin main v1.0.0
```

## Lisans

[MIT](LICENSE). OCP başka bir projenin kodunu içermez ve çalışırken ya da derlenirken hiçbirine ihtiyaç duymaz; mouse komutlarının tamamı [docs/protokoller.md](docs/protokoller.md) dosyasında yazılıdır.

Bu komutları ilk çözüp paylaşanlara teşekkürler: [OpenSnek](https://github.com/gh123man/OpenSnek) (Razer), [rivalcfg](https://github.com/flozz/rivalcfg) (SteelSeries), [libratbag](https://github.com/libratbag/libratbag) (Logitech).
