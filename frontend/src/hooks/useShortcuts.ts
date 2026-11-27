import { useEffect } from "react";

type Handler = (e: KeyboardEvent) => void;

/** Global single-key and "g then x" shortcuts, ignored while typing in form fields. */
export function useShortcuts(map: Record<string, Handler>) {
  useEffect(() => {
    let leader: string | null = null;
    let leaderTimer: ReturnType<typeof setTimeout> | undefined;
    const onKey = (e: KeyboardEvent) => {
      const t = e.target as HTMLElement | null;
      if (e.metaKey || e.ctrlKey || e.altKey) return;
      if (t && (t.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(t.tagName))) return;
      if (document.querySelector("[role=dialog]")) return;
      const key = e.key.toLowerCase();
      if (leader) {
        const combo = `${leader} ${key}`;
        leader = null;
        clearTimeout(leaderTimer);
        if (map[combo]) { e.preventDefault(); map[combo](e); }
        return;
      }
      if (Object.keys(map).some((k) => k.startsWith(`${key} `))) {
        leader = key;
        leaderTimer = setTimeout(() => (leader = null), 900);
        return;
      }
      if (map[key]) { e.preventDefault(); map[key](e); }
    };
    window.addEventListener("keydown", onKey);
    return () => { window.removeEventListener("keydown", onKey); clearTimeout(leaderTimer); };
  }, [map]);
}
