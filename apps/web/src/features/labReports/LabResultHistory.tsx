import { useCallback, useRef, useState } from 'react'
import { EmptyState } from '../../core/components/EmptyState'
import { WebSessionError } from '../auth/webSessionApi'
import { labAnalyteOptions } from './labAnalyteCatalog'
import { getLabResultHistory, LAB_HISTORY_PAGE_SIZE } from './labReportApi'
import type { LabResultHistoryItem } from './labReportApi'
import { useLabRead } from './labPanelScope'
import { comparatorLabels, dateKindLabels, flagLabels, labDate, warningLabel } from './labReportLabels'

const shown = (value: string | number | null) => value === null || value === '' ? 'Bilinmiyor' : String(value)
const dateSourceLabels = { result: 'Satırdaki tarih', report: 'Raporun örnek alma tarihi', none: 'Tarih bilinmiyor' }
const when = (row: LabResultHistoryItem) => row.dateAt ? Date.parse(row.dateAt) : row.date ? Date.parse(row.date) : null
// Only an exact (=) numeric value with a known date is a chart point; everything else stays in the table.
const plotted = (row: LabResultHistoryItem) => row.comparator === 'equal' && row.value !== null && when(row) !== null

export function LabResultHistory({ clientId, onOpenReport }: { clientId: string; onOpenReport: (reportId: string) => void }) {
  const [key, setKey] = useState(''), [page, setPage] = useState(1), token = useRef<string | undefined>(undefined), [notice, setNotice] = useState('')
  const analyte = labAnalyteOptions.find(option => option.key === key)
  const load = useCallback(async (signal: AbortSignal) => {
    if (!analyte) return undefined
    let result
    try { result = await getLabResultHistory(clientId, analyte.code, analyte.unit, page, page > 1 ? token.current : undefined, signal) }
    catch (error) {
      // Content changed between pages: never merge versions, restart from the first page.
      if (!(error instanceof WebSessionError && error.status === 409 && page > 1)) throw error
      result = await getLabResultHistory(clientId, analyte.code, analyte.unit, 1, undefined, signal)
      signal.throwIfAborted(); setNotice('Karşılaştırılan raporlar değişti; sonuçlar ilk sayfadan yeniden okundu.'); setPage(1)
    }
    token.current = result.consistencyToken
    return result
  }, [clientId, analyte, page])
  const state = useLabRead(load)
  const data = state.data
  const choose = (next: string) => { setKey(next); setPage(1); token.current = undefined; setNotice('') }
  const points = data?.items.filter(plotted) ?? []
  return <section className="card lab-history-compare" aria-label="Raporlar arası karşılaştırma">
    <header className="card-header"><div><h3>Raporlar arası karşılaştırma</h3>
      <p>Yalnız güncel sürümü doğrulanmış raporlardaki kabul edilmiş satırlar; analit kodu ve birim birebir eşleşir. Birim dönüşümü, ortak normal aralık veya klinik yorum yapılmaz.</p></div></header>
    <div className="lab-history-controls"><label>Analit ve birim<select value={key} onChange={event => choose(event.target.value)}><option value="">Analit seçin</option>
      {labAnalyteOptions.map(option => <option key={option.key} value={option.key}>{option.label}</option>)}</select></label></div>
    {notice && <p role="status" className="lab-notice">{notice}</p>}
    {!analyte ? <p className="lab-empty">Karşılaştırma için bir analit ve birim seçin.</p>
      : state.pending && !data ? <p role="status" className="lab-feedback">Karşılaştırma okunuyor…</p>
        : state.message ? <p role="alert" className="lab-feedback">{state.message}</p>
          : data && (data.totalCount === 0 ? <EmptyState icon="lab" title="Karşılaştırılabilir sonuç yok">Bu analit ve birimde, güncel sürümü doğrulanmış paylaşılan raporda kabul edilmiş satır bulunmuyor.</EmptyState> : <>
            <HistoryChart points={points} unit={analyte.unit} total={data.items.length} />
            <div className="lab-table-scroll" tabIndex={0} aria-label="Karşılaştırma tablosu yatay kaydırma alanı">
              <table className="lab-result-table"><caption>{analyte.label} · {data.totalCount} sonuç · kaynak listesi {data.analyteSource}</caption>
                <thead><tr>{['Tarih', 'Sonuç', 'Referans ve bayrak', 'Kaynak rapor', 'Uyarılar'].map(title => <th scope="col" key={title}>{title}</th>)}</tr></thead>
                <tbody>{data.items.map(row => <tr key={row.resultId}>
                  <th scope="row">{labDate(row.dateAt ?? row.date)}<small>{dateKindLabels[row.dateKind]} · {dateSourceLabels[row.dateSource]}</small><small>Ham tarih: {shown(row.dateRaw)}</small></th>
                  <td><strong>{shown(row.rawValue)}</strong><span>Sayısal: {row.value === null ? 'Bilinmiyor' : `${row.comparator ? comparatorLabels[row.comparator] : 'İlişki bilinmiyor:'} ${String(row.value)} ${row.unit}`}</span>{!plotted(row) && <small>Grafikte gösterilmedi</small>}</td>
                  <td><span>Ham referans: {shown(row.rawReference)}</span><small>Alt: {shown(row.referenceLow)} · Üst: {shown(row.referenceHigh)}</small><span>Sunucu bayrağı: {flagLabels[row.flag]}</span><small>Kaynak işareti: {shown(row.sourceFlag)}</small></td>
                  <td><span>{row.labName ?? 'Laboratuvar adı bilinmiyor'}</span><small>Sürüm {row.versionNumber} · Doğrulama: {labDate(row.verifiedAt)}</small>
                    <button className="button button-secondary" onClick={() => onOpenReport(row.labReportId)}>Raporu aç<span className="sr-only">: {labDate(row.dateAt ?? row.date)} tarihli sonuç</span></button></td>
                  <td>{row.warnings.length > 0 ? <ul className="lab-warnings" aria-label="Satır uyarıları">{row.warnings.map((code, i) => <li key={`${code}:${i}`}>{warningLabel(code)} <code>{code}</code></li>)}</ul> : <span>Yok</span>}</td>
                </tr>)}</tbody>
              </table>
            </div>
            <nav className="lab-pagination" aria-label="Karşılaştırma sayfaları"><button className="button button-secondary" disabled={page <= 1 || state.pending} onClick={() => { setNotice(''); setPage(page - 1) }}>Önceki<span className="sr-only"> karşılaştırma sayfası</span></button>
              <span>Sayfa {page} · {data.totalCount} sonuç</span><button className="button button-secondary" disabled={page * LAB_HISTORY_PAGE_SIZE >= data.totalCount || state.pending} onClick={() => { setNotice(''); setPage(page + 1) }}>Sonraki<span className="sr-only"> karşılaştırma sayfası</span></button></nav>
          </>)}
  </section>
}

function HistoryChart({ points, unit, total }: { points: LabResultHistoryItem[]; unit: string; total: number }) {
  if (points.length === 0) return <p className="lab-empty">Bu sayfada grafikte gösterilebilecek kesin sayısal ve tarihli sonuç yok; değerler tabloda.</p>
  const xs = points.map(p => when(p)!), ys = points.map(p => p.value!)
  const [x0, x1, y0, y1] = [Math.min(...xs), Math.max(...xs), Math.min(...ys), Math.max(...ys)]
  const x = (v: number) => 50 + (x1 === x0 ? 280 : (v - x0) / (x1 - x0) * 550), y = (v: number) => 176 - (y1 === y0 ? 76 : (v - y0) / (y1 - y0) * 146)
  return <figure className="lab-history-chart">
    <svg viewBox="0 0 640 214" role="img" aria-label={`${points.length} kesin sayısal sonuç, birim ${unit}. Ayrıntılar ve diğer ${total - points.length} satır tabloda.`}>
      <line x1="40" y1="190" x2="620" y2="190" className="lab-chart-axis" /><line x1="30" y1="10" x2="30" y2="190" className="lab-chart-axis" />
      <text x="34" y="14" className="lab-chart-label">{String(y1)} {unit}</text><text x="34" y="206" className="lab-chart-label">{String(y0)} {unit}</text>
      {points.map(p => <circle key={p.resultId} cx={x(when(p)!)} cy={y(p.value!)} r="5" className="lab-chart-point"><title>{`${labDate(p.dateAt ?? p.date)}: ${p.rawValue ?? p.value} ${p.unit}`}</title></circle>)}
    </svg>
    <figcaption>Yalnız “=” ilişkili sayısal ve tarihli sonuçlar nokta olarak çizilir; artış veya azalış klinik değerlendirme değildir.</figcaption>
  </figure>
}
