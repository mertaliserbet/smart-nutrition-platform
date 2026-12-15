# 04 — Kanonik isimler ve terminoloji

Bu belge yalnız adlandırma kaynağıdır. Kalıcı alan/tip/ilişkiler [05](05_DATA_DICTIONARY.md), method/route/DTO/yetki [06](06_API_CONTRACT.md) içindedir. Bir kavramın burada bulunması uygulanmış tablo veya endpoint olduğu anlamına gelmez.

## Uygulanan kavramlar

| Kavram | Kanonik ad |
|---|---|
| Hesap / danışan / uzman profili | User, ClientProfile, DietitianProfile |
| Web oturumu / mobil refresh geçmişi | AuthSession, RefreshToken |
| Diyetisyen–danışan ilişkisi / kategori paylaşımı | DietitianClientRelationship, DataSharingPermission |
| Beslenme programı / içerik sürümü / program kalemi | NutritionPlan, NutritionPlanVersion, NutritionPlanItem |
| Seçili sürümle günlük karşılaştırma | NutritionPlanMealComparisonResponse, NutritionPlanMealComparison, MealLogNutritionSummary, NutritionValueSummary |
| Gerçek tüketim / tüketilen kalem / yorum | MealLog, MealLogItem, MealLogComment |
| Su / günlük toplam DTO'su | WaterLog, WaterLogDailyTotalResponse |
| Programsız kişisel hedefler | PersonalNutritionTarget |
| Vücut ölçümü | BodyMeasurement |
| Danışan görevi / değişmez görev sürümü | ClientTask, ClientTaskVersion |
| Aktarım bağlantısı / native kaynak başlığı | WearableConnection, WearableRecord |
| Normalize sağlık örneği / aktivite / aktarım makbuzu | HealthMetricSample, ActivityLog, WearableSyncBatch |
| Denetim olayı | AuditEvent |
| Besin kataloğu / kaynaklı porsiyon | FoodItem / FoodItemPortion |
| Yemek görseli analiz kaydı | FoodAnalysis |

NutritionPlanItem ayrı EF tablosu değildir; program/snapshot içindeki kalemdir. “Plan/program” aynı kavramdır. MealLog gerçek tüketim, NutritionPlanItem tavsiyedir. ClientTask C# asenkron Task tipi veya bildirimle eşanlamlı değildir.

## M8 — besin kataloğu adları

30.11.2026 M8 göreviyle FoodItem sözleşmesi kesinleştirilmiştir; Recipe ve FoodAnalysis bu paketin dışındadır.

| Kavram | Kanonik ad |
|---|---|
| Kaynak/sürüme bağlı katalog besini ve kaynaklı porsiyon | FoodItem, FoodItemPortion |
| Liste/detay ve porsiyon DTO'ları | FoodItemResponse, FoodItemPortionResponse |
| Tekrarlanabilir proje besin veritabanı aktarımı ve sonucu | FoodCatalogImporter, FoodCatalogImportResult |
| Repodaki proje besin veritabanı dosyası ve okuyucusu | `project-foods.json`, ProjectFoodCatalog |

15.12.2026 kararıyla (Mert ve Uğur ortak onayı) USDA kataloğu kaldırılmış, yerine proje besin veritabanı gelmiştir. `preparation` kodları `raw` (pişmeden önce ölçülmüş), `cooked` (pişmiş ölçülmüş), `ready` (hazır tüketilen) ve yalnız eski kayıtlar için `unknown`'dur; Türkçe karşılığı `preparationDescription` içindedir. Proje kayıtlarında `dataSource=project`, `sourceDataType` `ingredient` (malzeme) veya `dish` (standart tarifli yemek), `sourceFoodId` kaydın kalıcı kimliği, `sourceVersion` kayıt sürümüdür. `category` web besin ikon kategorisidir. Eski `usda` satırları `isActive=false` ile yalnız mevcut öğün/program referansları için tutulur. Türkçe ad/alternatifler editoryaldir. Alanlar [05](05_DATA_DICTIONARY.md), API/yetki [06](06_API_CONTRACT.md)'dadır.

## M9 — yemek analizi adları

30.11.2026 M9 göreviyle FoodAnalysis alanları ve yaşam döngüsü kesinleştirilmiştir. Kanonik adlar: FoodAnalysis, FoodAnalysisAcceptedResponse, FoodAnalysisResponse, FoodAnalysisSuggestion, FoodAnalysisAlternative, FoodAnalysisPortionRange, FoodAnalysisResult. İşleme servisleri FoodAnalysisService ve GeminiFoodAnalysisClient'tır. Model varsayılanı `gemini-3.5-flash-lite`, prompt/şema sürümü `food-recognition-m9-v1` olur. Model yapılandırılabilir; otomatik model geçişi/tekrar yoktur.

Durum kodları pending → processing → completed/failed; kesinti veya süresi dolma pending/processing → failed olabilir. Görsel değerlendirmesi food/non_food/uncertain, kalite usable/poor/uncertain, hazırlama raw/cooked/mixed/unknown olur. portionBasis visible_reference/not_estimable sağlayıcı şemasında bulunur; M9 bağımsız ölçek doğrulamadığından istemciye yalnız not_estimable ve null miktar/aralık sunar. confidence nullable öznel model bildirimidir; doğruluk yüzdesi değildir. FoodAnalysisStatus laboratuvar işlerinde kullanılmaz.

## M10 — eşleştirme, hesap önizlemesi ve öğün onayı

30.11.2026 M10 görevi ve ortak dosya yazma sırası teyidiyle kesinleşmiştir. Yeni adlar FoodAnalysisMatchesResponse, FoodAnalysisMatchResponse, FoodAnalysisCandidateResponse, FoodAnalysisMealPreviewRequest, FoodAnalysisMealPreviewResponse, FoodAnalysisMealItemPreviewResponse; servisler FoodAnalysisMatchingService ve FoodAnalysisMealService olur. Mevcut MealLog/MealLogItem, CreateMealLogRequest, PatchMealLogRequest ve RecordSource adları korunur; ikinci tüketim entity'si veya confirm endpoint'i oluşturulmaz.

Eşleşme status kodları exact/ambiguous/unmatched; matchKind name/alias/alternative/terms'tür. Bunlar sözcüksel aday sınıflarıdır, doğrulanmış besin eşdeğerliği/olasılık veya otomatik seçim değildir. `suggestionIndex` FoodAnalysis.suggestions dizisinde sıfır tabanlı kaynak konumudur; yeni manuel eklenen kalemde null olabilir. M10.1 ile tek bileşik öneri ayrı besinlere çevrilirken aynı kaynak konumu birden fazla kalemde bulunabilir; kaynak konumu bütün yemek seçildiği anlamına gelmez. `sourcePortionId` katalogdaki FoodItemPortion.sourcePortionId kimliğidir; `portionAmount` kullanıcının seçtiği kaynak ölçü miktarıdır.

## Korunan gelecek kapsamı

Recipe (özel tarif) adı ve açık alan adayları [05](05_DATA_DICTIONARY.md)'te korunur. FoodAnalysis M9 sözleşmesindedir; FoodItem kataloğu yukarıdaki M8 sözleşmesindedir. Laboratuvar adları aşağıdaki U7 sözleşmesinde kesinleşmiştir. Recipe için mevcut EF kaydı/servisi yoktur. Bildirim/PDF için kesinleşmemiş yeni entity, enum veya DTO adı türetilmez.

## U7 — onaylı laboratuvar adları, henüz uygulanmadı

29.11.2026 tarihli kullanıcı teyidi ortak onayı kaydeder. Şema [05](05_DATA_DICTIONARY.md), HTTP/DTO [06](06_API_CONTRACT.md), güvenlik [11](11_SECURITY_AND_RELEASE.md) kaynağıdır. Bu bölüm mevcut kodda kategori veya endpoint açmaz.

| Kavram | Kanonik ad |
|---|---|
| Danışana ait rapor / sonuç satırı | LabReport / LabResult |
| Orijinal belge / raporun ilişkiye paylaşılması | LabReportDocument / LabReportShare |
| Yerel metin/OCR çıkarım işi | LabProcessingJob |
| Değişmez içerik sürümü / uzman doğrulama kanıtı | LabReportVersion / LabReportVerification |
| Sürüme bağlı uzman notu veya kurallı açıklama | LabInsight |
| Amaç ve ilişki kapsamlı açık onay kanıtı | ConsentRecord |

| Tip/kod grubu | JSON değerleri |
|---|---|
| Yeni DataSharingPermission.category | lab_reports; mevcut beş kategori ayrıca korunur |
| LabReportSource / LabResultSource | document, manual / pdf_text, ocr, manual |
| LabDocumentStatus | quarantined, clean, rejected, pending_deletion, deleted |
| LabProcessingStatus | queued, processing, succeeded, failed, cancelled |
| LabVerificationStatus (türetilen) | unverified, verified, stale |
| LabResultReviewStatus | pending_review, accepted, excluded |
| LabResultChange.operation | add, update, exclude |
| LabFlag | low, normal, high, unknown |
| LabValueComparator | equal, less_than, less_than_or_equal, greater_than, greater_than_or_equal |
| LabDateKind | collection, result, unknown |
| LabInsightMethod | expert_note, reference_rules |
| ConsentRecord.consentType / scope | lab_report_sharing / relationship |

Belgedeki L/N/H metni `sourceFlag`tır; `flag` sunucunun referans karşılaştırmasıdır. İkisi aynı alan değildir. Çıkarım başarısı uzman doğrulaması değildir; FoodAnalysisStatus laboratuvar işlerinde kullanılmaz. `processing` operasyonel durumdur; raporda henüz iş yoksa processingStatus null'dır.

Ortak metadata DTO'su LabReportSummaryResponse, içindeki belge özeti LabDocumentSummary'dir. Sonuç, iş, paylaşım, sürüm, doğrulama ve not DTO'ları sırasıyla LabResultResponse, LabProcessingResponse, LabReportShareResponse, LabReportVersionInfo/LabReportVersionResponse, LabReportVerificationResponse ve LabInsightResponse adlarını kullanır. İstek adları ve alanları yalnız [06](06_API_CONTRACT.md)'da tanımlanır; aynı amaç için mobil/web kopyası üretilmez.

## Kimlik ve dil kuralları

- userId User.id, clientId ClientProfile.id, dietitianId DietitianProfile.id anlamındadır; birbirlerinin yerine kullanılamaz. Dış kaynağın externalRecordId değeri string'dir, UUID olması gerekmez.
- C# tip/property PascalCase, Dart/TypeScript property camelCase; aynı kavram ve JSON anahtarı korunur. JSON camelCase, PostgreSQL tablo/sütun adları snake_case, tablolar çoğuldur.
- C# dosyaları PascalCase.cs, Dart dosyaları snake_case.dart; React bileşenleri PascalCase.tsx, yardımcılar camelCase.ts; mevcut feature düzeni korunur. HTTP kaynakları çoğul kebab-case ve `/api/v1` altındadır.
- MealLog yerine FoodRecord, aynı login için SignIn/Authenticate veya farklı istemciye ikinci yanıt modeli üretilmez. Aynı platformda sözleşme modelleri gereksiz kopyalanmaz.
- Birim adları açıktır: Kcal, Grams, Ml, Kg, Cm, Percent, Minutes, Km, Bpm. `...At` instant, `...Date` takvim günüdür. DayOfWeek ISO 1=Pazartesi…7=Pazar; null tüm günlerdir.
- Yeni boolean'larda is/has kullanımı tercih edilir; mevcut ConsentRecord.granted sırf bu nedenle isGranted yapılmaz.
- Dal, commit/PR başlığı, dosya, klasör ve modül adlarında geliştirme aracı adı kullanılmaz; proje amacı esas alınır. İşlem/yazma izinleri [AGENTS.md](../AGENTS.md) içindedir.

## Uygulanan enum ve kodlar

| Tip/kod grubu | JSON değerleri |
|---|---|
| UserRole | client, dietitian, admin |
| MealType | breakfast, lunch, dinner, snack, other |
| RelationshipStatus | pending, active, rejected, ended |
| NutritionPlanStatus | draft, active, archived |
| RecordSource | manual, wearable, ai_assisted |
| ClientTaskStatus | pending, in_progress, completed, cancelled |
| DataSharingPermission.category | nutrition_plans, meal_logs, body_measurements, client_tasks, water_logs |
| WearableConnection.provider | health_connect, health_kit |
| WearableConnection.status / lastSyncStatus | active, revoked / never, succeeded, failed |
| Health metric | steps, distance, exercise, active_energy, heart_rate |
| Sync operation / hesaplama politikası | upsert, delete / conservative_overlap_v1 |

Enum'un sözlükte bulunması her endpointin bütün değerleri kabul ettiği anlamına gelmez. Örneğin manuel öğün/su/ölçüm POST'u yalnız manual kabul eder. integer enum kabul edilmez. C# AiAssisted/Dart aiAssisted farklı yazılsa da JSON ai_assisted kalır.

FoodAnalysisStatus için M9 durum kodları pending/processing/completed/failed değerleridir; completed yalnız analizin tamamlanmasıdır, danışan onayı değildir. Laboratuvarın onaylı fakat uygulanmamış kodları U7 tablosundadır.

## Değişiklik kuralı

Önce mevcut ad, alan ve route'u ara. Ortak sözleşme değişikliği iki geliştiricinin açık onayını gerektirir; güncel kullanıcı teyidi yeterlidir. Kod–belge çelişkisi yeni alias veya sessiz sözleşme değişikliğiyle giderilmez; somut fark [12](12_TEAM_PLAN_AND_DECISIONS.md)'de izlenir. Belge yazma ve Git izinleri sözleşme onayından ayrı olarak AGENTS.md'ye tabidir.
