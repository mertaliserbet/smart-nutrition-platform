import { useCallback, useState } from 'react'
import { EmptyState } from '../../core/components/EmptyState'
import { Pager } from '../../core/components/Pager'
import { useWorkspaceRead } from '../workspace/workspaceSession'
import { mealLabels } from './clientTracking.types'
import { getMealReviewQueue } from './mealLogApi'

const time = new Intl.DateTimeFormat('tr-TR', { day: 'numeric', month: 'long', hour: '2-digit', minute: '2-digit' })

export function MealReviewQueue({ onOpen }: { onOpen: (clientId: string) => void }) {
  const [page, setPage] = useState(1)
  const load = useCallback((signal: AbortSignal) => getMealReviewQueue(page, signal), [page])
  const state = useWorkspaceRead(load)
  return <section className="card meal-review-queue" aria-labelledby="meal-review-queue-title">
    <header className="card-header"><div><h2 id="meal-review-queue-title">Yorum bekleyen öğünler</h2><p>Son 14 günde paylaşılan ve henüz yorum yazmadığınız öğünler.</p></div></header>
    {state.pending && <p className="panel-feedback" role="status">Yorum bekleyen öğünler okunuyor…</p>}
    {state.message && <div className="panel-feedback error-message" role="alert"><p>{state.message}</p><button className="button button-secondary" onClick={state.refresh}>Yeniden dene</button></div>}
    {state.data && (state.data.totalCount === 0
      ? <EmptyState icon="meal" title="Yorum bekleyen öğün yok">Danışanlarınızın yeni paylaştığı öğünler burada görünür.</EmptyState>
      : <ul className="meal-review-list">{state.data.items.map(item => <li key={item.meal.id}><button type="button" onClick={() => onOpen(item.clientId)}>
        <strong>{item.clientDisplayName}</strong><span>{mealLabels[item.meal.mealType]} · {time.format(new Date(item.meal.consumedAt))}</span>
        <small>{item.meal.items.map(food => food.displayName).join(', ')}</small>
      </button></li>)}</ul>)}
    {state.data && state.data.totalCount > 10 && <Pager status={`Sayfa ${page}`} previousLabel="Önceki öğünler" nextLabel="Sonraki öğünler" previousDisabled={page === 1 || state.pending}
      nextDisabled={page * 10 >= state.data.totalCount || state.pending} onPrevious={() => setPage(value => value - 1)} onNext={() => setPage(value => value + 1)} />}
  </section>
}
