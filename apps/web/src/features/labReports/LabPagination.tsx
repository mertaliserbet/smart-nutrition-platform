import { LAB_PAGE_SIZE } from './labReportApi'

export function LabPagination({ page, total, label, onPage }: { page: number; total: number; label: string; onPage: (page: number) => void }) {
  return <nav className="lab-pagination" aria-label={label}><button className="button button-secondary" disabled={page <= 1} onClick={() => onPage(page - 1)}>Önceki<span className="sr-only"> {label}</span></button>
    <span>Sayfa {page} · {total} kayıt</span><button className="button button-secondary" disabled={page * LAB_PAGE_SIZE >= total} onClick={() => onPage(page + 1)}>Sonraki<span className="sr-only"> {label}</span></button></nav>
}
