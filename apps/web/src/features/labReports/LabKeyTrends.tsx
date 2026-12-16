import { useCallback } from 'react'
import { Icon } from '../../core/components/Icon'
import { labAnalyteOptions } from './labAnalyteCatalog'
import { getLabResultHistory, LAB_HISTORY_PAGE_SIZE } from './labReportApi'
import type { LabResultHistoryItem } from './labReportApi'
import { useLabRead, useLabRefresh } from './labPanelScope'
import { flagLabels, labDate } from './labReportLabels'
import { LabTrendChart } from './LabTrendChart'
import { formatLabNumber, keyLabValues, labHistoryTime, plottedLabRows } from './labTrendSeries'

type Series = { key: string; unit: string; items: LabResultHistoryItem[]; totalCount: number }
type Card = { title: string; group: string; series?: Series; otherSeries: number }

const latestTime = (series: Series) => Math.max(...series.items.map(row => labHistoryTime(row) ?? -Infinity))
async function readSeries(clientId: string, option: (typeof labAnalyteOptions)[number], signal: AbortSignal): Promise<Series> {
  const first = await getLabResultHistory(clientId, option.code, option.unit, 1, undefined, signal)
  // The server orders oldest first; for a long series the card shows the newest page.
  const lastPage = Math.ceil(first.totalCount / LAB_HISTORY_PAGE_SIZE)
  const page = lastPage > 1 ? await getLabResultHistory(clientId, option.code, option.unit, lastPage, first.consistencyToken, signal) : first
  return { key: option.key, unit: option.unit, items: page.items, totalCount: first.totalCount }
}

export function LabKeyTrends({ clientId, onSelect }: { clientId: string; onSelect: (analyteKey: string) => void }) {
  const load = useCallback(async (signal: AbortSignal): Promise<Card[]> => Promise.all(keyLabValues.map(async value => {
    const options = labAnalyteOptions.filter(option => (value.codes as readonly string[]).includes(option.code))
    const found = (await Promise.all(options.map(option => readSeries(clientId, option, signal)))).filter(series => series.totalCount > 0)
    const series = found.sort((a, b) => latestTime(b) - latestTime(a))[0]
    return { title: value.title, group: value.group, series, otherSeries: Math.max(found.length - 1, 0) }
  })), [clientId])
  const state = useLabRead(load)
  useLabRefresh(state.revalidate)
  return <section className="card lab-key-trends" aria-label="Öne çıkan değerler">
    <header className="card-header"><div><h3>Öne çıkan değerler</h3>
      <p>Bir tahlilde ilk bakılan değerlerin raporlar arası seyri. Yeşil bant laboratuvarın kendi referans aralığıdır; artış veya azalış klinik değerlendirme değildir.</p></div></header>
    {state.pending && !state.data && <p role="status" className="lab-feedback">Öne çıkan değerler okunuyor…</p>}
    {state.message && <p role="alert" className="lab-feedback">{state.message}</p>}
    {state.data && <ul className="lab-trend-grid">{state.data.map(card => <li key={card.title}>{card.series ? <TrendCard card={card} series={card.series} onSelect={onSelect} />
      : <div className="lab-trend-card is-empty"><span className="lab-trend-group">{card.group}</span><h4>{card.title}</h4><p><Icon name="lab" />Henüz sonuç yok</p></div>}</li>)}</ul>}
  </section>
}

function TrendCard({ card, series, onSelect }: { card: Card; series: Series; onSelect: (analyteKey: string) => void }) {
  const points = plottedLabRows(series.items), last = points.at(-1), previous = points.at(-2)
  const delta = last && previous ? last.value! - previous.value! : undefined
  const reference = last?.rawReference ?? (last && last.referenceLow !== null && last.referenceHigh !== null ? `${formatLabNumber(last.referenceLow)}–${formatLabNumber(last.referenceHigh)}` : undefined)
  return <button type="button" className="lab-trend-card" onClick={() => onSelect(series.key)} aria-label={`${card.title} sonuçlarını karşılaştırma tablosunda aç`}>
    <span className="lab-trend-group">{card.group}</span>
    <span className="lab-trend-head"><h4>{card.title}</h4>{last && <span className={`lab-flag-badge is-${last.flag}`}>{last.flag === 'normal' ? 'Normal' : flagLabels[last.flag]}</span>}</span>
    {last ? <>
      <span className="lab-trend-value"><strong>{formatLabNumber(last.value!)}</strong> {series.unit}</span>
      <span className="lab-trend-delta">{delta === undefined ? 'Tek ölçüm' : delta === 0 ? 'Önceki sonuçla aynı' : `${delta > 0 ? '↑ +' : '↓ −'}${formatLabNumber(Math.abs(delta))} ${series.unit} · önceki ${labDate(previous!.dateAt ?? previous!.date)}`}</span>
      <LabTrendChart rows={series.items} unit={series.unit} size="compact" label={card.title} />
      <small>Son: {labDate(last.dateAt ?? last.date)}{reference ? ` · Referans ${reference}` : ' · Referans yok'}</small>
    </> : <span className="lab-trend-delta">{series.totalCount} sonuç var, ancak grafikte gösterilebilecek kesin sayısal ve tarihli değer yok.</span>}
    {card.otherSeries > 0 && <small>Başka birimde de sonuç var; tabloda görülebilir.</small>}
  </button>
}
