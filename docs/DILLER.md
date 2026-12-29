# Yeni bir dil ekleme

Her dil için [locales](../src/App/locales) altında bir UTF-8 JSON dosyası bulunur. Arayüz ve C# aynı dosyayı kullanır. Uygulama açılışta dosyaları bulur ve menüde her dilin kendi adını gösterir.

## Örnek olarak İtalyanca

1. Proje kökünde Python 3 ile dil dosyasını oluşturun.

   ```powershell
   python tools/locales.py --add it Italiano
   ```

2. `src/App/locales/it.json` dosyasında `messages` altındaki boş değerleri doldurun. Soldaki Türkçe anahtarları koruyun. Örneğin `"Klasör seç": "Scegli cartella"`. Uygun olduğunda `{0}` ve `{1}` gibi alanların sırası değişebilir. Her alanı kaynak metindeki kadar kullanın. Arayüzde düz metin ve tipografik tırnaklar kullanın.
3. Sözlükleri kontrol edin. İkinci komut Node.js ile her dilde arayüz betiklerini yükler ve ayar sekmelerini sınar.

   ```powershell
   python tools/locales.py
   node tests/locales.cjs
   ```

4. `dotnet publish src/App -c Release -o dist` ile dağıtımı güncelleyin. Yalnızca dil dosyası ekliyorsanız dosyayı doğrudan `dist/locales` içine de kopyalayabilirsiniz. Uygulamayı bildirim alanından tamamen kapatıp yeniden açın.

## Yeni metin ekleme

- JavaScript için `L("Kaydet")`, ofis için `window.officeText("Kaydet")`, C# için `I18n.T("Kaydet")` kullanın. Anahtarı doğrudan çift tırnakla yazın. Dinamik cümlelerde `L("{0} kaldırılsın mı?", name)` gibi tam cümleleri tercih edin. HTML içine giren kullanıcı verilerini `esc` ile kaçırın.
- Başlangıç HTML dosyalarındaki metinler ve `aria-label`, `title`, `data-tip`, `alt`, `placeholder` değerleri otomatik okunur.
- `python tools/locales.py --sync` eksik anahtarları mevcut çevirilere dokunmadan ekler. Boş değerler doldurulana kadar denetim hata verir. Kullanılmayan anahtarları kontrol edip elle kaldırın.
- Denetim eksik, boş, yinelenen ve kullanılmayan anahtarları, değişken uyuşmazlıklarını ve çeviri dışında kalan bazı Türkçe sabitleri yakalar. Dinamik üretilen metinleri, dilbilgisini ve taşmaları ayrıca gözden geçirin.
- Eksik çeviride Türkçe kaynak metin gösterilir. Dil kodu için `it` veya `pt-BR` gibi bir dil etiketi kullanın. Farklı alfabelerde ofis piksel yazı tipini, sağdan sola yazılan dillerde yerleşimi ayrıca sınayın.

## Arapça ve farklı alfabeler

Arapça seçildiğinde ana pencere ve gömülü ofis sağdan sola açılır. Kod, dosya yolları ve komut alanları soldan sağa gösterilir. Metin girişinde yön ilk güçlü karaktere göre belirlenir. Ofis tuvalinde Arapça, Hintçe ve Çince metinler sistem yazı tipiyle çizilir. Windows dil kodlarında zh-CN ve zh-Hans Çinceye, hi-IN Hintçeye, ar-SA ve ar-EG Arapçaya eşleşir. Çince paketi basitleştirilmiş yazı kullanır.
