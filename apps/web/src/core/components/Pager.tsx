import { Icon } from './Icon'
import './pager.css'

// Segmentli sayfalama: önceki ok, durum metni, sonraki ok. Butonların erişilebilir adları değişmez.
export function Pager({ className = '', status, previousLabel, nextLabel, previousDisabled, nextDisabled, onPrevious, onNext }: {
  className?: string; status: string; previousLabel: string; nextLabel: string
  previousDisabled: boolean; nextDisabled: boolean; onPrevious: () => void; onNext: () => void
}) {
  return <div className={`pager ${className}`}>
    <button type="button" className="pager-step pager-previous" aria-label={previousLabel} title={previousLabel} disabled={previousDisabled} onClick={onPrevious}><Icon name="chevron" /></button>
    <p role="status">{status}</p>
    <button type="button" className="pager-step pager-next" aria-label={nextLabel} title={nextLabel} disabled={nextDisabled} onClick={onNext}><Icon name="chevron" /></button>
  </div>
}
