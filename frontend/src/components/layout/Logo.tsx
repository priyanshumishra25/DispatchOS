import { cn } from "@/lib/utils";

export function Logo({ className, compact }: { className?: string; compact?: boolean }) {
  return (
    <div className={cn("flex items-center gap-2.5", className)}>
      <svg viewBox="0 0 32 32" className="size-7" aria-hidden>
        <rect width="32" height="32" rx="8" className="fill-text" />
        <path d="M9 9h7.5a7 7 0 0 1 0 14H9z" fill="none" className="stroke-accent-fill" strokeWidth="3" />
        <circle cx="16.5" cy="16" r="2.6" className="fill-accent-fill" />
      </svg>
      {!compact && <span className="font-display text-[17px] font-semibold tracking-tight">Dispatch<span className="text-muted">OS</span></span>}
    </div>
  );
}
