import type { LabResultHistoryItem } from './labReportApi'
import { flagLabels, labDate } from './labReportLabels'
import { formatLabNumber, labHistoryTime, plottedLabRows } from './labTrendSeries'

const sizes = {
  compact: { width: 320, height: 150, left: 40, right: 12, top: 12, bottom: 26, dot: 4.5 },
  full: { width: 640, height: 230, left: 52, right: 20, top: 16, bottom: 30, dot: 5.5 },
}
const shortDate = (time: number) => new Intl.DateTimeFormat('tr-TR', { day: '2-digit', month: '2-digit', year: '2-digit', timeZone: 'UTC' }).format(new Date(time))
// One series of one exact analyte+unit. The band is each report's own laboratory range; ranges are never merged or invented.
export function LabTrendChart({ rows, unit, size = 'full', label }: { rows: LabResultHistoryItem[]; unit: string; size?: keyof typeof sizes; label: string }) {
  const points = plottedLabRows(rows)
  if (points.length === 0) return null
  const s = sizes[size], plotLeft = s.left, plotRight = s.width - s.right, plotTop = s.top, plotBottom = s.height - s.bottom
  const times = points.map(p => labHistoryTime(p)!), values = points.map(p => p.value!)
  const bounds = points.flatMap(p => [p.referenceLow, p.referenceHigh]).filter((v): v is number => v !== null)
  const [low, high, step] = niceScale(Math.min(...values, ...bounds), Math.max(...values, ...bounds))
  const [t0, t1] = [Math.min(...times), Math.max(...times)]
  const x = (t: number) => t1 === t0 ? (plotLeft + plotRight) / 2 : plotLeft + 14 + (t - t0) / (t1 - t0) * (plotRight - plotLeft - 28)
  const y = (v: number) => plotBottom - (v - low) / (high - low) * (plotBottom - plotTop)
  const xs = points.map(p => x(labHistoryTime(p)!))
  const segment = (i: number) => [i === 0 ? plotLeft : (xs[i - 1]! + xs[i]!) / 2, i === points.length - 1 ? plotRight : (xs[i]! + xs[i + 1]!) / 2] as const
  const ticks = Array.from({ length: Math.round((high - low) / step) + 1 }, (_, i) => low + i * step)
  const dateTicks = points.length <= (size === 'full' ? 6 : 2) ? points.map((_, i) => i) : [0, points.length - 1]
  return <figure className={`lab-trend-chart is-${size}`}>
    <svg viewBox={`0 0 ${s.width} ${s.height}`} role="img" aria-label={`${label}: ${points.length} sonuç, ${points.map(p => `${labDate(p.dateAt ?? p.date)} ${formatLabNumber(p.value!)} ${unit}`).join('; ')}`}>
      {ticks.map(tick => <g key={tick}><line x1={plotLeft} x2={plotRight} y1={y(tick)} y2={y(tick)} className="lab-trend-gridline" /><text x={plotLeft - 6} y={y(tick) + 4} textAnchor="end" className="lab-trend-tick">{formatLabNumber(tick)}</text></g>)}
      {ranges(points).map(({ first, last, low: from, high: to }) => {
        const left = segment(first)[0], right = segment(last)[1], key = `range:${points[first]!.resultId}`
        if (from !== null && to !== null) return <rect key={key} x={left} width={right - left} y={y(to)} height={Math.max(y(from) - y(to), 1)} className="lab-trend-band" />
        const limit = to ?? from
        return limit === null ? null : <line key={key} x1={left} x2={right} y1={y(limit)} y2={y(limit)} className="lab-trend-limit" />
      })}
      {points.length > 1 && <polyline points={points.map((p, i) => `${xs[i]},${y(p.value!)}`).join(' ')} className="lab-trend-line" />}
      {points.map((p, i) => <circle key={p.resultId} cx={xs[i]} cy={y(p.value!)} r={s.dot} className={`lab-trend-dot is-${p.flag}`}>
        <title>{`${labDate(p.dateAt ?? p.date)}: ${p.rawValue ?? formatLabNumber(p.value!)} ${p.unit} · ${flagLabels[p.flag]}${p.rawReference ? ` · Referans ${p.rawReference}` : ''}`}</title></circle>)}
      {dateTicks.map(i => <text key={`date:${points[i]!.resultId}`} x={xs[i]} y={s.height - 8} textAnchor={points.length === 1 ? 'middle' : i === 0 ? 'start' : i === points.length - 1 ? 'end' : 'middle'} className="lab-trend-tick">{shortDate(times[i]!)}</text>)}
    </svg>
  </figure>
}

// Adjacent reports with the same laboratory range share one band, so the band only steps where the range changes.
function ranges(points: LabResultHistoryItem[]) {
  const out: { first: number; last: number; low: number | null; high: number | null }[] = []
  points.forEach((p, i) => {
    const valid = p.referenceLow === null || p.referenceHigh === null || p.referenceLow <= p.referenceHigh
    const [low, high] = valid ? [p.referenceLow, p.referenceHigh] : [null, null], previous = out.at(-1)
    if (previous && previous.low === low && previous.high === high) previous.last = i
    else out.push({ first: i, last: i, low, high })
  })
  return out
}
// Two to four round ticks that contain every value and range bound.
function niceScale(min: number, max: number): [number, number, number] {
  const span = max > min ? max - min : Math.max(Math.abs(max) * .2, 1)
  const raw = span / 3, power = 10 ** Math.floor(Math.log10(raw)), step = [1, 2, 2.5, 5, 10].map(f => f * power).find(f => f >= raw)!
  let low = Math.floor((max > min ? min : min - span / 2) / step) * step
  const high = Math.ceil((max > min ? max : max + span / 2) / step) * step
  if (min >= 0 && low < 0) low = 0
  return [low, high, step]
}
