import type { LabResultResponse } from './labReportApi'
import { labDate, warningLabel } from './labReportLabels'

const flagLabels = { low: 'Düşük', normal: 'Referans aralığında', high: 'Yüksek', unknown: 'Değerlendirilemedi' }
const comparatorLabels = { equal: '=', less_than: '<', less_than_or_equal: '≤', greater_than: '>', greater_than_or_equal: '≥' }
const reviewLabels = { pending_review: 'İnceleme bekliyor', accepted: 'Kabul edildi', excluded: 'Dışlandı' }
const sourceLabels = { pdf_text: 'PDF metin katmanı', ocr: 'OCR / belge çıkarımı', manual: 'Manuel kayıt' }
const dateKindLabels = { collection: 'Örnek alma tarihi', result: 'Sonuç tarihi', unknown: 'Tarih anlamı bilinmiyor' }
const shown = (value: string | number | null) => value === null || value === '' ? 'Bilinmiyor' : String(value)
export function LabResultTable({ results, selectedId, onSource, historical = false }: { results: LabResultResponse[]; selectedId?: string; onSource: (row: LabResultResponse) => void; historical?: boolean }) {
  if (results.length === 0) return <p className="lab-empty">Bu sürümde sonuç satırı yok.</p>
  return <div className="lab-table-scroll" tabIndex={0} aria-label="Tahlil sonuçları yatay kaydırma alanı">
    <table className="lab-result-table"><caption>{historical ? 'Geçmiş sürümün salt okunur sonuçları' : 'Güncel sürümün sonuç taslağı'}</caption>
      <thead><tr>{['Test', 'Sonuç', 'Birim ve referans', 'Kaynak ve işaretler', 'Tarih ve inceleme', 'Belgedeki alan'].map(title => <th scope="col" key={title}>{title}</th>)}</tr></thead>
      <tbody>{results.map(row => <tr key={row.id} className={row.id === selectedId ? 'lab-row-selected' : undefined}>
        <th scope="row">{shown(row.testName)}<small>Kod: {shown(row.testCode)}</small></th>
        <td><strong>{shown(row.rawValue)}</strong><small>Ham sonuç</small><span>Sayısal: {row.value === null ? 'Bilinmiyor' : `${row.comparator ? comparatorLabels[row.comparator] : 'İlişki bilinmiyor:'} ${String(row.value)}`}</span></td>
        <td><span>Ham birim: {shown(row.rawUnit)}</span><span>Birim: {shown(row.unit)}</span><span>Ham referans: {shown(row.rawReference)}</span><small>Alt: {shown(row.referenceLow)} · Üst: {shown(row.referenceHigh)}</small></td>
        <td><span>{sourceLabels[row.source]}</span><span>Kaynak işareti: {shown(row.sourceFlag)}</span><span>Sunucu bayrağı: {flagLabels[row.flag]}</span></td>
        <td><span>{dateKindLabels[row.dateKind]}</span><span>{labDate(row.sourceAt ?? row.sourceDate)}</span><small>Ham tarih: {shown(row.dateRaw)}</small><strong>{reviewLabels[row.reviewStatus]}</strong>{row.reviewReason !== null && <small>İnceleme gerekçesi: {row.reviewReason}</small>}
          {row.warnings.length > 0 && <ul className="lab-warnings" aria-label="Çıkarım uyarıları">{row.warnings.map((code, i) => <li key={`${code}:${i}`}>{warningLabel(code)} <code>{code}</code></li>)}</ul>}</td>
        <td>{row.sourceAnchors.length > 0 ? <button className="button button-secondary" aria-pressed={row.id === selectedId} onClick={() => onSource(row)}>Belgede göster<span className="sr-only">: {row.testName ?? row.testCode ?? 'Sonuç'}</span></button> : <span>Kaynak konumu yok</span>}</td>
      </tr>)}</tbody>
    </table>
  </div>
}
