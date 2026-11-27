import type { ReactNode } from "react";
import { motion, AnimatePresence } from "motion/react";
import { Skeleton } from "@/components/ui/primitives";
import { cn } from "@/lib/utils";

export function Kpi({ label, value, sub, icon, tone = "neutral", loading, testId }: {
  label: string; value: ReactNode; sub?: ReactNode; icon?: ReactNode; tone?: "neutral" | "accent" | "amber" | "red"; loading?: boolean; testId?: string;
}) {
  return (
    <div data-testid={testId} className="relative overflow-hidden rounded-xl border border-border bg-surface p-4">
      <div className="flex items-center justify-between">
        <p className="text-xs font-medium text-muted">{label}</p>
        {icon && <span className={cn("[&_svg]:size-4", { neutral: "text-faint", accent: "text-accent", amber: "text-amber", red: "text-red" }[tone])}>{icon}</span>}
      </div>
      {loading ? <Skeleton className="mt-2 h-8 w-20" /> : (
        <AnimatePresence mode="popLayout" initial={false}>
          <motion.p key={String(value)} initial={{ opacity: 0, y: -4 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: 4 }} transition={{ duration: 0.18 }}
            className={cn("mt-1.5 font-display text-[28px] leading-none font-semibold tracking-tight tabular", tone === "red" && "text-red", tone === "amber" && "text-amber")}>
            {value}
          </motion.p>
        </AnimatePresence>
      )}
      {sub && <p className="mt-2 text-[11px] text-faint">{sub}</p>}
    </div>
  );
}
