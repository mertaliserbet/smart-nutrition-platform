# 12 — Güncel sorumluluklar, özellik durumu ve açık kararlar

Genel durum matrisi **22.11.2026 / `4f160b3`** kaynak incelemesine dayanır; AI/katalog/tahlil satırları **28.11.2026 / `3870991`** yerel kaynağı ve 3 Aralık ürün kararlarıyla güncellenmiştir. Güncel uygulama ile geçmiş teslim beyanları ayrılmıştır. Bu belge güncellemesinde servis/test/cihaz çalıştırılmadı, uygulama DB'sine bağlanılmadı. Özellik için “kod mevcut”, “geçmişte test edildiği raporlanmış” ve “yeni ortamda doğrulanmış” farklı kanıtlardır.

**U7 sözleşme güncellemesi: 29.11.2026.** Kullanıcı bu çalışmada ortak onayı ve belge değişikliği/PR yetkisini teyit etti. Ortak main'deki Mert commit'leri dc14ff5 (ürün/görev akışı) ve a1319ac (AGENTS/README onay ayrımı) incelendi; paket a1319ac tabanındadır. Aşağıdaki laboratuvar kararları onaylı geliştirme sözleşmesidir; backend/React/Flutter/migration teslimi değildir.

## Görev sahipliği ve çalışma ilkeleri

Mert ağırlıklı Flutter/mobil, Uğur ağırlıklı React/web geliştirir. **Backend/API/DB/migration/test/entegrasyonu ikisi de üstlenebilir**, önceki geliştiricinin modülü kalıcı özel alan değildir. Sorumluluk güncel görev ve izinli dosyalara göre belirlenir. AI ortaktır; her işte tek değişiklik sorumlusu atanır.

Güncel yazma/Git/koordinasyon kuralları [AGENTS.md](../AGENTS.md) ve güncel kullanıcı talimatına tabidir. Aynı checkout'a iki oturum yazmaz; aynı dosya/özellik ve özellikle AppDbContext, EF migration, ModelSnapshot, Program.cs, ortak yapılandırmalar ve ortak sözleşmede koordinasyonsuz paralel yazma olmaz. Görev devrinde dosya listesi, mevcut diff, bağımlılık ve doğrulama sınırı paylaşılır.

Mert'in yerel main, Uğur'un fork/feature branch → ortak main PR modeli korunur; kullanıcı talimatı olmadan Git işlemi veya belge değişikliği yapılmaz. Eski plandaki kalıcı “backend/docs yalnız Uğur” ve herkese zorunlu feature branch hükümleri geçerli çalışma kuralı değildir. M1–M6/U1–U6 tarihsel görev kimlikleridir; yeni işe başlamanın zorunlu şartı değildir.

Sözleşme değişikliği diğer geliştiriciye method/route/DTO, profil/yetki, hata, migration, istemci etkisi ve test durumu ile aktarılır. Önceki API'yi kullanan istemciyle uyum kontrol edilmeden yeni kategori/açılım entegrasyonu tamamlandı sayılmaz. Bayrak kapatmak eski istemciye dönüşü tek başına güvenli yapmaz; bilinmeyen kategori satırları da değerlendirilir.

## 3 Aralık 2026 — AI ve entegrasyon görevleri

**Durum: ürün kararları ve görev dağılımı kesin. Besin kataloğunun M8/M8.1/M8.2 uygulama ve test durumu aşağıda güncellenmiştir; görev tablosu diğer işlerin tamamlandığı anlamına gelmez.** Yemek analizi Gemini API ile ASP.NET Core backend üzerinden yürütülecek, enerji/makrolar doğrulanmış katalogdan hesaplanacak ve MealLog için kullanıcı onayı gerekecektir. Mevcut öğünler, kişisel hedefler ve Dashboard korunur. Tahlilde mobil yükleme/geçmiş/durum/paylaşım; React webde belge/sonuç inceleme, manuel giriş, uzman düzeltme/doğrulama ve notlar bulunacaktır. Mobilde OCR, referans değerlendirmesi veya AI tahlil analizi gösterilmez. Ayrıntılı ürün akışının kaynağı [10](10_AI_SPEC.md)'dur.

| Mert | Görev | Uğur | Görev |
|---|---|---|---|
| M7 | Gemini araştırması ve prototip | U7 | Tahlil veri modeli ve API sözleşmesi |
| M8 | Besin kataloğu backend | U8 | Güvenli tahlil belge yönetimi ve yetkilendirme |
| M9 | Gemini backend entegrasyonu | U9 | PDF metin/tablo ayrıştırma |
| M10 | Besin eşleştirme ve makro hesaplama | U10 | Python/FastAPI OCR servisi |
| M11 | Flutter yemek analizi ve MealLog entegrasyonu | U11 | Tahlil backend entegrasyonu ve referans değerlendirmesi |
| M12 | Flutter tahlil yükleme ve paylaşım onayı | U12 | React diyetisyen tahlil paneli |
| M13 | Flutter tahlil geçmişi ve işlem durumu | U13 | Manuel tahlil girişi, uzman doğrulaması ve notlar |
| M14 | Mobil ve yemek analizi testleri | U14 | Geçmiş karşılaştırmaları, ML araştırması ve genel testler |

Her iki geliştirici kendi görevinin backend tarafını geliştirebilir. Ortak dosyalarda görev bazında tek değişiklik sorumlusu belirlenir; aynı anda iki migration üretilmez. U7 ile laboratuvar için pdfplumber ve özel ağda Python/FastAPI üzerinden yerel PaddleOCR yaklaşımı onaylanmıştır; üretim paket/model sürümleri ve OCR ölçümü henüz tamamlanmadı. Gemini için ayrı Python servisi zorunlu değildir.

Yemek hattında M7 araştırması, tahlil hattında U7 sözleşme çalışması ve U9/U10 uygunluk araştırmaları ilgili backend ve istemci görevlerine girdi sağlar. Açık teknik kararlar ilgili entegrasyondan önce ortak karara bağlanır; bağımsız işler ortak dosyalarda çakışmadan ilerleyebilir. M14/U14, mevcut öğün/hedef/Dashboard davranışını ve yeni onay/yetki akışlarını doğrulayacaktır.

### M8 / M8.1 / M8.2 — besin kataloğu uygulama ve doğrulama kaydı (30.11.2026)

Bu kayıt, yalnız besin kataloğu için belgedeki eski uygulama/kaynak/test durumu ifadelerinin yerini alır. Diğer alanların tarihsel durum ve test kayıtları güncellenmemiştir.

| Çalışma | Uygulama | Doğrulama |
|---|---|---|
| M8 — `dea4ddd` | FoodItem/FoodItemPortion, kaynaklı porsiyonlar, liste/Türkçe arama/detay API'leri, atomik ve mükerrersiz USDA aktarımı; API ve model sözleşmesi 04/05/06'da | Önceki M8 koşusu: 557 geçti, 3 Mailpit testi atlandı. Bu sayı M8.2 koşusu değildir |
| M8.1 — `857e89c` | Down işleminde parent→child tablo kilidi, eksik/geçersiz porsiyonun atlanıp özgün kaynağın korunması, 397 besin/281 porsiyon için kaynak–DB karşılaştırması ve iki yarış testi | Önceki M8.1 koşusu: 583 geçti, 3 Mailpit testi atlandı. Bu sayı M8.2 koşusu değildir |
| M8.2 — önceki çalışma | Backend içinde sabit katalog kopyası, JSON okunmadan önce bağımsız SHA-256 doğrulaması, eski kayıt özetlerinin korunması ve değiştirilmiş içerik regresyonları | Önceki M8.2 koşusu: derleme 0 uyarı/hata; 57 katalog birim testi ve 10 katalog entegrasyon/rollback testi geçti. Tam backend: 587 geçti, 3 Mailpit testi atlandı; toplam 590, başarısız yok |

Başlangıç kaynağı mevcut 397 USDA kaydıdır: Foundation 2026-10-29 (277) ve SR Legacy 2018-04 (120), lisans CC0 1.0 Universal. 281 kaynaklı porsiyon, 100 gram temeli, 95 eksik + 6 negatif değerin null kalması, kaynak kimlikleri/sürümleri ve 397 kayıt özeti korunmuştur.

Sabit dosya `backend/src/SmartNutrition.Api/Data/FoodCatalog/usda-catalog-2026-11-28.json`; SHA-256:
`1bd111b01e93fa3b8433abbfc2c15230bb0e0557863cd61377aac421e779a3cc`.
Yalnız satır sonları LF olarak sabitlenmiştir; JSON veri içeriği değişmemiştir. Gömülü kaynak adı `SmartNutrition.UsdaCatalog.json` korunur. Backend artık `previews/usda-tr-catalog/catalog.json` dosyasını derleme girdisi olarak kullanmaz. Önizleme/ikon üretimi kendi klasöründe kalır; sabit backend dosyası otomatik yeniden üretilmez. İçerik veya beklenen özet değişikliği ayrıca incelenmelidir.

Bu paragraf ve önceki M8 satırları tarihsel kayıttır; 15.12.2026'da katalog kaynağı proje besin veritabanıyla değiştirilmiştir (aşağıdaki bölüm).

İzole PostgreSQL 17 kullanıldı. İlk tam koşu PostgreSQL bağlantı sınırı (`53300`) nedeniyle başarısız oldu; uygulama/test kaynakları değiştirilmeden `dotnet test SmartNutrition.Backend.slnx --no-build --no-restore -- xUnit.MaxParallelThreads=4` ile tam paket yeniden çalıştırılıp yukarıdaki başarılı sonuç alındı. Atlanan üç test Mailpit ortamı gerektirir. `git diff --check` temizdir.

Uygulama DB'sine bağlanılmadı; uygulama DB'sine migration veya katalog aktarımı uygulanmadı. Bu kayıt dağıtımın veya gerçek kullanıcıya açılışın tamamlandığı anlamına gelmez. API sözleşmesi, veri modeli, mevcut migration'lar ve Uğur'un çalışmaları M8.2'de değişmedi. Bu paragraf M8.2 doğrulamasını kaydeder; sonraki M9/M10/M10.1 yemek/katalog durumu aşağıda ayrıca güncellenmiştir.

### Proje besin veritabanı — USDA kataloğunun yerine (15.12.2026)

Karar (Mert ve Uğur ortak onayı): USDA kataloğu kaldırıldı; katalog proje ekibinin oluşturduğu `backend/src/SmartNutrition.Api/Data/FoodCatalog/project-foods.json` dosyasından gelir. USDA verisine kayıtlarda başvuru yapılmaz. Eski gömülü USDA dosyası ve okuyucusu silindi.

- Kayıtlar malzeme (ingredient) veya standart tarifli yemek (dish) olur; her kayıt değerlerin pişmeden önce (raw), pişmiş (cooked) ya da hazır tüketilen (ready) ölçüme ait olduğunu belirtir. Yemek değerleri tariften hesaplanır.
- `20261215192905_ReplaceUsdaCatalogWithProjectFoods` category ve isActive sütunlarını ekler; mevcut USDA satırları silinmeden pasifleşir (geçmiş öğün/program referansları korunur). Proje kaydı varken Down reddedilir.
- Liste ve fotoğraf eşleşmesi yalnız aktif kayıtları kullanır. Aktarım komutu `--import-food-catalog` oldu. Kayıt değişikliği sürüm artışı ister.
- Web ikon kategorileri kayıttaki `category` alanından gelir; mevcut 36 Limely ikonu korunmuş, çorba/tencere yemeği/hamur işi için 3 ikon eklenmiştir. USDA kimliğine bağlı eski web eşleme listesi kaldırıldı.
- İlk içerik 66 malzeme ve 20 Türk yemeğidir. Değerler yaklaşıktır ve uygulama DB'sine aktarımdan önce diyetisyen incelemesi önerilir. Uygulama DB'sine migration veya aktarım uygulanmadı.

### M9 / M10 / M10.1 — FoodAnalysis ve katalog entegrasyonu (30.11.2026)

Bu bölüm yalnız yemek/katalog için önceki uygulanmamış/model seçilmemiş durum ifadelerinin yerini alır. Genel matrisin ve tahlil/OCR teslim notlarının diğer tarihsel değerlendirmeleri bu görevde güncellenmez.

| Çalışma | Kod ve sözleşme durumu | Doğrulama |
|---|---|---|
| M9 — 8ff5690 | ASP.NET Core Gemini servis katmanı; varsayılan yapılandırılabilir gemini-3.5-flash-lite, katı JSON ve görsel normalizasyonu, kullanıcı sahipliği/kota, FoodAnalysis yaşam döngüsü. Özellik varsayılan kapalı; anahtar User Secrets/ortam değişkeninde | Önceki M9 raporu: 657 backend testi geçti, 3 Mailpit testi atlandı. Bu sayı M10.1 koşusu değildir |
| M10 — mevcut çalışma ağacı | Katalog aday eşleştirme, doğrulanmış gram/kaynak porsiyon hesabı, kısmi toplamlar, ayrı açık onayla atomik MealLog/MealLogItem snapshot'ı, sahiplik FK'leri ve tek analiz/tek öğün koruması. 04/05/06 sözleşmeleri güncellendi | Önceki M10 raporu: 36 hedef test ve tam backend 693 başarılı/3 Mailpit atlanan. Uygulama DB'sine uygulanmış değildir |
| M10.1 — mevcut düzeltme | Genel MealLogResponse eski dokuz anahtara döndürüldü; DB onay kanıtı korundu. suggestionIndex kaynak ilişkisi birden çok ayrıştırılmış kalemde kullanılabilir; seçili bütün yemek/bileşen çift sayımı hâlâ reddedilir. Sahip kapsamlı tekrarlar kapalı özellik/dolu normal yükleme koşullarında hash kontrolüyle mevcut kaydı döndürür. İçerik engeli ve kesilmiş Gemini yanıtı ayrıldı | Bu görevde: derleme 0 uyarı/hata; FoodAnalysis/FoodCatalog/MealLog hedef koşusu 278 başarılı. Tam backend 715 başarılı, 3 Mailpit atlanan, toplam 718; hata yok. Flutter 779 başarılı. React 442 başarılı, 3 opt-in canlı HTTPS testi atlandı; kaynak/ayrıştırıcılar değiştirilmedi |

Komutlar: backend `dotnet build SmartNutrition.Backend.slnx --no-restore --disable-build-servers -m:1 -v:minimal`; `dotnet test SmartNutrition.Backend.slnx --no-build --no-restore --filter 'FullyQualifiedName~FoodAnalysis|FullyQualifiedName~FoodCatalog|FullyQualifiedName~MealLog' -- xUnit.MaxParallelThreads=4`; tam paket aynı komutun filtresiz biçimi. Mobil `flutter test --no-pub --reporter expanded`; web `npm test -- --reporter=dot`. Backend koşuları yalnız yeni, izole PostgreSQL 17 test DB'sindedir. `git diff --check` temizdir.

Gerçek HTTP testleri manuel/AI POST, detay/liste ve diyetisyen liste anahtarlarını denetler. foodAnalysisConfirmedAt DB'de kalır ve HTTP'ye çıkmaz; mevcut Flutter/React MealLog ayrıştırıcıları korunur. Yeni ortak alan/endpoint veya React değişikliği gerektiren bir sözleşme genişlemesi yapılmadı. Ayrı ve tek istekle sınırlı tekrar doğrulama yolu, normal kapasiteden bağımsızdır; kendi kapasitesi de dolarsa 429 döner. İçerik/hash ve kullanıcı kapsamı kontrolleri korunur.

M10.1 yeni migration üretmedi; bekleyen M10 migration/snapshot dosyaları korunmuştur. Uygulama DB'sine bağlanılmadı, migration/katalog aktarımı uygulanmadı. Canlı Gemini çağrısı yapılmadı. M7'nin gerçek fotoğraf prototip değerlendirmesi tarihsel araştırma kanıtıdır; M9 backend'in güvenli yapılandırma ve izinli görsellerle canlı doğrulaması sonraki görevdir. Atlanan React testleri ölçüm/görev/yorum için opt-in HTTPS koşularıdır; cihaz/tarayıcı veya mağaza yayını bu yerel testlerden çıkarılamaz. M11 mobil aday/miktar/önizleme/onay ekranları ve gerçek veri/yayın kapıları hâlâ ayrı kapsamdır.

### U7 ortak onay kaydı ve U8–U14 bağımlılıkları

- Kanonik adlar/enumlar [04](04_NAMING_CONVENTIONS.md), kalıcı hedef şema [05](05_DATA_DICTIONARY.md), method/route/DTO/hata/dosya limitleri [06](06_API_CONTRACT.md), güvenlik/temizlik [11](11_SECURITY_AND_RELEASE.md)'de tek kaynaktır. Belge yükleme ile çıkarım başlatma ayrılmıştır; eski POST lab-reports/ocr taslağı hedef endpoint değildir.
- Altıncı kategori lab_reports, ilişki kapsamlı tahlil ConsentRecord ve rapor bazlı LabReportShare birlikte gerekir. Yükleme izin vermez; yeni ilişki geçmiş grant devralmaz. Yeni manuel uzman kaydı yalnız onay metninin açık manuel kayıt amacıyla o ilişkiye paylaşılır. Sonraki uzmana eski not aktarımı kapsamı kapalı/açık karar olarak kalır.
- Eksik/nitel/eşitsizlikli değer, tarih hassasiyeti ve L/N/H kaynak işareti korunur; uygun olmayan karşılaştırma unknown'dur. Orijinal değişmez, düzeltme sürüm üretir, doğrulama belirli sürüme bağlıdır. Eski açıklama güncel sonuç değildir. Sistem tanı/tedavi üretmez.
- Çıkarımı uzman başlatır; tarama yüklemede yapılır. Geç/iptal edilmiş iş uzman düzeltmesini ezmez. pdfplumber/PaddleOCR yaklaşımı model doğruluğu veya klinik ML onayı değildir. Araştırma/prototip sınırı ve kaynaklar [10](10_AI_SPEC.md)'dadır.

| Görev | Sıradaki uygulama / bağımlılık | Bu belge paketindeki durum |
|---|---|---|
| U7 | Sözleşme ve fizibilite; ortak onay kullanıcı tarafından teyit edildi | Belge kapsamı tamamlandı; uygulama yok |
| U8 | Belge/özel depolama/tarama, sahiplik, onay/kategori/rapor seçimi ve iptal; temel şema | Geliştirilecek; M12'nin backend girdisi |
| U9 | Metin katmanı ayrıştırma, izinli/sentetik format kümesi, sayfa/satır eşleştirme | Geliştirilecek; U10 ile ortak dosya değiştirmeden ilerleyebilir |
| U10 | İzole yerel OCR; paket/model lisans ve hash sabitleme, CPU/başarım ölçümü | Geliştirilecek; gerçek OCR çıkarımı henüz denenmedi |
| U11 | U9/U10 iş entegrasyonu, sonuç/sürüm, referans kuralları ve son yetki kontrolü | U8 + U9/U10 çıktısına bağlı |
| U12 | React belge/sonuç birlikte gösterim, iş/hata/düzeltme ve erişim temizliği | U8/U11 API'sine bağlı |
| U13 | Manuel giriş, uzman doğrulaması ve not akışını tamamlama | U11/U12; manuel yol OCR'den bağımsız |
| U14 | Uyumlu geçmiş karşılaştırması, genel regresyon ve koşullu ML araştırması | Yeni yetki, iptal, sürüm ve silme kabul testleri dahil |

Ortak migration entegrasyon sırası **U8 temel şema → M8 katalog → U11 sonuç/işleme şeması** olarak planlanır; hazır/yürüyen migration varsa iki geliştirici mevcut sırayı koruyarak tek sorumlu altında uzlaştırır. Bu görevde Mert'in başka checkout'undaki commitlenmemiş işi veya uygulanan DB sürümü doğrulanmadı. Uygulama başlamadan mevcut migration tabanı ve tek dosya sorumlusu teyit edilir; aynı anda AppDbContext/ModelSnapshot/Program.cs düzenlenmez. Oluşturma ve gerçek uygulama DB'sine uygulama ayrı işlerdir; uygulama ayrıca açık yetki ve doğrulanabilir yedek ister.

U8'de ortak AppDbContext/ModelSnapshot, paylaşım modelleri/controller'ı, ilişki iptali ve Program.cs; U11'de sonuç/iş/sürüm eşlemeleri etkilenir. Yeni tahlil yolları WebSessionAuthentication.GuardAsync/no-store ve gerekli web proxy kapsamına alınır. M12'de Flutter'ın beş kategori ve null consentRecordId varsayımı kaldırılmadan altıncı kategori satırı açılamaz; M13 yalnız metadata/durum tüketir. Mevcut sentetik React tahlil türleri eksik değer/tarih/durumları kapsamadığından canlı DTO yerine kullanılamaz. Eski istemciyle uyum doğrulaması zorunludur.

Bu belge paketinde yalnız docs/04/05/06/07/08/10/11/12 değişir; AGENTS/README'deki a1319ac düzeltmesi korunur. Backend, istemciler, bağımlılıklar ve migration dosyaları değiştirilmez. Belge doğrulaması uygulama build/testi değildir; 28.11 repository dışı sentetik prototipin 41/41 sonucu yeni uygulama/CI/OCR testi sayılmaz.

## Uygulama ve doğrulama matrisi

| Alan | Mevcut kod | Test/kanıt düzeyi ve eksik doğrulama |
|---|---|---|
| Hesap/e-posta/JWT/refresh/W2/Admin MFA | ASP.NET Core, Flutter ve React temel oturum akışları mevcut | Auth/PostgreSQL/Mailpit ve istemci testleri var; tarihsel U5/U6 regresyon raporu mevcut. Üretim teslim/anahtar/proxy ve mobil platform doğrulaması ayrı |
| Parola sıfırlama | Backend, React fragment bağlantısı ve Flutter manuel kod formları mevcut; Admin MFA korunuyor | U5/U6 geçmiş raporu; M5 testleri/live probe kodu 4f160b3'te mevcut, bu görevde koşulmadı |
| Uzman/ilişki/izin | Aynı hesapla başvurunun backend desteği, onay, arama/davet, kabul/red/sonlandırma ve beş kategori mevcut | API/istemci testleri var; mobil Profil başvuru/durum ve onaylı panel geçişi geliştirilip doğrulanmadı. Yeni ortamın açılım/DB sürümü kontrol edilmedi |
| Program/sürüm | Backend ve React oluşturma/düzenleme/aktivasyon/arşiv/geçmiş; mobil aktif program okuma | Sahiplik/tek aktif/snapshot testleri var. Tam kişisel mobil editör veya genel atomik replace yok |
| Öğün ve yorum | Manuel CRUD, uzman okuma, mobil/web yorum ve tek düzey yanıt | API/DOM/widget testleri var; bildirim teslimi ve yorum düzenleme/silme/moderasyon yok |
| Su | Manuel CRUD/toplam, uzman su liste/toplam/geçmişi, Flutter beşinci kategori | API/React/mobil testleri var; WaterLogsEnabled kaynak varsayılanı false, gerçek ortam açılımı doğrulanmadı |
| Ölçüm/gelişim | Kilo/bel/kalça/göğüs/yağ CRUD, mobil ve web grafik | API/istemci testleri var; yeni izin oluşturma/açma Development şartına bağlı |
| Kişisel hedef | Beş nullable hedef, GET/PATCH upsert ve mobil düzenleme/gösterim | API/widget testleri var; otomatik öneri hesabı ve kişisel hedefin uzman paylaşımı yok |
| Günlük program–tüketim | Seçilen sürüm/gün, bilinen toplam/eksik değer ve kontrollü kcal farkı; mobil/web görünüm | API/istemci testleri var; genel uyum yüzdesi ve geçmiş aktivasyon çizelgesi yok |
| Görev | Backend, React atama/takip, Flutter liste/durum/geçmiş ve kategori | Snapshot/sürüm/yetki testleri, U6 web/API raporu ve mobil live probe var; hatırlatma gönderimi yok |
| Sağlık platformu ve API | Native okuma, açık ön plan upsert, bağlantı/receipt/özet ve manuel aktivite API'si | Sentetik reader/sync/API testleri ve probe dosyaları var. Fiziksel Android/HealthKit, gerçek sensör/native ID ve OS kapsamı bu incelemede doğrulanmadı |
| Manuel aktivite mobil formu | Ana sayfa hızlı işlem hâlâ önizleme | API varlığı UI teslimi değildir; gerçek manuel form/gelişmiş aktivite geçmişi eksik |
| Besin kataloğu/tarif/AI yemek | Proje besin veritabanı (15.12.2026; eski USDA satırları pasif), FoodItem API, M9 FoodAnalysis ve M10 aday/hesap/açık onay backend kodu mevcut; M10.1 uyumluluk düzeltmesi uygulandı | Yukarıdaki M10.1 yerel test kaydı günceldir; uygulama DB aktarımı, canlı Gemini backend doğrulaması ve M11 ekranları tamamlanmadı. Recipe ve otomatik kesin seçim yok |
| Tahlil belgesi/manuel giriş/OCR/LabInsight | Gerçek belge/DB/API akışı yok; React sentetik laboratuvar görünümü teslim değil | U7 şema/HTTP/güvenlik ortak onayı kaydedildi; U8–U14 uygulaması ve M12/M13 entegrasyonu yapılmadı. Yerel sentetik PDF prototipi gerçek OCR/e-Nabız testi değildir; klinik ML önerilmiyor |
| Bildirim/PDF/geniş Admin/Audit | Onaylı kapsam; yalnız uzman onayı audit'i ve uzman Admin ekranı mevcut | Teslim/dosya/moderasyon/operasyon şemaları ve uygulama açık |
| Tasarım | İki tema ve başlangıç tokenları kaynakta var | Nihai marka, tam erişilebilirlik ve bütün platform/görsel doğrulama ayrıca gerekli |

### Geçmiş test raporlarının sınırı

20.11.2026 tarihli U5/U6 kaydı, kod commit'i `1573fdd` ile gelen backend/React/gerçek Edge HTTPS doğrulamalarını raporlar; ortak main'e alınma commit'i `f4fcd50`dır. Ayrıntı ve komutlar [tarihsel koordinasyon kaydında](archive/2026-11-22/PARALLEL_WORK_PLAN_2026-11-19.md) korunur. React DOM, API/PostgreSQL ve gerçek Edge testleri ayrı kapsamlardır; danışan adımları API olabilir, Flutter/Health Connect/HealthKit cihaz testi değildir.

21.11.2026 `4f160b3` M5/M6 commit'i mobil reset, API/widget testleri ve live/device probe kaynakları içerir. Commit başlığı veya probe varlığı tek başına başarılı koşu kanıtı değildir; kullanılabilir komut/ortam/çıktı bulunmadan bütün mobil regresyon “doğrulandı” sayılmaz.

Geçmiş sayımlar README'ye güncel sonuç olarak taşınmamıştır. Bu görevde build/lint/unit/integration/E2E veya migration komutu çalıştırılmadı. Doküman/bağlantı kontrolleri uygulama testlerinin yerine geçmez.

## Kesinleşmiş 22 kararın korunması

Bu kayıt ürün kararlarını korur; ayrıntı kendi ana belgesindedir. Güncel kullanıcı talimatıyla 10'un yemek sağlayıcısı Gemini olarak, 11'in tahlil akışı mobil yükleme ve webde uzman doğrulaması olarak kesinleşmiştir; 21 görev bazlı sahipliği korur.

| No | Korunan karar | Ana kaynak |
|---|---|---|
| 1 | Tek aktif diyetisyen ve ilişki geçmişi | 01, 05/06 |
| 2 | Mobil/web başvuru ve aynı hesapta çift profil; Admin doğrulama, Flutter V1 danışan kullanımı ve uzman yönetimi web | 01, 07/08 |
| 3 | Arama/davet ve karşılıklı onay | 01, 06 |
| 4 | Tek aktif program, alternatifler ve sürüm geçmişi | 01, 05/06 |
| 5 | Diyetisyensiz kişisel hedef/program | 01, 06 |
| 6 | Atanmış programı yalnız yetkili uzman düzenler; tüketim serbest | 01, 06 |
| 7 | İlk sürüm öğün yorum/cevap/bildirim; sohbet sonraki sürüm | 01 |
| 8 | Kategori izni ve tahlilde ayrıca açık onay | 11 |
| 9 | Fotoğraf/galeri tahmini ve kullanıcı onayı; sürekli video sonraki aşama | 10 |
| 10 | Hibrit besin kaynağı ve özel tarif; yemek tanıma/porsiyon için backend üzerinden Gemini, enerji/makrolar doğrulanmış katalogdan | 10 |
| 11 | Mobil tahlil belgesi yükleme/paylaşım; webde manuel giriş ve uzman doğrulamalı yerel PDF/OCR; mobilde analiz gösterilmez | 07/08/10 |
| 12 | Referans karşılaştırması, doğrulanabilir ML opsiyonel, tanı/tedavi yok | 10 |
| 13 | Health Connect/HealthKit ve kaynak/tekilleştirme | 20 |
| 14 | Düzenlenebilir kişisel kalori/makro/su; uzman hedefi salt okunur | 01, 06 |
| 15 | Kilo/vücut ölçümleri, kaynak/geçmiş/grafik | 01, 07/08 |
| 16 | Görev/son tarih/durum ve isteğe bağlı hatırlatma tercihi | 01, 06 |
| 17 | Yetkili analiz/grafik, program uyumu ve PDF raporları | 01 |
| 18 | Admin doğrulama/kullanıcı/şikâyet/katalog/audit/sistem; varsayılan sağlık engeli | 01, 11 |
| 19 | E-posta/şifre/doğrulama/reset/güvenli oturum ve zorunlu Admin MFA | 06, 11 |
| 20 | Flutter, React, ASP.NET Core, PostgreSQL; gerektiğinde Python/FastAPI | 03 |
| 21 | Mobil/web ağırlıkları, backend ve ortak işlerde görev bazlı sorumluluk | AGENTS.md, bu belgenin ilk bölümü |
| 22 | Ortak premium UI/UX ve açık/koyu tema | 09 |

Sonraki ortak onaylı paketlerin güncel sonucu 04/05/06'da yer alır: kayıt/doğrulama/JWT/me/W2, uzman/MFA ve çift profil, ilişki/paylaşım, program sürümleri, refresh/reset güvenlik sürümü, manuel kayıtlar/hedefler, yorum, ölçüm, günlük karşılaştırma, görev, sağlık aktarımı, su paylaşımı ve henüz uygulanmamış U7 laboratuvar sözleşmesi. Bir paket onayı, kapsamı dışındaki gelecek şemaları onaylamaz.

## Kesinleşmiş çift profil ve mobil yönlendirme kararı

- Kullanıcı mobilde danışan olarak kayıt olur ve daha sonra mevcut hesabıyla diyetisyen başvurusu yapabilir. Tek User altında ClientProfile ve DietitianProfile birlikte bulunur; ikinci hesap oluşturulmaz. Mevcut backend başvuruda onaysız uzman profili oluşturur; Admin onayı uzman yetkisini açar. Başvuru/onay danışan profilini, öğünleri, ölçümleri, diğer kişisel kayıtları veya temel hesap rolünü değiştirmez.
- **Flutter V1 yalnız danışan kullanımına yöneliktir.** Onaylı diyetisyen mobilde kendi danışan özelliklerini kullanmaya devam eder; mobil diyetisyen yönetim paneli geliştirilmez.
- Mobil **Profil**, mevcut hesapla başvuru girişini ve güncel başvuru/onay durumunu gösterir. Onaylı diyetisyende **“Diyetisyen Paneline Git”** seçeneği bulunur.
- Bu seçenek güvenilir HTTPS web adresindeki çalışma alanını harici tarayıcıda açar. Web oturumu yoksa aynı e-posta/şifreyle ayrıca giriş yapılır; mobil JWT/refresh token web adresine, URL'ye veya tarayıcıya aktarılmaz. Yeni oturum aktarımı tanımlanmaz.
- Aynı kullanıcı, onaylı diyetisyen profiliyle web çalışma alanına erişir; yeni hesap gerekmez. Bekleyen/onaysız kullanıcı erişemez. Mevcut backend başvuru ve yetkilendirmesi ile [04](04_NAMING_CONVENTIONS.md)/[05](05_DATA_DICTIONARY.md)/[06](06_API_CONTRACT.md) sözleşmeleri korunur.

**Uygulama durumu:** karar kesindir; mobil Profil başvuru erişimi, durum gösterimi ve onaylı panel seçeneği geliştirilip doğrulanmış değildir. Ayrıntılı hedef davranış [01](01_PROJECT_SCOPE.md), mobil kaynak durumu [07](07_MOBILE_SPEC.md), web oturumu/erişimi [08](08_WEB_SPEC.md)'dedir.

## Açık kararlar ve somut uyuşmazlıklar

### AI ve tahlil için kalan teknik/yayın kararları

| Konu | Açık karar |
|---|---|
| Gemini modeli ve kullanım sınırları | Varsayılan gemini-3.5-flash-lite ve yapılandırılabilir uygulama kotaları M9 ile seçildi; gerçek Google proje kotası/maliyet ve sağlayıcı koşulları canlı doğrulamada kontrol edilecek |
| Gemini ve yemek görüntülerinin mahremiyeti | Veri işleme koşulları ve yemek görüntülerinin mahremiyeti; gerçek tahlillerin Gemini veya başka harici AI'ya gönderilmeyeceği kesindir |
| Besin kataloğu | 15.12.2026'dan itibaren kaynak proje besin veritabanıdır (malzeme + standart tarifli yemek, pişmeden önce/pişmiş/hazır ayrımı, sürümlü kayıt); önceki USDA kaynağı pasifleştirildi. M10 aday eşleştirmesi mevcut, otomatik kesin seçim yapılmaz; ek sağlayıcı önceliği açık |
| Yemek/katalog şemaları ve HTTP | FoodItem sözleşmesi M8 ile 04/05/06'da kesinleşti ve uygulandı. FoodAnalysis M9/M10/M10.1 sözleşmesi 04/05/06'da; Recipe kapsamı açık |
| Belge saklama ve gerçek veri | Storage sağlayıcısı/yer, aktif rapor/not/onay/audit/yedek süreleri ve hukuki dayanak. U7 teknik temizlik hedefleri yasal süre değildir; 30 günlük yedek adayı kesinleşmedi |
| PDF/OCR sürümü ve ölçümü | pdfplumber + yerel PaddleOCR yaklaşımı onaylı; kesin paket/model hash'leri, CPU limitleri ve izinli e-Nabız format doğrulaması U9/U10'da |
| Analit/birim ve not aktarımı | Doğrulanmış eşleştirme/dönüşüm kaynağı; eski uzman notlarının yeni ilişkiye açık aktarım kapsamı. Kaynak seçilmeden otomatik dönüşüm veya not devri yok |
| Migration uygulaması | U8 → M8 → U11 planı; mevcut yürüyen iş, gerçek DB sürümü, görev bazlı tek sorumlu ve uygulama/yedek yetkisi ayrıca doğrulanır |

**Kod–onaylı sözleşme farkı:** U7 bölümleri 04/05/06'da ortak onaylı hedefi, mevcut envanterler çalışan kodu anlatır. Mevcut paylaşım hâlâ beş kategori ve null consentRecordId kabul eder; ConsentRecord/LabReport EF/API yoktur ve React görünümü sentetiktir. Manuel öğün dalı null AI/katalog referansı kuralını korur; M10 ayrı açık onaylı ai_assisted dalında doğrulanmış referansları kullanır. Mert'in a1319ac commit'i AGENTS/README'de danışanın belge paylaşım onayı ile diyetisyenin OCR doğrulamasını ayırmıştır; eski ifade sorunu kapanmıştır. U8/U11 uygulaması yeni sözleşmeye göre ayrıca yapılır; belge onayı çalışan özellik veya gerçek veri açılımı değildir.

### Diğer açık kararlar ve uygulama farkları

| Konu | Doğrulanan sınır / gereken karar |
|---|---|
| Mobil Profil akışının uygulanması | Ürün kararı kesindir; uygulama eksiktir. API ve eski DietitianAccountPage mevcut; aktif AuthGate /dietitian-account yolunu WebPanelPage'e çeviriyor, ProfilePage'de başvuru bağlantısı yok. React başvuru metni kullanıcıyı mobil Profil'e yönlendiriyor. Profil başvuru/durum ve onaylı panel geçişi ayrı kod görevi ve uygulama doğrulaması gerektirir; mevcut UI tamamlanmış sayılmaz |
| Ölçüm izninin üretim açılımı | CategoryEnabled body_measurements için hem Development hem flag istiyor. Üretimde yeni POST/PATCH true açılamıyor; mevcut izin okuması/geri çekmesi farklıdır. Kısıt kendi başına kaldırılmadı; üretim kapsamı ortak karar ister |
| İstek doğrulama ortaklığı | Eski controller'lar yalnız query anahtarlarını/pozitif sayfayı kontrol ederken yeniler tekrar/100 üst sınırını da denetler; register gibi eski uçlarda query guard'ı yok. Global katı kural varsayılmadı, yeni kod/limit kararı verilmedi |
| Hedef/program geçişi | Programsız hedef saklama ve içerik sürümleri kapandı; güvenli otomatik öneri, program makro hedefleri, genel atomik replace ve sahiplikler arası geçiş açık |
| Gün ve uyum | Su/karşılaştırma/sağlık için somut gün sınırı var; tüm uygulamanın kayıtlı danışan saat dilimi, geçmiş aktivasyon çizelgesi ve genel uyum formülü yok |
| Cihaz kapsamı | Gerçek Android/iOS izin/sensör/cihaz/OS testi, kararlı native ID ve destek listesi gerekli. Otomatik arka plan sync ve native silme delta entegrasyonu uygulanmış değil; eksik pencere silme sayılmaz |
| Uzman yaşam döngüsü/profil | Mesleki açıklama ve onay mevcut; belge yükleme, doğrulama ölçütleri, ret/yeniden başvuru/geri alma, genel profil düzenleme ve mobil MFA açık |
| Tarif/katalog/AI | FoodItem/proje besin veritabanı, FoodAnalysis, aday eşleştirme/hesap ve DB onay kanıtı mevcut. Canlı backend/model doğruluğu, M11, ek kaynak önceliği ve tarif bileşen/porsiyon/görünürlük/geçmiş kapsamları açık; 10 |
| Laboratuvar/OCR | Şema, HTTP, rapor seçimi, uzman başlatması, sürüm/doğrulama ve LabInsight biçimi U7'de kapandı. Analit/birim kaynağı, gerçek OCR başarımı, saklama/yayın kararları ve uygulama/entegrasyon testleri kaldı; mobilde sonuç analizi gösterilmez |
| İletişim ve PDF | Yorum düzenleme/silme/moderasyon, bildirim/hatırlatma kanalı/teslimi, rapor DTO/dosya yetkisi ve PDF endpointi açık |
| Güvenlik ve yayın | Retention/silme/yedekten silme/veri hakları/ConsentRecord kanıtı, üretim SMTP/kalıcı teslim, ortak limit/proxy/anahtar/audit/izleme ve dağıtım açık; mevcut parola politikasının güçlendirilmesi/sızmış parola listesi kaynağı ayrı değerlendirme önerisi, mevcut kuralı değiştirmez; 11 |
| Sayısal ve istemci politikaları | Genel precision/yuvarlama, eski endpointlere ortak metin/pagination/idempotency politikası, kalıcı tema tercihi/nihai marka, ülke-dil/ücretli model açık |

Kod–onaylı ürün kararı farkları bu belgede bulgudur; kapsamdan çıkarma veya yeni davranış onayı değildir. Bağımsız izinli işler ilerleyebilir; çelişkili şema varsayılarak üretilmez.

## Belge birleştirme ve devir

Aktif ana belge sayısı 12'dir. 02'nin ürün akışları 01'e, yetkileri 06/11'e; 21'in su veri/API/güvenlik kuralları 05/06/11'e; paralel planın geçerli çalışma ilkeleri bu belgeye aktarılmıştır. 13–19'un onaylı ad/şema/HTTP kuralları 04/05/06/11'dedir; eski teklif seçenekleri güncel teknik sözleşme değildir.

Tüm 22 özgün docs belgesi ve önceki kök README [arşivde](archive/README.md) korunur. Arşivdeki test/teslim/PR ve hazırlık notları kendi tarihlerini anlatır; güncel uygulama durumu olarak kullanılmaz. Kalan ürün gereksinimleri aktif ana belgelerde korunmuştur.

Sonraki önerilen tek adım: U8 güvenli tahlil belge yönetimi/yetkilendirme geliştirmesini, burada onaylanan sözleşme ve görev bazlı ortak dosya sorumluluğu üzerinden başlatmak; gerçek veri açılımı ve migration uygulamasını ayrıca kapılarından geçirmek.
