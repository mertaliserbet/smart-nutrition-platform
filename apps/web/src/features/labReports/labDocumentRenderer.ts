import workerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url'
import type { PDFDocumentLoadingTask, PDFWorker, RenderTask } from 'pdfjs-dist'
import type { LabSourceAnchor } from './labReportApi'

export type LabDocumentRenderer = { pages: number; render: (canvas: HTMLCanvasElement, page: number, width: number, zoom: number, rotation: number) => Promise<void>; cancel: () => void; destroy: () => void }
const maxPixels = 8_000_000
function prepare(canvas: HTMLCanvasElement, width: number, height: number) {
  const ratio = Math.min(window.devicePixelRatio || 1, 2, Math.sqrt(maxPixels / (width * height)))
  canvas.width = Math.max(1, Math.floor(width * ratio)); canvas.height = Math.max(1, Math.floor(height * ratio))
  canvas.style.width = `${width}px`; canvas.style.height = `${height}px`
  return ratio
}
export function rotateLabAnchor(box: LabSourceAnchor['bbox'], rotation: number): LabSourceAnchor['bbox'] {
  const [l, t, r, b] = box
  const points = [[l, t], [r, t], [r, b], [l, b]].map(([x = 0, y = 0]) => rotation === 90 ? [1 - y, x] : rotation === 180 ? [1 - x, 1 - y] : rotation === 270 ? [y, 1 - x] : [x, y])
  const xs = points.map(p => p[0]!), ys = points.map(p => p[1]!)
  return [Math.min(...xs), Math.min(...ys), Math.max(...xs), Math.max(...ys)]
}
export async function openLabPdf(bytes: ArrayBuffer, expectedPages: number | null, signal: AbortSignal): Promise<LabDocumentRenderer> {
  const pdfjs = await import('pdfjs-dist')
  signal.throwIfAborted()
  const worker = new Worker(workerUrl, { type: 'module' })
  let pdfWorker: PDFWorker | undefined, loading: PDFDocumentLoadingTask | undefined, task: RenderTask | undefined
  let generation = 0, destroyed = false
  const cancel = () => { generation++; task?.cancel(); task = undefined }
  const destroy = () => {
    if (destroyed) return
    destroyed = true; cancel(); void loading?.destroy().catch(() => {}); pdfWorker?.destroy(); worker.terminate()
  }
  signal.addEventListener('abort', destroy, { once: true })
  try {
    pdfWorker = pdfjs.PDFWorker.create({ port: worker })
    // Core canvas API only: no viewer, scripting manager, annotation layer, forms,
    // XFA, actions or document URLs. PDF.js 6 removed the eval-based font path.
    loading = pdfjs.getDocument({ data: new Uint8Array(bytes), worker: pdfWorker, verbosity: 0, enableXfa: false,
      useSystemFonts: false, standardFontDataUrl: '/lab-pdf-assets/standard_fonts/', cMapUrl: '/lab-pdf-assets/cmaps/', cMapPacked: true,
      wasmUrl: '/lab-pdf-assets/wasm/', useWorkerFetch: true, disableRange: true, disableStream: true, disableAutoFetch: true,
      stopAtErrors: true, maxImageSize: 40_000_000, disableWorkerRendering: true })
    loading.onPassword = () => destroy()
    const document = await loading.promise
    signal.throwIfAborted()
    if (document.numPages < 1 || document.numPages > 20 || expectedPages !== null && document.numPages !== expectedPages) throw new Error('Invalid document pages.')
    return { pages: document.numPages, cancel, destroy: () => { signal.removeEventListener('abort', destroy); destroy() },
      render: async (canvas, number, width, zoom, rotation) => {
        cancel(); const current = generation
        const page = await document.getPage(number)
        if (destroyed || current !== generation) throw new DOMException('Aborted', 'AbortError')
        const base = page.getViewport({ scale: 1, rotation: (page.rotate + rotation) % 360 })
        const viewport = page.getViewport({ scale: Math.max(100, width) / base.width * zoom, rotation: (page.rotate + rotation) % 360 })
        const ratio = prepare(canvas, viewport.width, viewport.height)
        task = page.render({ canvas, viewport, transform: [ratio, 0, 0, ratio, 0, 0], annotationMode: pdfjs.AnnotationMode.DISABLE })
        try { await task.promise } finally { if (current === generation) { task = undefined; page.cleanup() } }
      } }
  } catch { signal.removeEventListener('abort', destroy); destroy(); throw new Error('PDF could not be rendered safely.') }
}
export async function openLabImage(bytes: ArrayBuffer, mediaType: string, signal: AbortSignal): Promise<LabDocumentRenderer> {
  signal.throwIfAborted()
  const url = URL.createObjectURL(new Blob([bytes], { type: mediaType })), image = new Image()
  let destroyed = false
  const destroy = () => { if (!destroyed) { destroyed = true; image.src = ''; URL.revokeObjectURL(url) } }
  try {
    await new Promise<void>((resolve, reject) => {
      const abort = () => { destroy(); reject(new DOMException('Aborted', 'AbortError')) }
      signal.addEventListener('abort', abort, { once: true })
      image.onload = () => { signal.removeEventListener('abort', abort); resolve() }
      image.onerror = () => { signal.removeEventListener('abort', abort); reject(new Error('Invalid image.')) }
      image.src = url
    })
    signal.throwIfAborted()
    if (!image.naturalWidth || !image.naturalHeight || image.naturalWidth * image.naturalHeight > 40_000_000) throw new Error('Invalid image size.')
    return { pages: 1, cancel: () => {}, destroy, render: async (canvas, _page, width, zoom, rotation) => {
      signal.throwIfAborted(); if (destroyed) throw new DOMException('Aborted', 'AbortError')
      const swap = rotation % 180 !== 0, originalWidth = swap ? image.naturalHeight : image.naturalWidth, originalHeight = swap ? image.naturalWidth : image.naturalHeight
      const w = Math.max(100, width) * zoom, h = w * originalHeight / originalWidth, ratio = prepare(canvas, w, h)
      const context = canvas.getContext('2d'); if (!context) throw new Error('Canvas is unavailable.')
      context.setTransform(ratio, 0, 0, ratio, w * ratio / 2, h * ratio / 2); context.rotate(rotation * Math.PI / 180)
      const scale = w / originalWidth; context.drawImage(image, -image.naturalWidth * scale / 2, -image.naturalHeight * scale / 2, image.naturalWidth * scale, image.naturalHeight * scale)
    } }
  } catch { destroy(); throw new Error('Image could not be rendered safely.') }
}
