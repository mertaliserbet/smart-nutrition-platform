import { useCallback, useState } from 'react'
import { ConfirmationDialog } from '../../core/components/ConfirmationDialog'
import { Icon } from '../../core/components/Icon'
import { Pager } from '../../core/components/Pager'
import { WebSessionError } from '../auth/webSessionApi'
import { useWorkspaceRead, useWorkspaceSession } from '../workspace/workspaceSession'
import { deleteNutritionPlanTemplate, getNutritionPlanTemplates } from './nutritionPlanApi'
import type { NutritionPlanTemplate } from './nutritionPlanApi'

export function PlanTemplatePicker({ onUse, onCancel }: { onUse: (template: NutritionPlanTemplate) => void; onCancel: () => void }) {
  const session = useWorkspaceSession()
  const [page, setPage] = useState(1), [message, setMessage] = useState(''), [busy, setBusy] = useState(false)
  const [removing, setRemoving] = useState<NutritionPlanTemplate>()
  const load = useCallback((signal: AbortSignal) => getNutritionPlanTemplates(page, signal), [page])
  const state = useWorkspaceRead(load)
  async function remove(template: NutritionPlanTemplate) {
    setRemoving(undefined); setBusy(true); setMessage('')
    try { await deleteNutritionPlanTemplate(template.id, session.token, new AbortController().signal); state.refresh() }
    catch (error) { if (!session.onFailure(error)) setMessage(error instanceof WebSessionError ? error.message : 'Şablon silinemedi.') }
    finally { setBusy(false) }
  }
  return <section className="card plan-copy-picker" aria-label="Program şablonları"><h3>Şablondan oluştur</h3>
    <p>Şablonun başlığı, hedefleri ve öğün yapısı yeni taslağa aktarılır. Tarihleri bu danışan için seçin; kayıt siz kaydedince yapılır.</p>
    {state.pending && <p role="status">Şablonlar okunuyor…</p>}{state.message && <p role="alert">{state.message}</p>}{message && <p role="alert">{message}</p>}
    {state.data && (state.data.totalCount === 0
      ? <p>Henüz şablonunuz yok. Program düzenleyicide “Şablon olarak kaydet” ile oluşturabilirsiniz.</p>
      : <ul className="plan-copy-options">{state.data.items.map(template => <li key={template.id} className="plan-template-option">
        <button className="button button-secondary plan-source-option" aria-label={`${template.title} şablonunu kullan`} disabled={busy} onClick={() => onUse(template)}><span><strong>{template.title}</strong><small>{template.items.length} öğün önerisi</small></span><Icon name="arrow" /></button>
        <button className="button button-secondary" aria-label={`${template.title} şablonunu sil`} disabled={busy} onClick={() => setRemoving(template)}><Icon name="close" />Sil</button>
      </li>)}</ul>)}
    {state.data && state.data.totalCount > 10 && <Pager className="pager-row" status={`Şablon sayfası ${page}`} previousLabel="Önceki şablonlar" nextLabel="Sonraki şablonlar"
      previousDisabled={busy || page <= 1} nextDisabled={busy || page * 10 >= state.data.totalCount} onPrevious={() => setPage(p => p - 1)} onNext={() => setPage(p => p + 1)} />}
    <div className="plan-copy-actions"><button className="button button-secondary" onClick={onCancel}>Şablonları kapat<Icon name="close" /></button></div>
    {removing && <ConfirmationDialog destructive title="Şablonu sil" confirmLabel="Şablonu sil" onCancel={() => setRemoving(undefined)} onConfirm={() => { void remove(removing) }}>
      <p>“{removing.title}” şablonu kalıcı olarak silinecek. Bu şablondan oluşturulmuş programlar etkilenmez.</p></ConfirmationDialog>}
  </section>
}
