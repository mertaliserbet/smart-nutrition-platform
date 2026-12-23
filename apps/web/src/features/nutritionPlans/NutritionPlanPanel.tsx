import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { WebSessionError } from '../auth/webSessionApi'
import { useWorkspaceRead, useWorkspaceSession } from '../workspace/workspaceSession'
import { NutritionPlanEditor } from './NutritionPlanEditor'
import { MealComparisonPanel } from './MealComparisonPanel'
import { changeNutritionPlan, findActiveNutritionPlan, getNutritionPlans, getNutritionPlanVersion, getNutritionPlanVersions, saveNutritionPlan, saveNutritionPlanTemplate } from './nutritionPlanApi'
import type { NutritionPlanResponse, NutritionPlanTemplate, PlanContentRequest } from './nutritionPlanApi'
import { PlanCopyPicker } from './PlanCopyPicker'
import { PlanTemplatePicker } from './PlanTemplatePicker'
import { PlanConfirmation } from './PlanConfirmation'
import { reusablePlanDraft, templateDraft } from './planDraft'
import type { PlanDraft } from './planDraft'
import { usePlanNavigation } from './usePlanNavigation'
import { getNutritionPlan } from './nutritionPlanApi'
import './nutritionPlans.css'
import { Icon } from '../../core/components/Icon'
import { Pager } from '../../core/components/Pager'
import { NutritionPlanPrint } from './NutritionPlanPrint'
import { ProgramContent } from './ProgramContent'

const statusLabels = { draft: 'Taslak', active: 'Aktif', archived: 'Arşiv' }
function ProgramHistory({ planId, handleDenied, onClose }: { planId: string; handleDenied: (error: unknown) => boolean; onClose: () => void }) {
  const [page, setPage] = useState(1); const [selected, setSelected] = useState<string>()
  const load = useCallback((signal: AbortSignal) => getNutritionPlanVersions(planId, page, signal), [planId, page])
  const list = useWorkspaceRead(load, handleDenied)
  const loadVersion = useCallback((signal: AbortSignal) => selected ? getNutritionPlanVersion(planId, selected, signal) : Promise.resolve(undefined), [planId, selected])
  const version = useWorkspaceRead(loadVersion, handleDenied)
  return <section className="card nutrition-history" aria-label="Program sürüm geçmişi"><h3>Sürüm geçmişi</h3>
    {list.pending && <p role="status">Sürümler okunuyor…</p>}{list.message && <p role="alert">{list.message}</p>}
    {list.data && <><ul>{list.data.items.map(row => <li key={row.id}><button className="text-link" type="button" onClick={() => setSelected(row.id)}>Sürüm {row.versionNumber}</button> · <time dateTime={row.createdAt}>{new Date(row.createdAt).toLocaleString('tr-TR')}</time></li>)}</ul>
      <Pager className="pager-row" status={`Sayfa ${page}`} previousLabel="Önceki sürümler sayfası" nextLabel="Sonraki sürümler sayfası" previousDisabled={page <= 1} nextDisabled={page * 10 >= list.data.totalCount} onPrevious={() => setPage(value => value - 1)} onNext={() => setPage(value => value + 1)} /></>}
    {selected && version.pending && <p role="status">Geçmiş içerik okunuyor…</p>}{version.message && <p role="alert">{version.message}</p>}
    {version.data && <article><h4>Sürüm {version.data.versionNumber}: {version.data.snapshot.title}</h4><p>Geçmiş içerik · Salt okunur</p><ProgramContent value={version.data.snapshot} /></article>}
    <button className="button button-secondary" type="button" onClick={onClose}>Geçmişi kapat</button>
  </section>
}

type PanelProps = { clientId: string; clientName?: string; active?: boolean; onReturnToEditor?: () => void; compact?: boolean; showPrintAction?: boolean; onDirtyChange?: (dirty: boolean) => void; onBusyChange?: (busy: boolean) => void }
export function NutritionPlanPanel({ clientId, clientName, active = true, onReturnToEditor, compact = false, showPrintAction = false, onDirtyChange, onBusyChange }: PanelProps) {
  const session = useWorkspaceSession()
  return <PlanPanel key={`${session.dietitianId}:${session.token}:${clientId}`} clientId={clientId} clientName={clientName} active={active} onReturnToEditor={onReturnToEditor} compact={compact} showPrintAction={showPrintAction} onDirtyChange={onDirtyChange} onBusyChange={onBusyChange} />
}
function PlanPanel({ clientId, clientName, active, onReturnToEditor, compact, showPrintAction, onDirtyChange, onBusyChange }: PanelProps & { active: boolean }) {
  const session = useWorkspaceSession()
  const [page, setPage] = useState(1); const [historyId, setHistoryId] = useState<string>()
  const [printProgram, setPrintProgram] = useState<NutritionPlanResponse>()
  const printTrigger = useRef<HTMLButtonElement | null>(null)
  const restorePrintFocus = useRef(false)
  useLayoutEffect(() => {
    if (!printProgram && restorePrintFocus.current) {
      restorePrintFocus.current = false
      printTrigger.current?.focus({ preventScroll: true })
    }
  }, [printProgram])
  const [editor, setEditor] = useState<{ key: string; initial?: NutritionPlanResponse; seed?: PlanDraft; seedNote?: string; source?: { id: string; clientId: string } }>()
  const [dirty, setDirty] = useState(false), [picker, setPicker] = useState(false), [templates, setTemplates] = useState(false)
  useEffect(() => { onDirtyChange?.(dirty); return () => onDirtyChange?.(false) }, [dirty, onDirtyChange])
  const editorTrigger = useRef<HTMLElement | null>(null)
  const createButton = useRef<HTMLButtonElement>(null)
  const restoreEditorFocus = useRef(false)
  const [confirmation, setConfirmation] = useState<{ title: string; body: string; label: string; run: () => void }>()
  const guard = useCallback((run: () => void) => {
    setConfirmation({ title: 'Kaydedilmemiş değişiklikler', body: 'Bu taslaktaki değişiklikler silinecek. Düzenlemeye dönebilir veya değişiklikleri silebilirsiniz.', label: 'Değişiklikleri sil', run })
  }, [])
  usePlanNavigation(dirty, guard)
  function replaceEditor(run: () => void) { if (dirty) guard(run); else run() }
  function closeEditor() { setEditor(undefined); setDirty(false) }
  function cancelEditor() {
    restoreEditorFocus.current = true
    closeEditor()
  }
  function openEditor(initial?: NutritionPlanResponse, source?: NutritionPlanResponse, trigger?: HTMLButtonElement) {
    editorTrigger.current = trigger ?? createButton.current
    setEditor({ key: crypto.randomUUID(), initial, ...(source ? { seed: reusablePlanDraft(source), source: { id: source.id, clientId: source.clientId } } : {}) }); setDirty(!!source); setPicker(false); setTemplates(false); setMessage(''); setNotice('')
  }
  function openTemplate(template: NutritionPlanTemplate) {
    editorTrigger.current = createButton.current
    setEditor({ key: crypto.randomUUID(), seed: templateDraft(template), seedNote: `“${template.title}” şablonu aktarıldı. Tarihleri seçin; açıklama, miktar ve hedefleri bu danışana göre gözden geçirin.` })
    setDirty(true); setPicker(false); setTemplates(false); setMessage(''); setNotice('')
  }
  async function saveTemplate(content: PlanContentRequest) {
    try { await saveNutritionPlanTemplate(content, session.token, new AbortController().signal); return 'Şablon kaydedildi. Yeni programlarda “Şablondan oluştur” ile kullanabilirsiniz.' }
    catch (error) {
      if (session.onFailure(error)) return ''
      return error instanceof WebSessionError && error.status === 409 ? 'Şablon sınırına ulaşıldı. Kullanmadığınız şablonları silin.'
        : error instanceof WebSessionError ? error.message : 'Şablon kaydedilemedi.'
    }
  }
  const [comparisonId, setComparisonId] = useState<string>()
  const [busy, setBusy] = useState(false); const [message, setMessage] = useState(''); const [notice, setNotice] = useState(''); const [denied, setDenied] = useState('')
  useEffect(() => { onBusyChange?.(busy); return () => onBusyChange?.(false) }, [busy, onBusyChange])
  const operation = useRef<AbortController | null>(null)
  const handleDenied = useCallback((error: unknown) => {
    if (error instanceof WebSessionError && [403, 404].includes(error.status)) {
      setDenied(error.message); setEditor(undefined); setDirty(false); setPicker(false); setConfirmation(undefined); setHistoryId(undefined); setPrintProgram(undefined); setNotice(''); return true
    }
    return false
  }, [setDenied, setEditor, setDirty, setPicker, setConfirmation, setHistoryId, setNotice])
  const load = useCallback((signal: AbortSignal) => getNutritionPlans(clientId, page, signal), [clientId, page])
  const state = useWorkspaceRead(load, handleDenied)
  useLayoutEffect(() => {
    if (editor || confirmation || !restoreEditorFocus.current || state.pending) return
    restoreEditorFocus.current = false
    const target = editorTrigger.current?.isConnected ? editorTrigger.current : createButton.current
    target?.focus()
  }, [editor, confirmation, state.pending])
  useEffect(() => () => operation.current?.abort(), [])
  const sourceId = editor?.source?.id, sourceClientId = editor?.source?.clientId
  useEffect(() => {
    if (!sourceId || !sourceClientId || !active) return
    let check: AbortController | undefined
    const recheck = async () => {
      if (document.visibilityState !== 'visible' || check) return
      const controller = new AbortController(); check = controller
      try {
        const source = await getNutritionPlan(sourceClientId, sourceId, controller.signal)
        if (source.dietitianId !== session.dietitianId) throw new WebSessionError(403, 'Kaynak sahipliği değişti.')
      } catch (error) {
        if (controller.signal.aborted) return
        if (error instanceof WebSessionError && [403, 404].includes(error.status)) {
          operation.current?.abort(); operation.current = null; setBusy(false)
          setEditor(undefined); setDirty(false); setConfirmation(undefined)
          setMessage('Kaynak erişimi sona erdi. Kopyalanan taslak kaldırıldı; kayıt yapılmadı.')
        } else session.onFailure(error)
      } finally { if (check === controller) check = undefined }
    }
    const visible = () => { void recheck() }
    const timer = window.setInterval(visible, 30_000)
    window.addEventListener('focus', visible); document.addEventListener('visibilitychange', visible)
    return () => { check?.abort(); window.clearInterval(timer); window.removeEventListener('focus', visible); document.removeEventListener('visibilitychange', visible) }
  }, [sourceId, sourceClientId, active, session])
  const { revalidate } = state
  useEffect(() => {
    if (!active) return
    const visible = () => { if (document.visibilityState === 'visible' && !operation.current) revalidate() }
    visible()
    window.addEventListener('focus', visible)
    return () => window.removeEventListener('focus', visible)
  }, [active, revalidate])

  async function mutate(action: 'save' | 'activate' | 'archive', plan?: NutritionPlanResponse, content?: PlanContentRequest, replaced?: NutritionPlanResponse) {
    if (operation.current || state.pending || denied) return
    const controller = new AbortController(); operation.current = controller; setBusy(true); setPicker(false); setMessage(''); setNotice('')
    try {
      if (action === 'save' && editor?.source) {
        try {
          const source = await getNutritionPlan(editor.source.clientId, editor.source.id, controller.signal)
          if (source.dietitianId !== session.dietitianId) throw new WebSessionError(403, 'Kaynak program artık size ait değil.')
        } catch (error) {
          if (!controller.signal.aborted && error instanceof WebSessionError && [403, 404].includes(error.status)) { closeEditor(); setMessage('Kaynak erişimi sona erdi. Kopyalanan taslak kaldırıldı; kayıt yapılmadı.'); return }
          throw error
        }
      }
      if (controller.signal.aborted) return
      const result = action === 'save' ? await saveNutritionPlan(clientId, content!, session.token, controller.signal, plan)
        : await changeNutritionPlan(clientId, plan!.id, action, session.token, controller.signal, replaced?.id)
      if (result.dietitianId !== session.dietitianId) throw new WebSessionError(500, 'Program sahipliği doğrulanamadı.')
      if (!controller.signal.aborted) {
        if (action === 'save') { restoreEditorFocus.current = true; closeEditor() }
        setHistoryId(undefined)
        setNotice(action === 'save' ? (plan ? 'Yeni program sürümü kaydedildi.' : 'Taslak kaydedildi. Danışana atamak için programı etkinleştirin.')
          : action === 'activate' ? (replaced ? `Yeni program danışana atandı. “${replaced.title}” arşivlendi.` : 'Beslenme programı etkinleştirildi ve danışana atandı.') : 'Beslenme programı arşivlendi.')
        state.refresh()
      }
    } catch (error) {
      if (!controller.signal.aborted && !handleDenied(error) && !session.onFailure(error)) {
        setMessage(error instanceof WebSessionError ? error.message : 'Program işlemi doğrulanamadı.')
        if (error instanceof WebSessionError && error.status === 409) state.refresh()
      }
    } finally { if (!controller.signal.aborted) { operation.current = null; setBusy(false) } }
  }
  function refresh() { setDenied(''); setMessage(''); state.refresh() }
  async function confirmActivation(plan: NutritionPlanResponse) {
    if (operation.current || state.pending || denied || !state.data) return
    let current = state.data.items.find(row => row.status === 'active')
    if (!current && state.data.totalCount > state.data.items.length) {
      const controller = new AbortController(); operation.current = controller; setBusy(true); setMessage(''); setNotice('')
      try { current = await findActiveNutritionPlan(clientId, controller.signal) }
      catch (error) {
        if (!controller.signal.aborted && !handleDenied(error) && !session.onFailure(error)) setMessage(error instanceof WebSessionError ? error.message : 'Danışanın aktif programı okunamadı.')
        return
      } finally { if (!controller.signal.aborted) { operation.current = null; setBusy(false) } }
      if (controller.signal.aborted) return
    }
    if (!current || current.id === plan.id) { confirmStatus('activate', plan); return }
    if (current.dietitianId !== session.dietitianId) {
      setNotice(''); setMessage(`Danışanın aktif programı “${current.title}” size ait değil. Yeni program atanabilmesi için önce sahibi onu arşivlemeli; taslağınız korunuyor.`)
      return
    }
    const replaced = current
    setConfirmation({ title: 'Aktif programı değiştir', body: `“${plan.title}” danışanın yeni programı olacak. Şu an aktif olan “${replaced.title}” arşivlenecek; içeriği ve sürüm geçmişi korunur.`,
      label: 'Onayla ve değiştir', run: () => { void mutate('activate', plan, undefined, replaced) } })
  }
  function confirmStatus(action: 'activate' | 'archive', plan: NutritionPlanResponse) {
    setConfirmation({ title: action === 'activate' ? 'Programı etkinleştir ve ata' : 'Programı arşivle',
      body: `“${plan.title}” ${action === 'activate' ? 'etkinleştirilecek ve bu danışana atanacak.' : 'arşivlenecek. Başka bir program otomatik etkinleştirilmeyecek.'}`,
      label: action === 'activate' ? 'Onayla ve etkinleştir' : 'Onayla ve arşivle', run: () => { void mutate(action, plan) } })
  }
  return <><section hidden={!!printProgram} className={`nutrition-panel${compact ? ' compact-program-panel' : ''}${editor ? ' is-editing' : ''}`} aria-label="Beslenme programları"><div className="page-heading" hidden={!!editor}><h2>Beslenme programları</h2><p>Program önerileri ve gerçek tüketim kayıtları ayrı tutulur.</p></div>
    {denied ? <p className="form-message" role="alert">{denied}</p> : <>
      {state.pending && <p role="status">Programlar okunuyor…</p>}{state.message && <p role="alert">{state.message}</p>}{message && <p role="alert">{message}</p>}{notice && <p role="status">{notice}</p>}
      {state.data && <div hidden={!!editor} className="expert-pagination program-page-actions">{compact && <span className="program-page-label">Danışanın programları</span>}<button ref={createButton} className="button button-primary" disabled={busy || state.pending} onClick={event => { const trigger = event.currentTarget; replaceEditor(() => openEditor(undefined, undefined, trigger)) }}>Yeni program oluştur</button>
        <button className="button button-secondary" disabled={busy || state.pending} onClick={() => { setTemplates(false); setPicker(true) }}>Kendi programımdan kopyala</button>
        <button className="button button-secondary" disabled={busy || state.pending} onClick={() => { setPicker(false); setTemplates(true) }}>Şablondan oluştur</button></div>}
      {templates && <PlanTemplatePicker onUse={template => replaceEditor(() => openTemplate(template))} onCancel={() => setTemplates(false)} />}
      {picker && <PlanCopyPicker onCopy={source => replaceEditor(() => openEditor(undefined, source))} onCancel={() => setPicker(false)} />}
      {editor && <NutritionPlanEditor key={editor.key} initial={editor.initial} seed={editor.seed} seedNote={editor.seedNote} onSaveTemplate={saveTemplate} clientName={clientName} busy={busy || state.pending} onDirtyChange={setDirty} onCancel={() => replaceEditor(cancelEditor)} onSave={content => mutate('save', editor.initial, content)} onCopy={() => setPicker(true)}
        onPrint={editor.initial && showPrintAction ? () => { printTrigger.current = document.activeElement as HTMLButtonElement; setPrintProgram(editor.initial) } : undefined} />}
      {state.data && <>
        <div hidden={!!editor} className="plan-list-view">
        {state.data.totalCount === 0 && <p>Bu danışanın kayıtlı beslenme programı bulunmuyor.</p>}
        <div className="nutrition-programs-grid">{state.data.items.map(plan => <article className="card nutrition-card" key={plan.id} aria-labelledby={`plan-heading-${plan.id}`}><header className="card-header">{compact && <span className="program-card-icon"><Icon name="plan" /></span>}<div><h3 id={`plan-heading-${plan.id}`}>{plan.title}</h3><p className="plan-status-line"><span className={`plan-status-badge is-${plan.status}`}>{statusLabels[plan.status]}</span>Sürüm {plan.versionNumber}</p></div><span className="neutral-badge">{plan.dietitianId === null ? 'Kişisel program · Salt okunur' : plan.dietitianId === session.dietitianId ? 'Atadığınız program' : 'Başka diyetisyenin programı · Salt okunur'}</span></header>
          {compact || plan.status !== 'active' ? <><div className="program-card-summary"><p><Icon name="chart" />Günlük hedef: <strong>{plan.dailyCaloriesTargetKcal === null ? 'Belirtilmemiş' : `${plan.dailyCaloriesTargetKcal} kcal`}</strong></p><small><Icon name="meal" />{plan.items.length} öğün önerisi · {plan.startDate}</small></div></> : <ProgramContent value={plan} />}<div className="expert-pagination">
            {plan.dietitianId === session.dietitianId && <><button className="button button-secondary" disabled={busy} onClick={event => { const trigger = event.currentTarget; replaceEditor(() => openEditor(plan, undefined, trigger)) }} aria-label="Programı düzenle">{compact ? 'Düzenle' : 'Programı düzenle'}</button>
              {plan.status !== 'active' && <button className="button button-primary" disabled={busy} onClick={() => { void confirmActivation(plan) }} aria-label="Programı etkinleştir">{compact ? 'Danışana ata' : 'Programı etkinleştir'}</button>}
              </>}
            {showPrintAction && <button className="button button-secondary" type="button" disabled={busy || state.pending} aria-label={plan.title + ' programını yazdır'} title="Yazdır" onClick={event => { printTrigger.current = event.currentTarget; setPrintProgram(plan) }}>Yazdır</button>}
          </div><details className="program-content-disclosure"><summary aria-label={`${plan.title} ${compact || plan.status !== 'active' ? 'ayrıntıları ve diğer işlemler' : 'diğer işlemler'}`}>{compact || plan.status !== 'active' ? 'Ayrıntılar ve diğer işlemler' : 'Diğer işlemler'}</summary><div className="program-more-content">{(compact || plan.status !== 'active') && <ProgramContent value={plan} />}<div className="expert-pagination">
            {plan.dietitianId === session.dietitianId && plan.status !== 'archived' && <button className="button button-secondary" disabled={busy} onClick={() => { confirmStatus('archive', plan) }}>Programı arşivle</button>}
            <button className="button button-secondary" disabled={busy} onClick={() => { setHistoryId(plan.id) }}>Sürüm geçmişini aç</button><button className="button button-secondary" disabled={busy} onClick={() => setComparisonId(plan.id)}>Program ve tüketimi karşılaştır</button></div></div></details>
          {comparisonId === plan.id && <MealComparisonPanel plan={plan} onClose={() => setComparisonId(undefined)} />}
        </article>)}</div>
        <nav className="nutrition-pagination" aria-label="Beslenme programı sayfaları"><Pager status={`Sayfa ${page} / ${Math.max(1, Math.ceil(state.data.totalCount / 10))}`} previousLabel="Önceki programlar sayfası" nextLabel="Sonraki programlar sayfası"
          previousDisabled={busy || page <= 1} nextDisabled={busy || page * 10 >= state.data.totalCount} onPrevious={() => { setPage(value => value - 1); setHistoryId(undefined) }} onNext={() => { setPage(value => value + 1); setHistoryId(undefined) }} /></nav>
        {historyId && <ProgramHistory key={historyId} planId={historyId} handleDenied={handleDenied} onClose={() => setHistoryId(undefined)} />}
        </div>
      </>}
    </>}
    {confirmation && <PlanConfirmation title={confirmation.title} confirmLabel={confirmation.label} onCancel={() => { setConfirmation(undefined); if (confirmation.label === 'Değişiklikleri sil') { onReturnToEditor?.(); requestAnimationFrame(() => document.getElementById('plan-title')?.focus({ preventScroll: true })) } }} onConfirm={() => { const run = confirmation.run; setConfirmation(undefined); run() }}><p>{confirmation.body}</p></PlanConfirmation>}
    <div hidden={!!editor} className="nutrition-refresh-actions"><button className="button button-secondary pager-refresh" aria-label="Programları yeniden kontrol et" disabled={busy || state.pending} onClick={refresh}><Icon name="refresh" />Yenile</button></div>
  </section>{printProgram && <NutritionPlanPrint clientId={clientId} clientName={clientName ?? 'Belirtilmemiş'} program={printProgram} onBack={() => { restorePrintFocus.current = true; setPrintProgram(undefined) }} />}</>
}
