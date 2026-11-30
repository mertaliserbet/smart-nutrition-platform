import { describe, expect, it, vi } from 'vitest'
import { openLabImage, openLabPdf, rotateLabAnchor } from './labDocumentRenderer'

const pdf = vi.hoisted(() => { const cancel = vi.fn(); return { destroy: vi.fn(async () => {}), workerDestroy: vi.fn(), cancel, render: vi.fn(() => ({ promise: Promise.resolve(), cancel })), getDocument: vi.fn(), create: vi.fn() } })
vi.mock('pdfjs-dist', () => ({
  AnnotationMode: { DISABLE: 0 }, PDFWorker: { create: pdf.create }, getDocument: pdf.getDocument,
}))
function worker() {
  const terminate = vi.fn(), constructor = vi.fn(function () { return { terminate } })
  vi.stubGlobal('Worker', constructor)
  pdf.create.mockReturnValue({ destroy: pdf.workerDestroy })
  pdf.getDocument.mockReturnValue({ destroy: pdf.destroy, promise: Promise.resolve({ numPages: 1, getPage: async () => ({ rotate: 0,
    getViewport: ({ scale, rotation }: { scale: number; rotation: number }) => ({ width: (rotation % 180 ? 300 : 400) * scale, height: (rotation % 180 ? 400 : 300) * scale }),
    render: pdf.render, cleanup: vi.fn() }) }) })
  return { constructor, terminate }
}
describe('local document renderer lifecycle', () => {
  it('uses bytes and a dedicated worker with only local assets and no scripting/form layers', async () => {
    const w = worker(), controller = new AbortController(), renderer = await openLabPdf(new ArrayBuffer(10), 1, controller.signal)
    expect(w.constructor).toHaveBeenCalledWith(expect.stringContaining('pdf.worker.min.mjs'), { type: 'module' })
    const options = pdf.getDocument.mock.calls.at(-1)![0]
    expect(options.data).toBeInstanceOf(Uint8Array)
    expect(options).toMatchObject({ verbosity: 0, enableXfa: false, disableRange: true, disableStream: true, disableAutoFetch: true, disableWorkerRendering: true,
      standardFontDataUrl: '/lab-pdf-assets/standard_fonts/', cMapUrl: '/lab-pdf-assets/cmaps/', wasmUrl: '/lab-pdf-assets/wasm/' })
    expect(options).not.toHaveProperty('url'); expect(options).not.toHaveProperty('enableScripting', true)
    const canvas = document.createElement('canvas'); await renderer.render(canvas, 1, 400, 1.5, 90)
    expect(pdf.render).toHaveBeenCalledWith(expect.objectContaining({ canvas, annotationMode: 0 }))
    expect(canvas.width).toBeGreaterThan(0); controller.abort(); renderer.destroy(); renderer.destroy()
    expect(pdf.destroy).toHaveBeenCalled(); expect(pdf.workerDestroy).toHaveBeenCalled(); expect(w.terminate).toHaveBeenCalledTimes(1)
  })
  it('rejects page-count mismatch and closes its worker', async () => {
    const w = worker(); await expect(openLabPdf(new ArrayBuffer(10), 2, new AbortController().signal)).rejects.toThrow('PDF could not be rendered safely.')
    expect(w.terminate).toHaveBeenCalled()
  })
  it('bounds rendered pixels even on large zoom and high DPI', async () => {
    worker(); const renderer = await openLabPdf(new ArrayBuffer(10), 1, new AbortController().signal), canvas = document.createElement('canvas')
    await renderer.render(canvas, 1, 5000, 2, 0); expect(canvas.width * canvas.height).toBeLessThanOrEqual(8_000_000); renderer.destroy()
  })
  it.each([0, 90, 180, 270])('maps original normalized anchors after %s-degree rotation', rotation => {
    const box = rotateLabAnchor([0.1, 0.2, 0.8, 0.35], rotation)
    const expected = rotation === 90 ? [0.65, 0.1, 0.8, 0.8] : rotation === 180 ? [0.2, 0.65, 0.9, 0.8] : rotation === 270 ? [0.2, 0.2, 0.35, 0.9] : [0.1, 0.2, 0.8, 0.35]
    box.forEach((n, i) => expect(n).toBeCloseTo(expected[i]!))
  })
  it('releases Blob URLs and images when decode is aborted', async () => {
    const revoke = vi.fn(), create = vi.fn(() => 'blob:synthetic-only'), controller = new AbortController()
    vi.stubGlobal('Image', vi.fn(function () { return { set src(_value: string) {} } }))
    Object.defineProperty(URL, 'createObjectURL', { configurable: true, value: create }); Object.defineProperty(URL, 'revokeObjectURL', { configurable: true, value: revoke })
    const opened = openLabImage(new ArrayBuffer(8), 'image/png', controller.signal); controller.abort()
    await expect(opened).rejects.toThrow(); expect(create).toHaveBeenCalledTimes(1); expect(revoke).toHaveBeenCalledWith('blob:synthetic-only')
  })
})
