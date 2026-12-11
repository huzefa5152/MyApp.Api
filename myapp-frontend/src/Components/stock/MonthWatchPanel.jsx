import { colors } from "../../theme";
import { useCallback, useEffect, useState } from "react";
import { MdVisibility, MdCheckCircle, MdWarning } from "react-icons/md";
import { usePermissions } from "../../contexts/PermissionsContext";
import { getMonthWatch } from "../../api/stockApi";

const money = (n) =>
  Number(n || 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const qty = (n) => Number(n || 0).toLocaleString(undefined, { maximumFractionDigits: 4 });
const day = (d) =>
  d
    ? new Date(d).toLocaleDateString("en-GB", { day: "2-digit", month: "short", year: "numeric" })
    : "";
// Importers type a month's invoices and GDs in the next month, so the month
// being worked on is usually last month.
const lastMonth = () => {
  const d = new Date();
  d.setDate(1);
  d.setMonth(d.getMonth() - 1);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}`;
};

const entry = (e) =>
  `${day(e.movementDate)} · ${e.kind}${e.reference ? ` ${e.reference}` : ""} · ${qty(e.quantity)}` +
  (e.valueChangeExcludingTax ? ` · value ${money(e.valueChangeExcludingTax)}` : "") +
  ` · typed ${day(e.enteredAt)}${e.notes ? ` · ${e.notes}` : ""}`;

/**
 * Month watch: what in a month will make the books differ from the
 * consultant's stock sheet, listed as it happens (CLAUDE.md 5b-17). Read-only;
 * the sheet itself is compared on Reconcile to stock sheet.
 * Server: GET /api/stock/company/{id}/month-watch?month=yyyy-MM.
 */
export default function MonthWatchPanel({ companyId, refreshKey }) {
  const { has } = usePermissions();
  const allowed = has("stock.dashboard.view");
  const [month, setMonth] = useState(lastMonth);
  const [data, setData] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  const load = useCallback(async () => {
    if (!allowed || !companyId) return;
    setBusy(true);
    setError("");
    try {
      const { data: d } = await getMonthWatch(companyId, month);
      setData(d);
    } catch (e) {
      setData(null);
      setError(e?.response?.data?.message || "The month watch could not be loaded.");
    } finally {
      setBusy(false);
    }
  }, [allowed, companyId, month]);

  useEffect(() => {
    load();
  }, [load, refreshKey]);

  if (!allowed) return null;

  const sections = data
    ? [
        {
          key: "late",
          title: "Typed after the month was matched",
          why: data.lastMatch
            ? `Dated on or before ${day(data.lastMatch.date)}, typed after it was matched to "${data.lastMatch.sourceFile}" on ${day(data.lastMatch.enteredAt)}. Each one moves a month that was equal to the sheet.`
            : "",
          rows: data.enteredAfterMatch.map((e) => ({
            id: e.movementId,
            name: e.itemTypeName,
            sub: entry(e),
          })),
        },
        {
          key: "hand",
          title: "Hand adjustments in the month",
          why: "The sheet changes only with GDs and invoices; a hand adjustment needs the consultant to make the same change.",
          rows: data.handAdjustments.map((e) => ({
            id: e.movementId,
            name: e.itemTypeName,
            sub: entry(e),
          })),
        },
        {
          key: "item",
          title: "Invoice lines that read like another item",
          why: "The stock comes off the item on the invoice; the consultant deducts it from the goods named. One of them is wrong.",
          rows: data.wrongItemLines.map((l) => ({
            id: `${l.invoiceId}-${l.itemTypeId}-${l.description}`,
            name: `Invoice ${l.invoiceNumber} · ${l.description}`,
            sub: `${day(l.date)} · ${money(l.amount)} · on ${l.itemTypeName}; reads like ${l.betterItemTypeName}${l.betterHsCode ? ` (${l.betterHsCode})` : ""}`,
          })),
        },
        {
          key: "cost",
          title: "Invoice lines far from their stock cost",
          why: "The sheet deducts the invoice amount; these lines took a different value out of stock.",
          rows: data.costGapLines.map((r) => ({
            id: `${r.invoiceId}-${r.itemTypeId}`,
            name: `Invoice ${r.invoiceNumber} · ${r.itemName}`,
            sub: `${day(r.date)} · billed ${money(r.billedAmount)}, stock gave up ${money(r.stockCost)} (difference ${money(r.gap)}) · ${r.note}`,
          })),
        },
        {
          key: "zero",
          title: "Items below zero",
          why: "Sold before their GD came in. The next GD for the item pays this off first; check the consultant does the same.",
          rows: data.belowZero.map((i) => ({
            id: i.itemTypeId,
            name: i.itemTypeName,
            sub: `${i.hsCode || ""} · ${qty(i.quantity)} · ${money(i.valueExcludingTax)}`,
          })),
        },
      ].filter((s) => s.rows.length > 0)
    : [];

  return (
    <div style={st.box}>
      <div style={st.head}>
        <MdVisibility size={20} style={{ color: colors.blue, flexShrink: 0 }} />
        <div style={{ minWidth: 0, flex: 1 }}>
          <div style={st.title}>Month watch</div>
          <div style={st.help}>
            What will make this month differ from the consultant&apos;s stock sheet, as it happens.
            Compare the sheet itself on Reconcile to stock sheet.
          </div>
        </div>
        <input
          type="month"
          aria-label="Month to watch"
          value={month}
          onChange={(e) => e.target.value && setMonth(e.target.value)}
          style={st.month}
        />
      </div>

      {busy && <div style={st.note}>Checking…</div>}
      {error && <div style={{ ...st.note, color: colors.danger }}>{error}</div>}
      {data && !busy && data.issueCount === 0 && (
        <div style={{ ...st.note, color: colors.successInk }}>
          <MdCheckCircle size={16} style={{ verticalAlign: "-3px" }} /> Nothing known will make this
          month differ from a sheet built the same way.
        </div>
      )}
      {data && !busy && data.issueCount > 0 && (
        <div style={{ ...st.note, color: colors.warnInk }}>
          <MdWarning size={16} style={{ verticalAlign: "-3px" }} /> {data.issueCount} thing
          {data.issueCount === 1 ? "" : "s"} to check before this month matches the sheet.
        </div>
      )}

      {!busy &&
        sections.map((s) => (
          <details key={s.key} style={st.section}>
            <summary style={st.summary}>
              {s.title} <span style={st.count}>{s.rows.length}</span>
            </summary>
            <div style={st.why}>{s.why}</div>
            <ul style={st.list}>
              {s.rows.map((r) => (
                <li key={r.id} style={st.row}>
                  <span style={st.name}>{r.name}</span>
                  <span style={st.sub}>{r.sub}</span>
                </li>
              ))}
            </ul>
          </details>
        ))}
      {data && !busy && data.notes?.length > 0 && <div style={st.foot}>{data.notes.join(" ")}</div>}
    </div>
  );
}

const st = {
  box: {
    border: `1px solid ${colors.infoLine}`,
    background: colors.infoTint,
    borderRadius: 12,
    padding: "0.8rem 0.9rem",
    margin: "0 0 1rem",
  },
  head: { display: "flex", gap: 10, alignItems: "flex-start", flexWrap: "wrap" },
  title: { fontWeight: 800, fontSize: 14.5, color: colors.textPrimary },
  help: { fontSize: 13, color: colors.textSecondary, marginTop: 2, lineHeight: 1.45 },
  month: {
    minHeight: 44,
    padding: "0.3rem 0.5rem",
    borderRadius: 8,
    border: `1px solid ${colors.inputBorder}`,
    background: colors.white,
    fontSize: 14,
    maxWidth: 180,
  },
  note: { marginTop: "0.6rem", fontSize: 13.5, fontWeight: 600 },
  section: {
    marginTop: "0.6rem",
    background: colors.white,
    border: `1px solid ${colors.cardBorder}`,
    borderRadius: 8,
    padding: "0.5rem 0.7rem",
  },
  summary: {
    cursor: "pointer",
    fontWeight: 700,
    fontSize: 13.5,
    minHeight: 28,
    color: colors.textPrimary,
  },
  count: {
    display: "inline-block",
    minWidth: 22,
    padding: "0 6px",
    marginLeft: 6,
    borderRadius: 999,
    background: colors.warnSoft,
    color: colors.warnInk,
    fontSize: 12,
    textAlign: "center",
  },
  why: { fontSize: 12.5, color: colors.textSecondary, margin: "0.35rem 0", lineHeight: 1.45 },
  list: { listStyle: "none", margin: 0, padding: 0, display: "grid", gap: 6 },
  row: {
    background: colors.mutedLight,
    borderRadius: 8,
    padding: "0.4rem 0.6rem",
    border: `1px solid ${colors.cardBorder}`,
  },
  name: {
    display: "-webkit-box",
    WebkitLineClamp: 2,
    WebkitBoxOrient: "vertical",
    overflow: "hidden",
    fontWeight: 700,
    fontSize: 13,
  },
  sub: {
    display: "block",
    fontSize: 12.5,
    color: colors.textSecondary,
    marginTop: 2,
    wordBreak: "break-word",
  },
  foot: { marginTop: "0.6rem", fontSize: 12, color: colors.muted, lineHeight: 1.45 },
};
