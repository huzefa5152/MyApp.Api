import { useState, useEffect, useCallback } from "react";
import { MdClose } from "react-icons/md";
import { formStyles, modalSizes, colors } from "../theme";
import Pagination from "./Pagination";
import { getStockCostChanges } from "../api/stockApi";

const money = (n) =>
  (n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const qty = (n) => (n ?? 0).toLocaleString(undefined, { maximumFractionDigits: 4 });
const stamp = (s) =>
  s
    ? new Date(s).toLocaleString(undefined, {
        day: "2-digit",
        month: "short",
        year: "numeric",
        hour: "2-digit",
        minute: "2-digit",
      })
    : "—";

// Helpers/StockCostChangeSources — the writers of a cost change, in the words
// an operator would use for them.
const SOURCE_LABEL = {
  GdCostingImport: "GD costing import",
  GdLineCorrection: "GD line corrected",
  ConsignmentDelete: "Consignment deleted",
  OpeningBalanceEdit: "Opening balance",
  OpeningBalanceDelete: "Opening balance removed",
  StockAdjustment: "Stock adjustment",
};

/**
 * An item's cost history — the audit trail behind its actual cost.
 *
 * The reason this exists: the actual-cost pool is SET, not accumulated. A
 * Backfill import overwrites it outright, a New Arrivals import adds to it, a
 * hand edit replaces it. Before this table there was no record of what a
 * figure had been, so "the margin looks wrong" could only be answered by
 * re-deriving it from the sheets — which is exactly what the person asking no
 * longer trusts.
 *
 * Every figure here is landed cost or margin, so the screen is behind
 * stock.actualcost.view, the same key that redacts the grid's own cost
 * columns. The endpoint enforces it; this dialog is simply not offered
 * without it.
 *
 * One card per change, not a table (2026-12-03): eight columns needed a
 * 900px table that scrolled sideways and cut names and notes. A card wraps
 * at any width and shows every figure and the whole note.
 */
export default function CostHistoryDialog({ companyId, item, onClose }) {
  const [rows, setRows] = useState([]);
  const [total, setTotal] = useState(0);
  const [totalPages, setTotalPages] = useState(1);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  const load = useCallback(async () => {
    setLoading(true);
    setError("");
    try {
      const { data } = await getStockCostChanges(companyId, {
        itemTypeId: item?.itemTypeId || undefined,
        page,
        pageSize,
      });
      setRows(data.items || []);
      setTotal(data.totalCount || 0);
      setTotalPages(data.totalPages || 1);
    } catch {
      setError("Could not load the cost history.");
      setRows([]);
    } finally {
      setLoading(false);
    }
  }, [companyId, item?.itemTypeId, page, pageSize]);

  useEffect(() => {
    load();
  }, [load]);

  return (
    <div style={formStyles.backdrop} onMouseDown={onClose}>
      <div
        style={{ ...formStyles.modal, maxWidth: `${modalSizes.xxl}px` }}
        onMouseDown={(e) => e.stopPropagation()}
      >
        <div style={formStyles.header}>
          <h3 style={formStyles.title}>
            Cost history{item?.itemTypeName ? ` — ${item.itemTypeName}` : ""}
          </h3>
          <button style={formStyles.closeButton} onClick={onClose} aria-label="Close">
            <MdClose size={18} />
          </button>
        </div>

        <div style={formStyles.body}>
          {error && <div style={formStyles.error}>{error}</div>}

          <p style={{ fontSize: 13, color: colors.textSecondary, marginTop: 0, lineHeight: 1.5 }}>
            Every recorded change to {item?.itemTypeId ? "this item's" : "an item's"} actual cost,
            quantity and selling value, newest first. Changes made before the audit trail started
            (2026-09-13) were not kept.
          </p>

          {loading ? (
            <p style={{ fontSize: 13, color: colors.textSecondary }}>Loading…</p>
          ) : rows.length === 0 ? (
            <p style={{ fontSize: 13, color: colors.textSecondary }}>No recorded changes.</p>
          ) : (
            <div style={{ display: "grid", gap: 10 }}>
              {rows.map((r) => (
                <ChangeCard key={r.id} r={r} showItem={!item?.itemTypeId} />
              ))}
            </div>
          )}

          {total > 0 && (
            <Pagination
              page={page}
              totalPages={totalPages}
              total={total}
              onPage={setPage}
              pageSize={pageSize}
              onPageSize={(n) => {
                setPageSize(n);
                setPage(1);
              }}
            />
          )}
        </div>

        <div style={formStyles.footer}>
          <button
            style={{ ...formStyles.button, ...formStyles.cancel, minHeight: 40 }}
            onClick={onClose}
          >
            Close
          </button>
        </div>
      </div>
    </div>
  );
}

function ChangeCard({ r, showItem }) {
  return (
    <div style={card}>
      <div style={headRow}>
        <div style={{ minWidth: 0, flex: "1 1 260px" }}>
          <div style={{ fontWeight: 700, color: colors.textPrimary }}>
            {SOURCE_LABEL[r.source] || r.source}
            {r.sourceRef && (
              <span style={{ fontWeight: 500, color: colors.textSecondary }}> · {r.sourceRef}</span>
            )}
          </div>
          {showItem && (
            <div style={{ ...breakable, marginTop: 2, color: colors.textPrimary }}>
              {r.itemTypeName}
              {r.hsCode && <span style={hsChip}>{r.hsCode}</span>}
            </div>
          )}
        </div>
        <div style={{ fontSize: 12.5, color: colors.textSecondary, textAlign: "right" }}>
          <div>{stamp(r.changedAt)}</div>
          <div style={{ fontWeight: 600 }}>{r.changedByUserName || "—"}</div>
        </div>
      </div>

      <div style={figures}>
        <Figure
          label="Quantity"
          was={r.oldQuantity}
          now={r.newQuantity}
          delta={r.quantityDelta}
          fmt={qty}
        />
        <Figure
          label="Actual cost"
          was={r.oldActualCostExcludingTax}
          now={r.newActualCostExcludingTax}
          delta={r.actualCostDelta}
          fmt={money}
        />
        <Figure
          label="Selling value"
          was={r.oldValueExcludingTax}
          now={r.newValueExcludingTax}
          delta={r.valueDelta}
          fmt={money}
        />
      </div>

      {r.note && <div style={{ ...breakable, ...noteBox }}>{r.note}</div>}
    </div>
  );
}

/** The new figure in bold; the old one and the signed change only when the
 *  figure actually moved, so a row that changed cost alone does not shout
 *  about a quantity that stayed put. */
function Figure({ label, was, now, delta, fmt }) {
  const moved = (delta ?? 0) !== 0;
  return (
    <div style={figureBox}>
      <div style={figureLabel}>{label}</div>
      <div
        style={{
          ...num,
          fontSize: 15,
          fontWeight: moved ? 700 : 500,
          color: moved ? colors.textPrimary : colors.textSecondary,
        }}
      >
        {fmt(now)}
      </div>
      {moved ? (
        <div style={{ ...num, fontSize: 12, color: colors.textSecondary }}>
          was <span style={{ textDecoration: "line-through" }}>{fmt(was)}</span>{" "}
          <span style={{ fontWeight: 700, color: delta > 0 ? colors.successDark : colors.error }}>
            {delta > 0 ? "+" : "−"}
            {fmt(Math.abs(delta))}
          </span>
        </div>
      ) : (
        <div style={{ fontSize: 12, color: colors.muted }}>unchanged</div>
      )}
    </div>
  );
}

const card = {
  border: `1px solid ${colors.cardBorder}`,
  borderRadius: 10,
  padding: "12px 14px",
  background: colors.cardBg,
  display: "grid",
  gap: 10,
};
const headRow = { display: "flex", flexWrap: "wrap", gap: 8, justifyContent: "space-between" };
// Collapses to one column on a phone with no media query (CLAUDE.md 3).
const figures = {
  display: "grid",
  gridTemplateColumns: "repeat(auto-fit, minmax(min(170px, 100%), 1fr))",
  gap: 8,
};
const figureBox = {
  background: colors.surface,
  borderRadius: 8,
  padding: "8px 10px",
  minWidth: 0,
};
const figureLabel = {
  fontSize: 11,
  fontWeight: 700,
  textTransform: "uppercase",
  letterSpacing: "0.04em",
  color: colors.textSecondary,
  marginBottom: 2,
};
const num = { fontVariantNumeric: "tabular-nums", overflowWrap: "anywhere" };
// Names and notes wrap in full -- never nowrap+ellipsis (CLAUDE.md 3).
const breakable = { overflowWrap: "anywhere", whiteSpace: "normal" };
const hsChip = {
  marginLeft: 8,
  fontSize: 12,
  padding: "1px 6px",
  borderRadius: 4,
  background: colors.neutralSoft,
  color: colors.neutralInk,
  whiteSpace: "nowrap",
};
const noteBox = {
  fontSize: 13,
  lineHeight: 1.5,
  color: colors.textSecondary,
  borderTop: `1px dashed ${colors.cardBorder}`,
  paddingTop: 8,
};
