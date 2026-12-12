# Lumetra Akıllı Widget'lar

![Lumetra Akıllı Widget'lar – temsili ekran görüntüsü (örnek verilerle)](docs/ekran.png)

Windows 10/11 için şeffaf masaüstü widget'ları. Arayüzler HTML/CSS/JS ile yazıldı, WebView2 içinde çalışıyor. Pencere, sistem ve ağ tarafı C# (.NET Framework 4.x).

## Kurulum

**Gerekenler:** Windows 10 veya 11 ve Microsoft Edge WebView2 Runtime. WebView2 Windows 11'de hazır gelir; yoksa kurulum programı Microsoft'un WebView2 kurulumunu kendisi çalıştırır. Yönetici izni gerekmez.

1. [GitHub Releases sayfasından](https://github.com/OsmnKlc/Lumetra-Akilli-Widgetlar/releases/latest) **Lumetra-Kurulum.exe** dosyasını indirin.
2. İndirdiğiniz dosyaya çift tıklayın. Kurulum programı imzalı olmadığı için Windows SmartScreen "Windows bilgisayarınızı korudu" uyarısı gösterebilir. Bu durumda **Ek bilgi** bağlantısına, ardından **Yine de çalıştır** düğmesine tıklayın.
3. **Hoş geldiniz** sayfasında **Sonraki**'ye tıklayın.
4. **Widget seçimi** sayfasında kurmak istediğiniz widget'ları işaretleyin (başlangıçta hepsi seçilidir; en az bir tane seçilmelidir).
5. **Konum ve başlangıç** sayfasında kurulum klasörünü seçin. Varsayılan ve önerilen klasör `%LOCALAPPDATA%` (yani `C:\Users\<kullanıcı>\AppData\Local`) klasörüdür. Her widget bu klasörün içinde kendi alt klasörüne kurulur: `HizliBaslatici`, `WindyWidget`, `GuvenlikWidget`, `SistemWidget`, `AgWidget`, `EkranCeviri`. Tepsi programı her zaman `%LOCALAPPDATA%\WidgetPaketi\` klasörüne kurulur.
   - Aynı sayfadaki **"Windows açılışında widget'ları otomatik başlat"** seçeneği yeni kurulumda işaretli gelir; işaretliyse Windows açılışında tepsi programı başlar, o da widget'ları açar. Bu seçenek yalnızca varsayılan klasöre kurulumda uygulanır. Daha önce kurulmuşsa mevcut açılış tercihiniz korunur.
   - **Kur**'a tıklayın. Zaten kurulu widget'lar varsa program dosyaları güncellenir; ayarlarınız, sabitlemeleriniz ve geçmişiniz korunur.
6. **Bitti** sayfasındaki **"Widget'ları şimdi başlat"** seçeneği işaretli gelir. **Bitti**'ye tıklayınca seçtiğiniz widget'lar açılır.

**Kaldırma:** Windows **Ayarlar → Uygulamalar → Yüklü uygulamalar** listesinde **Lumetra Akıllı Widget'lar** öğesini bulup **Kaldır**'ı seçin. Kaldırma işlemi widget klasörlerini, tepsi programını, açılış kaydını ve konum/görünüm ayarlarını siler. Güvenlik widget'ının "Şifreli Klasör"üne dokunulmaz; bazı dosyalar kullanımda olduğu için silinemezse bilgisayarı yeniden başlattıktan sonra kalan dosyaları silebilirsiniz.

## Widget'lar
| Widget | Ne yapar |
|---|---|
| [**Ağ**](#ağ-agwidget) | Bağlantı durumu, ping, hız, modem ve router bilgileri (desteklenen modellerde), Wi-Fi QR kodu |
| [**Sistem**](#sistem-sistemwidget) | CPU, GPU, RAM, disk ve sıcaklık bilgileri, fan ve performans kısayolları |
| [**Güvenlik ve Depolama**](#güvenlik-ve-depolama-guvenlikwidget) | Güvenlik durumu, depolama temizliği, AES-256 şifreli klasör |
| [**Hava Durumu**](#hava-durumu-windywidget) | Windy rüzgar haritası ve hava durumu kartı |
| [**Hızlı Başlatıcı**](#hızlı-başlatıcı-hizlibaslatici) | Uygulama ve kısayol başlatıcı |
| [**Ekran Çeviri**](#ekran-çeviri-ekranceviri) | Ekrandaki metni okuyup çeviren araç |

Ayrıca **Lumetra Akıllı Widget'lar** tepsi programı (WidgetPaketi) hepsini tek menüden açar/kapatır, zamanlar ve görünüm ayarlarını yönetir. Ayrıntılar [aşağıda](#tepsi-programı).

Özellikler: her pikselde gerçek şeffaflık, sürükle-bırak ile konumlandırma (dişli simgesi), konumlar kaydediliyor, ekran kenarında açılan paneller ekranın içine kayıyor, tam ekran oyun ve uygulamalarda odağı çalmıyor.

Aşağıdaki görseller gerçek widget'lardan alınmıştır; kişisel bilgiler bulanıklaştırılmıştır.

### Ağ (AgWidget)
![Ağ widget'ı](docs/ag.png)

Küçük halde bağlantı durumu, anlık indirme/yükleme hızı ve ping görünür. Ok simgesiyle açılan panelde beş sekme vardır.

- **Durum:** Bulunan Wi-Fi ağları sinyal yüzdesiyle listelenir, "Geç" ile başka ağa geçilir. "Sinyal zayıflayınca otomatik geç" açıksa sinyal seçtiğiniz eşiğin altına düşünce ve diğer ağ en az seçtiğiniz kadar iyiyse otomatik geçiş yapılır. Modem girişi yapılmışsa ve modem destekleniyorsa "Hat" kartında hat hızı, SNR, zayıflama ve modem çalışma süresi görünür. Ping grafiği son 60 ölçümü gösterir; hedef Google, Cloudflare, Modem ya da özel bir adres seçilebilir. Paket kaybı, titreşim, dış IP, bugünkü ve aylık veri kullanımı da bu sekmededir. "Oyun açılınca otomatik" Oyun modunu otomatik açar. Odaya gidip adını yazıp "Ölç"e basarak her odada hangi ağın daha iyi çektiğini kaydedebilirsiniz. Wi-Fi ağlarının şifresi QR kod olarak gösterilebilir (şifre yazıyla gösterilmez).
- **Cihazlar:** Ağdaki cihazlar adı, IP'si ve hangi ağda olduğuyla listelenir. Cihazlara kalem simgesiyle kendi adınızı verebilirsiniz. Modem girişi yapılmışsa modemdeki cihazlar "Kes" ile internetten kesilip tekrar açılabilir. Router girişi yapılmışsa cihaz hızları görünür ve "Hız" ile hız sınırı konabilir (Sınırsız → 5 → 2 → 1 Mbit); misafir ağı için de sınır vardır. "Yeni cihaz uyarısı" ağa yeni bir cihaz girince haber verir.
- **Uygulamalar:** Bugün en çok ağ kullanan programlar listelenir. Her program için internet erişimi engellenebilir ya da gönderme hızı sınırlanabilir. Bu özellikler için bir kez yönetici izni gerekir. "Tüm engel ve sınırları kaldır" widget'ın koyduğu kuralları temizler. Widget'ların kendi kullandığı bileşenler korunur.
- **Araçlar:** VPN anahtarı (ilgili istemci kuruluysa), DNS seçimi (Cloudflare, Google, Otomatik), "Bağlantıyı onar", hız testi, mobil hotspot anahtarı, modem arayüzünü açma ve modemi yeniden başlatma, "İndirme bitince bilgisayarı kapat".
- **Geçmiş:** Son kesintiler ve hız testi sonuçları.

**Oyun modu** ve **İndirme modu** tuşları arka planda ağ kullanan programları (bulut eşitleme, oyun mağazası istemcileri gibi) durdurur ve yönetici izni verilmişse Windows Update'i duraklatır; mod kapanınca durdurulanlar geri açılır. Modem ve router şifreleri Windows DPAPI ile yalnızca o bilgisayarda şifreli saklanır.

### Sistem (SistemWidget)
![Sistem widget'ı](docs/sistem.png)

CPU, GPU ve RAM halkalarında kullanım yüzdesi ve (kullanılabiliyorsa) sıcaklık görünür; GPU altında işlemcideki dahili ekran kartının kullanımı, RAM altında RAM önbelleği gösterilir. Ayrı ekran kartı yoksa GPU halkası gizlenir. Sıcaklık yükselince halka sarıya, sonra kırmızıya döner. Pil varsa üstte pil yüzdesi ve şarj durumu bulunur.

- **Halkalar:** Üzerine gelince son 5 dakikanın grafiği (sıcaklık, RAM için kullanım) açılır. Tıklayınca CPU, GPU ya da RAM'i en çok kullanan programlar listelenir ve "✕" ile kapatılabilir.
- **Tuşlar:** Fan modu (aşağıdaki nota bakın), Oyun Modu (yüksek performans güç planı, üretici yazılımı varsa Turbo fan; tekrar basınca eski ayara döner), RAM Temizle (RAM önbelleğini, çalışma kümelerini ve değiştirilmiş sayfaları temizler), Zamanlayıcı (seçilen süre dolunca bilgisayarı kapatır; hazır süreler ve özel süre).
- **Ok simgesiyle açılan bölüm:** Windows'un kurulu olduğu sürücünün doluluğu, günün en yüksek CPU/GPU sıcaklığı ve üç anahtar: *Otomatik mod* (fişteyken Oyun Modu, pildeyken sessiz mod ve pil tasarrufu), *%80 şarj uyarısı* (pil %80 olunca şarjı çıkarmanızı hatırlatır) ve *Isı uyarısı* (CPU 95°C ya da GPU 87°C üzerinde 10 saniye kalırsa uyarır ve fanı Turbo'ya alır).
- **Uyarılar:** Bir program yanıt vermeyince ya da çok RAM kullanınca bildirim çıkar; buradan kapatılabilir. Kısayol açıksa donan program Ctrl+Alt+K ile kapatılır.

Fan modları, CPU/GPU sıcaklığı, ısı uyarısı ve günlük en yüksek sıcaklık yalnızca dizüstü üreticisinin kontrol merkezi yazılımı kuruluysa görünür; kurulu değilse bu kontroller gizlenir.

### Güvenlik ve Depolama (GuvenlikWidget)
![Güvenlik ve Depolama widget'ı](docs/guvenlik.png)

Küçük halde güvenlik puanı, Windows Defender ve güvenlik duvarı durumu görünür. Açılan panelde **Güvenlik** ve **Depolama** sekmeleri vardır; her ikisinde de önce bir özet, "Tümü" ile tüm ayrıntılar açılır.

**Güvenlik**
- Güvenlik puanı ve puanı düşüren nedenler; özetten "Düzelt" ya da "Bak" ile ilgili bölüme gidilir.
- Windows Defender: gerçek zamanlı koruma, virüs tanımları, son hızlı tarama, son 30 günde bulunan tehdit; "Hızlı tarama" tuşu.
- Güvenlik duvarı: ağ profillerinin durumu, kapalı olanı tek tuşla açma.
- Windows güncellemesi: bekleyen güncellemeleri denetler ve yükler. Sürücü güncelleme: Windows Update'teki sürücü güncellemelerini yükler. Eksik sürücüler: "Tara" ile sürücüsü eksik aygıtları listeler, Windows Update'te uyumlu sürücü varsa "Yükle" ile kurar.
- Başlangıç programları: listelenir, tek tek açılıp kapatılabilir.
- Şüpheli bağlantılar: açık bağlantılar taranır; şüpheli olanın internet erişimi güvenlik duvarıyla engellenebilir.
- İmzasız / bilinmeyen işlemler: listelenir, "Kapat" ile kapatılır ya da "Tanıyorum" ile listeden çıkarılır.
- Haftalık otomatik bakım (açılıp kapatılabilir): her pazar 12:00'de hızlı Defender taraması ve 2 saatten eski geçici dosyaların temizliği.
- USB aygıtı takılınca bildirim çıkar; `autorun.inf` ya da kökte program dosyası varsa uyarır.

**Depolama**
- Diskler: doluluk, sağlık durumu; "SMART ayrıntısı" ile sıcaklık, yıpranma ve çalışma saati (yönetici izni gerekir).
- En çok yer kaplayan klasörler, büyük (300 MB üstü) dosyalar ve yinelenen dosyalar; yinelenenler çöp kutusuna gönderilebilir.
- İndirilenler'i düzenle: dosyaları türüne göre alt klasörlere taşır (silmez, geri alınabilir; son 10 dakikada inenlere dokunmaz).
- Pil ve enerji: pil sağlığı, kapasite, şarj döngüsü ve en çok enerji kullanan programlar (tahmini).
- Temizlik: çöp kutusunu boşaltma, geçici ve gereksiz dosyalar, tarayıcı önbelleği (şifreler, çerezler ve oturumlar korunur).
- Şifreli klasör: seçtiğiniz şifreyle AES-256 ile şifrelenen klasör; kilitleyip açabilirsiniz. Şifre unutulursa dosyalar açılamaz.
- Yüklü programlar: arama, güncellemesi olanları winget ile güncelleme ve kaldırma.

### Hava Durumu (WindyWidget)
![Hava Durumu widget'ı](docs/windy.png)

Küçük hali; konumun adını, sıcaklığı, hava durumunu, hissedilen sıcaklığı ve ay evresini gösteren, gökyüzü animasyonlu bir karttır. Gökyüzü saate ve hava durumuna göre değişir (gece/gündüz, bulut, yağmur, kar, sis). Karta tıklayınca açılır.

- **Üst satır:** Konum adı, sıcaklık ve durum, rüzgâr hızı/yönü. Yanındaki yenile tuşu Windows konumunu yeniden sorar.
- **Harita:** Windy haritası; Rüzgâr, Yağmur, Sıcaklık ve Dalgalar katmanları arasında geçilir. Harita yalnızca görüntülemek içindir: kaydırıp yakınlaştırabilirsiniz, ama haritaya tıklamak ya da kaydırmak konumu, etiketi veya hava durumunu değiştirmez; tahmin tablosu gibi açılır pencereler gösterilmez.
- **Gün ve ay:** Gün doğumu, gün batımı ve gün uzunluğu yayıyla gösterilir; ayın evresi, aydınlık yüzdesi, ay doğuş ve batış saatleri bulunur.
- **Zaman çizelgesi:** Önümüzdeki 5 günlük saatlik tahmin; düğmeyi sürükleyerek ya da ▶ ile oynatarak ilerlersiniz, harita da seçtiğiniz saate gider.
- Alt satırda son güncelleme saati ve yenile tuşu, "Windy" bağlantısı vardır.

Hava durumu verisi Open-Meteo'dan gelir. Konum önce Windows Konum Hizmeti'nden alınır (konum izni verilmişse; izin penceresi açılmaz, alınamazsa sessizce vazgeçilir) ve yaklaşık 30 dakikada bir yenilenir. Alınamazsa son kayıtlı konum, o da yoksa ilk açılışta IP ile bulunan konum kullanılır; hiçbiri olmazsa İstanbul gösterilir. Görünüm ayarlarındaki şehir adı da kayıtlı konumu belirler.

### Hızlı Başlatıcı (HizliBaslatici)
![Hızlı Başlatıcı widget'ı](docs/hizli.png)

Ekranın üstünde duran bir arama çubuğudur. Kısayola (varsayılan Alt+Boşluk) basınca panel açılır; yazmaya başlayınca sonuçlar anında süzülür.

- **Ana ekran:** Sabitlenen uygulamalar (Alt+1…8 ile açılır), kategorilere ayrılmış uygulamalar (Oyunlar, Programlar, Geliştirme, İnternet, Medya, Ofis, Sistem araçları, Market) ve son dosyalar. Uygulamalar Başlat menüsünden, oyunlar Steam ve Epic kitaplıklarından bulunur; sık kullandıklarınız öne çıkar.
- **Arama:** Uygulamalar, dosyalar ve klasörler, "*" ile dosya içeriği. Sağ tıkla ya da Tab ile menü açılır; Ctrl+Enter dosya konumunu, Ctrl+Shift+Enter yönetici olarak çalıştırmayı açar, Ctrl+P sabitler.
- **Yazarak yapılanlar:** `>` komutlar (ipconfig, DNS temizle, Windows ayar sayfaları, işlemler vb.); `?` ya da `g` Google'da ara; `yt`, `wiki`, `harita`, `play`, `gh` ile sitede arama; `=` hesap makinesi; birim ve kur çevirme (`10 km mil`, `100 usd tl`); `çevir` ile çeviri; zamanlayıcı (`25dk çay`) ve hatırlatıcı (`hatırlat 18:30 ilaç`); `not` / `yap` ile not ve yapılacaklar; `kill` ile işlem kapatma; `:` ile emoji; `şifre 20` ile güçlü şifre; renk kodu önizleme; harf dönüştürme; saat, tarih ve hava durumu; `ss` ile ekran görüntüsü; `proje` ile projeler; `kullanılmayan` ile kullanılmayan uygulamalar. Panelde "Neler yazabilirim?" tam listeyi gösterir.
- **Ağ araçları:** IP adresi, ping, Wi-Fi şifresi, internet hız testi.
- **Kısayollar ve profiller:** Kendi kısayollarınızı (ör. `yt` → bir site ya da klasör) ve birden çok adımı sırayla çalıştıran başlatma profillerini tanımlayabilirsiniz.
- **Dosya bırakma:** Çubuğa dosya sürükleyip bırakınca kopyalama/taşıma seçenekleri çıkar.
- **Ayarlar:** Kısayol tuşu (Alt+Boşluk, Ctrl+Boşluk, Ctrl+Alt+Boşluk, Alt+Q, Ctrl+Shift+Boşluk), vurgu rengi, cam yoğunluğu (Şeffaf / Normal / Koyu), ana ekranda son dosyaları gösterme, konum düzenleme (Ctrl+sürükle de çubuğu taşır) ve yeniden dizinleme.

### Ekran Çeviri (EkranCeviri)
![Ekran Çeviri](docs/ceviri.png)

Ekrandan seçtiğiniz bir alandaki metni okuyup çevirir; seçilemeyen metinlerde de çalışır çünkü metni ekran görüntüsünden okur. Tepsi simgesi ve kısayol tuşuyla çalışır.

1. Kısayol tuşuna (varsayılan **Insert**) basın ya da tepsi simgesine tıklayın.
2. Fareyle çevrilecek alanı seçin.
3. Metin Windows'un yerleşik OCR'ı ile okunur, çevrimiçi bir çeviri hizmetiyle çevrilir ve seçilen alanın yanında bir kart açılır.

Kartta kaynak dil (Otomatik algıla dahil) ve hedef dil açılır listeleriyle değiştirilebilir, ⇄ ile dillerin yeri değişir; **Kopyala**, **Orijinali kopyala**, **Sesli oku** ve **Kapat** tuşları vardır. Tepsi menüsünde: "Alan seç ve çevir", "Alan seç, sadece kopyala" (çevirmeden metni panoya alır), "Sadece kopyalama modu", son 20 çevirilik **Geçmiş**, **Ayarlar** (hedef dil, kaynak dil, çeviriyi otomatik kopyala, kısayol tuşu: Insert, F8–F12, Pause, Scroll Lock) ve Çıkış.

### Tepsi programı
Lumetra Akıllı Widget'lar tepsi simgesi (WidgetPaketi) altı bileşeni tek yerden yönetir:
- Her bileşenin alt menüsünde **Aç**, **Kapat**, **Yeniden başlat** ve **Çıkış** vardır; durumu (açık, kapalı, gizli, çalışmıyor, çıkış yapıldı) başlıkta görünür. Ekran Çevirisi'nin alt menüsünde ayrıca "Alan seç ve çevir", "Alan seç, sadece kopyala" ve Ekran Çevirisi menüsü (geçmiş, diller, kısayol) bulunur.
- **Tümünü aç / Tümünü kapat / Tümünü yeniden başlat.**
- **Zamanlama…:** Her bileşen için açılış ve kapanış saati seçilir; zamanlama her saat başı ve Windows açılışında uygulanır.
- **Görünüm ayarları…** ve **Windows açılışında başlat** seçeneği.

## Görünüm ayarları
Tepsi menüsü → **Görünüm ayarları…**: tüm widget'lar için ya da tek bir widget için arka plan rengi, vurgu rengi (hazır renkler veya "+" ile özel renk), küçük hal saydamlığı (%30–95), açık panel opaklığı (%85–100) ve "Parlak arka planda otomatik koyulaştır". Değişiklikler masaüstünde anında görünür; **Kaydet**'e basmadan kapatılırsa eski ayara döner, **Varsayılana dön** orijinal görünümü geri getirir. Ayarlar `%LOCALAPPDATA%\WidgetLayout\theme.json` dosyasında tutulur; dosya yoksa widget'lar orijinal tasarımla görünür. Hava Durumu'nun küçük halindeki gökyüzü görseli korunur.

Hava durumu konumu Windows Konum Hizmeti'nden alınır (izin verilmişse); alınamazsa Görünüm ayarlarında yazdığınız şehir (Open-Meteo konum araması) kullanılır. Hiç kayıtlı konum yoksa ilk açılışta internet bağlantısından bulunur (ipapi.co, yedek ipwho.is); bulunamazsa İstanbul gösterilir.

## Farklı bilgisayarlar ve donanım
Widget'lar çalıştıkları bilgisayarın verilerini gösterir; kodda kişisel konum, IP, MAC veya cihaz bilgisi yoktur.
- **Ağ:** ağ geçidi, yerel ve dış IP, Wi-Fi adı ve cihazlar o anki bağlantıdan okunur. Modem ve router panelleri desteklenen modellerde çalışır. Desteklenmeyen modemde "Modem bilgisi bu modelde alınamıyor" satırı görünür; hız, IP ve ağ bilgileri çalışmaya devam eder.
- **Sistem:** CPU ve RAM her bilgisayarda çalışır. Ekran kartı DXGI ile bulunur, kullanımı Windows sayaçlarından okunur; ayrı ekran kartı yoksa GPU halkası gizlenir. Disk satırı Windows'un kurulu olduğu sürücüyü gösterir. Pil yoksa pil göstergesi, otomatik mod ve %80 şarj hatırlatıcısı gizlenir.
- **Üretici kontrol merkezi:** fan modları, CPU/GPU sıcaklığı, ısı uyarısı ve günlük en yüksek sıcaklık yalnızca dizüstü üreticisinin kontrol merkezi yazılımı kuruluysa görünür; değilse bu kontroller gizlenir.

## Derleme
Gerekenler: Windows 10/11, .NET Framework 4.x (`csc.exe` Windows'ta hazır gelir) ve [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).

1. [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) NuGet paketinden `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll` ve `WebView2Loader.dll` dosyalarını alın.
2. Bu dosyaları `%LOCALAPPDATA%\<WidgetAdı>\` klasörüne koyun (örneğin `%LOCALAPPDATA%\AgWidget\`).
3. Widget'ları derleyin:
   - Ağ, Sistem, Güvenlik ve Hava Durumu için `powershell -ExecutionPolicy Bypass -File src\common-base\build.ps1` (yalnızca biri için `-Only ag|si|gw|wi`).
   - Hızlı Başlatıcı için `src\hb\build-hb.ps1`, Ekran Çeviri için `src\ek\build-ek.ps1` (WebView2 DLL'lerini `%LOCALAPPDATA%\AgWidget\` içinde arar).
   - Tepsi programı için `src\paket\build-paket.ps1` (WebView2 gerekmez).
4. Çıkan `.exe` dosyasını (her betiğin yanındaki `out` klasöründe), `web\<WidgetAdı>\` içindeki dosyaları `web` alt klasörüne koyarak `%LOCALAPPDATA%\<WidgetAdı>\` klasörüne kopyalayın.

## Uyumluluk
- Windows 10 ve 11'de çalışır. Windows 11'e özel pencere efektleri Windows 10'da sessizce atlanır.
- WebView2 Runtime yoksa widget boş pencere açmaz. Uyarı verir ve indirme sayfasını önerir.
- Windows'ta animasyon efektleri kapalıysa geçişler de kapanır.
- Widget'lar ekran çözünürlüğü veya monitör sayısı değişince çalışma alanının içine geri yerleşir.
- Bilinen sınır: DPI desteği sistem genelinde. Farklı ölçekli iki monitörde, ikinci ekrandaki yazılar biraz bulanık görünebilir.

## Gizlilik
Modem ve router şifreleri kodda bulunmuyor. Kullanıcı girdiğinde Windows DPAPI ile yalnızca o bilgisayarda şifreli saklanıyor.

## Lisans
MIT. Ayrıntılar [LICENSE](LICENSE) dosyasında.
