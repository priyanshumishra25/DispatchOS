import type { ReactNode } from "react";

export function PageHeader({ title, description, actions }: { title: string; description?: ReactNode; actions?: ReactNode }) {
  return (
    <div className="flex flex-wrap items-end justify-between gap-3 px-5 pt-6 pb-4 sm:px-8">
      <div>
        <h1 className="font-display text-[26px] font-semibold tracking-tight">{title}</h1>
        {description && <p className="mt-1 max-w-2xl text-sm text-muted">{description}</p>}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </div>
  );
}

export function Pager({ page, totalPages, total, onPage, pageSize = 25 }: { page: number; totalPages?: number; total: number; onPage: (p: number) => void; pageSize?: number }) {
  totalPages ??= Math.ceil(total / pageSize);
  return (
    <div className="flex items-center justify-between border-t border-border px-4 py-3 text-xs text-muted">
      <span>{total.toLocaleString()} results</span>
      <div className="flex items-center gap-2">
        <button className="rounded-md border border-border px-2.5 py-1 hover:bg-surface-2 disabled:opacity-40" disabled={page <= 1} onClick={() => onPage(page - 1)}>Previous</button>
        <span className="tabular">Page {page} of {Math.max(1, totalPages)}</span>
        <button className="rounded-md border border-border px-2.5 py-1 hover:bg-surface-2 disabled:opacity-40" disabled={page >= totalPages} onClick={() => onPage(page + 1)}>Next</button>
      </div>
    </div>
  );
}
