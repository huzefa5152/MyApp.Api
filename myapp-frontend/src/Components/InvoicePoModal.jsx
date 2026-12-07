import { useState } from "react";
import { MdClose, MdInfoOutline } from "react-icons/md";
import { formStyles, modalSizes, colors } from "../theme";
import { updateInvoicePo } from "../api/invoiceApi";

/**
 * The customer's PO number and date on an invoice with no delivery challan,
 * filed with FBR or not (importer, 2026-12-07). FBR is not sent the PO, so the
 * filing does not change. A blank number clears both.
 *
 * The server is the authority: bills.manage.update, the invoice's company and
 * division, not voided, not a note, no challan.
 */
const toInputDate = (v) => (v ? String(v).slice(0, 10) : "");

export default function InvoicePoModal({ invoice, docName = "Invoice", onClose, onDone }) {
  const [poNumber, setPoNumber] = useState(invoice.poNumber || "");
  const [poDate, setPoDate] = useState(toInputDate(invoice.poDate));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const filed = invoice.fbrStatus === "Submitted";

  const save = async () => {
    setError("");
    const number = poNumber.trim();
    if (!number && poDate) return setError("Enter the PO number for this date, or clear the date.");
    setBusy(true);
    try {
      await updateInvoicePo(invoice.id, number || null, number && poDate ? poDate : null);
      onDone?.();
    } catch (e) {
      setError(
        e?.response?.data?.error ||
          e?.response?.data?.message ||
          "The PO could not be saved. Try again.",
      );
      setBusy(false);
    }
  };

  return (
    <div
      style={formStyles.backdrop}
      onMouseDown={(e) => {
        if (e.target === e.currentTarget && !busy) onClose();
      }}
    >
      <div
        style={{ ...formStyles.modal, maxWidth: modalSizes.sm }}
        onMouseDown={(e) => e.stopPropagation()}
      >
        <div style={formStyles.header}>
          <h3 style={formStyles.title}>
            Customer PO · {docName} #{invoice.invoiceNumber}
          </h3>
          <button
            style={formStyles.closeButton}
            onClick={onClose}
            disabled={busy}
            aria-label="Close"
          >
            <MdClose size={18} />
          </button>
        </div>

        <div style={formStyles.body}>
          {filed && (
            <div
              style={{
                display: "flex",
                gap: 10,
                alignItems: "flex-start",
                borderRadius: 10,
                padding: "0.7rem 0.85rem",
                marginBottom: "1rem",
                fontSize: "0.83rem",
                background: colors.infoSoft,
                border: `1px solid ${colors.infoLine}`,
                color: colors.infoInk,
              }}
            >
              <MdInfoOutline size={20} style={{ flexShrink: 0, marginTop: 1 }} />
              <span>
                This {docName.toLowerCase()} is filed with FBR. FBR is not sent the PO, so the
                filing stays as it is.
              </span>
            </div>
          )}
          <div
            style={{
              display: "grid",
              gap: "0.75rem",
              gridTemplateColumns: "repeat(auto-fit, minmax(min(180px, 100%), 1fr))",
            }}
          >
            <div style={formStyles.formGroup}>
              <label style={formStyles.label} htmlFor="po-number">
                PO number
              </label>
              <input
                id="po-number"
                style={formStyles.input}
                value={poNumber}
                maxLength={100}
                disabled={busy}
                onChange={(e) => setPoNumber(e.target.value)}
              />
            </div>
            <div style={formStyles.formGroup}>
              <label style={formStyles.label} htmlFor="po-date">
                PO date
              </label>
              <input
                id="po-date"
                type="date"
                style={formStyles.input}
                value={poDate}
                disabled={busy}
                onChange={(e) => setPoDate(e.target.value)}
              />
            </div>
          </div>
          <p style={{ fontSize: "0.8rem", color: colors.textSecondary, margin: "0.25rem 0 0" }}>
            Leave the PO number blank to take the PO off this {docName.toLowerCase()}.
          </p>
          {error && <div style={formStyles.error}>{error}</div>}
        </div>

        <div style={formStyles.footer}>
          <button
            style={{ ...formStyles.button, ...formStyles.cancel }}
            onClick={onClose}
            disabled={busy}
          >
            Cancel
          </button>
          <button
            style={{ ...formStyles.button, ...formStyles.submit }}
            onClick={save}
            disabled={busy}
          >
            {busy ? "Saving…" : "Save"}
          </button>
        </div>
      </div>
    </div>
  );
}
