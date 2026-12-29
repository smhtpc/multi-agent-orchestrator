# Multi-Agent Orchestrator

Claude Code, Codex ve (kuruluysa) Gemini'nin yerini alan Antigravity CLI'yi tek bir projede birlikte çalıştıran Windows masaüstü uygulaması. Ajanlar yaklaşımı tartışır, ortak plan çıkarır, işi kalan kotalarına göre alt ajanlara paylaştırır ve sonucu birbirine denetletir.

*A Windows desktop app that lets Claude Code and Codex debate, plan, share work by remaining quota and review each other. The interface supports Turkish, English, German, Spanish, French, Russian, Simplified Chinese, Hindi and Arabic.*

![Sohbet, plan, izin sorusu ve proje paneli](docs/genel.jpg)

Görüntüler `--demo` modundandır.

## İndirme

[Son sürümü indirin](https://github.com/smhtpc/multi-agent-orchestrator/releases/latest), zip'in tamamını ayıklayın ve `MultiAgentOrchestrator.exe` dosyasını açın. .NET kurmanız gerekmez. Program imzalı olmadığı için Windows ilk açılışta uyarı gösterebilir.

*[Download the latest release](https://github.com/smhtpc/multi-agent-orchestrator/releases/latest), extract the whole zip and open `MultiAgentOrchestrator.exe`. .NET is included.*

## Dil seçimi

**Ayarlar → Genel → Dil** üzerinden Türkçe, İngilizce, Almanca, İspanyolca, Fransızca, Rusça, Basitleştirilmiş Çince, Hintçe veya Arapça seçebilirsiniz. Varsayılan olarak Windows görüntüleme dili kullanılır. Eşleşme yoksa İngilizce açılır. Seçim kaydedilir ve pencere yenilenir. Geçmiş mesajlar, proje içeriği ve dış araçların yanıtları özgün dilinde kalır. Uygulama içindeki ofis seçilen dili izler. Ayrı açılan ofis demosu Türkçe çalışır.

[Yeni dil ekleme ve çeviri denetimi](docs/DILLER.md)

## Başlatma

64 bit Windows gerekir. Pencere Microsoft WebView2 kullanır; eksikse uygulama kurar. Ajanların tarayıcıda iş yapması için Microsoft Edge ya da Chrome gerekir. Claude Code, Codex ya da Antigravity CLI kurulu değilse uygulama kurar.

Kendiniz derlemek isterseniz .NET 10 SDK ile:

```powershell
dotnet publish src/App -c Release -o dist
```

```powershell
.\dist\MultiAgentOrchestrator.exe
```

1. **Hesap ekle**: sağlayıcıyı seçin. Araç bu bilgisayarda yoksa sağlayıcının resmî kurulum betiğiyle kurulur, ardından giriş adımına geçilir. Claude ve Codex masaüstü uygulamalarının içindeki kopyalar da kullanılır, ancak Claude uygulamasındaki oturum paylaşılmaz. *Başka bir hesapla giriş yap* aracın kendi giriş sayfasını tarayıcıda açar, sonuç uygulamada görünür (Antigravity CLI terminal penceresi açar). *Bu bilgisayardaki oturumu kullan* zaten açık olan oturumu ekler.
2. **Klasör seç**: proje klasörünü açın.
3. Ne istediğinizi yazın. *Ekip* tartışma, plan ve uygulama yapar. *Hızlı yanıt* tek ajanla, dosya değiştirmeden yanıtlar.

Kota harcamadan denemek için: `dist\MultiAgentOrchestrator.exe --demo`

## Nasıl çalışır

| Aşama | Ne olur |
|---|---|
| Öneri | Her sağlayıcı projeyi salt okunur inceler ve kendi yaklaşımını yazar |
| Tartışma | Birbirlerinin önerisini eleştirir, kendi tutumlarını günceller; uzlaşınca ya da tur sınırında biter |
| Plan | Kotası en çok olan planı yazar, diğeri denetler, siz onaylarsınız |
| Uygulama | Görevler bağımlılık ve dosya çakışmasına göre aynı anda yürür. Dağıtımda kalan kota, sıfırlanma zamanı, yük ve planın tercihi birlikte puanlanır |
| Denetim | İşin en azını yapan sağlayıcı sonucu denetler ve testleri çalıştırır; sorunlar düzeltme görevi olur |

Bir sağlayıcının kotası dolarsa görev **diğer sağlayıcıya** geçer. Hepsi dolarsa sıfırlanma anı beklenir ve iş kendiliğinden sürer.

### Model ve efor

Mesaj kutusunun altındaki *Model ve efor* düğmesi Claude ve ChatGPT için ayrı ayrı model ve efor seçtirir. Seçim tartışmaya, görevlere ve denetime uygulanır; süren görevler değişmez, sonrakiler yeni ayarla başlar. *Otomatik* seçiliyken plan her görev için bir seviye (hafif, standart, güçlü) ve efor önerir, nedenini yazar. Onaydan önce kart üzerinde ajanı, modeli ve eforu değiştirebilirsiniz. Seviyelerin hangi modele karşılık geldiği Codex'te hesabın model listesinden, Claude Code'da `haiku`, `sonnet`, `opus` adlarından gelir ve Ayarlar'dan değiştirilir. Bir model işi yapamazsa görev bir üst seviyeyle bir kez daha denenir.

### Çalışma sürerken

- Mesaj yazabilirsiniz. Tartışma ve planda liderlere, onayda plana, uygulamada çalışan ajana iletilir; gerekirse yeni görev açılır ya da görev iptal edilir. Antigravity CLI çalışırken mesaj alamaz; mesajınız iş bitince ek görev olur.
- Bir soruyu yalnızca Claude ya da ChatGPT yanıtlasın isterseniz mesaj kutusundaki *Ekip* menüsünden onu seçin. Ofiste bir karaktere tıklayınca açılan pencereden de sorabilirsiniz. Soru onun kotasından gider, süren işi etkilemez.
- Mesaj kutusunun altındaki şimşek *Hızlı mod*u açıp kapatır, açıkken 1.5x yazar. ChatGPT için hızlı hizmeti açar, Claude'un efor seviyesini bir kademe düşürür. Ofisteki kırbaç da aynı ayarı açar. Claude'un ayrıca ücretlendirilen hızlı hizmeti kullanılmaz.
- Bir ajan çalışırken diğeri boştaysa süren görevin bağımsız bir parçasını alır (*Ayarlar > Ekip çalışması*). Bir sağlayıcının kotası %8'e inince görevi, yeterli kotası olan diğer sağlayıcıya devredilir.
- İş sürerken bilgisayar kendiliğinden uykuya geçmez. Görev çubuğu simgesindeki sayı, sizi bekleyen ve siz bakmazken biten sohbetleri gösterir.
- Mesaja resim ve dosya ekleyebilirsiniz: ataş düğmesiyle, Ctrl+V ile ya da sürükleyip bırakarak (mesaj başına 20 dosya, dosya başına 100 MB). Dosyalar bu bilgisayardaki veri klasörüne kopyalanır ve sohbet silinince silinir.
- Ajanlar yalnızca sizin verebileceğiniz bir karar varsa soru sorar. Soru sohbette görünür, bağımsız görevler sürer. Ajan seçenek sunduysa birine tıklarsınız, birden çoğu olabiliyorsa işaretlersiniz ya da kendi yanıtınızı yazarsınız; yanıtınızla ajan kaldığı yerden devam eder.
- İki ajan da her aşamada webde canlı arama yapar ve sayfa açar. zip, rar, 7z ve tar dosyalarının içine bakabilir, iş sırasında projeye açabilir. Dosya adları da şifrelenmiş rar dosyaları için WinRAR gibi kurulu bir program gerekir.
- `%USERPROFILE%\.claude` ve `.codex` klasörlerindeki kendi yetenekleriniz (skills), komutlarınız ve talimat dosyalarınız eklediğiniz bütün hesaplarda geçerlidir. Girişler ve ayarlar kopyalanmaz.
- *Döküm* bir ajanın talimatını, adımlarını, komut çıktılarını ve token kullanımını gösterir.

### Değişiklikler ve geri alma

Sonuçta değişen dosyalar satır satır fark olarak görülür; tek tek ya da topluca geri alınır ve yeniden uygulanır. Sonradan düzenlenmiş dosyalara dokunulmaz. Proje git deposu olmasa da çalışır, ancak bilgisayarda git kurulu olmalıdır. `.gitignore` içindeki dosyalar, `node_modules`, `obj` gibi klasörler ve 50 MB'tan büyük dosyalar kapsam dışıdır.

## Bağlantılar (MCP)

*Ayarlar > Bağlantılar* bu bilgisayarda Claude Code, Codex ve Claude uygulaması için kurulu MCP sunucularını listeler; adres ya da komutla yenisi de eklenir. Açtığınız bağlantıyı iki araç, bütün hesaplarda birlikte kullanır. Yalnızca okuyan araçlar sormadan çalışır, diğerleri için sohbette izin istenir. Güvendiğiniz bağlantıyı *Sormadan kullansın* yapabilirsiniz.

Ajanlar kendi MCP sunucusunu da yazabilir. Sınadıktan sonra bağlamak için bir kez onay ister. Onayladığınız sürüm uygulamanın veri klasörüne kopyalanır ve oradan çalışır.

Tarayıcıda oturum açma (OAuth) isteyen sunucular desteklenmez; erişim anahtarıyla çalışanlar desteklenir.

![Bağlantılar](docs/baglantilar.jpg)

## Bilgisayardaki programlar

Claude ve ChatGPT bir programı sizin ekranınızda açabilir, penceresine bakabilir, tıklayıp sürükleyebilir, yazabilir ve sonucu kontrol edebilir. Böylece yazdıkları programı size açtırmadan kendileri dener.

- Her program için iş başına bir kez izin istenir. Gönderme, silme ve ödeme adımlarında ayrıca sorulur. Parola alanlarını yalnızca siz doldurursunuz.
- Ajan yalnızca izin verdiğiniz programın pencerelerini görür ve kullanır. Saydam bir pencerede (ekranda gezen bir karakter gibi) arkasındaki kısım da görünür. Komut satırları, kayıt defteri, dosya gezgini, parola yöneticileri ve kendi tarayıcınız hiç açılamaz.
- Pencereye bakmak ve düğmelerin çoğuna basmak farenizi kullanmaz. Fare ya da klavye gerekirse ajan üç saniye boyunca dokunmamanızı bekler, ekranın üstünde bir yazı çıkar. Fareyi oynattığınız ya da bir tuşa bastığınız anda bırakır.
- Ajanın kendisi için açtığı program iş bitince kapanır, sizin denemeniz için açtığı açık kalır.
- *Ayarlar > Genel > Ajanlar program kullanabilsin* ile kapatılır.

## Birden çok bilgisayar

*Ayarlar > Eşitleme*'ye boş ve özel bir GitHub deposunun adresini yazın. Sohbetler, planlar ve ekler bu depoda eşitlenir. Hesap girişleri, ayarlar ve ajanların ayrıntılı adım kayıtları her bilgisayarda ayrı kalır. Herkese açık bir depoya sohbet gönderilmez.

- Bir projede aynı anda tek bilgisayar çalışır, diğerleri sohbeti yalnızca okur.
- *Öbür bilgisayarda devam et* çalışmayı durdurur, bitmemiş dosyaları projenin kendi deposunda `orchestrator/devam` dalına gönderir ve projeyi bırakır. Kendi dallarınıza ve commit'lerinize dokunulmaz.
- Öbür bilgisayarda aynı depoyu bağlayın, listedeki projeye tıklayıp klasör seçin. Yarım kalan iş *Devam et* ile sürer. Orada farklı dosyalar varsa önce `orchestrator/yedek-…` dalında saklanır.
- `.gitignore` ile dışarıda bırakılanlar, `.env` gibi şifre dosyaları ve 95 MB'tan büyük dosyalar gönderilmez.
- İki bilgisayarda da Git kurulu olmalıdır.

## Tarayıcıda iş yapma

Ajanlar ayrı profilli bir tarayıcı penceresinde sayfa açar, okur ve form doldurur. Girişleri siz yaparsınız; parola, kod ve kart alanlarını ajan dolduramaz. Göndermeden, silmeden ve ödemeden önce izin istenir. Bu adımlar düğmenin adı, form gönderimi ve ajanın kendi bildirimiyle tanınır. Bu tanıma kusursuz değildir; önemli hesaplarda pencereyi izleyin.

## Proje paneli

- **İşler**: projenin sohbetleri, durumları ve çalışan ajanlar.
- **Bağlam**: her ajanın okuduğu talimatlar, sabitlenen dosyalar ve proje klasörü.
- **Zamanlanmış**: belirli gün ve saatte başlayan işler. Sohbette "her pazartesi 9'da..." diyerek de kurulur.
- **Özel görünüm**: sabitlediğiniz ya da ajanların hazırladığı sayfa, tablo ve belgeler.
- **Ofis**: ajanların o an ne yaptığını gösteren pixel-art ofis.

![Bağlam sekmesi, koyu tema](docs/baglam.jpg)

![Ofis](docs/ofis.jpg)

## Birden fazla hesap

Aynı sağlayıcıdan istediğiniz kadar hesap ekleyebilirsiniz. Her hesabın oturumu kendi klasöründe durur (`CLAUDE_CONFIG_DIR`, `CODEX_HOME`). Her sağlayıcıda aynı anda **bir** hesap etkindir ve bunu yalnızca siz değiştirirsiniz. Kota dolunca uygulama aynı sağlayıcının başka hesabına kendiliğinden geçmez: OpenAI koşulları kullanım sınırlarını aşmayı yasaklar, ChatGPT ile giriş koşulları hesap döndürmeyi açıkça sayar; Anthropic'in sınırları da bireysel ve olağan kullanıma göredir.

Antigravity CLI oturumları ayıramadığı için tek hesap destekler.

## Kota bilgisi

- Claude Code: `/usage` komutu ve çalışma sırasındaki sınır olayları. Model çağrısı yapmaz.
- Codex: `codex app-server` içindeki `account/rateLimits/read`.
- Antigravity CLI: belgelenmiş alanları olmadığından "bilinmiyor" gösterilir.

## Güvenlik

- Uygulama hiçbir hesap parolasını ya da oturum anahtarını okumaz; oturumlar CLI'lerin kendi klasörlerinde kalır.
- Bağlantı için girdiğiniz erişim anahtarı Windows hesabınıza bağlı olarak şifreli saklanır.
- Tartışma ve plan salt okunurdur. Uygulama aşamasında Codex kendi korumalı alanında, Claude Code kendi otomatik izin denetimiyle çalışır. Kendi başına izin veremedikleri adımı sohbette size sorarlar. Kendiliğinden başlayan zamanlanmış işlerde bu adımlar reddedilir.
- Her uygulamadan önce ve sonra proje dosyalarının kopyası uygulamanın kendi veri klasöründe saklanır; projenizin git deposuna dokunulmaz.
- Arayüz yalnızca bu bilgisayardan, uygulamanın açtığı pencereden erişilebilir.

Veriler `%USERPROFILE%\.multi-agent-orchestrator` klasöründedir.

## Geliştirme

```powershell
dotnet test tests/Core.Tests
```

- `src/Core`: motor, sağlayıcılar, kota ve görev dağıtımı. Yeni sağlayıcı için `IProvider` uygulayıp `src/App/Program.cs` listesine ekleyin.
- `src/App`: yerel sunucu, pencere ve arayüz (`wwwroot`).
- `office-sim`: pixel-art ofis; canlı akışı okur ([docs/EVENTS.md](docs/EVENTS.md)).

## Lisans

[MIT](LICENSE). `office-sim/fonts` içindeki yazı tipleri SIL Open Font License ile dağıtılır.
