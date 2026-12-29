# Ajan ofisi (office-sim)

Orkestratörün çalışmasını canlandıran, bağımlılıksız, izometrik piksel ofis. Derleme adımı yoktur.

- **Tek başına:** `index.html` dosyasına çift tıklayın; demo senaryosu oynar.
- **Uygulama içinde:** klasör `/office/` altında sunulur, `/office/index.html` iframe'de gösterilir. Sayfa aynı origin'deki `/events` akışına bağlanır. Iframe içinde demo hiç oynamaz. Sayfa bir sunucudan tek başına açılır ve akışa ulaşılamazsa demo başlar, arka planda bağlanmayı dener ve `hello` gelince canlıya geçer. Canlıyken bağlantı koparsa demo başlamaz; son sahne kalır ve rozet bunu söyler.
- `index.html?demo=1` doğrudan demoyu açar.

Olay biçiminin kaynağı `../docs/EVENTS.md` dosyasıdır.

| Durum | Ofiste |
|---|---|
| `idle` | Koltukta, puflarda ya da kahve makinesinde |
| `thinking` | Masasında; tartışma masasındaysa orada kalır |
| `debating` | Toplantı masasında |
| `coding`, `reviewing` | Masasında, ekranı buna göre değişir |
| `waiting_quota` | Şarj istasyonunda |
| `done` | Konfetiyle kutlar, sonra dinlenmeye geçer |
| `error` | Masasında, kırmızı ekran ve duman |

`worker` rolündekiler daha küçük çizilir ve aynı çalışmadaki liderinin yanında belirir. Bilinmeyen sağlayıcılar genel bir karakterle, sağlayıcı adından türetilen renkle çizilir. `run.text` beyaz tahtada, `run.phase` duvardaki ekranda görünür.

## Oyun

Taçlı karakter sizsiniz. WASD/ok tuşları ya da zemine tıklama yürütür, `E` etkileşir: ajanla konuşma, kahve alıp ikram etme, kediyi sevme. Bunlar yalnızca görseldir, orkestratörü etkilemez. Tekerlek yakınlaştırır, sürükleme kaydırır.

## Dosyalar

- `office-sim.js`: motor (`new OfficeSim(kap, { player, labels, hour, zoom })`, `sim.push(olay)`, `sim.on('event' | 'change' | 'select', fn)`)
  `sim.setMembers([{ provider, name, model, effort }])` çalışma yokken de ofiste duran ekibi verir, `sim.crack()` kırbaç animasyonunu oynatır, `hover` olayı imlecin altındaki ajanı bildirir. `hello` olayından sonra gelen ilk ajanlar kapıdan girmez, yerlerinde görünür.
- `app.js`: canlı bağlantı, demo ve yan panel
- `demo.js`: demo senaryosu
- `fonts/`: Jersey 10; tuval yazısı Tiny5'ten üretildi (ikisi de SIL OFL 1.1)
