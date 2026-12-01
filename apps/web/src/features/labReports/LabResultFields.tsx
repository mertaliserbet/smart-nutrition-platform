import type { ResultDraft } from './labResultDraft'
import { resultFields } from './labResultDraft'
import { labAnalyteOptions } from './labAnalyteCatalog'

export function LabResultFields({ draft, onChange }: { draft: ResultDraft; onChange: (draft: ResultDraft) => void }) {
  const selected = labAnalyteOptions.find(option => option.code === draft.testCode && option.name === draft.testName && option.unit === draft.unit)?.key ?? ''
  return <><label>Doğrulanmış test ve birim<select value={selected} onChange={event => {
    const option = labAnalyteOptions.find(item => item.key === event.target.value)
    onChange({ ...draft, testCode: option?.code ?? '', ...(option ? { testName: option.name, unit: option.unit } : {}), reviewStatus: 'pending_review', reviewReason: '' })
  }}><option value="">Serbest giriş / eşleşme yok</option>{labAnalyteOptions.map(option => <option key={option.key} value={option.key}>{option.label}</option>)}</select></label>
    <p>Raporla aynı test, numune, yöntem ve birimi seçin. Seçim kodu, test adını ve birimi doldurur; sonuç ve referans sayılarını değiştirmez. İnceleme kararı ayrıca verilir.</p>
    <div className="lab-form-grid">{resultFields.map(([key, label]) => <label key={key}>{label}<input value={draft[key]} onChange={e => onChange({ ...draft, [key]: e.target.value })} /></label>)}
    <label>Sayısal karşılaştırıcı<select value={draft.comparator} onChange={e => onChange({ ...draft, comparator: e.target.value })}>{[['', 'Bilinmiyor'], ['equal', '='], ['less_than', '<'], ['less_than_or_equal', '≤'], ['greater_than', '>'], ['greater_than_or_equal', '≥']].map(([v, label]) => <option key={v} value={v}>{label}</option>)}</select></label>
    <label>Tarih anlamı<select value={draft.dateKind} onChange={e => onChange({ ...draft, dateKind: e.target.value })}><option value="unknown">Bilinmiyor</option><option value="collection">Örnek alma</option><option value="result">Sonuç</option></select></label>
  </div></>
}
