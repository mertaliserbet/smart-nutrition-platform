export const processingLabels = { queued: 'Kuyrukta', processing: 'İşleniyor', succeeded: 'Çıkarım tamamlandı', failed: 'Başarısız', cancelled: 'İptal edildi' }
export const verificationLabels = { unverified: 'Uzman doğrulaması yok', verified: 'Güncel sürüm doğrulandı', stale: 'Önceki doğrulama güncel değil' }
export const flagLabels = { low: 'Düşük', normal: 'Referans aralığında', high: 'Yüksek', unknown: 'Değerlendirilemedi' }
export const comparatorLabels = { equal: '=', less_than: '<', less_than_or_equal: '≤', greater_than: '>', greater_than_or_equal: '≥' }
export const dateKindLabels = { collection: 'Örnek alma tarihi', result: 'Sonuç tarihi', unknown: 'Tarih anlamı bilinmiyor' }
export const documentLabels = { quarantined: 'Güvenlik taraması bekleniyor', clean: 'Güvenlik taraması tamamlandı', rejected: 'Belge reddedildi', pending_deletion: 'Silinmesi bekleniyor', deleted: 'Belge silindi' }
const warnings: Record<string, string> = {
  missing_test_name: 'Test adı çıkarılamadı.', missing_unit: 'Birim eksik.', missing_value: 'Sonuç değeri eksik.', missing_reference: 'Referans bilgisi eksik.',
  ambiguous_number_format: 'Sayı biçimi belirsiz.', ambiguous_decimal_separator: 'Ondalık ayırıcı belirsiz.', low_ocr_confidence: 'OCR güveni düşük; kaynak belgeyle kontrol edilmelidir.',
  ocr_requires_expert_review: 'OCR satırı uzman incelemesi gerektirir.', unsupported_document_layout: 'Belgenin bazı alanları çıkarılamadı.',
  source_flag_conflict: 'Kaynak işareti ile sunucu karşılaştırması farklı.', unreliable_row_alignment: 'Satır hizalaması belirsiz.',
  nearby_unassociated_evidence: 'Yakındaki bazı belge alanları satıra bağlanamadı.', unreliable_ocr_row_alignment: 'OCR satır eşleşmesi belirsiz.',
  anchor_clipped: 'Kaynak alanı sayfa sınırında kırpıldı.', empty_page: 'Boş sayfa bildirildi.', empty_ocr_output: 'Sayfadan OCR sonucu çıkarılamadı.',
  external_extraction_unverified: 'Alan çıkarımı doğrulanmadı; her sonucu kaynak belgeyle karşılaştırın.',
  source_unit_unverified: 'Birim kaynak belgeyle doğrulanmadı. ng/L ile pg/L gibi farklı birimleri özellikle kontrol edin.',
  source_location_unverified: 'Satırın kesin konumu doğrulanmadı; kaynak sayfanın tamamını kontrol edin.',
  raw_value_not_unambiguous_number: 'Sonuç metni kesin bir sayıya ayrıştırılamadı; ham metni kontrol edin.',
  raw_reference_not_unambiguous_range: 'Referans metni kesin bir aralığa ayrıştırılamadı; ham metni kontrol edin.',
  source_date_unparsed: 'Tarih metni ayrıştırılamadı; kaynaktaki tarihi kontrol edin.',
  source_text_not_found: 'Bu satırın bazı alanları belirtilen sayfanın metin katmanında bulunamadı (görsel bölümde olabilir); değer, birim ve adı belgeyle karşılaştırın.',
  source_page_mismatch: 'Satır belgede başka bir sayfada görünüyor; kaynak sayfa numarasını kontrol edin.',
  duplicate_row_unconfirmed: 'Bu test sayfada çıkarılan satır sayısından daha az geçiyor; tekrar veya fazladan satır olabilir.',
  pages_without_rows: 'Bazı sayfalardan hiç satır çıkarılmadı; boş/ilgisiz sayfa mı yoksa atlanmış tablo mu kontrol edin.',
  no_rows_extracted: 'Bu sayfadan satır çıkarılmadı.',
  second_read_mismatch: 'Belge iki kez okundu ve bu satır iki okumada farklı çıktı; değer, birim ve referansı belgeyle mutlaka karşılaştırın.',
  second_read_extra_rows: 'İkinci okuma bu listede olmayan satırlar buldu; atlanmış bir test olabilir, belgeyi kontrol edin.',
  second_read_unavailable: 'Belgenin ikinci kontrol okuması yapılamadı; tüm değerleri belgeyle dikkatle karşılaştırın.',
}
export function warningLabel(code: string) { return warnings[code] ?? 'Ek teknik çıkarım uyarısı; kaynak belge üzerinden inceleyin.' }
export function labDate(value: string | null) { return value === null ? 'Bilinmiyor' : value.includes('T') ? new Intl.DateTimeFormat('tr-TR', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value)) : value.split('-').reverse().join('.') }
