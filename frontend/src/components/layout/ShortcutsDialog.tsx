import { Dialog, DialogContent } from "@/components/ui/overlay";
import { Kbd } from "@/components/ui/primitives";

export function ShortcutsDialog({ open, onOpenChange, shortcuts }: { open: boolean; onOpenChange: (o: boolean) => void; shortcuts: [string, string][] }) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent title="Keyboard shortcuts">
        <ul className="grid gap-1.5">
          {shortcuts.map(([keys, label]) => (
            <li key={label} className="flex items-center justify-between rounded-lg px-2 py-1.5 text-sm hover:bg-surface-2">
              <span className="text-muted">{label}</span>
              <span className="flex gap-1">{keys.split(" then ").map((k, i) => <Kbd key={i}>{k}</Kbd>)}</span>
            </li>
          ))}
        </ul>
      </DialogContent>
    </Dialog>
  );
}
