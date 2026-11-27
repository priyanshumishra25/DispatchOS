import type { ReactNode } from "react";
import { useState } from "react";
import { Table as TableIcon, LineChart as ChartIcon } from "lucide-react";
import { Card, CardHeader, EmptyState, Skeleton } from "@/components/ui/primitives";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";

export const axisProps = { tick: { fontSize: 10, fill: "var(--faint)" }, tickLine: false, axisLine: false } as const;
export const gridProps = { stroke: "var(--chart-grid)", vertical: false } as const;
export const tooltipStyle = {
  contentStyle: { background: "var(--surface)", border: "1px solid var(--border)", borderRadius: 10, fontSize: 12, color: "var(--text)" },
  labelStyle: { color: "var(--muted)" },
  cursor: { stroke: "var(--border-strong)", strokeWidth: 1, fill: "var(--surface-2)" },
} as const;
export const legendProps = { verticalAlign: "top" as const, align: "right" as const, height: 26, iconType: "plainline" as const, wrapperStyle: { fontSize: 11, color: "var(--muted)" } };

/** Chart card with loading/empty states and an accessible table view of the same data. */
export function ChartCard<T extends Record<string, unknown>>({ title, description, loading, rows, columns, children, height = 240, actions }: {
  title: string; description?: string; loading?: boolean; rows: T[] | undefined;
  columns: { key: keyof T & string; label: string; format?: (v: unknown) => string }[];
  children: ReactNode; height?: number; actions?: ReactNode;
}) {
  const [asTable, setAsTable] = useState(false);
  const empty = !loading && (!rows || rows.length === 0);
  return (
    <Card>
      <CardHeader title={title} description={description} actions={<>
        {actions}
        <button onClick={() => setAsTable((v) => !v)} className="rounded-md p-1.5 text-faint hover:bg-surface-2 hover:text-text" aria-pressed={asTable} aria-label={asTable ? "Show chart" : "Show as table"}>
          {asTable ? <ChartIcon className="size-4" /> : <TableIcon className="size-4" />}
        </button>
      </>} />
      <div className="px-2 pb-3" style={{ height: asTable ? undefined : height }}>
        {loading ? <Skeleton className="mx-2 h-full" /> : empty ? <EmptyState title="No data in this range" description="Start the simulation or widen the date range." /> : asTable ? (
          <div className="max-h-80 overflow-y-auto px-2">
            <Table><THead><TR>{columns.map((c) => <TH key={c.key}>{c.label}</TH>)}</TR></THead>
              <TBody>{rows!.map((r, i) => <TR key={i}>{columns.map((c) => <TD key={c.key} className="tabular text-xs">{c.format ? c.format(r[c.key]) : String(r[c.key] ?? "—")}</TD>)}</TR>)}</TBody>
            </Table>
          </div>
        ) : children}
      </div>
    </Card>
  );
}
