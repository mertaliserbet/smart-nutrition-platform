import { useCallback, useEffect, useRef, useState } from 'react'
import { useWorkspaceSession } from '../workspace/workspaceSession'
import { createLabInsight, getLabInsights } from './labReportApi'
import type { LabReportSummaryResponse } from './labReportApi'
import { useLabRead } from './labPanelScope'
import { useLabMutation } from './useLabMutation'
import { LabPagination } from './LabPagination'
import { labDate } from './labReportLabels'

export function LabReportInsights({ reportId, report, historicalVersion, refresh, busy, verifiedHere = false }: { reportId: string; report?: LabReportSummaryResponse; historicalVersion?: number; refresh: () => void; busy: boolean; verifiedHere?: boolean }) {
  const { token } = useWorkspaceSession(), [page, setPage] = useState({ version: 0, page: 1 })
  const noteInput = useRef<HTMLTextAreaElement>(null)
  const [draft, setDraft] = useState<{ version: number; summary: string }>()
  const number = historicalVersion ?? report?.versionNumber
  const currentPage = page.version === number ? page.page : 1
  const hasDraft = !!draft
  useEffect(() => { if (hasDraft) noteInput.current?.focus() }, [hasDraft])
  const verificationStatus = report?.verificationStatus
  const load = useCallback((signal: AbortSignal) => number ? getLabInsights(reportId, number, currentPage, signal) : Promise.resolve(undefined), [reportId, number, currentPage])
  const read = useLabRead(load), mutation = useLabMutation(() => { read.revalidate(); refresh() })
  const { revalidate } = read
  useEffect(() => { if (verificationStatus === 'verified') revalidate() }, [verificationStatus, revalidate])
  return <section className="lab-insights" aria-label="Sürüme bağlı uzman notları">
    <h4>Not geçmişi · {number ? `sürüm ${number}` : 'Okunuyor…'}</h4>
    {historicalVersion && <p>Geçmiş sürümün notları gösteriliyor. Güncel sürüm: {report?.versionNumber ?? 'Okunuyor…'}.</p>}
    {read.pending && <p role="status">Not geçmişi okunuyor…</p>}{read.message && <p role="alert">{read.message}</p>}
    {read.data && <>{read.data.items.length === 0 ? <p>Bu ilişki ve sürümde not yok.</p> : <ol className="lab-note-list">{read.data.items.map(note => <li key={note.id}><strong>{note.method === 'expert_note' ? 'Uzman notu' : 'Kurallı referans açıklaması'} · sürüm {note.versionNumber}</strong><small>{labDate(note.createdAt)}</small><p>{note.summary}</p>{note.limitations.length > 0 && <ul>{note.limitations.map((limitation, i) => <li key={i}>{limitation}</li>)}</ul>}</li>)}</ol>}
      <LabPagination page={currentPage} total={read.data.totalCount} label="Not geçmişi" onPage={page => setPage({ version: number!, page })} /></>}
    <button className="button button-secondary" disabled={read.pending} onClick={read.refresh}>Not geçmişini yenile</button>
    {mutation.message && <p role="alert">{mutation.message}</p>}
    {!draft ? <button className="button button-secondary" disabled={busy || !verifiedHere || !report || report.verificationStatus !== 'verified' || historicalVersion !== undefined && historicalVersion !== report.versionNumber} onClick={() => { if (report) { setDraft({ version: report.versionNumber, summary: '' }); mutation.setMessage('') } }}>Güncel sürüme not yaz</button> : <form className="lab-edit-form" onSubmit={event => {
      event.preventDefault()
      if (!report || busy || !verifiedHere || draft.version !== report.versionNumber || report.verificationStatus !== 'verified') return
      if (!draft.summary.trim() || draft.summary.includes('\0') || [...draft.summary].length > 8000) { mutation.setMessage('Not boş olamaz ve en çok 8000 Unicode karakter içerebilir.'); return }
      void mutation.run(signal => createLabInsight(reportId, draft.version, draft.summary, token, signal), () => { setDraft(undefined); mutation.setMessage('Not sürüme eklendi.') })
    }}>
      <label>Uzman notu · taslak sürüm {draft.version}<textarea ref={noteInput} value={draft.summary} disabled={mutation.pending} onChange={event => setDraft({ ...draft, summary: event.target.value })} /></label><p>{[...draft.summary].length} / 8000 karakter. Not sonradan değiştirilmez.</p>
      {report && report.versionNumber !== draft.version && <p role="alert">Taslak eski sürüme ait ve korundu. Güncel sürüme otomatik aktarılmaz.</p>}
      <div className="lab-edit-actions"><button className="button button-primary" disabled={busy || mutation.pending || !verifiedHere || !report || report.versionNumber !== draft.version || report.verificationStatus !== 'verified'}>Notu ekle</button><button type="button" className="button button-secondary" disabled={mutation.pending} onClick={() => { setDraft(undefined); mutation.setMessage('') }}>Not taslağını kapat ve temizle</button></div>
    </form>}
    {report?.verificationStatus !== 'verified' && <p>Not yazmak için güncel içerik sürümünü doğrulayın.</p>}
    {report?.verificationStatus === 'verified' && !verifiedHere && <p>Not yazmadan önce “Güncel sürümü doğrula” ile doğrulamanın size ve bu ilişkiye ait olduğunu kontrol edin. Önceki diyetisyenin doğrulaması devralınmaz.</p>}
  </section>
}
