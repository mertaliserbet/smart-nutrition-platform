export const processingLabels = { queued: 'Kuyrukta', processing: 'İşleniyor', succeeded: 'Çıkarım tamamlandı', failed: 'Başarısız', cancelled: 'İptal edildi' }
export const verificationLabels = { unverified: 'Uzman doğrulaması yok', verified: 'Güncel sürüm doğrulandı', stale: 'Önceki doğrulama güncel değil' }
export const documentLabels = { quarantined: 'Güvenlik taraması bekleniyor', clean: 'Güvenlik taraması tamamlandı', rejected: 'Belge reddedildi', pending_deletion: 'Silinmesi bekleniyor', deleted: 'Belge silindi' }
const warnings: Record<string, string> = {
  missing_test_name: 'Test adı çıkarılamadı.', missing_unit: 'Birim eksik.', missing_value: 'Sonuç değeri eksik.', missing_reference: 'Referans bilgisi eksik.',
  ambiguous_number_format: 'Sayı biçimi belirsiz.', ambiguous_decimal_separator: 'Ondalık ayırıcı belirsiz.', low_ocr_confidence: 'OCR güveni düşük; kaynak belgeyle kontrol edilmelidir.',
  ocr_requires_expert_review: 'OCR satırı uzman incelemesi gerektirir.', unsupported_document_layout: 'Belgenin bazı alanları çıkarılamadı.',
  source_flag_conflict: 'Kaynak işareti ile sunucu karşılaştırması farklı.', unreliable_row_alignment: 'Satır hizalaması belirsiz.',
  nearby_unassociated_evidence: 'Yakındaki bazı belge alanları satıra bağlanamadı.', unreliable_ocr_row_alignment: 'OCR satır eşleşmesi belirsiz.',
  anchor_clipped: 'Kaynak alanı sayfa sınırında kırpıldı.', empty_page: 'Boş sayfa bildirildi.', empty_ocr_output: 'Sayfadan OCR sonucu çıkarılamadı.',
}
export function warningLabel(code: string) { return warnings[code] ?? 'Ek teknik çıkarım uyarısı; kaynak belge üzerinden inceleyin.' }
export function labDate(value: string | null) { return value === null ? 'Bilinmiyor' : value.includes('T') ? new Intl.DateTimeFormat('tr-TR', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value)) : value.split('-').reverse().join('.') }
