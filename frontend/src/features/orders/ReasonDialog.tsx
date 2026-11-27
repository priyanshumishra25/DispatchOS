import { useState } from "react";
import { Dialog, DialogContent } from "@/components/ui/overlay";
import { Button } from "@/components/ui/button";
import { Field, Textarea } from "@/components/ui/primitives";

/** Confirmation for destructive actions that require a reason (cancel, fail). */
export function ReasonDialog({ open, onOpenChange, title, description, confirmLabel, presets, onConfirm, pending }: {
  open: boolean; onOpenChange: (o: boolean) => void; title: string; description: string; confirmLabel: string;
  presets: string[]; onConfirm: (reason: string) => void; pending?: boolean;
}) {
  const [reason, setReason] = useState("");
  return (
    <Dialog open={open} onOpenChange={(o) => { onOpenChange(o); if (!o) setReason(""); }}>
      <DialogContent title={title} description={description}>
        <div className="mb-3 flex flex-wrap gap-1.5">
          {presets.map((p) => <button key={p} type="button" onClick={() => setReason(p)} className="rounded-full border border-border px-2.5 py-1 text-xs text-muted hover:border-border-strong hover:text-text">{p}</button>)}
        </div>
        <Field label="Reason" htmlFor="reason">
          <Textarea id="reason" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500} placeholder="Recorded in the audit trail" />
        </Field>
        <div className="mt-4 flex justify-end gap-2">
          <Button variant="ghost" onClick={() => onOpenChange(false)}>Back</Button>
          <Button variant="danger" disabled={!reason.trim()} loading={pending} onClick={() => onConfirm(reason.trim())}>{confirmLabel}</Button>
        </div>
      </DialogContent>
    </Dialog>
  );
}
