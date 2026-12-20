import { useCallback, useRef, useState } from 'react'
import { EmptyState } from '../../core/components/EmptyState'
import { Pager } from '../../core/components/Pager'
import { WebSessionError } from '../auth/webSessionApi'
import { labAnalyteOptions } from './labAnalyteCatalog'
import { getLabResultHistory, LAB_HISTORY_PAGE_SIZE } from './labReportApi'
import { useLabRead } from './labPanelScope'
import { comparatorLabels, dateKindLabels, flagLabels, labDate, warningLabel } from './labReportLabels'
import { LabTrendChart } from './LabTrendChart'
import { isPlottedLabRow } from './labTrendSeries'

const shown = (value: string | number | null) => value === null || value === '' ? 'Bilinmiyor' : String(value)
const dateSourceLabels = { result: 'Satırdaki tarih', report: 'Raporun örnek alma tarihi', none: 'Tarih bilinmiyor' }

// The chosen analyte is owned by the panel so the key-value cards can open it; page, token and notice belong to one choice.
export function LabResultHistory({ clientId, analyteKey: key, onAnalyteChange, onOpenReport }: { clientId: string; analyteKey: string; onAnalyteChange: (key: string) => void; onOpenReport: (reportId: string) => void }) {
  const [paging, setPaging] = useState({ key, page: 1 }), token = useRef<{ key: string; value: string } | undefined>(undefined), [notices, setNotices] = useState({ key, text: '' })
  const page = paging.key === key ? paging.page : 1, notice = notices.key === key ? notices.text : ''
  const setPage = (next: number) => setPaging({ key, page: next }), setNotice = (text: string) => setNotices({ key, text })
  const analyte = labAnalyteOptions.find(option => option.key === key)
  const load = useCallback(async (signal: AbortSignal) => {
    if (!analyte) return undefined
    let result
    const previous = token.current?.key === analyte.key ? token.current.value : undefined
    try { result = await getLabResultHistory(clientId, analyte.code, analyte.unit, page, page > 1 ? previous : undefined, signal) }
    catch (error) {
      // Content changed between pages: never merge versions, restart from the first page.
      if (!(error instanceof WebSessionError && error.status === 409 && page > 1)) throw error
      result = await getLabResultHistory(clientId, analyte.code, analyte.unit, 1, undefined, signal)
      signal.throwIfAborted(); setNotices({ key: analyte.key, text: 'Karşılaştırılan raporlar değişti; sonuçlar ilk sayfadan yeniden okundu.' }); setPaging({ key: analyte.key, page: 1 })
    }
    token.current = { key: analyte.key, value: result.consistencyToken }
    return result
  }, [clientId, analyte, page])
  const state = useLabRead(load)
  const data = state.data
  const choose = (next: string) => { onAnalyteChange(next); setPaging({ key: next, page: 1 }); token.current = undefined; setNotices({ key: next, text: '' }) }
  const points = data ? data.items.filter(isPlottedLabRow) : []
  return <section id="lab-history-compare" className="card lab-history-compare" aria-label="Raporlar arası karşılaştırma">
    <header className="card-header"><div><h3>Raporlar arası karşılaştırma</h3>
      <p>Yalnız güncel sürümü doğrulanmış raporlardaki kabul edilmiş satırlar; analit kodu ve birim birebir eşleşir. Birim dönüşümü, ortak normal aralık veya klinik yorum yapılmaz.</p></div></header>
    <div className="lab-history-controls"><label>Analit ve birim<select value={key} onChange={event => choose(event.target.value)}><option value="">Analit seçin</option>
      {labAnalyteOptions.map(option => <option key={option.key} value={option.key}>{option.label}</option>)}</select></label></div>
    {notice && <p role="status" className="lab-notice">{notice}</p>}
    {!analyte ? <p className="lab-empty">Karşılaştırma için bir analit ve birim seçin.</p>
      : state.pending && !data ? <p role="status" className="lab-feedback">Karşılaştırma okunuyor…</p>
        : state.message ? <p role="alert" className="lab-feedback">{state.message}</p>
          : data && (data.totalCount === 0 ? <EmptyState icon="lab" title="Karşılaştırılabilir sonuç yok">Bu analit ve birimde, güncel sürümü doğrulanmış paylaşılan raporda kabul edilmiş satır bulunmuyor.</EmptyState> : <>
            {points.length === 0 ? <p className="lab-empty">Bu sayfada grafikte gösterilebilecek kesin sayısal ve tarihli sonuç yok; değerler tabloda.</p>
              : <div className="lab-history-chart"><LabTrendChart rows={data.items} unit={analyte.unit} label={analyte.label} />
                <p>Grafikte {points.length} kesin sayısal sonuç var{data.items.length > points.length ? `; diğer ${data.items.length - points.length} satır yalnız tabloda` : ''}. Yeşil bant her raporun kendi referans aralığıdır; artış veya azalış klinik değerlendirme değildir.</p></div>}
            <div className="lab-table-scroll" tabIndex={0} aria-label="Karşılaştırma tablosu yatay kaydırma alanı">
              <table className="lab-result-table"><caption>{analyte.label} · {data.totalCount} sonuç · kaynak listesi {data.analyteSource}</caption>
                <thead><tr>{['Tarih', 'Sonuç', 'Referans ve bayrak', 'Kaynak rapor', 'Uyarılar'].map(title => <th scope="col" key={title}>{title}</th>)}</tr></thead>
                <tbody>{data.items.map(row => <tr key={row.resultId}>
                  <th scope="row">{labDate(row.dateAt ?? row.date)}<small>{dateKindLabels[row.dateKind]} · {dateSourceLabels[row.dateSource]}</small><small>Ham tarih: {shown(row.dateRaw)}</small></th>
                  <td><strong>{shown(row.rawValue)}</strong><span>Sayısal: {row.value === null ? 'Bilinmiyor' : `${row.comparator ? comparatorLabels[row.comparator] : 'İlişki bilinmiyor:'} ${String(row.value)} ${row.unit}`}</span>{!isPlottedLabRow(row) && <small>Grafikte gösterilmedi</small>}</td>
                  <td><span>Ham referans: {shown(row.rawReference)}</span><small>Alt: {shown(row.referenceLow)} · Üst: {shown(row.referenceHigh)}</small><span>Sunucu bayrağı: {flagLabels[row.flag]}</span><small>Kaynak işareti: {shown(row.sourceFlag)}</small></td>
                  <td><span>{row.labName ?? 'Laboratuvar adı bilinmiyor'}</span><small>Sürüm {row.versionNumber} · Doğrulama: {labDate(row.verifiedAt)}</small>
                    <button className="button button-secondary" onClick={() => onOpenReport(row.labReportId)}>Raporu aç<span className="sr-only">: {labDate(row.dateAt ?? row.date)} tarihli sonuç</span></button></td>
                  <td>{row.warnings.length > 0 ? <ul className="lab-warnings" aria-label="Satır uyarıları">{row.warnings.map((code, i) => <li key={`${code}:${i}`}>{warningLabel(code)} <code>{code}</code></li>)}</ul> : <span>Yok</span>}</td>
                </tr>)}</tbody>
              </table>
            </div>
            <nav className="lab-pagination" aria-label="Karşılaştırma sayfaları"><Pager status={`Sayfa ${page} · ${data.totalCount} sonuç`} previousLabel="Önceki karşılaştırma sayfası" nextLabel="Sonraki karşılaştırma sayfası"
              previousDisabled={page <= 1 || state.pending} nextDisabled={page * LAB_HISTORY_PAGE_SIZE >= data.totalCount || state.pending}
              onPrevious={() => { setNotice(''); setPage(page - 1) }} onNext={() => { setNotice(''); setPage(page + 1) }} /></nav>
          </>)}
  </section>
}
