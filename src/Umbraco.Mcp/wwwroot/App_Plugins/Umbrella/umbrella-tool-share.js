/**
 * Pure helpers for the "tools on" visuals: the Overview's Default permissions tiles, the Tool Permissions meter label
 * and the API user Info modal. No imports, so plain `node` can load and check it.
 * Kept apart from `umbrella-tool-size.js` (released; its exports stay) so cached older modules never miss an export.
 */

/** Per-product accent colours, shared by the Overview tiles and the Info modal. */
export const PRODUCT_COLORS = {
  cms: "var(--uui-color-interactive-emphasis, #2152a3)",
  engage: "#2a9d8f",
  forms: "#e09f3e",
  automate: "#8b6cc1",
};

const FALLBACK_COLORS = ["#2b7a9b", "#c2526f"];

export function productColor(id, index) {
  return PRODUCT_COLORS[id] ?? FALLBACK_COLORS[index % FALLBACK_COLORS.length];
}

/** Percentage of `on` out of `total`, clamped to 0–100; 0 when the total is unknown or 0. */
export function sharePercent(on, total) {
  if (typeof on !== "number" || typeof total !== "number" || total <= 0) return 0;
  return Math.min(100, Math.max(0, (on / total) * 100));
}

/** "312 of 433 tools on" (singular "tool" for a total of 1). */
export function toolsOnLabel(on, total) {
  return `${on} of ${total} ${total === 1 ? "tool" : "tools"} on`;
}

/**
 * One segment per product for the Info modal, sized by the product's total tools (`totals[productId]`, else its own
 * count) and filled by the API user's tools on. Off and no-access products count 0 on. Products with no known total
 * are left out; returns `null` when nothing remains.
 */
export function buildAccessShareSegments(access, totals = {}) {
  if (!Array.isArray(access) || access.length === 0) return null;
  const rows = [];
  for (const a of access) {
    const inactive = a.sectionAccess === false || a.level === "off";
    const count = typeof a.toolCount === "number" ? a.toolCount : null;
    const knownTotal = typeof totals[a.productId] === "number" && totals[a.productId] > 0 ? totals[a.productId] : null;
    const total = knownTotal ?? (count !== null && count > 0 ? count : null);
    if (total === null) continue;
    const on = inactive || count === null ? 0 : Math.min(total, count);
    rows.push({ productId: a.productId, displayName: a.displayName, on, total, inactive });
  }
  const total = rows.reduce((sum, r) => sum + r.total, 0);
  if (total <= 0) return null;
  const segments = rows.map((r) => ({ ...r, widthPct: (r.total / total) * 100, fillPct: sharePercent(r.on, r.total) }));
  return { total, on: rows.reduce((sum, r) => sum + r.on, 0), segments, byProduct: new Map(segments.map((s) => [s.productId, s])) };
}
