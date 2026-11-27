import { formatDistanceToNowStrict, format } from "date-fns";

export const fmt = {
  time: (iso?: string | null) => (iso ? format(new Date(iso), "HH:mm:ss") : "—"),
  shortTime: (iso?: string | null) => (iso ? format(new Date(iso), "HH:mm") : "—"),
  dateTime: (iso?: string | null) => (iso ? format(new Date(iso), "d MMM, HH:mm") : "—"),
  relative: (iso?: string | null) => (iso ? `${formatDistanceToNowStrict(new Date(iso))} ago` : "never"),
  percent: (v?: number | null, digits = 0) => (v == null ? "—" : `${(v * 100).toFixed(digits)}%`),
  minutes: (v?: number | null) => (v == null ? "—" : v < 60 ? `${v.toFixed(1)} min` : `${(v / 60).toFixed(1)} h`),
  km: (v?: number | null) => (v == null || !Number.isFinite(v) ? "—" : `${v.toFixed(v < 10 ? 2 : 1)} km`),
  kg: (v?: number | null) => (v == null ? "—" : `${v.toLocaleString(undefined, { maximumFractionDigits: 1 })} kg`),
  int: (v?: number | null) => (v == null ? "—" : v.toLocaleString()),
  /** "in 12 min" / "8 min late" relative to a reference instant. */
  due: (deadline: Date, now: Date) => {
    const mins = Math.round((deadline.getTime() - now.getTime()) / 60000);
    if (mins === 0) return "due now";
    if (mins > 0) return mins >= 120 ? `in ${Math.round(mins / 60)} h` : `in ${mins} min`;
    return -mins >= 120 ? `${Math.round(-mins / 60)} h late` : `${-mins} min late`;
  },
  humanise: (s: string) => s.replace(/([a-z])([A-Z])/g, "$1 $2"),
};
