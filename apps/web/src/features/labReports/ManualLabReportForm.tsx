import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { useWorkspaceSession } from '../workspace/workspaceSession'
import { createManualLabReport } from './labReportApi'
import { emptyResult, resultInput } from './labResultDraft'
import { LabResultFields } from './LabResultFields'
import { useLabMutation } from './useLabMutation'

export function ManualLabReportForm({ clientId, onCreated }: { clientId: string; onCreated: (id: string) => void }) {
  const { token } = useWorkspaceSession(), [open, setOpen] = useState(false)
  const [labName, setLabName] = useState(''), [collectedDate, setCollectedDate] = useState(''), [collectedAt, setCollectedAt] = useState('')
  const [rows, setRows] = useState(() => [{ id: 1, draft: emptyResult() }]), nextId = useRef(2), form = useRef<HTMLFormElement>(null)
  const mutation = useLabMutation(() => {})
  useEffect(() => { if (open) form.current?.querySelector('input')?.focus() }, [open])
  function clear() { setOpen(false); setLabName(''); setCollectedDate(''); setCollectedAt(''); setRows([{ id: 1, draft: emptyResult() }]); nextId.current = 2; mutation.setMessage('') }
  async function submit(event: FormEvent) {
    event.preventDefault()
    try {
      if (collectedDate && collectedAt) throw new Error('Örnek alma günü ve açık saat dilimli zaman birlikte doldurulamaz.')
      const results = rows.map(row => resultInput(row.draft))
      if (results.some(row => !row.testName?.trim() && !row.rawValue?.trim())) throw new Error('Her satırda test adı veya ham sonuç bulunmalıdır.')
      await mutation.run(async signal => {
        const report = await createManualLabReport({ clientId, labName: labName || null, collectedDate: collectedDate || null, collectedAt: collectedAt || null, results }, token, signal)
        signal.throwIfAborted(); clear(); onCreated(report.id)
      }, () => {})
    } catch (error) { mutation.setMessage(error instanceof Error ? error.message : 'Alanları kontrol edin.') }
  }
  return <section className="card lab-feedback manual-lab-card" aria-label="Manuel tahlil oluşturma"><h3>Manuel rapor</h3>
    <p>Danışanın bu ilişkide manuel uzman kaydı oluşturulmasını içeren açık onayı ve tahlil kategorisi izni gerekir. Oluşturulan rapor yalnız bu ilişkiye paylaşılır; sonuçlar inceleme bekler.</p>
    {mutation.message && <p role="alert">{mutation.message}</p>}
    {!open ? <button className="button button-secondary" onClick={() => setOpen(true)}>Manuel rapor oluştur</button> : <form ref={form} className="lab-edit-form" onSubmit={event => { void submit(event) }}>
      <fieldset disabled={mutation.pending}><legend>Yeni rapor bilgileri</legend><div className="lab-form-grid">
        <label>Laboratuvar adı<input value={labName} onChange={e => setLabName(e.target.value)} /></label>
        <label>Örnek alma günü (YYYY-MM-DD)<input value={collectedDate} onChange={e => setCollectedDate(e.target.value)} /></label>
        <label>Örnek alma zamanı (açık saat dilimli)<input value={collectedAt} onChange={e => setCollectedAt(e.target.value)} /></label>
      </div></fieldset>
      {rows.map((row, index) => <fieldset key={row.id} disabled={mutation.pending}><legend>Sonuç satırı {index + 1}</legend><LabResultFields draft={row.draft} onChange={draft => setRows(current => current.map(r => r.id === row.id ? { ...r, draft } : r))} />
        {rows.length > 1 && <button type="button" className="button button-secondary" onClick={() => setRows(current => current.filter(r => r.id !== row.id))}>Satır {index + 1} kaldır</button>}</fieldset>)}
      <div className="lab-edit-actions"><button type="button" className="button button-secondary" disabled={mutation.pending || rows.length >= 1000} onClick={() => setRows(current => [...current, { id: nextId.current++, draft: emptyResult() }])}>Sonuç satırı ekle</button>
        <button className="button button-primary" disabled={mutation.pending}>{mutation.pending ? 'Oluşturuluyor…' : 'Manuel raporu kaydet'}</button><button type="button" className="button button-secondary" disabled={mutation.pending} onClick={clear}>Vazgeç ve temizle</button></div>
    </form>}
  </section>
}
