import { useEffect, useMemo } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { useMutation, useQuery } from "@tanstack/react-query";
import { toast } from "sonner";
import { Dialog, DialogContent } from "@/components/ui/overlay";
import { Button } from "@/components/ui/button";
import { Field, Input, Select, Textarea } from "@/components/ui/primitives";
import { api, ApiError, describeError, unwrap } from "@/lib/api";
import { newIdempotencyKey } from "@/lib/utils";
import { operations } from "@/features/operations/store";
import { useOpenEntity } from "@/components/layout/AppShell";

const location = z.object({
  zone: z.string().min(1, "Choose a zone"),
  address: z.string().trim().min(3, "Enter an address").max(300),
  latitude: z.number().min(-90).max(90),
  longitude: z.number().min(-180).max(180),
});

const schema = z.object({
  customerName: z.string().trim().min(1, "Customer name is required").max(200),
  priority: z.enum(["Low", "Normal", "High", "Urgent"]),
  weightKg: z.number({ error: "Enter a weight" }).positive("Must be greater than 0").max(2000, "At most 2000 kg"),
  dueInMinutes: z.number().int().min(5, "At least 5 minutes").max(60 * 24 * 7),
  notes: z.string().max(2000).optional(),
  pickup: location,
  dropoff: location,
}).refine((v) => v.pickup.latitude !== v.dropoff.latitude || v.pickup.longitude !== v.dropoff.longitude, { message: "Pickup and drop-off must differ", path: ["dropoff", "address"] });

type Values = z.infer<typeof schema>;

export function CreateOrderDialog({ open, onOpenChange }: { open: boolean; onOpenChange: (o: boolean) => void }) {
  const zones = useQuery({ queryKey: ["zones"], queryFn: () => unwrap(api.GET("/api/v1/reference/zones")), staleTime: Infinity, enabled: open });
  const { openOrder } = useOpenEntity();
  // eslint-disable-next-line react-hooks/exhaustive-deps -- one key per form session (regenerated when reopened)
  const key = useMemo(() => newIdempotencyKey(), [open]);
  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: { customerName: "", priority: "Normal", weightKg: 2, dueInMinutes: 120, notes: "", pickup: { zone: "", address: "", latitude: 0, longitude: 0 }, dropoff: { zone: "", address: "", latitude: 0, longitude: 0 } },
  });

  useEffect(() => { if (!open) form.reset(); }, [open, form]);

  const create = useMutation({
    mutationFn: (v: Values) => unwrap(api.POST("/api/v1/orders", {
      headers: { "Idempotency-Key": key },
      body: {
        customerName: v.customerName, priority: v.priority, weightKg: v.weightKg, notes: v.notes || null, referenceNumber: null, scheduledPickupAt: null,
        deliverBy: new Date(Date.now() + v.dueInMinutes * 60_000).toISOString(),
        pickup: { address: v.pickup.address, latitude: v.pickup.latitude, longitude: v.pickup.longitude, zone: v.pickup.zone },
        dropoff: { address: v.dropoff.address, latitude: v.dropoff.latitude, longitude: v.dropoff.longitude, zone: v.dropoff.zone },
      },
    })),
    onSuccess: (order) => {
      operations.upsertOrder(order);
      toast.success(`Order ${order.referenceNumber} created`, { action: { label: "Open", onClick: () => openOrder(order.id) } });
      onOpenChange(false);
    },
    onError: (e) => {
      if (e instanceof ApiError && e.errors) for (const [k, msgs] of Object.entries(e.errors)) form.setError(k.charAt(0).toLowerCase() + k.slice(1) as keyof Values, { message: msgs[0] });
      toast.error(describeError(e));
    },
  });

  const pickZone = (which: "pickup" | "dropoff", name: string) => {
    const z = zones.data?.find((x) => x.name === name);
    if (!z) return;
    // Zone centre with a small deterministic offset so pickup and drop-off in one zone differ.
    const offset = which === "pickup" ? -0.0015 : 0.0015;
    form.setValue(`${which}.zone`, z.name, { shouldValidate: true });
    form.setValue(`${which}.latitude`, Number((z.latitude + offset).toFixed(6)));
    form.setValue(`${which}.longitude`, Number((z.longitude + offset).toFixed(6)));
    if (!form.getValues(`${which}.address`)) form.setValue(`${which}.address`, `1 ${z.streets[0]}, ${z.name} NSW`);
  };

  const e = form.formState.errors;
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent wide title="New delivery order" description="Coordinates default to the selected zone's centre; adjust them if you know the exact location.">
        <form onSubmit={form.handleSubmit((v) => create.mutate(v))} className="grid gap-4" noValidate>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Customer" htmlFor="customerName" error={e.customerName?.message}><Input id="customerName" {...form.register("customerName")} aria-invalid={!!e.customerName} /></Field>
            <div className="grid grid-cols-3 gap-3">
              <Field label="Priority" htmlFor="priority"><Select id="priority" {...form.register("priority")}>{["Low", "Normal", "High", "Urgent"].map((p) => <option key={p}>{p}</option>)}</Select></Field>
              <Field label="Weight (kg)" htmlFor="weightKg" error={e.weightKg?.message}><Input id="weightKg" type="number" step="0.1" {...form.register("weightKg", { valueAsNumber: true })} aria-invalid={!!e.weightKg} /></Field>
              <Field label="Due in (min)" htmlFor="dueInMinutes" error={e.dueInMinutes?.message}><Input id="dueInMinutes" type="number" {...form.register("dueInMinutes", { valueAsNumber: true })} /></Field>
            </div>
          </div>
          {(["pickup", "dropoff"] as const).map((which) => (
            <fieldset key={which} className="grid gap-3 rounded-xl border border-border p-3 sm:grid-cols-[1fr_1.6fr_0.8fr_0.8fr]">
              <legend className="px-1 text-xs font-semibold text-muted">{which === "pickup" ? "Pickup" : "Drop-off"}</legend>
              <Field label="Zone" htmlFor={`${which}-zone`} error={e[which]?.zone?.message}>
                <Select id={`${which}-zone`} value={form.watch(`${which}.zone`)} onChange={(ev) => pickZone(which, ev.target.value)}>
                  <option value="">Select…</option>
                  {zones.data?.map((z) => <option key={z.name}>{z.name}</option>)}
                </Select>
              </Field>
              <Field label="Address" htmlFor={`${which}-address`} error={e[which]?.address?.message}><Input id={`${which}-address`} {...form.register(`${which}.address`)} /></Field>
              <Field label="Latitude" htmlFor={`${which}-lat`}><Input id={`${which}-lat`} type="number" step="0.000001" {...form.register(`${which}.latitude`, { valueAsNumber: true })} /></Field>
              <Field label="Longitude" htmlFor={`${which}-lng`}><Input id={`${which}-lng`} type="number" step="0.000001" {...form.register(`${which}.longitude`, { valueAsNumber: true })} /></Field>
            </fieldset>
          ))}
          <Field label="Notes (optional)" htmlFor="notes"><Textarea id="notes" rows={2} {...form.register("notes")} /></Field>
          <div className="flex justify-end gap-2">
            <Button variant="ghost" onClick={() => onOpenChange(false)}>Cancel</Button>
            <Button type="submit" variant="primary" loading={create.isPending}>Create order</Button>
          </div>
        </form>
      </DialogContent>
    </Dialog>
  );
}
