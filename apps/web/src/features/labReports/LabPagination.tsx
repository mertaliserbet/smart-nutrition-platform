import { Pager } from '../../core/components/Pager'
import { LAB_PAGE_SIZE } from './labReportApi'

export function LabPagination({ page, total, label, onPage }: { page: number; total: number; label: string; onPage: (page: number) => void }) {
  return <nav className="lab-pagination" aria-label={label}><Pager status={`Sayfa ${page} · ${total} kayıt`} previousLabel={`Önceki ${label}`} nextLabel={`Sonraki ${label}`}
    previousDisabled={page <= 1} nextDisabled={page * LAB_PAGE_SIZE >= total} onPrevious={() => onPage(page - 1)} onNext={() => onPage(page + 1)} /></nav>
}
