import BillNumberField, { billNumberPayload } from "../Components/BillNumberField";
import { useState, useEffect, useMemo, useCallback, useRef } from "react";
import { useNavigate, useSearchParams } from "react-router-dom";
import { MdUndo, MdSearch, MdReceipt, MdArrowBack } from "react-icons/md";
import { getInvoicesByCompany, createNote } from "../api/invoiceApi";
import { getDivisionsByCompany } from "../api/divisionApi";
import AttachmentManager from "../Components/AttachmentManager";
import RichText from "../Components/RichText";
import { useCompany } from "../contexts/CompanyContext";
import { usePermissions } from "../contexts/PermissionsContext";
import { notify } from "../utils/notify";
import { furtherTaxOn } from "../utils/furtherTax";

const colors = {
  blue: "#0d47a1",
  purple: "#5e35b1",
  teal: "#00695c",
  textPrimary: "#1a2332",
  textSecondary: "#5f6d7e",
  border: "#d0d7e2",
  inputBg: "#f8f9fb",
};

// FBR's OFFICIAL note reasons — the enumerated list from IRIS (bulk-import
// template REFERENCES sheet / Annexure-I DCN dropdown). Free text is not
// accepted; "Others" requires remarks (FBR 0028).
const FBR_REASONS = [
  "Cancellation of supply",
  "Return of goods",
  "Change in nature of supply",
  "Change in value of supply",
  "Change in amount of tax",
  "Others",
  "Adjustment given to Steel Melters",
];

// Reasons where goods PHYSICALLY move — drives the default of the
// "affects stock" toggle (industry pattern: physical return is separate
// from the financial adjustment; a discount note must not touch stock).
const GOODS_REASONS = new Set(["Return of goods", "Cancellation of supply"]);

// Effective (FBR-facing) line values — mirror the server's overlay-first logic
// so the quantities the operator sees match what was filed.
const effQty = (it) => it.adjustment?.adjustedQuantity ?? it.quantity;
const effPrice = (it) => it.adjustment?.adjustedUnitPrice ?? it.unitPrice;
const effDesc = (it) => it.adjustment?.adjustedDescription ?? it.description;
const effHs = (it) => it.adjustment?.adjustedHSCode ?? it.hsCode;

export default function CreditDebitNotePage() {
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const { selectedCompany } = useCompany();
  const { has } = usePermissions();
  const canCreate = has("invoices.note.create");
  // FBR-on companies raise notes against FBR-submitted invoices (the IRIS
  // adjustment); FBR-off companies raise them against fully PAID sale invoices.
  const fbrOn = selectedCompany?.fbrEnabled !== false;

  // ?type=credit|debit picks the note kind; ?invoiceId=N preselects the
  // original invoice (the Reverse button's entry path).
  const isCredit = (searchParams.get("type") || "credit") !== "debit";
  const docType = isCredit ? 10 : 9;
  const label = isCredit ? "Credit Note" : "Debit Note";
  const preselectId = Number(searchParams.get("invoiceId")) || null;

  const [invoices, setInvoices] = useState([]);
  const [loading, setLoading] = useState(false);
  const [search, setSearch] = useState("");
  // Division + payment filters for the invoice picker. A note inherits its
  // original invoice's division (and numbers from that division's own note
  // sequence), so the operator narrows the picker to one division's
  // submitted invoices. Payment filter defaults to PAID — returns are
  // normally raised against settled invoices; switch to All to widen.
  const [divisions, setDivisions] = useState([]);
  const [divisionFilter, setDivisionFilter] = useState("all"); // all | company | <divisionId>
  const [paymentFilter, setPaymentFilter] = useState("Paid"); // Paid | All | Unpaid | PartiallyPaid | Overdue
  const [selected, setSelected] = useState(null); // the chosen original invoice
  const [lines, setLines] = useState([]); // [{ id, include, noteQty, noteRate, ... }]
  const [reason, setReason] = useState(isCredit ? "Return of goods" : "");
  const [remarks, setRemarks] = useState("");
  const [affectsStock, setAffectsStock] = useState(isCredit); // derived default, operator-overridable
  const [stockTouched, setStockTouched] = useState(false);
  const [numberMode, setNumberMode] = useState("auto");
  const [customNumber, setCustomNumber] = useState("");
  const [numberValid, setNumberValid] = useState(true);
  const [submitting, setSubmitting] = useState(false);
  const attachmentRef = useRef(null); // staged files flush against the note id post-create

  const pickInvoice = useCallback((inv) => {
    setSelected(inv);
    setNumberMode("auto");
    setCustomNumber("");
    setLines(
      (inv.items || []).map((it) => ({
        id: it.id,
        description: effDesc(it),
        hsCode: effHs(it),
        uom: it.uom,
        invoicedQty: effQty(it),
        invoicedRate: effPrice(it),
        include: true,
        noteQty: effQty(it),
        noteRate: effPrice(it), // debit notes may lower this to the delta
      })),
    );
  }, []);

  const fetchInvoices = useCallback(async () => {
    if (!selectedCompany?.id) return;
    setLoading(true);
    try {
      getDivisionsByCompany(selectedCompany.id)
        .then((r) => setDivisions(r.data || []))
        .catch(() => setDivisions([]));
      const { data } = await getInvoicesByCompany(selectedCompany.id);
      // Eligible = sale invoices (not notes, not cancelled) that don't already
      // carry a live note of THIS type (FBR 0064 — one per type per invoice),
      // AND that are billable for a note: FBR-submitted when FBR is on, fully
      // PAID when FBR is off.
      const eligible = (data || []).filter((i) => {
        if (i.documentType === 9 || i.documentType === 10 || i.isCancelled) return false;
        const notAlreadyNoted = isCredit
          ? !i.reversedByCreditNoteNumber
          : !i.adjustedByDebitNoteNumber;
        if (!notAlreadyNoted) return false;
        return fbrOn ? i.fbrStatus === "Submitted" : i.paymentStatus === "Paid";
      });
      setInvoices(eligible);
      if (preselectId) {
        const pre = eligible.find((i) => i.id === preselectId);
        if (pre) pickInvoice(pre);
        else
          notify(
            fbrOn
              ? "That invoice is not eligible (not submitted, or it already has a note of this type)."
              : "That invoice is not eligible (not fully paid, or it already has a note of this type).",
            "error",
          );
      }
    } catch {
      notify("Failed to load invoices.", "error");
    } finally {
      setLoading(false);
    }
  }, [selectedCompany?.id, isCredit, preselectId, pickInvoice, fbrOn]);

  useEffect(() => {
    fetchInvoices();
  }, [fetchInvoices]);

  // Reason drives the stock default until the operator overrides the toggle.
  useEffect(() => {
    if (!stockTouched) setAffectsStock(isCredit && GOODS_REASONS.has(reason));
  }, [reason, isCredit, stockTouched]);

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    let list = invoices;
    if (divisionFilter === "company") list = list.filter((i) => !i.divisionId);
    else if (divisionFilter !== "all")
      list = list.filter((i) => String(i.divisionId) === String(divisionFilter));
    if (paymentFilter !== "All")
      list = list.filter((i) => (i.paymentStatus || "Unpaid") === paymentFilter);
    if (q) {
      list = list.filter(
        (i) =>
          String(i.invoiceNumber).includes(q) ||
          (i.clientName || "").toLowerCase().includes(q) ||
          (i.fbrIRN || "").toLowerCase().includes(q),
      );
    }
    return list.slice(0, 50);
  }, [invoices, search, divisionFilter, paymentFilter]);

  const clearSelection = () => {
    setSelected(null);
    setLines([]);
    setRemarks("");
  };

  const updateLine = (id, patch) =>
    setLines((prev) => prev.map((l) => (l.id === id ? { ...l, ...patch } : l)));

  const chosen = lines.filter((l) => l.include && Number(l.noteQty) > 0);
  const subtotal = chosen.reduce((s, l) => s + Number(l.noteQty) * Number(l.noteRate), 0);
  const gstRate = selected?.gstRate ?? 0;
  const gstAmount = Math.round(subtotal * gstRate) / 100;
  const furtherTaxAmount = furtherTaxOn(subtotal, selected?.furtherTaxRate);
  const grandTotal = subtotal + gstAmount + furtherTaxAmount;

  const overQty = lines.some((l) => l.include && Number(l.noteQty) > Number(l.invoicedQty));
  const overRate = lines.some((l) => l.include && Number(l.noteRate) > Number(l.invoicedRate));
  const needsRemarks = reason === "Others" && !remarks.trim();
  const canSubmit =
    numberValid &&
    canCreate &&
    selected &&
    chosen.length > 0 &&
    reason &&
    !needsRemarks &&
    !overQty &&
    !overRate &&
    !submitting;

  const handleSubmit = async () => {
    if (!canSubmit) return;
    setSubmitting(true);
    try {
      // Full reversal (credit note, every line untouched) → empty lines so
      // the server mirrors the original's totals exactly; otherwise the
      // explicit selection.
      const fullReversal =
        isCredit &&
        chosen.length === lines.length &&
        lines.every(
          (l) =>
            Number(l.noteQty) === Number(l.invoicedQty) &&
            Number(l.noteRate) === Number(l.invoicedRate),
        );
      const payload = {
        customNumber: billNumberPayload(numberMode, customNumber),
        originalInvoiceId: selected.id,
        documentType: docType,
        reason,
        remarks: reason === "Others" ? remarks.trim() : remarks.trim() || null,
        affectsStock,
        lines: fullReversal
          ? []
          : chosen.map((l) => ({
              invoiceItemId: l.id,
              quantity: Number(l.noteQty),
              // Debit notes may carry a per-unit DELTA (undercharge); credit
              // notes always refund at the original rate — the server pins it.
              ...(isCredit ? {} : { unitPrice: Number(l.noteRate) }),
            })),
      };
      const { data: note } = await createNote(payload);
      // Upload attachments staged before the note had an id — must finish
      // BEFORE navigate() unmounts this page.
      try {
        await attachmentRef.current?.flush(note.id);
      } catch {
        /* attachments are best-effort — the note is already created */
      }
      notify(
        `${label} #${note.invoiceNumber} created against bill #${selected.invoiceNumber}.${fbrOn ? " Validate then submit it to FBR." : ""}`,
        "success",
      );
      navigate(isCredit ? "/credit-notes" : "/debit-notes");
    } catch (err) {
      notify(err.response?.data?.error || "Failed to create note.", "error");
    } finally {
      setSubmitting(false);
    }
  };

  if (!canCreate) {
    return (
      <div style={{ padding: 24 }}>You don't have permission to create Credit/Debit Notes.</div>
    );
  }
  if (!selectedCompany?.id) {
    return <div style={{ padding: 24 }}>Select a company to create a {label}.</div>;
  }

  return (
    <div style={{ maxWidth: 1100, margin: "0 auto" }}>
      <h2
        style={{
          display: "flex",
          alignItems: "center",
          gap: 8,
          color: colors.textPrimary,
          margin: "0 0 4px",
        }}
      >
        <MdUndo style={{ color: isCredit ? colors.purple : colors.teal }} /> New {label}
      </h2>
      <p style={{ color: colors.textSecondary, marginTop: 0 }}>
        {isCredit
          ? `Reverse ${fbrOn ? "an FBR-submitted" : "a paid"} invoice — fully or partially. A Credit Note reduces the sale (goods returned, cancellation, discount) and re-enters stock only when goods physically come back.`
          : `Record an upward adjustment against ${fbrOn ? "an FBR-submitted" : "a paid"} invoice (undercharge, rate change, extra goods). A Debit Note increases the sale and normally leaves stock untouched.`}
        {fbrOn && " The note is created unsubmitted — validate and submit it to FBR from its tab."}
      </p>

      {!selected ? (
        <>
          <div
            style={{
              display: "grid",
              gridTemplateColumns: "repeat(auto-fit, minmax(min(220px, 100%), 1fr))",
              gap: 10,
              margin: "12px 0 0",
            }}
          >
            <label style={{ fontSize: "0.82rem", color: colors.textSecondary }}>
              Division
              <select
                value={divisionFilter}
                onChange={(e) => setDivisionFilter(e.target.value)}
                style={{
                  width: "100%",
                  padding: 8,
                  borderRadius: 8,
                  border: `1px solid ${colors.border}`,
                  marginTop: 4,
                  background: "#fff",
                }}
              >
                <option value="all">All divisions</option>
                <option value="company">Company level (no division)</option>
                {divisions.map((d) => (
                  <option key={d.id} value={d.id}>
                    {d.name}
                  </option>
                ))}
              </select>
            </label>
            <label style={{ fontSize: "0.82rem", color: colors.textSecondary }}>
              Payment status
              <select
                value={paymentFilter}
                onChange={(e) => setPaymentFilter(e.target.value)}
                style={{
                  width: "100%",
                  padding: 8,
                  borderRadius: 8,
                  border: `1px solid ${colors.border}`,
                  marginTop: 4,
                  background: "#fff",
                }}
              >
                <option value="Paid">Paid only</option>
                <option value="All">All statuses</option>
                <option value="PartiallyPaid">Partially paid</option>
                <option value="Unpaid">Unpaid</option>
                <option value="Overdue">Overdue</option>
              </select>
            </label>
          </div>
          <div style={{ position: "relative", margin: "12px 0" }}>
            <MdSearch
              style={{ position: "absolute", left: 10, top: 12, color: colors.textSecondary }}
            />
            <input
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder={
                fbrOn
                  ? "Search submitted invoices by #, client, or IRN…"
                  : "Search paid invoices by #, client, or PO…"
              }
              style={{
                width: "100%",
                padding: "10px 10px 10px 34px",
                borderRadius: 8,
                border: `1px solid ${colors.border}`,
                background: colors.inputBg,
                boxSizing: "border-box",
              }}
            />
          </div>
          {loading ? (
            <p style={{ color: colors.textSecondary }}>Loading…</p>
          ) : filtered.length === 0 ? (
            <p style={{ color: colors.textSecondary }}>
              No eligible {fbrOn ? "FBR-submitted" : "paid"} invoices
              {paymentFilter !== "All" ? ` with status "${paymentFilter}"` : ""}
              {divisionFilter !== "all" ? " in the selected division" : ""}. Adjust the filters
              above to widen the list.
            </p>
          ) : (
            <div
              style={{
                display: "grid",
                gridTemplateColumns: "repeat(auto-fit, minmax(min(280px, 100%), 1fr))",
                gap: 10,
              }}
            >
              {filtered.map((inv) => (
                <button
                  key={inv.id}
                  onClick={() => pickInvoice(inv)}
                  style={{
                    textAlign: "left",
                    padding: 12,
                    borderRadius: 10,
                    border: `1px solid ${colors.border}`,
                    background: "#fff",
                    cursor: "pointer",
                  }}
                >
                  <div
                    style={{
                      display: "flex",
                      alignItems: "center",
                      gap: 6,
                      fontWeight: 700,
                      color: colors.textPrimary,
                    }}
                  >
                    <MdReceipt style={{ color: colors.blue }} /> Bill #{inv.invoiceNumber}
                  </div>
                  <div style={{ fontSize: "0.85rem", color: colors.textSecondary }}>
                    {inv.clientName}
                  </div>
                  <div style={{ display: "flex", gap: 6, flexWrap: "wrap", marginTop: 4 }}>
                    <span
                      style={{
                        fontSize: "0.7rem",
                        fontWeight: 700,
                        padding: "2px 8px",
                        borderRadius: 10,
                        background: "#e3f2fd",
                        color: "#0d47a1",
                      }}
                    >
                      {inv.divisionName || "Company level"}
                    </span>
                    <span
                      style={{
                        fontSize: "0.7rem",
                        fontWeight: 700,
                        padding: "2px 8px",
                        borderRadius: 10,
                        background:
                          inv.paymentStatus === "Paid"
                            ? "#e8f5e9"
                            : inv.paymentStatus === "PartiallyPaid"
                              ? "#fff8e1"
                              : "#ffebee",
                        color:
                          inv.paymentStatus === "Paid"
                            ? "#1b5e20"
                            : inv.paymentStatus === "PartiallyPaid"
                              ? "#b26a00"
                              : "#b71c1c",
                      }}
                    >
                      {inv.paymentStatus === "PartiallyPaid"
                        ? "Partially paid"
                        : inv.paymentStatus || "Unpaid"}
                    </span>
                  </div>
                  <div style={{ fontSize: "0.8rem", color: colors.textSecondary }}>
                    {inv.date ? new Date(inv.date).toLocaleDateString() : ""} · Rs{" "}
                    {Number(inv.grandTotal).toLocaleString()}
                  </div>
                  {inv.fbrIRN && (
                    <div
                      style={{
                        fontSize: "0.72rem",
                        color: colors.textSecondary,
                        marginTop: 4,
                        wordBreak: "break-all",
                      }}
                    >
                      IRN {inv.fbrIRN}
                    </div>
                  )}
                </button>
              ))}
            </div>
          )}
        </>
      ) : (
        <>
          <div style={{ maxWidth: 360, marginBottom: 12 }}>
            <BillNumberField
              key={`${docType}-${selected.id}`}
              companyId={selected.companyId || selectedCompany.id}
              divisionId={selected.divisionId}
              documentType={isCredit ? "credit-note" : "debit-note"}
              mode={numberMode}
              onModeChange={setNumberMode}
              number={customNumber}
              onNumberChange={setCustomNumber}
              onValidityChange={setNumberValid}
              disabled={submitting}
            />
          </div>
          <button
            onClick={clearSelection}
            style={{
              display: "inline-flex",
              alignItems: "center",
              gap: 4,
              background: "none",
              border: "none",
              color: colors.blue,
              cursor: "pointer",
              padding: 0,
              marginBottom: 8,
            }}
          >
            <MdArrowBack /> Choose a different invoice
          </button>

          <div
            style={{
              padding: 12,
              borderRadius: 10,
              border: `1px solid ${colors.border}`,
              background: colors.inputBg,
              marginBottom: 12,
            }}
          >
            <strong>Bill #{selected.invoiceNumber}</strong> · {selected.clientName}
            <span
              style={{
                marginLeft: 8,
                fontSize: "0.72rem",
                fontWeight: 700,
                padding: "2px 8px",
                borderRadius: 10,
                background: "#e3f2fd",
                color: "#0d47a1",
              }}
            >
              {selected.divisionName || "Company level"}
            </span>
            {selected.fbrIRN && (
              <div
                style={{ fontSize: "0.78rem", color: colors.textSecondary, wordBreak: "break-all" }}
              >
                IRN {selected.fbrIRN}
              </div>
            )}
          </div>

          {/* Lines */}
          <div data-admin-table-region="" style={{ overflowX: "auto" }}>
            <table style={{ width: "100%", borderCollapse: "collapse", fontSize: "0.85rem" }}>
              <thead>
                <tr
                  style={{
                    textAlign: "left",
                    color: colors.textSecondary,
                    borderBottom: `1px solid ${colors.border}`,
                  }}
                >
                  <th style={{ padding: 6 }}>Incl.</th>
                  <th style={{ padding: 6 }}>Item</th>
                  <th style={{ padding: 6 }}>HS</th>
                  <th style={{ padding: 6, textAlign: "right" }}>Invoiced</th>
                  <th style={{ padding: 6, textAlign: "right" }}>
                    {isCredit ? "Return qty" : "Adjust qty"}
                  </th>
                  <th style={{ padding: 6, textAlign: "right" }}>
                    {isCredit ? "Rate (fixed)" : "Rate / delta"}
                  </th>
                  <th style={{ padding: 6, textAlign: "right" }}>Total</th>
                </tr>
              </thead>
              <tbody>
                {lines.map((l) => {
                  const oQty = l.include && Number(l.noteQty) > Number(l.invoicedQty);
                  const oRate = l.include && Number(l.noteRate) > Number(l.invoicedRate);
                  return (
                    <tr
                      key={l.id}
                      style={{ borderBottom: "1px solid #eef1f5", opacity: l.include ? 1 : 0.5 }}
                    >
                      <td style={{ padding: 6 }}>
                        <input
                          type="checkbox"
                          checked={l.include}
                          onChange={(e) => updateLine(l.id, { include: e.target.checked })}
                        />
                      </td>
                      <td style={{ padding: 6 }}>
                        <RichText text={l.description} />
                      </td>
                      <td style={{ padding: 6, color: colors.textSecondary }}>{l.hsCode || "—"}</td>
                      <td style={{ padding: 6, textAlign: "right" }}>
                        {Number(l.invoicedQty).toLocaleString()} {l.uom} @{" "}
                        {Number(l.invoicedRate).toLocaleString()}
                      </td>
                      <td style={{ padding: 6, textAlign: "right" }}>
                        <input
                          type="number"
                          min="0"
                          step="any"
                          disabled={!l.include}
                          value={l.noteQty}
                          onChange={(e) => updateLine(l.id, { noteQty: e.target.value })}
                          style={{
                            width: 84,
                            padding: "4px 6px",
                            textAlign: "right",
                            borderRadius: 6,
                            border: `1px solid ${oQty ? "#e53935" : colors.border}`,
                          }}
                        />
                      </td>
                      <td style={{ padding: 6, textAlign: "right" }}>
                        {isCredit ? (
                          Number(l.noteRate).toLocaleString()
                        ) : (
                          <input
                            type="number"
                            min="0"
                            step="any"
                            disabled={!l.include}
                            value={l.noteRate}
                            onChange={(e) => updateLine(l.id, { noteRate: e.target.value })}
                            title="Per-unit adjustment value — e.g. the undercharged amount per unit. Cannot exceed the invoiced rate."
                            style={{
                              width: 84,
                              padding: "4px 6px",
                              textAlign: "right",
                              borderRadius: 6,
                              border: `1px solid ${oRate ? "#e53935" : colors.border}`,
                            }}
                          />
                        )}
                      </td>
                      <td style={{ padding: 6, textAlign: "right" }}>
                        {(Number(l.noteQty || 0) * Number(l.noteRate || 0)).toLocaleString(
                          undefined,
                          { maximumFractionDigits: 2 },
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
          {overQty && (
            <p style={{ color: "#e53935", fontSize: "0.8rem" }}>
              A quantity exceeds what was invoiced.
            </p>
          )}
          {overRate && (
            <p style={{ color: "#e53935", fontSize: "0.8rem" }}>
              An adjustment rate exceeds the invoiced rate (FBR caps the note at the original).
            </p>
          )}

          {/* Reason + remarks + stock toggle */}
          <div
            style={{
              display: "grid",
              gridTemplateColumns: "repeat(auto-fit, minmax(min(240px, 100%), 1fr))",
              gap: 12,
              marginTop: 12,
            }}
          >
            <label style={{ fontSize: "0.85rem", color: colors.textSecondary }}>
              Reason (FBR official list)
              <select
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                style={{
                  width: "100%",
                  padding: 8,
                  borderRadius: 8,
                  border: `1px solid ${colors.border}`,
                  marginTop: 4,
                }}
              >
                <option value="">Select a reason…</option>
                {FBR_REASONS.map((r) => (
                  <option key={r} value={r}>
                    {r}
                  </option>
                ))}
              </select>
            </label>
            <label style={{ fontSize: "0.85rem", color: colors.textSecondary }}>
              Remarks {reason === "Others" && <span style={{ color: "#e53935" }}>*</span>}
              <input
                value={remarks}
                onChange={(e) => setRemarks(e.target.value)}
                placeholder={reason === "Others" ? "Required when reason is Others" : "Optional"}
                style={{
                  width: "100%",
                  padding: 8,
                  borderRadius: 8,
                  border: `1px solid ${needsRemarks ? "#e53935" : colors.border}`,
                  marginTop: 4,
                  boxSizing: "border-box",
                }}
              />
            </label>
          </div>
          <label
            style={{
              display: "flex",
              alignItems: "center",
              gap: 8,
              marginTop: 12,
              fontSize: "0.88rem",
              color: colors.textPrimary,
            }}
          >
            <input
              type="checkbox"
              checked={affectsStock}
              onChange={(e) => {
                setAffectsStock(e.target.checked);
                setStockTouched(true);
              }}
            />
            <span>
              Goods physically{" "}
              {isCredit
                ? "returned — add the quantities back to stock"
                : "shipped — deduct the quantities from stock"}
              <span style={{ color: colors.textSecondary }}>
                {" "}
                (off = value-only adjustment, inventory untouched)
              </span>
            </span>
          </label>

          {/* Notes are Invoice rows — staged here, flushed against the note id after create */}
          <AttachmentManager
            ref={attachmentRef}
            companyId={selectedCompany.id}
            entityType="Invoice"
            entityId={null}
            mode="edit"
            title="Attachments"
          />

          {/* Totals + submit */}
          <div
            style={{
              display: "flex",
              flexWrap: "wrap",
              justifyContent: "space-between",
              alignItems: "center",
              gap: 12,
              marginTop: 16,
            }}
          >
            <div style={{ fontSize: "0.9rem", color: colors.textPrimary }}>
              <div>
                Subtotal:{" "}
                <strong>
                  Rs {subtotal.toLocaleString(undefined, { maximumFractionDigits: 2 })}
                </strong>
              </div>
              <div style={{ color: colors.textSecondary }}>
                GST ({gstRate}%): Rs{" "}
                {gstAmount.toLocaleString(undefined, { maximumFractionDigits: 2 })}
              </div>
              {furtherTaxAmount > 0 && (
                <div style={{ color: colors.textSecondary }}>
                  Further tax ({selected.furtherTaxRate}%): Rs{" "}
                  {furtherTaxAmount.toLocaleString(undefined, { maximumFractionDigits: 2 })}
                </div>
              )}
              <div>
                Grand total:{" "}
                <strong>
                  Rs {grandTotal.toLocaleString(undefined, { maximumFractionDigits: 2 })}
                </strong>
              </div>
            </div>
            <button
              onClick={handleSubmit}
              disabled={!canSubmit}
              style={{
                padding: "12px 20px",
                borderRadius: 8,
                border: "none",
                fontWeight: 700,
                fontSize: "0.95rem",
                cursor: canSubmit ? "pointer" : "not-allowed",
                background: canSubmit ? (isCredit ? colors.purple : colors.teal) : "#c5c9d1",
                color: "#fff",
              }}
            >
              {submitting ? "Creating…" : `Generate ${label}`}
            </button>
          </div>
        </>
      )}
    </div>
  );
}
