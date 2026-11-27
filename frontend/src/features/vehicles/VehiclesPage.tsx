import { useState } from "react";
import { useMutation, useQuery, useQueryClient, keepPreviousData } from "@tanstack/react-query";
import { Car, Plus, Wrench } from "lucide-react";
import { toast } from "sonner";
import { PageHeader, Pager } from "@/components/common/PageHeader";
import { Badge, Card, EmptyState, ErrorState, Field, Input, Select, SimulatedTag, Skeleton } from "@/components/ui/primitives";
import { Table, TBody, TD, TH, THead, TR } from "@/components/ui/table";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent } from "@/components/ui/overlay";
import { api, describeError, unwrap } from "@/lib/api";
import { fmt } from "@/lib/format";
import { useMe, canAdminister, canDispatch } from "@/features/auth/auth";
import type { Vehicle, VehicleStatus, VehicleType } from "@/types";

const types: VehicleType[] = ["Bicycle", "Motorcycle", "Car", "Van", "Truck"];

export default function VehiclesPage() {
  const [page, setPage] = useState(1);
  const [status, setStatus] = useState<VehicleStatus | "">("");
  const [creating, setCreating] = useState(false);
  const { data: me } = useMe();
  const qc = useQueryClient();
  const q = useQuery({
    queryKey: ["vehicles", page, status],
    queryFn: () => unwrap(api.GET("/api/v1/vehicles", { params: { query: { page, pageSize: 25, status: status || undefined } } })),
    placeholderData: keepPreviousData,
  });
  const setVehicleStatus = useMutation({
    mutationFn: (v: Vehicle & { next: VehicleStatus }) => unwrap(api.POST("/api/v1/vehicles/{id}/status", { params: { path: { id: v.id } }, body: { status: v.next, expectedVersion: v.version } })),
    onSuccess: (v) => { toast.success(`${v.registration} is now ${v.operationalStatus}`); void qc.invalidateQueries({ queryKey: ["vehicles"] }); },
    onError: (e) => toast.error(describeError(e)),
  });

  return (
    <div className="pb-8">
      <PageHeader title="Vehicles" description="Payload capacity determines which orders a vehicle can carry."
        actions={canAdminister(me) && <Button variant="primary" onClick={() => setCreating(true)}><Plus />Add vehicle</Button>} />
      <div className="px-5 sm:px-8">
        <Card>
          <div className="flex gap-2 border-b border-border p-3">
            <Select value={status} onChange={(e) => { setStatus(e.target.value as VehicleStatus | ""); setPage(1); }} className="w-44" aria-label="Status filter">
              <option value="">All statuses</option><option>Active</option><option>Maintenance</option><option>Retired</option>
            </Select>
          </div>
          {q.isError ? <ErrorState error={q.error} onRetry={() => q.refetch()} /> : (
            <Table aria-label="Vehicles">
              <THead><TR><TH>Registration</TH><TH>Type</TH><TH>Payload</TH><TH>Status</TH><TH>Driver</TH><TH /></TR></THead>
              <TBody>
                {q.isLoading && Array.from({ length: 6 }).map((_, i) => <TR key={i}><TD colSpan={6}><Skeleton className="h-5" /></TD></TR>)}
                {q.data?.items.map((v) => (
                  <TR key={v.id}>
                    <TD><span className="flex items-center gap-2 font-mono text-[13px]">{v.registration}{v.isSimulated && <SimulatedTag />}</span></TD>
                    <TD>{v.vehicleType}</TD>
                    <TD className="tabular">{fmt.kg(v.capacityKg)}</TD>
                    <TD><Badge tone={v.operationalStatus === "Active" ? "green" : v.operationalStatus === "Maintenance" ? "amber" : "faint"} dot>{v.operationalStatus}</Badge></TD>
                    <TD className="font-mono text-xs text-muted">{v.assignedDriverCallSign ?? "—"}</TD>
                    <TD className="text-right">
                      {canDispatch(me) && v.operationalStatus !== "Retired" && (
                        <Button size="sm" variant="ghost" onClick={() => setVehicleStatus.mutate({ ...v, next: v.operationalStatus === "Active" ? "Maintenance" : "Active" })}>
                          <Wrench />{v.operationalStatus === "Active" ? "Send to maintenance" : "Return to service"}
                        </Button>
                      )}
                    </TD>
                  </TR>
                ))}
              </TBody>
            </Table>
          )}
          {q.data?.items.length === 0 && <EmptyState icon={<Car />} title="No vehicles" />}
          {q.data && q.data.totalCount > 0 && <Pager page={q.data.page} totalPages={q.data.totalPages} total={q.data.totalCount} pageSize={q.data.pageSize} onPage={setPage} />}
        </Card>
      </div>
      <CreateVehicleDialog open={creating} onOpenChange={setCreating} />
    </div>
  );
}

function CreateVehicleDialog({ open, onOpenChange }: { open: boolean; onOpenChange: (o: boolean) => void }) {
  const qc = useQueryClient();
  const [registration, setRegistration] = useState("");
  const [type, setType] = useState<VehicleType>("Van");
  const create = useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/vehicles", { body: { registration, vehicleType: type, capacityKg: null } })),
    onSuccess: (v) => { toast.success(`${v.registration} added`); void qc.invalidateQueries({ queryKey: ["vehicles"] }); onOpenChange(false); setRegistration(""); },
    onError: (e) => toast.error(describeError(e)),
  });
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent title="Add vehicle" description="Payload defaults to the typical capacity for the vehicle type.">
        <div className="grid gap-3">
          <Field label="Registration" htmlFor="rego"><Input id="rego" value={registration} onChange={(e) => setRegistration(e.target.value.toUpperCase())} maxLength={16} /></Field>
          <Field label="Type" htmlFor="vtype"><Select id="vtype" value={type} onChange={(e) => setType(e.target.value as VehicleType)}>{types.map((t) => <option key={t}>{t}</option>)}</Select></Field>
          <div className="flex justify-end gap-2"><Button variant="ghost" onClick={() => onOpenChange(false)}>Cancel</Button><Button variant="primary" disabled={!registration} loading={create.isPending} onClick={() => create.mutate()}>Add</Button></div>
        </div>
      </DialogContent>
    </Dialog>
  );
}
