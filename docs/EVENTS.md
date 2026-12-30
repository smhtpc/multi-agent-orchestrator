# Canlı etkinlik akışı (sürüm 1)

Orkestratör, ajanların durumunu JSON olayları olarak yayınlar. Pixel-art ofis bu akışı okur.

- Uç nokta: `GET /events` (Server-Sent Events, aynı origin; kimlik doğrulama çerezle otomatik).
- Her SSE mesajının `data` alanı tek bir JSON nesnesidir. `event:` adı kullanılmaz, `onmessage` yeterlidir.
- Bağlanınca önce `hello`, ardından o an var olan `run` ve her ajan için bir `agent` olayı gelir. Yeniden bağlanan istemci `hello` görünce sahnesini sıfırlamalıdır.
- Uygulama `office-sim/` klasörünü `/office/` altında sunar ve `/office/index.html` dosyasını bir iframe içinde gösterir. Göreli yollar kullanılmalıdır; `/events` mutlak yolu çalışır.

## Olaylar

```json
{"v":1,"type":"hello","ts":"2026-12-29T09:00:00.000Z"}
{"v":1,"type":"run","ts":"…","runId":"r1","phase":"debate","text":"Yaklaşım tartışılıyor"}
{"v":1,"type":"agent","ts":"…","runId":"r1","agentId":"r1-lead-claude","name":"Claude","provider":"claude","role":"lead","state":"debating","text":"SQLite öneriyor","taskId":null}
{"v":1,"type":"agent.removed","ts":"…","runId":"r1","agentId":"r1-t3"}
```

`agent` olayı her zaman ajanın **tam** güncel halidir (fark değil). İlk kez görülen `agentId` yeni ajandır.

| Alan | Değerler |
|---|---|
| `provider` | `claude`, `codex`, `gemini`; ileride yenileri eklenebilir (bilinmeyeni genel karakterle çizin) |
| `role` | `lead` (tartışan ve planlayan), `worker` (alt ajan), `reviewer` (denetleyen), `helper` (bir ajanın çağırdığı yardımcı) |
| `state` | `idle`, `thinking`, `debating`, `coding`, `reviewing`, `waiting_quota`, `done`, `error` |
| `text` | En fazla 140 karakter, konuşma balonu için; boş olabilir |
| `taskId` | Çalışılan plan görevi veya `null` |
| `model`, `effort` | Alt ajanın modeli ve eforu; bilinmiyorsa `null` |
| `account`, `fast` | Çalıştığı hesabın adı ve hızlı modda olup olmadığı; bilinmiyorsa `null` |
| `person`, `rank` | Ajanın seçilen dildeki adı ve rütbesi; `name` görevin adı olarak kalır |
| `parent` | Yardımcıyı çağıran ajanın `agentId` değeri; yoksa `null` |
| `act`, `verb`, `on` | O anki adım: türü (`think`, `web`, `page`, `read`, `find`, `run`, `edit`, `image`, `skill`, `tool`, `plan`, `wait`, `team`, `compact`, `retry`), ekranda görünen fiili ve neyin üzerinde olduğu |
| `since` | Adımın başladığı an |
| `run.phase` | `propose`, `debate`, `plan`, `approval`, `build`, `review`, `done`, `cancelled`, `failed` |

Bilinmeyen `type`, `state`, `role` ve ek alanlar yok sayılmalıdır.
