import { useCallback, useEffect, useRef, useState } from 'react'
import { WebSessionError } from '../auth/webSessionApi'
import { getLabDocument } from './labReportApi'
import type { LabDocumentSummary, LabResultResponse } from './labReportApi'
import { useLabScope } from './labPanelScope'
import { documentLabels } from './labReportLabels'
import { openLabImage, openLabPdf, rotateLabAnchor } from './labDocumentRenderer'
import type { LabDocumentRenderer } from './labDocumentRenderer'

export function LabDocumentViewer({ reportId, document: file, source, onConflict }: { reportId: string; document: LabDocumentSummary | null; source?: LabResultResponse; onConflict: () => void }) {
  const scope = useLabScope(), canvas = useRef<HTMLCanvasElement>(null), host = useRef<HTMLDivElement>(null), renderer = useRef<LabDocumentRenderer | null>(null), heading = useRef<HTMLHeadingElement>(null)
  const [revision, setRevision] = useState(0), [ready, setReady] = useState(false), [rendered, setRendered] = useState(false), [message, setMessage] = useState('')
  const [page, setPage] = useState(1), [pages, setPages] = useState(1), [zoom, setZoom] = useState(1), [rotation, setRotation] = useState(0), [width, setWidth] = useState(600)
  const resetCanvas = useCallback(() => { const value = canvas.current; if (value) { value.width = 0; value.height = 0 } }, [])
  const fileId = file?.id, fileStatus = file?.status, mediaType = file?.mediaType, size = file?.sizeBytes, pageCount = file?.pageCount
  useEffect(() => {
    if (!file || file.status !== 'clean') return
    const controller = new AbortController(), signal = AbortSignal.any([controller.signal, scope.signal])
    let loaded: LabDocumentRenderer | undefined
    setReady(false); setRendered(false); setMessage(''); resetCanvas()
    void getLabDocument(reportId, file, signal).then(async bytes => {
      signal.throwIfAborted()
      loaded = file.mediaType === 'application/pdf' ? await openLabPdf(bytes, file.pageCount, signal) : await openLabImage(bytes, file.mediaType, signal)
      if (signal.aborted) { loaded.destroy(); return }
      renderer.current = loaded; setPages(loaded.pages); setPage(1); setReady(true)
    }).catch((error: unknown) => {
      if (signal.aborted) return
      resetCanvas()
      if (scope.onFailure(error)) return
      if (error instanceof WebSessionError && error.status === 409) { onConflict(); return }
      setMessage(error instanceof WebSessionError ? error.message : 'Belge güvenli biçimde görüntülenemedi. Dosya bozuk, şifreli veya desteklenmeyen bir biçimde olabilir.')
    })
    return () => { controller.abort(); loaded?.destroy(); renderer.current = null; resetCanvas() }
    // Immutable document fields define the read; metadata object identity does not.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [reportId, fileId, fileStatus, mediaType, size, pageCount, revision, scope, onConflict, resetCanvas])
  useEffect(() => {
    const container = host.current; if (!container) return
    const update = () => setWidth(Math.max(100, container.clientWidth || 600))
    update(); const observer = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(update) : undefined
    observer?.observe(container); window.addEventListener('resize', update)
    return () => { observer?.disconnect(); window.removeEventListener('resize', update) }
  }, [])
  useEffect(() => {
    const target = source?.sourceAnchors[0]?.pageNumber
    if (target && target <= pages) { setPage(target); heading.current?.focus() }
  }, [source, pages])
  useEffect(() => {
    if (!ready || !renderer.current || !canvas.current) return
    const current = renderer.current, value = canvas.current; let active = true
    setRendered(false); resetCanvas()
    void current.render(value, page, width, zoom, rotation).then(() => { if (active) setRendered(true) }).catch(() => {
      if (active) { resetCanvas(); setMessage('Bu sayfa güvenli biçimde görüntülenemedi.'); setReady(false); current.destroy(); renderer.current = null }
    })
    return () => { active = false; current.cancel(); value.width = 0; value.height = 0 }
  }, [ready, page, width, zoom, rotation, resetCanvas])
  const anchors = source?.sourceAnchors.filter(anchor => anchor.pageNumber === page) ?? []
  const sourcePages = [...new Set(source?.sourceAnchors.map(anchor => anchor.pageNumber) ?? [])]
  return <section className="lab-document" aria-label="Orijinal tahlil belgesi"><h4 ref={heading} tabIndex={-1}>Orijinal belge</h4>
    {!file ? <p>Bu raporun orijinal belgesi yok.</p> : file.status !== 'clean' ? <p role="status">{documentLabels[file.status]}. Önizleme açılmadı.</p> : <>
      <p className="lab-document-name">{file.originalFileName}</p>
      <div className="lab-document-tools"><button className="button button-secondary" disabled={!ready || page <= 1} onClick={() => setPage(n => n - 1)} aria-label="Önceki belge sayfası">Önceki sayfa</button>
        <span aria-live="polite">Sayfa {page} / {pages}</span><button className="button button-secondary" disabled={!ready || page >= pages} onClick={() => setPage(n => n + 1)} aria-label="Sonraki belge sayfası">Sonraki sayfa</button>
        <label>Yakınlaştırma<select value={zoom} onChange={event => setZoom(Number(event.target.value))}><option value={1}>Sayfaya sığdır</option><option value={1.5}>%150</option><option value={2}>%200</option></select></label>
        <button className="button button-secondary" disabled={!ready} onClick={() => setRotation(n => (n + 90) % 360)}>Sağa döndür</button>
      </div>
      {source && <div className="lab-source-status" role="status">Seçili sonuç: {source.testName ?? source.testCode ?? 'Adı bilinmiyor'} · {source.warnings.includes('source_location_unverified') ? 'Kaynak sayfa gösteriliyor; satırın kesin konumu doğrulanmadı.' : source.sourceAnchors.length ? 'Belgedeki kaynak alanı işaretlendi.' : 'Kaynak konumu yok.'}
        {sourcePages.length > 1 && <label>Kaynak sayfası<select value={sourcePages.includes(page) ? page : ''} onChange={event => setPage(Number(event.target.value))}><option value="" disabled>Sayfa seçin</option>{sourcePages.map(p => <option key={p} value={p}>{p}</option>)}</select></label>}</div>}
      {!ready && !message && <p role="status">Belge yetkili kaynaktan okunuyor…</p>}
      {message && <div className="lab-notice" role="alert"><p>{message}</p><button className="button button-secondary" onClick={() => setRevision(n => n + 1)}>Belgeyi yeniden kontrol et</button></div>}
      <div className="lab-document-scroll" ref={host} tabIndex={0} aria-label="Belge kaydırma alanı"><div className="lab-page" style={{ visibility: rendered ? 'visible' : 'hidden' }}>
        <canvas ref={canvas} aria-label={`Orijinal belge, sayfa ${page}. Sonuç metni yanındaki tabloda sunulur.`} />
        {rendered && <div className="lab-anchor-overlay" aria-label="Kaynak alanları">{anchors.map((anchor, i) => {
          const [l, t, r, b] = rotateLabAnchor(anchor.bbox, rotation)
          return <span className="lab-anchor" data-testid="lab-source-anchor" key={i} style={{ left: `${l * 100}%`, top: `${t * 100}%`, width: `${(r - l) * 100}%`, height: `${(b - t) * 100}%` }} />
        })}</div>}
      </div></div>
      <p className="lab-explanation">Kaynak alanını açmak için sonuç tablosundaki “Belgede göster” düğmesini kullanın.</p>
    </>}
  </section>
}
