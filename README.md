# Smart Nutrition Platform (Limely)

Yapay zekâ destekli beslenme ve diyetisyen platformu. Danışan günlük beslenmesini Flutter mobil uygulamasında takip eder, diyetisyen izin verilen kayıtları React web panelinden izler. İki istemci aynı ASP.NET Core API'sini ve PostgreSQL veritabanını kullanır.

Mersin Üniversitesi Bilgisayar Mühendisliği bitirme projesi · Mert Ali Şerbet ve Uğur Çetin

**Son güncelleme:** 30.12.2026 · **İncelenen kod:** `0b680e7`

## Özellikler

### Danışan (mobil)

- **Hesap:** kayıt, e-posta doğrulama, parola sıfırlama ve güvenli oturum. Aynı hesapla diyetisyen başvurusu yapılabilir.
- **Günlük takip:** öğün, su ve vücut ölçümü kaydı; enerji ve makro toplamları; kişisel hedefler ve grafikler.
- **Fotoğraftan yemek tanıma:** Google Gemini yemekleri önerir, kullanıcı besini ve porsiyonu seçer. Değerler besin kataloğundan hesaplanır ve kullanıcı onaylamadan öğün kaydı oluşmaz.
- **Besin kataloğu:** 66 malzeme ve 20 Türk yemeği, ev ölçüsüyle porsiyonlar.
- **Program ve görevler:** diyetisyenin atadığı haftalık program, günlük karşılaştırma, görev durumu ve öğün yorumlarına yanıt.
- **Tahliller:** PDF veya fotoğraf yükleme, güvenlik taraması, belge bazında gizleme ve paylaşım.
- **Paylaşım:** altı kategori için ayrı izin (program, öğün, ölçüm, görev, su, tahlil). Tahlil ayrıca açık onay ister.
- **Sağlık verisi:** Health Connect ve HealthKit üzerinden izinli okuma, ayrı onayla aktarım.

### Diyetisyen (web)

- **Genel bakış ve danışanlar:** takip listesi, bağlantı istekleri, davet kodu ve danışan detayı.
- **Program düzenleyici:** besin kataloğundan sürükle bırak, enerji ve makro özeti, şablon, sürüm geçmişi ve yazdırma.
- **Takip:** yorum bekleyen öğünler, görev atama, ölçüm ve su grafikleri, CSV olarak indirilebilen dönem raporu.
- **Tahlil inceleme:** özgün belge ile sonuçlar yan yana; otomatik çıkarım, düzeltme, uzman doğrulaması ve notlar. On iki öncelikli değer için seyir grafiği.

### Yönetici (web)

- Ayrı MFA girişi, diyetisyen başvurularını onaylama ve gerekçeyle reddetme.

Fotoğraf analizi bir tahmindir. Tahlil ekranları tanı veya tedavi önermez. Proje yerel geliştirme ortamında, yalnız sentetik veriyle çalıştırılır; canlı yayın koşulları [güvenlik belgesinde](docs/11_SECURITY_AND_RELEASE.md), açık işler [ekip planında](docs/12_TEAM_PLAN_AND_DECISIONS.md) izlenir.

## Teknolojiler

| Katman | Kullanılanlar |
|---|---|
| Mobil | Flutter, Dart, Material 3, health, flutter_secure_storage |
| Web | React 19, TypeScript 6, React Router 7, Vite 8 |
| Sunucu | .NET 10, ASP.NET Core, EF Core 10, Npgsql, MailKit, Otp.NET |
| Veritabanı | PostgreSQL 17 |
| Yemek tanıma | Google Gemini API (yalnız sunucudan çağrılır) |
| Tahlil çıkarımı | Python, FastAPI, pdfplumber, yerel PaddleOCR; ClamAV ile belge taraması |
| Test | xUnit, Vitest, Testing Library, Playwright, flutter_test, oxlint |

## Klasörler

| Klasör | İçerik |
|---|---|
| `mobile/` | Flutter danışan uygulaması |
| `apps/web/` | React diyetisyen ve yönetici paneli |
| `backend/` | API, migration'lar, testler ve yerel Docker Compose servisleri |
| `tools/lab-pdf-parser/`, `tools/lab-ocr-service/` | Tahlil PDF ayrıştırma ve yerel OCR |
| `tools/dev-seed/` | Sentetik örnek hesap ve kayıtlar |
| `docs/` | Kapsam, mimari, veri sözlüğü, API sözleşmesi ve diğer teknik belgeler |

## Yerel kurulum

Ortak başlatıcı Windows içindir.

**Gerekenler:** Docker Desktop, PowerShell 7, .NET 10 SDK, Node.js 22.13 veya üstü. Mobil için ayrıca Flutter (Dart 3.12.2 veya üstü) ve Android emülatörü. iOS derlemesi macOS ve Xcode gerektirir.

1. Depoyu indirin:

   ```powershell
   git clone https://github.com/mertaliserbet/smart-nutrition-platform.git
   cd smart-nutrition-platform
   ```

2. Paketleri kurun:

   ```powershell
   cd backend; dotnet restore; dotnet tool restore; cd ..
   cd apps/web; npm ci --include=optional; cd ../..
   cd mobile; flutter pub get; cd ..
   ```

3. [Backend kurulumunu](backend/README.md#2-gereksinimler-ve-kurulum) izleyerek veritabanı parolasını (`backend/.env`), bağlantı dizesini, JWT ve SMTP ayarlarını hazırlayın. Sırlar Git'e eklenmez.
4. [Web oturumu adımlarıyla](apps/web/README.md#web-oturumu-w2) localhost HTTPS sertifikasını oluşturun.
5. `Auth:WebSession:Origin` değerini `https://localhost:5173`, `Auth:WebSession:KeyRingPath` değerini Git dışındaki kalıcı bir klasör olarak ayarlayın.

Mevcut `.env` dosyasını, sırları veya veritabanı volume'unu yeniden oluşturup ezmeyin.

### İsteğe bağlı servisler

Bunlar olmadan da uygulama açılır; ilgili özellik kapalı kalır, elle kayıt çalışmaya devam eder.

- **Yemek tanıma:** `backend/` içinde kendi Gemini anahtarınızı User Secrets'a ekleyin:

  ```powershell
  dotnet user-secrets set "FoodAnalysis:Enabled" "true" --project src/SmartNutrition.Api
  dotnet user-secrets set "FoodAnalysis:ApiKey" "<anahtarınız>" --project src/SmartNutrition.Api
  ```

- **Otomatik tahlil çıkarımı:** `tools/lab-ocr-service/` servisi 127.0.0.1:8097 adresinde çalışır. API tarafında `LabReports:Analyses:Enabled`, `ServiceAddress` ve `ServiceKey` ayarlanır. Bu servis olmadan diyetisyen sonuçları elle girebilir.

## Çalıştırma

Depo kökünden:

```powershell
.\start.ps1
```

Başlatıcı PostgreSQL, Mailpit ve ClamAV'ı, API'yi, web'i ve varsa Android emülatöründe mobil uygulamayı aynı terminalde açar. Yerel Compose veritabanında bekleyen migration varsa önce `smart-nutrition-yedekler` klasörüne yedek alır, sonra uygular ve besin listesini yükler. Paket kurmaz, sır üretmez. `Ctrl+C` yalnız kendi başlattığı servisleri durdurur, veriler korunur.

| Bileşen | Yerel adres |
|---|---|
| Diyetisyen paneli | [localhost:5173/giris](https://localhost:5173/giris) |
| Yönetici girişi | [localhost:5173/yonetici-giris](https://localhost:5173/yonetici-giris) |
| API belgesi (Swagger) | [localhost:7099/swagger](https://localhost:7099/swagger) |
| API durumu | [live](https://localhost:7099/health/live), [ready](https://localhost:7099/health/ready) |
| Yerel e-posta kutusu | [127.0.0.1:8025](http://127.0.0.1:8025) |
| PostgreSQL | 127.0.0.1:5433 |
| ClamAV | 127.0.0.1:3310; ilk açılışta imza indirme birkaç dakika sürer |

İlk yönetici hesabı için [Admin kurulumuna](backend/README.md#admin-kurulumu-ve-mfa) bakın.

### Örnek veri

API çalışırken sentetik bir diyetisyen, danışanlar ve kayıtlar oluşturur. Yeniden çalıştırmak kayıtları çoğaltmaz. Hesap bilgileri betiğin başındadır.

```powershell
node --use-system-ca tools/dev-seed/seed-demo.mjs --api https://localhost:7099
```

### Android Chrome için yerel HTTPS

Web panelini emülatördeki Chrome'da açmak için, yalnız test emülatöründe ve PowerShell 7.5 veya üstüyle:

```powershell
adb devices
.\setup-local-https.ps1 -EmulatorId emulator-5580 # listeden kendi emülatörünüz
```

Yalnız açık CA sertifikası Android'in standart ekranından kurulur. Kişisel cihaza CA eklemeyin ve sertifika hatasını atlamayın. Ayrıntı ve geri alma adımları [mimari belgesindedir](docs/03_SYSTEM_ARCHITECTURE.md).

## Testler

| Klasör | Komutlar |
|---|---|
| `backend/` | `dotnet test SmartNutrition.Backend.slnx` |
| `apps/web/` | `npm run typecheck`, `npm run lint`, `npm test`, `npm run build` |
| `apps/web/` | `npm run test:e2e` (ayrı [test ortamı](apps/web/README.md#u5u6-gerçek-edge-https-testleri) gerekir) |
| `mobile/` | `flutter analyze`, `flutter test` |

Backend testleri [ayrı bir test veritabanı](backend/README.md#ayrı-geçici-postgresqlmailpit-ortamı) kullanır; uygulama veritabanını test hedefi yapmayın.

Bazı testler canlı dış servis veya ek ortam değişkeni ister ve bunlar yoksa atlanır; sonuçta atlanan test sayısını da kontrol edin. Tarihli sonuçlar [12 numaralı belgede](docs/12_TEAM_PLAN_AND_DECISIONS.md) tutulur.

## Teknik belgeler

| Belge | Konu |
|---|---|
| [01](docs/01_PROJECT_SCOPE.md) | Ürün kapsamı, roller ve kullanıcı akışları |
| [03](docs/03_SYSTEM_ARCHITECTURE.md) | Mimari, klasörler ve yerel altyapı |
| [04](docs/04_NAMING_CONVENTIONS.md) | Adlar ve terminoloji |
| [05](docs/05_DATA_DICTIONARY.md) | Veri modeli, alanlar ve kısıtlar |
| [06](docs/06_API_CONTRACT.md) | API uçları, yetki ve hatalar |
| [07](docs/07_MOBILE_SPEC.md) | Mobil ekranlar |
| [08](docs/08_WEB_SPEC.md) | Web ekranları |
| [09](docs/09_DESIGN_SYSTEM.md) | Tasarım sistemi |
| [10](docs/10_AI_SPEC.md) | Yapay zekâ, besin kataloğu ve tahlil kuralları |
| [11](docs/11_SECURITY_AND_RELEASE.md) | Güvenlik, mahremiyet ve yayın koşulları |
| [12](docs/12_TEAM_PLAN_AND_DECISIONS.md) | Görevler, durum ve kararlar |
| [20](docs/20_HEALTH_DATA_SYNC_CONTRACT.md) | Sağlık verisi aktarımı |

Bazı belgeler ve alt klasörlerdeki README dosyaları daha eski tarihli durum notları içerir; her belge kendi inceleme tarihini belirtir. [Arşiv](docs/archive/README.md) yalnız tarihsel kayıttır.

## Birlikte çalışma

Katkıdan önce [AGENTS.md](AGENTS.md) okunur. Mert ağırlıklı olarak mobil, Uğur ağırlıklı olarak web geliştirir; sunucu, test ve entegrasyon işleri göreve göre paylaşılır.
