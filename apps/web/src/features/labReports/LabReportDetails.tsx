import { useCallback, useEffect, useRef, useState } from 'react'
import { WebSessionError } from '../auth/webSessionApi'
import { useWorkspaceSession } from '../workspace/workspaceSession'
import { getLabAnalysis, getLabReport, getLabResults, getLabVersion, getLabVersions, invalidLabResponse, startLabAnalysis } from './labReportApi'
import type { LabProcessingResponse, LabReportVersionInfo, LabResultResponse } from './labReportApi'
import { useLabRead, useLabRefresh, useLabScope } from './labPanelScope'
import { LabResultTable } from './LabResultTable'
import { documentLabels, labDate, processingLabels, verificationLabels } from './labReportLabels'
import { LabPagination } from './LabPagination'
import { LabDocumentViewer } from './LabDocumentViewer'
import { LabReportEditor } from './LabReportEditor'
import { LabReportInsights } from './LabReportInsights'

const errors: Record<NonNullable<LabProcessingResponse['errorCode']>, string> = {
  unsupported_document_layout: 'Belge düzeninden kullanılabilir sonuç çıkarılamadı.', invalid_document: 'Belge işlenemedi.', ocr_unavailable: 'Çıkarım servisi şu anda kullanılamıyor.',
  processing_timeout: 'Çıkarım işlemi süre sınırına ulaştı.', conflict: 'Giriş sürümü veya belge değişti; çıktı uygulanmadı.', internal_error: 'Çıkarım tamamlanamadı.',
}
export function LabReportDetails({ clientId, reportId }: { clientId: string; reportId: string }) {
  const { token } = useWorkspaceSession(), scope = useLabScope()
  const [resultPage, setResultPage] = useState({ version: 0, page: 1 }), [versionPage, setVersionPage] = useState(1)
  const [history, setHistory] = useState<LabReportVersionInfo>(), [jobId, setJobId] = useState<string>()
  const [source, setSource] = useState<{ row: LabResultResponse; key: string }>(), [notice, setNotice] = useState('')
  const [ownVerifiedVersion, setOwnVerifiedVersion] = useState<number>()
  const [smallView, setSmallView] = useState('document')
  const [pastFailure, setPastFailure] = useState<{ id: string; message: string }>()
  const lastFailureSeen = useRef('')
  const [sending, setSending] = useState(false), operation = useRef<AbortController | null>(null), heading = useRef<HTMLHeadingElement>(null)
  const load = useCallback(async (signal: AbortSignal) => {
    const checked = <T,>(promise: Promise<T>) => promise.catch((error: unknown) => { scope.onFailure(error); throw error })
    const report = await checked(getLabReport(clientId, reportId, signal))
    const page = resultPage.version === report.versionNumber ? resultPage.page : 1
    try {
      const [results, versions, job, snapshot] = await Promise.all([
        checked(getLabResults(reportId, page, report.versionNumber, signal, report.document?.pageCount ?? 20)),
        checked(getLabVersions(reportId, versionPage, signal)),
        jobId ? checked(getLabAnalysis(reportId, jobId, signal)) : undefined,
        history ? checked(getLabVersion(reportId, history.id, signal)) : undefined,
      ])
      if (snapshot && snapshot.versionNumber !== history?.versionNumber) throw invalidLabResponse()
      if (versions.items.some(v => v.versionNumber > report.versionNumber) || snapshot && snapshot.versionNumber > report.versionNumber)
        throw new WebSessionError(409, 'Rapor içeriği okuma sırasında değişti.')
      signal.throwIfAborted()
      const failure = job?.status === 'failed' && job.errorCode ? { id: job.id, message: errors[job.errorCode] }
        : report.processingStatus === 'failed' ? { id: `metadata:${report.versionNumber}`, message: 'Son çıkarım işi başarısız. Bu oturumda ayrıntılı iş kimliği bulunmuyor.' } : undefined
      if (failure && failure.id !== lastFailureSeen.current) { lastFailureSeen.current = failure.id; setPastFailure(failure) }
      return { kind: 'ready' as const, report, results, versions, job, snapshot, page }
    } catch (error) {
      if (error instanceof WebSessionError && error.status === 409) {
        const current = await checked(getLabReport(clientId, reportId, signal))
        return { kind: 'conflict' as const, report: current }
      }
      throw error
    }
  }, [clientId, reportId, resultPage, versionPage, jobId, history, scope])
  const state = useLabRead(load)
  const { refresh } = state
  useLabRefresh(state.revalidate)
  const data = state.data?.kind === 'ready' ? state.data : undefined
  const report = state.data?.report
  useEffect(() => { heading.current?.focus(); return () => { operation.current?.abort() } }, [])
  async function start() {
    if (!report || operation.current || sending || report.document?.status !== 'clean' || ['queued', 'processing'].includes(report.processingStatus ?? '')) return
    const controller = new AbortController(); operation.current = controller; setSending(true); setJobId(undefined)
    const signal = AbortSignal.any([controller.signal, scope.signal])
    try {
      const job = await startLabAnalysis(reportId, report.versionNumber, token, signal)
      signal.throwIfAborted(); setJobId(job.id); setNotice('Analiz isteği alındı. Durum ve güncel sürüm yeniden okunuyor.')
      state.revalidate()
    } catch (error) {
      if (signal.aborted) return
      if (scope.onFailure(error)) return
      // 422/429 are definite refusals: no job was created, so they are not an unknown outcome.
      setNotice(error instanceof WebSessionError && error.status === 409
        ? 'Başlatma sırasında rapor sürümü veya belge durumu değişti. Otomatik tekrar gönderilmedi; güncel içerik yeniden okunuyor.'
        : error instanceof WebSessionError && error.status === 422
          ? 'Bu belge otomatik çıkarım koşullarını karşılamıyor (ör. otomatik çıkarımın dosya boyutu veya sayfa sınırı). İş başlatılmadı; sonuçları belgeyle karşılaştırarak manuel girebilirsiniz.'
          : error instanceof WebSessionError && error.status === 429
            ? 'Otomatik çıkarım kotası doldu veya çok fazla istek yapıldı. İş başlatılmadı; daha sonra yeniden deneyin.'
            : 'Başlatma isteğinin sonucu doğrulanamadı. İstek tekrar gönderilmedi. Güncel durumu kontrol edin; gerekiyorsa aşağıdaki düğmeyle açıkça yeniden başlatın.')
      setSource(undefined); state.refresh()
    } finally { if (operation.current === controller) operation.current = null; if (!signal.aborted) setSending(false) }
  }
  const documentConflict = useCallback(() => { setSource(undefined); setNotice('Belge durumu değişti; erişim ve güncel sürüm yeniden kontrol ediliyor.'); refresh() }, [refresh])
  const sourceKey = data ? `${data.report.versionNumber}:${data.snapshot?.id ?? ''}` : ''
  const shownSource = source?.key === sourceKey && (data?.results.items.some(r => r.id === source.row.id) || data?.snapshot?.snapshot.results.some(r => r.id === source.row.id)) ? source.row : undefined
  const selectSource = (row: LabResultResponse) => { setSource({ row, key: sourceKey }); setSmallView('document') }
  return <section className="card lab-detail" aria-label="Seçili tahlil raporu">
    {state.pending && <p role="status" className="lab-feedback">Rapor ve içerik sürümü okunuyor…</p>}
    {state.message && <p role="alert" className="lab-feedback">{state.message}</p>}
    {notice && <div className="lab-notice" role="status"><p>{notice}</p><button className="text-link" onClick={() => setNotice('')}>Bildirimi kapat</button></div>}
    {pastFailure && <div className="lab-notice lab-warning" role="alert"><p>Önceki çıkarım hatası: {pastFailure.message}</p><button className="text-link" onClick={() => setPastFailure(undefined)}>Hata bildirimini kapat</button></div>}
    <div className="lab-detail-toolbar"><h3 ref={heading} tabIndex={-1}>Rapor incelemesi</h3><button className="button button-secondary" disabled={state.pending} onClick={state.refresh}>Güncel durumu yenile</button></div>
    {report && <>
      <dl className="lab-metadata"><div><dt>Laboratuvar</dt><dd>{report.labName ?? 'Bilinmiyor'}</dd></div><div><dt>Örnek alma</dt><dd>{labDate(report.collectedAt ?? report.collectedDate)}</dd></div>
        <div><dt>Kayıt zamanı</dt><dd>{labDate(report.createdAt)}</dd></div><div><dt>İçerik sürümü</dt><dd>{report.versionNumber}</dd></div>
        <div><dt>İşlem durumu</dt><dd aria-live="polite">{report.processingStatus ? processingLabels[report.processingStatus] : 'Analiz başlatılmadı'}</dd></div>
        <div><dt>Doğrulama durumu</dt><dd>{verificationLabels[report.verificationStatus]}</dd></div><div><dt>Belge durumu</dt><dd>{report.document ? documentLabels[report.document.status] : 'Belge yok'}</dd></div></dl>
      <div className="lab-analysis-controls"><button className="button button-primary" onClick={() => { void start() }} disabled={sending || state.pending || report.document?.status !== 'clean' || ['queued', 'processing'].includes(report.processingStatus ?? '')}>{sending ? 'Analiz isteği gönderiliyor…' : 'Analizi başlat'}</button>
        <p>Bu işlem sonuç taslağı üretir. Uzman doğrulaması oluşturmaz.</p>
        {data?.job && <p role="status">Bu oturumdaki iş: {processingLabels[data.job.status]}{data.job.errorCode ? ` · ${errors[data.job.errorCode]}` : ''}</p>}
        {!jobId && ['queued', 'processing'].includes(report.processingStatus ?? '') && <p>İş kimliği bu oturumda bilinmiyor. Yalnız rapor durumu yenileniyor.</p>}
      </div>
    </>}
    {state.data?.kind === 'conflict' && <div className="lab-notice" role="alert"><p>Rapor sürümü değişti. Eski sonuç sayfası kaldırıldı. Güncel sürüm {state.data.report.versionNumber}.</p><button className="button button-secondary" onClick={() => { setResultPage({ version: 0, page: 1 }); setVersionPage(1); setHistory(undefined); setSource(undefined); state.refresh() }}>Güncel sürümü yükle</button></div>}
    {data && <><div className="lab-view-switch" role="group" aria-label="Belge ve sonuç görünümü"><button className="button button-secondary" aria-pressed={smallView === 'document'} onClick={() => setSmallView('document')}>Belge görünümü</button><button className="button button-secondary" aria-pressed={smallView === 'results'} onClick={() => setSmallView('results')}>Sonuç görünümü</button></div><div className="lab-review-layout" data-view={smallView}>
      <LabDocumentViewer key={`${reportId}:${data.report.versionNumber}:${data.report.document?.id}`} reportId={reportId} document={data.report.document} source={shownSource} onConflict={documentConflict} />
      <div className="lab-results-column"><section aria-label="Güncel tahlil sonuçları"><header className="lab-subheading"><h4>Güncel sonuçlar · sürüm {data.report.versionNumber}</h4></header>
        <p className="lab-explanation">Kaynak işareti ve sunucu bayrağı farklı bilgilerdir. Referans aralığı karşılaştırması genel sağlık hükmü değildir.</p>
        <LabResultTable results={data.results.items} selectedId={shownSource?.id} onSource={selectSource} />
        <LabPagination page={data.page} total={data.results.totalCount} label="Güncel sonuçlar" onPage={page => { setSource(undefined); setResultPage({ version: data.report.versionNumber, page }) }} />
      </section>
      <section className="lab-history" aria-label="Rapor sürüm geçmişi"><h4>Sürüm geçmişi</h4><ul>{data.versions.items.map(v => <li key={v.id}><button className="button button-secondary" aria-pressed={history?.id === v.id} onClick={() => { setSource(undefined); setHistory(v) }}>Sürüm {v.versionNumber} · {labDate(v.createdAt)}</button></li>)}</ul>
        <LabPagination page={versionPage} total={data.versions.totalCount} label="Sürüm geçmişi" onPage={setVersionPage} />
        {data.snapshot && <div className="lab-snapshot"><div className="lab-notice"><strong>Geçmiş kaydı · sürüm {data.snapshot.versionNumber}</strong><p>Bu geçmiş kayıt güncel sonuç tablosundan ayrıdır. Güncel içerik sürümü {data.report.versionNumber}.</p></div>
          <p>Laboratuvar: {data.snapshot.snapshot.labName ?? 'Bilinmiyor'} · Örnek alma: {labDate(data.snapshot.snapshot.collectedAt ?? data.snapshot.snapshot.collectedDate)}</p><p>Kayıt gerekçesi: {({ document_uploaded: 'Belge yüklendi', analysis_completed: 'Çıkarım tamamlandı' } as Record<string, string>)[data.snapshot.reason] ?? data.snapshot.reason}</p>
          <LabResultTable results={data.snapshot.snapshot.results} selectedId={shownSource?.id} onSource={selectSource} historical />
          <button className="text-link" onClick={() => { setHistory(undefined); setSource(undefined) }}>Geçmiş kaydını kapat</button></div>}
      </section></div>
    </div></>}
    <LabReportEditor report={report} rows={data?.results.items} clientId={clientId} reportId={reportId} refresh={state.revalidate} busy={state.pending || sending} onVerified={setOwnVerifiedVersion} />
    <LabReportInsights reportId={reportId} report={report} historicalVersion={data?.snapshot?.versionNumber} refresh={state.revalidate} busy={state.pending || sending} verifiedHere={ownVerifiedVersion === report?.versionNumber} />
  </section>
}
