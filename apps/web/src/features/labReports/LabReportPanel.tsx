import { useCallback, useEffect, useMemo, useState } from 'react'
import { EmptyState } from '../../core/components/EmptyState'
import { Icon } from '../../core/components/Icon'
import { WebSessionError } from '../auth/webSessionApi'
import { useWorkspaceSession } from '../workspace/workspaceSession'
import { getLabReports } from './labReportApi'
import { LabPanelScope, useLabRead, useLabRefresh } from './labPanelScope'
import { LabReportDetails } from './LabReportDetails'
import { LabPagination } from './LabPagination'
import { LabKeyTrends } from './LabKeyTrends'
import { LabResultHistory } from './LabResultHistory'
import { ManualLabReportForm } from './ManualLabReportForm'
import { labDate, processingLabels, verificationLabels } from './labReportLabels'
import './labReports.css'

export function LabReportPanel({ clientId }: { clientId: string }) {
  const { dietitianId, token } = useWorkspaceSession()
  const [visible, setVisible] = useState(document.visibilityState === 'visible')
  useEffect(() => {
    const update = () => setVisible(document.visibilityState === 'visible')
    document.addEventListener('visibilitychange', update)
    return () => document.removeEventListener('visibilitychange', update)
  }, [])
  return <section className="lab-panel" aria-label="Tahliller">
    <header className="card lab-panel-header"><p className="eyebrow">PAYLAŞILAN BELGELER</p><h3>Tahlil incelemesi</h3><p>Orijinal belgeyi ve çıkarım taslağını birlikte inceleyin. Çıkarımın tamamlanması uzman doğrulaması değildir.</p></header>
    {visible && document.visibilityState === 'visible' ? <LabScope key={`${dietitianId}:${token}:${clientId}`} clientId={clientId} /> : <p role="status">Gizli sekmede tahlil içeriği kaldırıldı. Geri dönüşte erişim yeniden kontrol edilecek.</p>}
  </section>
}
function LabScope({ clientId }: { clientId: string }) {
  const session = useWorkspaceSession()
  const [epoch, setEpoch] = useState(0)
  const [blocked, setBlocked] = useState<WebSessionError>()
  const [controller, setController] = useState(() => new AbortController())
  const onFailure = useCallback((error: unknown) => {
    if (!(error instanceof WebSessionError) || ![401, 403, 404].includes(error.status)) return false
    controller.abort(); setBlocked(error)
    if (error.status === 401) session.onFailure(error)
    return true
  }, [controller, session])
  const scope = useMemo(() => ({ signal: controller.signal, onFailure }), [controller, onFailure])
  return <LabPanelScope.Provider value={scope}>{blocked ? <div className="card lab-feedback"><p role="alert">{blocked.message}</p><button className="button button-secondary" onClick={() => { setController(new AbortController()); setBlocked(undefined); setEpoch(n => n + 1) }}>Tahlil erişimini yeniden kontrol et</button></div> : <LabReports key={epoch} clientId={clientId} />}</LabPanelScope.Provider>
}
function LabReports({ clientId }: { clientId: string }) {
  const [page, setPage] = useState(1), [selected, setSelected] = useState<string>(), [analyteKey, setAnalyteKey] = useState('')
  const load = useCallback((signal: AbortSignal) => getLabReports(clientId, page, signal), [clientId, page])
  const state = useLabRead(load)
  useLabRefresh(state.revalidate)
  const openAnalyte = (key: string) => {
    setAnalyteKey(key)
    requestAnimationFrame(() => {
      const section = document.getElementById('lab-history-compare')
      section?.scrollIntoView?.({ behavior: 'smooth', block: 'start' }); section?.querySelector('select')?.focus({ preventScroll: true })
    })
  }
  return <>
    {/* Client detail joins the panel header and this card into one row, so it stays right after the header. */}
    <ManualLabReportForm clientId={clientId} onCreated={id => { setPage(1); setSelected(id); state.revalidate() }} />
    <LabKeyTrends clientId={clientId} onSelect={openAnalyte} />
    <section className="card lab-list" aria-label="Paylaşılan tahlil raporları"><header className="card-header"><div><h3>Raporlar</h3><p>Danışanın tahlil paylaşım onayıyla açılan, gizlemediği ve güvenlik kontrolünden geçen kayıtlar.</p></div><button className="button button-secondary pager-refresh" aria-label="Rapor listesini yenile" disabled={state.pending} onClick={state.refresh}><Icon name="refresh" />Yenile</button></header>
      {state.pending && <p role="status" className="lab-feedback">Rapor listesi okunuyor…</p>}{state.message && <p role="alert" className="lab-feedback">{state.message}</p>}
      {state.data && <>{state.data.items.length === 0 ? <EmptyState icon="lab" title="Paylaşılan rapor yok">Danışan tahlil paylaşımını mobil uygulamadan tek bir açık onayla açar; istediği raporu gizleyebilir veya onayı geri çekebilir.</EmptyState> : <ul className="lab-report-list">{state.data.items.map(report => <li key={report.id}><button className="lab-report-choice" aria-pressed={selected === report.id} onClick={() => setSelected(report.id)}>
        <strong>{report.labName ?? 'Laboratuvar adı bilinmiyor'}</strong><span>{report.document?.originalFileName ?? 'Manuel rapor'}</span><span>Örnek alma: {labDate(report.collectedAt ?? report.collectedDate)}</span>
        <small>Sürüm {report.versionNumber} · {report.processingStatus ? processingLabels[report.processingStatus] : 'Analiz başlatılmadı'} · {verificationLabels[report.verificationStatus]}</small></button></li>)}</ul>}
        <LabPagination page={page} total={state.data.totalCount} label="Rapor listesi" onPage={next => { setSelected(undefined); setPage(next) }} /></>}
    </section>
    <LabResultHistory clientId={clientId} analyteKey={analyteKey} onAnalyteChange={setAnalyteKey} onOpenReport={setSelected} />
    {selected && <LabReportDetails key={selected} clientId={clientId} reportId={selected} />}
  </>
}
