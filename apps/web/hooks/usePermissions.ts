"use client";

import { useEffect, useState } from "react";
import { fetchMe } from "@/lib/services/api";

// resolve /me once so gated controls follow the mfg _lib idiom: null permissions
// (unresolved) → disabled, never enabled by default; false → hidden.
export function usePermissions(token: string | null): string[] | null {
  const [permissions, setPermissions] = useState<string[] | null>(null);
  useEffect(() => {
    if (!token) return;
    let cancelled = false;
    void fetchMe(token).then((res) => {
      if (!cancelled && res.ok) setPermissions(res.data.permissions);
    });
    return () => { cancelled = true; };
  }, [token]);
  return permissions;
}

export function hasPermission(permissions: string[] | null, perm: string): boolean | null {
  if (permissions === null) return null;
  return permissions.includes(perm) || permissions.includes("*");
}
