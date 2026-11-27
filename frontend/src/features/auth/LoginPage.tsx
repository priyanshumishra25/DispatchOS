import { zodResolver } from "@hookform/resolvers/zod";
import { useForm } from "react-hook-form";
import { Navigate, useLocation, useNavigate } from "react-router";
import { z } from "zod";
import { motion } from "motion/react";
import { Activity, Lock, Radio, ShieldCheck } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Field, Input } from "@/components/ui/primitives";
import { describeError } from "@/lib/api";
import { useLogin, useMe } from "./auth";
import { Logo } from "@/components/layout/Logo";

const schema = z.object({
  email: z.email("Enter a valid email"),
  password: z.string().min(1, "Password is required"),
});
type FormValues = z.infer<typeof schema>;

const demoAccounts = [
  ["dispatcher@harbourcity.demo", "Dispatcher"],
  ["admin@harbourcity.demo", "Administrator"],
  ["viewer@harbourcity.demo", "Viewer (read-only)"],
  ["dispatcher@westernfreight.demo", "Second organisation"],
] as const;

export function LoginPage() {
  const { data: me } = useMe();
  const login = useLogin();
  const navigate = useNavigate();
  const location = useLocation();
  const form = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: { email: "", password: "" } });

  if (me) return <Navigate to="/" replace />;

  const onSubmit = form.handleSubmit(async (values) => {
    try {
      await login.mutateAsync(values);
      navigate((location.state as { from?: string } | null)?.from ?? "/", { replace: true });
    } catch (e) {
      form.setError("root", { message: describeError(e) });
    }
  });

  return (
    <div className="grid min-h-full lg:grid-cols-[1.1fr_1fr]">
      <aside className="relative hidden overflow-hidden border-r border-border bg-surface lg:flex lg:flex-col lg:justify-between lg:p-12">
        <GridBackdrop />
        <Logo className="relative" />
        <div className="relative max-w-lg">
          <h1 className="font-display text-[44px] leading-[1.05] font-semibold tracking-tight">
            Real-time intelligence for <span className="text-accent">modern delivery operations.</span>
          </h1>
          <p className="mt-5 text-[15px] leading-relaxed text-muted">
            Coordinate drivers, orders and exceptions from one live control centre — with concurrency-safe dispatch,
            explainable assignments and a full audit trail.
          </p>
          <ul className="mt-8 grid gap-3 text-sm text-muted">
            {[
              [Radio, "Live fleet map and event stream over SignalR"],
              [ShieldCheck, "Database-enforced capacity and assignment invariants"],
              [Activity, "Deterministic Sydney fleet simulation for demos"],
            ].map(([Icon, text]) => {
              const I = Icon as typeof Radio;
              return <li key={text as string} className="flex items-center gap-3"><I className="size-4 text-accent" />{text as string}</li>;
            })}
          </ul>
        </div>
        <p className="relative text-xs text-faint">All fleet data shown in this environment is simulated.</p>
      </aside>

      <main className="flex items-center justify-center p-6">
        <motion.div initial={{ opacity: 0, y: 8 }} animate={{ opacity: 1, y: 0 }} transition={{ duration: 0.3 }} className="w-full max-w-sm">
          <Logo className="mb-10 lg:hidden" />
          <h2 className="font-display text-2xl font-semibold tracking-tight">Sign in</h2>
          <p className="mt-1 text-sm text-muted">Use your organisation account.</p>
          <form onSubmit={onSubmit} className="mt-8 grid gap-4" noValidate>
            <Field label="Email" htmlFor="email" error={form.formState.errors.email?.message}>
              <Input id="email" type="email" autoComplete="username" aria-invalid={!!form.formState.errors.email} {...form.register("email")} />
            </Field>
            <Field label="Password" htmlFor="password" error={form.formState.errors.password?.message}>
              <Input id="password" type="password" autoComplete="current-password" aria-invalid={!!form.formState.errors.password} {...form.register("password")} />
            </Field>
            {form.formState.errors.root && <p role="alert" className="rounded-lg border border-red/30 bg-red/8 px-3 py-2 text-sm text-red">{form.formState.errors.root.message}</p>}
            <Button type="submit" variant="primary" size="lg" loading={login.isPending} className="mt-2 w-full"><Lock /> Sign in</Button>
          </form>
          <div className="mt-10 rounded-xl border border-border bg-surface p-4">
            <p className="text-xs font-medium text-text">Demo accounts</p>
            <p className="mt-1 text-xs text-faint">Password is set locally via the <code className="font-mono">Seed__DemoPassword</code> environment variable.</p>
            <ul className="mt-3 grid gap-1.5">
              {demoAccounts.map(([email, role]) => (
                <li key={email}>
                  <button type="button" onClick={() => form.setValue("email", email)} className="flex w-full items-center justify-between rounded-md px-2 py-1 text-left text-xs hover:bg-surface-2">
                    <span className="font-mono text-muted">{email}</span><span className="text-faint">{role}</span>
                  </button>
                </li>
              ))}
            </ul>
          </div>
        </motion.div>
      </main>
    </div>
  );
}

function GridBackdrop() {
  return (
    <svg className="pointer-events-none absolute inset-0 h-full w-full opacity-[0.35]" aria-hidden>
      <defs>
        <pattern id="grid" width="36" height="36" patternUnits="userSpaceOnUse">
          <path d="M36 0H0V36" fill="none" stroke="var(--border)" strokeWidth="1" />
        </pattern>
        <radialGradient id="fade" cx="70%" cy="40%" r="70%">
          <stop offset="0%" stopColor="white" stopOpacity="1" />
          <stop offset="100%" stopColor="white" stopOpacity="0" />
        </radialGradient>
        <mask id="m"><rect width="100%" height="100%" fill="url(#fade)" /></mask>
      </defs>
      <rect width="100%" height="100%" fill="url(#grid)" mask="url(#m)" />
    </svg>
  );
}
