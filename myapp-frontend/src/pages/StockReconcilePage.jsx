import { useEffect, useMemo, useState } from "react";
import { Link } from "react-router-dom";
import {
  MdArrowBack,
  MdCloudUpload,
  MdDoneAll,
  MdErrorOutline,
  MdExpandMore,
  MdChevronRight,
  MdWarningAmber,
  MdFileDownload,
  MdHelpOutline,
} from "react-icons/md";
import { useCompany } from "../contexts/CompanyContext";
import { usePermissions } from "../contexts/PermissionsContext";
import { useConfirm } from "../Components/ConfirmDialog";
import { notify } from "../utils/notify";
import { colors } from "../theme";
import { getImportProfiles, previewOpeningStock } from "../api/spreadsheetImportApi";
import { planStockReconcile, applyStockReconcile } from "../api/stockApi";

/**
 * Reconcile to my stock sheet (2026-10-03). The client's monthly sheet is read
 * with the same layout reader as the opening-stock import; the SERVER plans
 * what would make the books hold it (per item: a quantity correction where the
 * counted quantity differs, and the GD lines it will hold) and Apply does it in
 * one transaction. This screen only collects decisions and shows the plan --
 * no figure is computed here.
 */
const money = (v) =>
  Number(v || 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const qty = (v) => Number(v || 0).toLocaleString(undefined, { maximumFractionDigits: 4 });
const monthEnd = (ym) => {
  const [y, m] = ym.split("-").map(Number);
  return new Date(Date.UTC(y, m, 0)).toISOString().slice(0, 10);
};
const lastMonth = () => {
  const d = new Date();
  d.setDate(1);
  d.setMonth(d.getMonth() - 1);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}`;
};

export default function StockReconcilePage() {
  const { selectedCompany } = useCompany();
  const { has } = usePermissions();
  const confirm = useConfirm();
  const [month, setMonth] = useState(lastMonth);
  const [file, setFile] = useState(null);
  const [rows, setRows] = useState(null);
  const [readerNotes, setReaderNotes] = useState([]);
  const [plan, setPlan] = useState(null);
  const [choices, setChoices] = useState({}); // sourceRow -> itemTypeId | -1
  const [useSheet, setUseSheet] = useState(null); // Set of itemTypeIds, null = proposals
  const [busy, setBusy] = useState(false);
  // Quantity corrections: a loss of the period (expense) unless the operator
  // says the sheet fixes an earlier wrong count (equity).
  const [qtyAreCorrections, setQtyAreCorrections] = useState(false);
  const [open, setOpen] = useState({});
  const [guideOpen, setGuideOpen] = useState(null); // null = open until a file is chosen
  // Two confirmations the server asks for before it applies (2026-12-07):
  // rows valued unlike the GD the books recorded, and a month already
  // reconciled to another sheet.
  const [acceptGd, setAcceptGd] = useState(false);
  const [replaceEarlier, setReplaceEarlier] = useState(false);

  const companyId = selectedCompany?.id;
  const canRun = has("stock.policy.manage") && has("spreadsheetimport.stock.run");

  useEffect(() => {
    setRows(null);
    setPlan(null);
    setChoices({});
    setUseSheet(null);
    setAcceptGd(false);
    setReplaceEarlier(false);
  }, [companyId]);

  const request = (overrides = {}) => ({
    asOf: monthEnd(month),
    sourceFile: file?.name,
    rows: (rows || []).map((r) => ({ ...r, chosenItemTypeId: choices[r.sourceRow] ?? null })),
    acceptGdValueDifferences: acceptGd,
    replaceEarlierReconcile: replaceEarlier,
    ...overrides,
  });

  // The plan is always built with the operator's quantity decisions (null on
  // the first pass = the server's proposals), so an item whose lines only fit
  // at the sheet's quantity clears its error the moment that box is ticked.
  const replan = async (
    nextChoices = choices,
    nextUse = useSheet,
    nextAccept = acceptGd,
    nextReplace = replaceEarlier,
  ) => {
    setBusy(true);
    try {
      const { data } = await planStockReconcile(companyId, {
        asOf: monthEnd(month),
        sourceFile: file?.name,
        rows: (rows || []).map((r) => ({
          ...r,
          chosenItemTypeId: nextChoices[r.sourceRow] ?? null,
        })),
        useSheetQuantityItemTypeIds: nextUse ? [...nextUse] : null,
        acceptGdValueDifferences: nextAccept,
        replaceEarlierReconcile: nextReplace,
      });
      setPlan(data);
      setUseSheet(
        nextUse ?? new Set(data.items.filter((i) => i.useSheetQuantity).map((i) => i.itemTypeId)),
      );
    } catch (e) {
      notify(e?.response?.data?.message || "Could not plan the reconciliation.", "error");
    } finally {
      setBusy(false);
    }
  };

  // Rows arrive -> plan them.
  useEffect(() => {
    if (rows) replan(); /* eslint-disable-next-line react-hooks/exhaustive-deps */
  }, [rows]);

  const onUpload = async (f) => {
    if (!f || !companyId) return;
    setFile(f);
    setBusy(true);
    setPlan(null);
    setChoices({});
    setUseSheet(null);
    setAcceptGd(false);
    setReplaceEarlier(false);
    try {
      const { data: profiles } = await getImportProfiles({ kind: "OpeningStock", companyId });
      const profile = (profiles || []).find((p) => p.isDefault) || (profiles || [])[0];
      if (!profile) {
        notify("No stock sheet layout is set up yet.", "error");
        return;
      }
      const { data } = await previewOpeningStock({
        file: f,
        companyId,
        profileId: profile.id,
        purpose: "reconcile",
      });
      if ((data.blockingErrors || []).length > 0) {
        setReaderNotes(data.blockingErrors);
        setRows(null);
        return;
      }
      setReaderNotes(data.warnings || []);
      setRows(
        (data.rows || []).flatMap((row) =>
          (row.lots || []).map((l) => ({
            sourceRow: l.sourceRow,
            itemNameOnSheet: l.itemNameOnSheet,
            hsCode: l.hsCode,
            lotRef: l.lotRef,
            lotDate: l.lotDate,
            claimMonth: l.claimMonth,
            unit: l.unit,
            balanceQuantity: l.balanceQuantity,
            balanceValueExcludingTax: l.balanceValueExcludingTax,
            balanceSalesTaxRate: l.balanceSalesTaxRate,
          })),
        ),
      );
    } catch (e) {
      notify(e?.response?.data?.message || "The sheet could not be read.", "error");
    } finally {
      setBusy(false);
    }
  };

  const choose = (sourceRow, value) => {
    const next = { ...choices };
    if (value === "") delete next[sourceRow];
    else next[sourceRow] = Number(value);
    setChoices(next);
    replan(next, useSheet);
  };

  const toggleUse = (id) => {
    const next = new Set(useSheet || []);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    setUseSheet(next);
    replan(choices, next);
  };

  const toggleAcceptGd = () => {
    const v = !acceptGd;
    setAcceptGd(v);
    replan(choices, useSheet, v, replaceEarlier);
  };
  const toggleReplace = () => {
    const v = !replaceEarlier;
    setReplaceEarlier(v);
    replan(choices, useSheet, acceptGd, v);
  };

  const corrections = useMemo(
    () =>
      (plan?.items || []).filter(
        (i) => useSheet?.has(i.itemTypeId) && Math.abs(i.sheetQuantity - i.onHand) > 0.00005,
      ),
    [plan, useSheet],
  );

  const apply = async () => {
    const ok = await confirm({
      title: "Reconcile the books to this sheet?",
      message:
        `${plan.items.filter((i) => !i.error).length} item(s) will hold the sheet's GD lines` +
        (corrections.length
          ? `, and ${corrections.length} quantity correction(s) will be dated ${monthEnd(month)}`
          : "") +
        `. Stock value goes from ${money(plan.currentValueExcludingTax)} to ${money(plan.plannedValueExcludingTax)}. All or nothing.`,
      confirmText: "Reconcile",
    });
    if (!ok) return;
    setBusy(true);
    try {
      const { data } = await applyStockReconcile(
        companyId,
        request({
          useSheetQuantityItemTypeIds: [...(useSheet || [])],
          quantityDifferencesAreCorrections: qtyAreCorrections,
        }),
      );
      notify((data.messages || []).join(" ") || "Reconciled.", "success");
      setUseSheet(new Set());
      await replan(choices, new Set());
    } catch (e) {
      notify(e?.response?.data?.message || "The reconciliation was not applied.", "error");
    } finally {
      setBusy(false);
    }
  };

  if (!canRun)
    return (
      <div style={st.page}>
        <p style={st.muted}>
          You need stock policy and spreadsheet import permissions to reconcile stock.
        </p>
      </div>
    );

  const changed = (plan?.items || []).filter(
    (i) =>
      i.error ||
      Math.abs(i.targetValueExcludingTax - i.currentValueExcludingTax) > 0.005 ||
      Math.abs(i.targetQuantity - i.onHand) > 0.00005 ||
      (useSheet?.has(i.itemTypeId) && Math.abs(i.sheetQuantity - i.onHand) > 0.00005),
  );
  const same = (plan?.items || []).length - changed.length;

  return (
    <div style={st.page}>
      <Link to="/stock" style={st.back}>
        <MdArrowBack style={{ flexShrink: 0 }} size={16} /> Stock Dashboard
      </Link>
      <h1 className="page-title" style={st.h1}>
        Reconcile to my stock sheet
      </h1>
      <p className="page-subtitle" style={st.muted}>
        Upload the month's stock sheet. Each row is matched to an item and its GD; the plan shows
        what would make the books hold the sheet. Nothing changes until you press Reconcile.
      </p>

      <SheetGuide open={guideOpen ?? !file} onToggle={() => setGuideOpen(!(guideOpen ?? !file))} />

      <div style={st.bar}>
        <label style={st.field}>
          <span style={st.label}>The sheet describes</span>
          <input
            type="month"
            value={month}
            onChange={(e) => setMonth(e.target.value)}
            style={st.input}
            disabled={busy}
          />
        </label>
        <label style={{ ...st.field, ...st.upload }}>
          <MdCloudUpload style={{ flexShrink: 0 }} size={18} />{" "}
          {file ? file.name : "Choose the stock sheet (.xlsx)"}
          <input
            type="file"
            accept=".xlsx,.xls"
            style={{ display: "none" }}
            disabled={busy || !companyId}
            onChange={(e) => onUpload(e.target.files?.[0])}
          />
        </label>
      </div>

      {readerNotes.length > 0 && (
        <ul style={st.notes}>
          {readerNotes.map((n, i) => (
            <li key={i}>
              <MdWarningAmber style={{ flexShrink: 0 }} size={14} /> {n}
            </li>
          ))}
        </ul>
      )}
      {busy && <p style={st.muted}>Working…</p>}

      {plan && (
        <>
          <div style={st.tiles}>
            <Tile label="Books now" value={money(plan.currentValueExcludingTax)} />
            <Tile label="After reconcile" value={money(plan.plannedValueExcludingTax)} strong />
            <Tile label="Sheet total" value={money(plan.sheetValueExcludingTax)} />
            <Tile label="Items to change" value={`${changed.length} (${same} already match)`} />
          </div>

          {(plan.earlierReconciles || []).length > 0 && (
            <section style={{ ...st.card, ...st.warnCard }}>
              <h2 style={st.h2}>
                <MdWarningAmber color="#8a4b00" style={{ flexShrink: 0 }} /> This month was
                reconciled already
              </h2>
              {plan.earlierReconciles.map((e) => (
                <div key={`${e.sourceFile}${e.enteredAt}`} style={st.muted}>
                  &ldquo;{e.sourceFile}&rdquo; · reconciled{" "}
                  {new Date(e.enteredAt).toLocaleDateString()} · {e.itemCount} item(s)
                </div>
              ))}
              <p style={st.muted}>
                Reconcile again only to a sheet that replaces that one. Every item on this sheet
                takes this sheet&rsquo;s values; an item only the earlier sheet listed keeps them.
              </p>
              <label style={st.check}>
                <input
                  type="checkbox"
                  checked={replaceEarlier}
                  onChange={toggleReplace}
                  disabled={busy}
                />
                This sheet replaces the earlier one
              </label>
            </section>
          )}

          {(plan.gdValueDifferences || []).length > 0 && (
            <section style={{ ...st.card, ...st.warnCard }}>
              <h2 style={st.h2}>
                <MdErrorOutline color="#b71c1c" style={{ flexShrink: 0 }} /> Rows valued unlike the
                GD on record ({plan.gdValueDifferences.length})
              </h2>
              <p style={st.muted}>
                These rows value a GD line at a different price per unit than the books recorded
                when the GD was entered. Reconciling as they stand changes stock by{" "}
                {money(plan.gdValueDifferences.reduce((a, d) => a + d.valueEffect, 0))}. Usually the
                sheet is a draft: ask the consultant before going on.
              </p>
              <div style={{ overflowX: "auto" }}>
                <table style={st.table}>
                  <thead>
                    <tr>
                      <th>Row</th>
                      <th>GD</th>
                      <th>Product</th>
                      <th style={st.num}>Qty</th>
                      <th style={st.num}>Sheet / unit</th>
                      <th style={st.num}>GD / unit</th>
                      <th style={st.num}>Effect</th>
                    </tr>
                  </thead>
                  <tbody>
                    {plan.gdValueDifferences.map((d) => (
                      <tr key={d.sourceRow}>
                        <td>{d.sourceRow}</td>
                        <td>{d.gdNumber}</td>
                        <td>{d.itemNameOnSheet}</td>
                        <td style={st.num}>{qty(d.sheetQuantity)}</td>
                        <td style={st.num}>{money(d.sheetUnitValue)}</td>
                        <td style={st.num}>{money(d.recordedUnitValue)}</td>
                        <td style={st.num}>{money(d.valueEffect)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <label style={st.check}>
                <input
                  type="checkbox"
                  checked={acceptGd}
                  onChange={toggleAcceptGd}
                  disabled={busy}
                />
                The consultant confirmed the sheet is right for these rows
              </label>
            </section>
          )}

          {(plan.adjustmentsSinceLastReconcile || []).length > 0 && (
            <section style={st.card}>
              <h2 style={st.h2}>
                <MdWarningAmber color="#8a4b00" style={{ flexShrink: 0 }} />
                {` Stock adjustments since the last reconcile (${plan.adjustmentsSinceLastReconcile.length})`}
              </h2>
              <p style={st.muted}>
                {plan.lastReconciledAt
                  ? `Entered by hand since ${new Date(plan.lastReconciledAt).toLocaleDateString()}. `
                  : "Entered by hand; this company has not been reconciled before. "}
                For an item on this sheet, reconciling replaces what the adjustment did. Check each
                one is on the consultant&rsquo;s sheet, or ask why it was made.
              </p>
              <div style={{ overflowX: "auto" }}>
                <table style={st.table}>
                  <thead>
                    <tr>
                      <th>Date</th>
                      <th>Item</th>
                      <th style={st.num}>Qty</th>
                      <th style={st.num}>Value</th>
                      <th>Reason</th>
                      <th>On this sheet</th>
                    </tr>
                  </thead>
                  <tbody>
                    {plan.adjustmentsSinceLastReconcile.map((a) => (
                      <tr key={a.movementId}>
                        <td>{new Date(a.movementDate).toLocaleDateString()}</td>
                        <td>{a.itemTypeName}</td>
                        <td style={st.num}>{a.quantity ? qty(a.quantity) : ""}</td>
                        <td style={st.num}>
                          {a.valueChangeExcludingTax ? money(a.valueChangeExcludingTax) : ""}
                        </td>
                        <td>
                          {a.notes || <strong style={{ color: "#b71c1c" }}>No reason given</strong>}
                        </td>
                        <td>{a.onThisSheet ? "Yes" : "No"}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </section>
          )}

          {plan.unmatched.length > 0 && (
            <section style={st.card}>
              <h2 style={st.h2}>
                <MdErrorOutline color="#b71c1c" /> Rows to decide ({plan.unmatched.length})
              </h2>
              {plan.unmatched.map((u) => (
                <div key={u.sourceRow} style={st.issue}>
                  <div style={st.issueText}>
                    <strong>
                      Row {u.sourceRow}: {u.itemNameOnSheet}
                    </strong>{" "}
                    · {u.hsCode || "no HS"} · {u.gdNumber || "no GD"} · {qty(u.balanceQuantity)} /{" "}
                    {money(u.balanceValueExcludingTax)}
                    <div style={st.muted}>{u.reason}</div>
                  </div>
                  <select
                    value={choices[u.sourceRow] ?? ""}
                    onChange={(e) => choose(u.sourceRow, e.target.value)}
                    disabled={busy}
                    style={st.select}
                  >
                    <option value="">Choose…</option>
                    {u.candidates.map((c) => (
                      <option key={c.itemTypeId} value={c.itemTypeId}>
                        {c.itemTypeName} ({qty(c.onHand)} held)
                      </option>
                    ))}
                    <option value="-1">Leave this row out</option>
                  </select>
                </div>
              ))}
            </section>
          )}

          <section style={st.card}>
            <h2 style={st.h2}>Items ({plan.items.length})</h2>
            {changed.length === 0 && (
              <p style={st.muted}>Every item on the sheet already matches the books.</p>
            )}
            {changed.map((i) => (
              <div key={i.itemTypeId} style={{ ...st.item, ...(i.error ? st.itemErr : null) }}>
                <button
                  type="button"
                  onClick={() => setOpen({ ...open, [i.itemTypeId]: !open[i.itemTypeId] })}
                  style={st.itemHead}
                >
                  {open[i.itemTypeId] ? (
                    <MdExpandMore style={{ flexShrink: 0 }} size={18} />
                  ) : (
                    <MdChevronRight style={{ flexShrink: 0 }} size={18} />
                  )}
                  <span style={st.itemName}>{i.itemTypeName}</span>
                  <span style={st.itemFig}>
                    {money(i.currentValueExcludingTax)} →{" "}
                    <strong>{money(i.targetValueExcludingTax)}</strong>
                  </span>
                </button>
                <div style={st.itemMeta}>
                  {i.hsCode} · books hold {qty(i.onHand)}
                  {i.unit ? ` ${i.unit}` : ""}, sheet {qty(i.sheetQuantity)}
                  {Math.abs(i.sheetQuantity - i.onHand) > 0.00005 && (
                    <label style={st.check}>
                      <input
                        type="checkbox"
                        checked={!!useSheet?.has(i.itemTypeId)}
                        onChange={() => toggleUse(i.itemTypeId)}
                        disabled={busy}
                      />
                      Correct the quantity to the sheet's {qty(i.sheetQuantity)}
                      {i.proposeSheetQuantity
                        ? " (suggested: a counted figure)"
                        : " (not suggested: looks derived from value ÷ price)"}
                    </label>
                  )}
                </div>
                {i.error && <div style={st.err}>{i.error}</div>}
                {i.notes.map((n, k) => (
                  <div key={k} style={st.muted}>
                    {n}
                  </div>
                ))}
                {open[i.itemTypeId] && (
                  <div style={{ overflowX: "auto" }}>
                    <table style={st.table}>
                      <thead>
                        <tr>
                          <th>GD</th>
                          <th>Row</th>
                          <th>Product</th>
                          <th>HS</th>
                          <th style={st.num}>Qty</th>
                          <th style={st.num}>Value</th>
                          <th style={st.num}>Now</th>
                        </tr>
                      </thead>
                      <tbody>
                        {i.lines.map((l) => (
                          <tr key={l.sourceRow}>
                            <td>{l.gdNumber}</td>
                            <td>{l.sourceRow}</td>
                            <td>{l.description}</td>
                            <td>{l.hsCode}</td>
                            <td style={st.num}>{qty(l.quantity)}</td>
                            <td style={st.num}>{money(l.valueExcludingTax)}</td>
                            <td style={st.num}>
                              {l.currentValueExcludingTax == null
                                ? "—"
                                : money(l.currentValueExcludingTax)}
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            ))}
          </section>

          {(plan.notApplied.length > 0 || plan.notInSheet.length > 0) && (
            <section style={st.card}>
              <h2 style={st.h2}>Left as they are</h2>
              {plan.notApplied.map((u) => (
                <div key={`na${u.sourceRow}`} style={st.muted}>
                  Row {u.sourceRow} · {u.itemNameOnSheet} · {money(u.balanceValueExcludingTax)} —{" "}
                  {u.reason}
                </div>
              ))}
              {plan.notInSheet.map((n) => (
                <div key={`nis${n.itemTypeId}`} style={st.muted}>
                  {n.itemTypeName} — holds {qty(n.onHand)} but is not on the sheet; not touched.
                </div>
              ))}
            </section>
          )}

          <div style={st.footer}>
            <span style={st.muted}>
              {plan.canApply
                ? `${corrections.length} quantity correction(s) · ${plan.items.filter((i) => !i.error).length} item(s) restated`
                : (plan.messages || []).find(
                    (m) => m.includes("Confirm") || m.includes("consultant"),
                  ) || "Decide every highlighted row and item to continue."}
            </span>
            {corrections.length > 0 && (
              <select
                value={qtyAreCorrections ? "correction" : "loss"}
                disabled={busy}
                onChange={(e) => setQtyAreCorrections(e.target.value === "correction")}
                aria-label="What the quantity corrections are"
                style={{ flex: 1, minWidth: 0, maxWidth: 360, minHeight: 44 }}
              >
                <option value="loss">Quantity differences are losses (expense)</option>
                <option value="correction">
                  Quantity differences correct earlier counts (equity)
                </option>
              </select>
            )}
            <button
              type="button"
              onClick={apply}
              disabled={busy || !plan.canApply || changed.length === 0}
              style={st.primary}
            >
              <MdDoneAll style={{ flexShrink: 0 }} size={18} /> Reconcile
            </button>
          </div>
        </>
      )}
    </div>
  );
}

/**
 * What to upload, for a new importer or a client sending their sheet for the
 * first time. The reader is the opening-stock layout reader, so the shipped
 * opening-stock template IS the sample: same headings, same Balance block.
 */
function SheetGuide({ open, onToggle }) {
  const sample = `${import.meta.env.BASE_URL || "/"}templates/opening-stock-template.xlsx`;
  return (
    <section style={st.guide}>
      <button type="button" onClick={onToggle} style={st.guideHead}>
        <MdHelpOutline style={{ flexShrink: 0 }} size={18} aria-hidden="true" />
        <span style={{ flex: 1, textAlign: "left" }}>What sheet should I upload?</span>
        {open ? (
          <MdExpandMore style={{ flexShrink: 0 }} size={18} />
        ) : (
          <MdChevronRight style={{ flexShrink: 0 }} size={18} />
        )}
      </button>
      {open && (
        <div style={st.guideBody}>
          <a href={sample} download style={st.sample}>
            <MdFileDownload style={{ flexShrink: 0 }} size={18} aria-hidden="true" /> Download the
            sample stock sheet (.xlsx)
          </a>
          <p style={st.p}>
            Use the stock sheet you keep each month, as it stands at <strong>month end</strong>, and
            pick that month above. The sample shows the layout; your own sheet works if its headings
            match (the order of the columns may differ).
          </p>
          <ul style={st.ul}>
            <li>
              <strong>One row per GD line</strong> — a product on a GD. Two products under the same
              HS code stay on separate rows.
            </li>
            <li>
              <strong>GD Number</strong>, <strong>GD Date</strong> and <strong>Claim Month</strong>{" "}
              (the return the input tax was claimed in).
            </li>
            <li>
              <strong>Description</strong>, the <strong>8-digit HS code</strong> (e.g. 8482.1000)
              and the <strong>Unit</strong>.
            </li>
            <li>
              The <strong>Balance</strong> block: <strong>Bal Qty</strong>, <strong>Bal Exl</strong>{" "}
              (value excluding sales tax, at cost) and <strong>Rate</strong>. This is what is
              reconciled; the Opening and Consumed blocks are for your own reference.
            </li>
            <li>
              Write the quantity you <strong>counted</strong>. A quantity worked out as value ÷
              price (e.g. 44.4496) is treated as arithmetic, and the books' quantity is kept.
            </li>
          </ul>
          <p style={st.p}>
            <strong>New importer?</strong> If the books hold no stock yet, load your opening stock
            first in{" "}
            <Link to="/accounting/spreadsheet-import" style={{ color: colors.blue }}>
              Accounting ▸ Spreadsheet Import
            </Link>{" "}
            (same sheet), then reconcile here at the end of each month.
          </p>
        </div>
      )}
    </section>
  );
}

function Tile({ label, value, strong }) {
  return (
    <div style={st.tile}>
      <div style={st.tileLabel}>{label}</div>
      <div style={{ ...st.tileValue, ...(strong ? { color: colors.blue } : null) }}>{value}</div>
    </div>
  );
}

const st = {
  page: { padding: 0, maxWidth: 1100, margin: "0 auto" },
  back: {
    display: "inline-flex",
    alignItems: "center",
    gap: 4,
    color: colors.blue,
    fontSize: 13,
    textDecoration: "none",
    minHeight: 44,
  },
  h1: { margin: "0.25rem 0 0.4rem", fontSize: "1.35rem", color: colors.textPrimary },
  h2: { margin: "0 0 0.6rem", fontSize: "1rem", display: "flex", alignItems: "center", gap: 6 },
  muted: { color: "#5f6d7e", fontSize: 13, margin: "0.2rem 0" },
  bar: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(220px, 100%), 1fr))",
    gap: "0.75rem",
    margin: "0.75rem 0",
  },
  field: { display: "flex", flexDirection: "column", gap: 4 },
  label: { fontSize: 12, fontWeight: 700, color: "#5f6d7e" },
  input: {
    minHeight: 44,
    padding: "0.4rem 0.6rem",
    border: `1px solid ${colors.inputBorder}`,
    borderRadius: 8,
    fontSize: 14,
  },
  upload: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    minHeight: 44,
    border: `1px dashed ${colors.blue}`,
    borderRadius: 8,
    color: colors.blue,
    cursor: "pointer",
    padding: "0.4rem 0.75rem",
    fontWeight: 600,
    overflowWrap: "anywhere",
  },
  notes: { listStyle: "none", padding: 0, margin: "0.5rem 0", color: "#8a4b00", fontSize: 13 },
  guide: {
    background: "#f5f9ff",
    border: "1px solid #cfe0f7",
    borderRadius: 10,
    margin: "0.75rem 0",
  },
  guideHead: {
    display: "flex",
    alignItems: "center",
    gap: 8,
    width: "100%",
    minHeight: 44,
    padding: "0.5rem 0.8rem",
    background: "none",
    border: "none",
    cursor: "pointer",
    color: colors.blue,
    fontWeight: 700,
    fontSize: 14,
  },
  guideBody: { padding: "0 0.9rem 0.8rem", fontSize: 13.5, color: colors.textPrimary },
  sample: {
    display: "inline-flex",
    alignItems: "center",
    gap: 6,
    minHeight: 44,
    padding: "0.4rem 0.8rem",
    borderRadius: 8,
    border: `1px solid ${colors.blue}`,
    color: colors.blue,
    fontWeight: 700,
    textDecoration: "none",
    background: "#fff",
  },
  p: { margin: "0.5rem 0" },
  ul: { margin: "0.4rem 0", paddingLeft: "1.2rem", display: "grid", gap: 4 },
  tiles: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(200px, 100%), 1fr))",
    gap: "0.6rem",
    margin: "0.75rem 0",
  },
  tile: {
    background: "#fff",
    border: `1px solid ${colors.cardBorder}`,
    borderRadius: 10,
    padding: "0.7rem 0.85rem",
  },
  tileLabel: { fontSize: 12, color: "#5f6d7e", fontWeight: 600 },
  tileValue: {
    fontSize: "1.1rem",
    fontWeight: 700,
    color: colors.textPrimary,
    overflowWrap: "anywhere",
  },
  card: {
    background: "#fff",
    border: `1px solid ${colors.cardBorder}`,
    borderRadius: 10,
    padding: "0.85rem",
    margin: "0.75rem 0",
  },
  warnCard: { borderColor: "#e0b25a", background: "#fffaf0" },
  issue: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(260px, 100%), 1fr))",
    gap: "0.5rem",
    padding: "0.55rem 0",
    borderTop: `1px solid ${colors.cardBorder}`,
    alignItems: "center",
  },
  issueText: { fontSize: 13.5, overflowWrap: "anywhere" },
  select: {
    width: "100%",
    minHeight: 44,
    padding: "0.4rem 0.6rem",
    border: `1px solid ${colors.inputBorder}`,
    borderRadius: 8,
    fontSize: 13.5,
  },
  item: { borderTop: `1px solid ${colors.cardBorder}`, padding: "0.55rem 0" },
  itemErr: { background: "#fff5f5" },
  itemHead: {
    display: "flex",
    alignItems: "center",
    gap: 6,
    width: "100%",
    minHeight: 44,
    background: "none",
    border: "none",
    padding: 0,
    cursor: "pointer",
    textAlign: "left",
    flexWrap: "wrap",
  },
  itemName: {
    flex: "1 1 220px",
    fontWeight: 700,
    fontSize: 14,
    color: colors.textPrimary,
    display: "-webkit-box",
    WebkitLineClamp: 2,
    WebkitBoxOrient: "vertical",
    overflow: "hidden",
  },
  itemFig: { fontSize: 13.5, color: colors.textPrimary },
  itemMeta: {
    fontSize: 12.5,
    color: "#5f6d7e",
    paddingLeft: 24,
    display: "flex",
    flexDirection: "column",
    gap: 4,
  },
  check: {
    display: "flex",
    alignItems: "center",
    gap: 6,
    minHeight: 44,
    color: colors.textPrimary,
    cursor: "pointer",
  },
  err: { color: "#b71c1c", fontSize: 13, paddingLeft: 24 },
  table: { width: "100%", borderCollapse: "collapse", fontSize: 12.5, marginTop: 6 },
  num: { textAlign: "right", whiteSpace: "nowrap" },
  footer: {
    background: "#fff",
    borderTop: `1px solid ${colors.cardBorder}`,
    padding: "0.75rem 0",
    display: "flex",
    flexWrap: "wrap",
    gap: "0.75rem",
    alignItems: "center",
    justifyContent: "space-between",
  },
  primary: {
    display: "inline-flex",
    alignItems: "center",
    gap: 6,
    minHeight: 44,
    padding: "0.5rem 1.1rem",
    borderRadius: 8,
    border: "none",
    background: colors.blue,
    color: "#fff",
    fontWeight: 700,
    cursor: "pointer",
  },
};
