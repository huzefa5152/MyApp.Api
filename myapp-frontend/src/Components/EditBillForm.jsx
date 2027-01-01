import BillTaxTreatmentField from "./BillTaxTreatmentField";
import ManualChallanNumberField from "./ManualChallanNumberField";
import SiteField from "./SiteField";
import { withTaxUom, taxGroupKey } from "../utils/taxInvoiceGrouping";
import FreightChargesField from "./FreightChargesField";
import BillChallansEditor from "./BillChallansEditor";
import { defaultFurtherTaxRate, isUnregisteredBuyer } from "../utils/furtherTax";
import {
  Fragment,
  useState,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useCallback,
} from "react";
import { toLocalYmd, todayYmd } from "../utils/dateInput";
import {
  MdInfo,
  MdAdd,
  MdCheckCircle,
  MdWarning,
  MdInventory2,
  MdLightbulb,
  MdRefresh,
  MdError,
  MdExpandMore,
  MdExpandLess,
  MdAutoAwesome,
} from "react-icons/md";
import {
  getInvoiceById,
  updateInvoice,
  updateInvoiceItemTypes,
  updateInvoiceItemTypesAndQty,
  setTaxInvoiceLayout,
} from "../api/invoiceApi";
import { getItemTypes } from "../api/itemTypeApi";
import { getClientsByCompany } from "../api/clientApi";
import { getAllUnits } from "../api/unitsApi";
import { getClaimSummary } from "../api/taxClaimApi";
import QuantityInput from "./QuantityInput";
import DocumentTaxFields from "./DocumentTaxFields";
import { isDecimalUnit } from "../utils/formatQuantity";
import { splitGroupQuantity, splitConsultantQuantity } from "../utils/groupQuantitySplit";

// Tax Claim Snapshot temporarily HIDDEN (2026-07-11, user request). Everything
// is left intact — flip this flag to true to bring the whole panel back
// (and its per-edit /tax-claim/claim-summary fetch). No rebuild beyond this.
const SHOW_TAX_CLAIM_PANEL = false;
import { getFbrApplicableScenarios } from "../api/fbrApi";
import { formStyles, modalSizes } from "../theme";
import { usePermissions } from "../contexts/PermissionsContext";
import { useAuth } from "../contexts/AuthContext";
import LookupAutocomplete from "./LookupAutocomplete";
import SearchableItemTypeSelect, { NON_HS_EMPTY_MESSAGE } from "./SearchableItemTypeSelect";
import SearchableSelect from "./SearchableSelect";
import SearchableClientSelect from "./SearchableClientSelect";
import { useConfirm } from "./ConfirmDialog";
import ItemTypeForm from "./ItemTypeForm";
import AttachmentManager from "./AttachmentManager";
import useScrollToError from "../hooks/useScrollToError";
import BillNumberField from "./BillNumberField";
import DocumentNotesEditor from "./DocumentNotesEditor";
import TaxFilingRowsEditor from "./TaxFilingRowsEditor";

const colors = {
  blue: "var(--k-blue)",
  teal: "var(--k-teal)",
  textPrimary: "var(--k-ink)",
  textSecondary: "var(--k-muted)",
  cardBorder: "var(--k-line)",
  inputBg: "var(--k-surface-2)",
  inputBorder: "var(--k-line-strong)",
  danger: "var(--k-danger)",
  dangerLight: "var(--k-danger-bg)",
  warn: "var(--k-warn-2)",
  warnBg: "var(--k-warn-bg-2)",
  warnBorder: "var(--k-warn-line)",
  infoBg: "var(--k-info-bg)",
  infoBorder: "var(--k-info-line)",
};

/**
 * Edit an existing bill.
 *
 * Items cannot be added or removed here — add/remove items on the linked
 * delivery challan instead (the bill auto-syncs). Here the user can only
 * update per-item fields: description, quantity, UOM, unit price, HS Code, sale type.
 *
 * Description and UOM use LookupAutocomplete with /api/lookup/items and /api/lookup/units,
 * matching the delivery challan form — picks existing values, creates new ones if needed.
 */
export default function EditBillForm(props) {
  return props.forceItemTypeAndQty && !props.billsMode ? (
    <TaxFilingRowsEditor {...props} />
  ) : (
    <CommercialBillEditor {...props} />
  );
}

function CommercialBillEditor({
  invoiceId,
  onClose,
  onSaved,
  onLayoutSaved,
  readOnly = false,
  billsMode = false,
  forceItemTypeAndQty = false,
}) {
  const confirm = useConfirm();
  // billsMode: true when this form is mounted from the Bills tab. Hides
  // the Item Type column + picker and the bulk-apply toolbar (item-type
  // classification is the Invoices tab's responsibility). Existing item-
  // type bindings on the bill are preserved on save — Bills mode just
  // doesn't expose editing them. HS Code, Sale Type, scenario stay visible.
  //
  // forceItemTypeAndQty: true when this form is mounted from the Invoices
  // tab. Forces the existing itemTypeAndQtyMode flow regardless of the
  // user's permission tier — only Item Type and Qty are editable, every
  // other field locks read-only. Use case: FBR officer classifies items
  // and corrects qty without touching prices/dates that the bookkeeper
  // set on Bills.
  const { has } = usePermissions();
  // 2026-05-09: pull the live narrow-edit tolerance from the user object
  // (populated by /api/auth/me from the server's appsettings). Falls back
  // to 2 if the field hasn't loaded yet (e.g. during the first render
  // before AuthContext finishes refreshUser). Pre-fix this was hardcoded
  // to 2 even when production had it set to 10 — the running diff showed
  // "exceeds Rs. 2 tolerance" while the server happily saved.
  const { user } = useAuth();
  // Three permission tiers for editing a bill, ordered narrowest → broadest:
  //   • invoices.manage.update.itemtype       → ONLY Item Type column
  //   • invoices.manage.update.itemtype.qty   → Item Type + Quantity columns
  //   • invoices.manage.update                → full edit (price, all fields)
  //
  // The narrow paths are for operators who classify or correct quantities
  // but shouldn't touch commercial values. When the user has only a narrow
  // permission, every input on this form outside its scope becomes
  // read-only and Save POSTs to the matching narrow PATCH endpoint.
  const canFullEdit = has("bills.manage.update");
  const canEditItemTypeAndQty = has("invoices.manage.update.itemtype.qty");
  const canEditItemType = has("invoices.manage.update.itemtype");
  // Inline "+ New Item Type" availability — same gate the create-bill
  // forms use. Hidden in Bills mode (item-type management is the
  // Invoices tab's responsibility).
  const canCreateItemType = has("itemtypes.manage.create");
  // Mode flags — exactly one of these is true at a time (in priority order).
  // canFullEdit takes precedence: a full-editor doesn't need the narrow modes.
  // forceItemTypeAndQty (caller override, set when launched from Invoices tab)
  // wins over the permission-derived flags so the form locks down to
  // ItemType + Qty editing regardless of how broad the user's perms are.
  const itemTypeOnlyMode =
    !forceItemTypeAndQty && !canFullEdit && !canEditItemTypeAndQty && canEditItemType;
  const itemTypeAndQtyMode = forceItemTypeAndQty || (!canFullEdit && canEditItemTypeAndQty);

  // Effective read-only: caller-forced OR no edit permission at all.
  const effectiveReadOnly =
    readOnly || (!canFullEdit && !canEditItemTypeAndQty && !canEditItemType);

  const [invoice, setInvoice] = useState(null);
  const [showChallanEditor, setShowChallanEditor] = useState(false);
  const [reloadVersion, setReloadVersion] = useState(0);
  // True when the loaded invoice carries an Invoice-mode FBR overlay
  // (InvoiceItemAdjustment) on any line — gates the "Send back for
  // re-adjustment" action, which reverts that overlay. confirmingSendBack
  // drives the inline two-step confirm on that (stock-affecting) action.
  const [anyOverlay, setAnyOverlay] = useState(false);
  const [confirmingSendBack, setConfirmingSendBack] = useState(false);
  const [items, setItems] = useState([]);
  // "Exact Line Total" adjustment method, per grouped row (group.key -> string).
  // A key being PRESENT is what makes that group's target authoritative and
  // locks its Qty / Unit Price; clearing it is an explicit act, never a silent
  // unlock, so it is always obvious which value is driving the line.
  const [exactTotals, setExactTotals] = useState({});
  // Groups the operator explicitly switched back to "Qty & Unit Price". The
  // seeding effect below defaults every group to Exact Line Total, so without
  // this the next render would re-seed the one they just unlocked.
  const clearedExactKeys = useRef(new Set());
  // Responsive: the wide FBR line-item table side-scrolls on a phone, so below
  // 760px the individual-lines view renders as tap-friendly stacked cards
  // instead (grouped view keeps the table — it's a summary lens).
  const [isNarrow, setIsNarrow] = useState(
    () => typeof window !== "undefined" && window.innerWidth < 760,
  );
  useEffect(() => {
    const onResize = () => setIsNarrow(window.innerWidth < 760);
    window.addEventListener("resize", onResize);
    return () => window.removeEventListener("resize", onResize);
  }, []);
  // A dialog on a laptop is narrower than the window, so the line table also
  // turns into cards when the items area is narrower than its columns, instead
  // of scrolling sideways. Measured on the full-width Items heading row, which
  // renders in both views.
  const [linesWidth, setLinesWidth] = useState(null);
  const linesObserver = useRef(null);
  const linesBox = useRef(null);
  const setLinesBox = useCallback((el) => {
    linesBox.current = el;
    linesObserver.current?.disconnect();
    linesObserver.current = null;
    if (!el || typeof ResizeObserver === "undefined") return;
    linesObserver.current = new ResizeObserver(() => setLinesWidth(el.clientWidth));
    linesObserver.current.observe(el);
  }, []);
  // Also read on every render, so the check never waits on the observer.
  useLayoutEffect(() => {
    const w = linesBox.current?.clientWidth;
    if (w != null && w !== linesWidth) setLinesWidth(w);
  });

  // Bill-mode source-of-truth snapshot (2026-05-11).
  //
  // Captured ONCE when the bill loads. Represents whatever qty +
  // unit_price the operator saved in Bill mode — those are legitimate
  // bill values and act as the floor we return to whenever an
  // Invoice-mode tweak needs to be undone.
  //
  // Two places consume this:
  //   1. updateItemType / applyItemTypeToAll: in invoice mode
  //      (!billsMode), switching a row's HS code resets that row's
  //      qty + unit_price + lineTotal back to its original index entry.
  //      The optimization suggestion is HS-code-specific, so the
  //      qty/price applied for the OLD HS no longer make sense once
  //      the operator picks a different HS.
  //   2. resetItemsToOriginal: the panel's "Reset to original bill
  //      values" button restores the entire items[] array.
  //
  // Stored as a ref (not state) so mutations to items[] don't trigger
  // re-renders that would also bump this. Set exactly once in the
  // load useEffect.
  const originalItemsRef = useRef([]);
  const attachmentRef = useRef(null);
  const [itemTypes, setItemTypes] = useState([]);
  // Buyer reassignment — only meaningful for standalone bills (no
  // linked challan). Loaded lazily after the bill itself comes back so
  // we know which company's client list to pull. clientId starts as the
  // bill's existing buyer.
  const [clients, setClients] = useState([]);
  const [clientId, setClientId] = useState("");
  // Units list — gates each row's quantity input on the picked UOM
  // (decimal allowed for KG/Liter/etc., integer-only for Pcs/SET/etc.).
  const [units, setUnits] = useState([]);
  const [gstRate, setGstRate] = useState(18);
  const [taxTreatment, setTaxTreatment] = useState("FBR");
  // Optional document taxes, both NONE until added. Only editable in the full
  // bill edit — the Invoices-tab narrow edit must not change what was charged.
  const [furtherTaxRate, setFurtherTaxRate] = useState(null);
  const [withholdingTaxRate, setWithholdingTaxRate] = useState(null);
  const [withholdingTaxAmount, setWithholdingTaxAmount] = useState(null);
  const [billDate, setBillDate] = useState("");
  // The bill number is editable here, but only while nothing has gone to
  // FBR under it (see billNumberLock below). Held as text so the box can be
  // cleared while typing; null is sent when it is unchanged.
  const [billNumber, setBillNumber] = useState("");
  const [billNumberOk, setBillNumberOk] = useState(true);
  const [paymentTerms, setPaymentTerms] = useState("");
  const [manualChallanNumber, setManualChallanNumber] = useState("");
  // A standalone bill keeps its own PO and site. A challan-linked one takes its
  // site from its challans, and a PO changed here is saved on every one of them.
  const [poNumber, setPoNumber] = useState("");
  const [poDate, setPoDate] = useState("");
  const [site, setSite] = useState("");
  const [notes, setNotes] = useState("");
  const [freightCharges, setFreightCharges] = useState(0);
  const [paymentMode, setPaymentMode] = useState("");
  const [documentType, setDocumentType] = useState(4);
  const [loading, setLoading] = useState(true);
  // Bulk-apply mode for the "Apply same Item Type to all rows" UX.
  const [bulkApplyMode, setBulkApplyMode] = useState("all");
  // Invoice-mode view: "grouped" collapses every line sharing an Item Type
  // into one editable row (summed qty + summed value) — the same shape FBR
  // receives — while "lines" shows each bill line individually. Only used
  // when the Item Type column is visible (!billsMode). The saved document
  // preference seeds the view; existing invoices default to individual lines.
  const [groupedView, setGroupedView] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const errRef = useScrollToError(error);

  // ── FBR scenario lock — same UX as the bill-creation form ──────────
  // Picking a scenario filters the Item Type dropdown to catalog rows
  // whose stored saleType matches, so the bill can't drift into a
  // mixed-bucket state that PRAL rejects with 0052. Auto-detected
  // from the existing paymentTerms ("[SNxxx] ...") on load.
  const [scenarios, setScenarios] = useState([]);
  const [scenarioCode, setScenarioCode] = useState("");
  // True once we've found an explicit [SNxxx] tag on load — suppresses the
  // buyer-inferred default below so we never override an operator's choice.
  const hadScenarioTagRef = useRef(false);
  // ── Inline "+ New Item Type" + HS Stock panel state ────────────────
  // showAddItemType: drives the shared ItemTypeForm modal.
  // hsStockSummary:  cache of the latest /tax-claim/hs-stock-summary
  //                  payload, indexed by HS code for O(1) lookup.
  // hsStockLoading:  spinner flag while the panel re-fetches after
  //                  the operator picks a new ItemType.
  const [showAddItemType, setShowAddItemType] = useState(false);
  // claimSummary holds the full Phase-B response: rows[], totals,
  // warnings, period, config. Frontend renders it directly.
  const [claimSummary, setClaimSummary] = useState(null);
  const [claimLoading, setClaimLoading] = useState(false);
  // Period override — null = service default ("this-month" derived
  // from bill date). Operator can pick last-month / this-quarter /
  // year-to-date / all-time for analysis.
  const [claimPeriod, setClaimPeriod] = useState("this-month");

  useEffect(() => {
    const load = async () => {
      try {
        // Load catalogs only after resolving the document's owning company.
        const { data } = await getInvoiceById(invoiceId);
        const [typesRes, unitsRes] = await Promise.all([
          getItemTypes(data.companyId),
          getAllUnits(data.companyId),
        ]);
        setInvoice(data);
        // A company that prints its original bill lines never groups: the adjust screen opens on separate lines.
        setGroupedView(
          !data.taxInvoiceUseOriginalBillLines &&
            (forceItemTypeAndQty || !!data.groupTaxInvoiceByItemType),
        );
        setAnyOverlay((data.items || []).some((it) => it.adjustment));
        // Bill-mode source-of-truth: every InvoiceItem field as the
        // bill carries it. Used to seed both `items[]` (when no
        // Invoice-mode overlay applies) AND originalItemsRef (which
        // anchors the HS-change reset + the "Reset to bill values"
        // button).
        const billItems = data.items.map((it) => ({ ...it }));

        // Invoice-mode overlay (2026-07-15 — dual-book widened to the
        // FBR reclassification): the InvoiceItemAdjustment overlay
        // carries the tax consultant's Invoice-mode changes — the
        // qty / unit_price / line_total decomposition AND, when they
        // reclassified a group, the FBR Item Type / HS Code / Sale
        // Type / UOM. We render those adjusted values as the
        // Invoice-mode "current" state so the grouped view + the
        // picker's value key off the EFFECTIVE itemTypeId. The bill
        // row (bi.*) stays the delivery document's source of truth and
        // is preserved verbatim in originalItemsRef. Bill mode ignores
        // the overlay entirely.
        // Seed the editable rows from the tax consultant's LAST ADJUSTED
        // decomposition (their filed qty / unit price), NOT the live bill.
        // The current bill values are stashed on next._bill* so the grouped
        // view can show the drift ("bill: N") beneath qty / unit price when
        // the operator has since changed the bill. When the line was only
        // RECLASSIFIED (item-type-only — no qty/price adjustment) there is no
        // adjusted decomposition to restore, so we keep the bill's own numbers.
        const editableItems = billItems.map((bi) => {
          if (!forceItemTypeAndQty || !bi.adjustment) return { ...bi };
          const adj = bi.adjustment;
          const next = { ...bi };
          // Item Type: always show the consultant's FBR reclassification —
          // it stays valid across a bill qty/price tweak, so they don't
          // have to re-pick it.
          if (adj.adjustedItemTypeId != null) {
            next.itemTypeId = adj.adjustedItemTypeId;
            next.itemTypeName = adj.adjustedItemTypeName || "";
            next.hsCode = adj.adjustedHSCode || "";
            next.saleType = adj.adjustedSaleType || "";
            if (adj.adjustedUOM != null) next.uom = adj.adjustedUOM;
            if (adj.adjustedFbrUOMId != null) next.fbrUOMId = adj.adjustedFbrUOMId;
          }
          // The live bill values (drift reference target).
          next._billQty = bi.quantity;
          next._billUnitPrice = bi.unitPrice;
          next._billLineTotal = bi.lineTotal;
          // A line is "numerically adjusted" only when the consultant changed
          // qty or unit price (AdjustedLineTotal alone is now always stored as
          // a drift snapshot, so it is NOT a "was adjusted" signal). Restore
          // that decomposition; keep it internally consistent (qty × price).
          const numericallyAdjusted = adj.adjustedQuantity != null || adj.adjustedUnitPrice != null;
          if (numericallyAdjusted) {
            const q = adj.adjustedQuantity != null ? adj.adjustedQuantity : bi.quantity;
            const lt =
              adj.adjustedLineTotal != null
                ? adj.adjustedLineTotal
                : Math.round(q * bi.unitPrice * 100) / 100;
            next.quantity = q;
            next.lineTotal = lt;
            next.unitPrice =
              adj.adjustedUnitPrice != null
                ? adj.adjustedUnitPrice
                : q
                  ? Math.round((lt / q) * 100) / 100
                  : bi.unitPrice;
          }
          // else: item-type-only — leave bi.quantity / unitPrice / lineTotal.
          return next;
        });
        setItems(
          forceItemTypeAndQty
            ? editableItems.map((row) =>
                withTaxUom(row, typesRes.data || [], !!data.fbrIRN || !!data.fbrSubmittedAt),
              )
            : editableItems,
        );
        // originalItemsRef ALWAYS holds the raw bill values — the
        // overlay is never the source of truth.
        originalItemsRef.current = billItems.map((it) => ({ ...it }));
        setItemTypes(typesRes.data || []);
        setUnits(unitsRes.data || []);
        setClientId(data.clientId ? String(data.clientId) : "");
        setGstRate(data.gstRate ?? 18);
        setTaxTreatment(data.taxTreatment || "FBR");
        setFurtherTaxRate(data.furtherTaxRate ?? null);
        setWithholdingTaxRate(data.withholdingTaxRate ?? null);
        setWithholdingTaxAmount(
          data.withholdingTaxRate == null && data.withholdingTaxAmount > 0
            ? data.withholdingTaxAmount
            : null,
        );
        // Date arrives as ISO string; the <input type="date"> control wants
        // YYYY-MM-DD in LOCAL time. Pre-fix (.toISOString().slice(0,10))
        // converted to UTC first, which rolled the calendar day forward in
        // PKT (UTC+5) — the bill card showed "May 9" but the edit form
        // showed "May 8" for the same row. Use the shared helper which
        // takes the date prefix verbatim when the API string starts with
        // YYYY-MM-DD (it always does).
        setBillDate(toLocalYmd(data.date));
        setBillNumber(data.invoiceNumber != null ? String(data.invoiceNumber) : "");
        const pt = data.paymentTerms ?? "";
        setPaymentTerms(pt);
        setManualChallanNumber(data.manualChallanNumber || "");
        const standalone = !(data.challanNumbers && data.challanNumbers.length > 0);
        setPoNumber(data.poVariesByChallan ? "" : data.poNumber || "");
        setPoDate(!data.poVariesByChallan && data.poDate ? toLocalYmd(data.poDate) : "");
        setSite(standalone ? data.site || "" : "");
        setNotes(data.notes || "");
        setFreightCharges(data.freightCharges ?? 0);
        setPaymentMode(data.paymentMode ?? "");
        setDocumentType(data.documentType ?? 4);

        // Auto-detect scenario from paymentTerms tag.
        const tag = pt.match(/\[\s*(SN\d{3})\s*\]/i);
        if (tag) {
          hadScenarioTagRef.current = true;
          setScenarioCode(tag[1].toUpperCase());
        }

        // Lazy-load applicable scenarios for the bill's company.
        if (data.companyId) {
          getFbrApplicableScenarios(data.companyId)
            .then(({ data: sc }) => setScenarios(sc?.scenarios || []))
            .catch(() => setScenarios([]));
          // Load the company's clients so the operator can reassign the
          // buyer on a standalone bill (challan-linked bills get the
          // same dropdown but disabled — see lockClient below).
          getClientsByCompany(data.companyId)
            .then((res) => setClients(res.data || []))
            .catch(() => setClients([]));
        }
      } catch {
        setError("Failed to load bill.");
      } finally {
        setLoading(false);
      }
    };
    load();
  }, [invoiceId, reloadVersion]);

  // Bug fix: bills with NO [SNxxx] tag (created before scenario tagging, or
  // seeded data) used to leave the picker on "auto-detect", which the
  // backend resolves to SN001 (registered) regardless of buyer — mis-routing
  // unregistered / walk-in retail sales. Once scenarios + clients are loaded,
  // infer a sensible default from the buyer's registration type. This only
  // pre-selects the dropdown (visible + overridable); it isn't persisted
  // until the operator saves.
  useEffect(() => {
    if (hadScenarioTagRef.current || scenarioCode) return;
    if (scenarios.length === 0 || clients.length === 0 || !clientId) return;
    const client = clients.find((c) => String(c.id) === String(clientId));
    if (!client) return;
    const isRegistered = (client.registrationType || "").toLowerCase() === "registered";
    const preferred = isRegistered ? "SN001" : "SN002";
    const wantBuyer = isRegistered ? "registered" : "unregistered";
    const pick =
      scenarios.find((s) => s.code === preferred) ||
      scenarios.find((s) => (s.buyerRegistrationType || "").toLowerCase() === wantBuyer);
    if (pick) setScenarioCode(pick.code);
  }, [scenarios, clients, clientId, scenarioCode]);

  // The chosen scenario record drives both the item-type filter and the
  // bill-level GST rate when it differs from the canonical scenario rate.
  const chosenScenario = useMemo(
    () => scenarios.find((s) => s.code === scenarioCode) || null,
    [scenarios, scenarioCode],
  );

  // Item-type picker list — HS-code-aware and mode-dependent (2026-07-15):
  //   • Bills tab (billsMode) — the operator DECLARES what kind of goods
  //     shipped, so only NON-HS "product family" types show (e.g.
  //     "Hardware Items"). FBR classification is deferred to the Invoice tab.
  //   • Invoices tab (!billsMode) — the tax consultant assigns the real FBR
  //     classification, so only HS-coded types show, further narrowed to the
  //     chosen scenario's sale type ("auto" = no scenario shows all HS types).
  const filteredItemTypes = useMemo(() => {
    const hasHs = (it) => !!(it.hsCode && String(it.hsCode).trim());
    if (billsMode) return itemTypes.filter((it) => !hasHs(it));
    const withHs = itemTypes.filter(hasHs);
    if (!chosenScenario) return withHs;
    const target = (chosenScenario.saleType || "").trim().toLowerCase();
    return withHs.filter((it) => (it.saleType || "").trim().toLowerCase() === target);
  }, [itemTypes, chosenScenario, billsMode]);

  // The Invoice-mode picker lists only HS-coded types, but a line's CURRENT
  // type is often a non-HS "product family" declared in Bill mode — which the
  // HS/scenario filter drops. Without this the dropdown renders an empty
  // "Pick item…" even though the row IS classified (and grouped) under that
  // type. So we always inject the current selection into its own picker's
  // list: it DISPLAYS as selected, and the operator still picks an HS-coded
  // type from the rest to reclassify for FBR. No-op when the current type is
  // already in the filtered list (e.g. already HS, or Bills mode).
  const pickerItemsWithCurrent = (currentId) => {
    if (!currentId) return filteredItemTypes;
    const cid = String(currentId); // callers pass number (rows) or string (bulk)
    if (filteredItemTypes.some((t) => String(t.id) === cid)) return filteredItemTypes;
    const cur = itemTypes.find((t) => String(t.id) === cid);
    return cur ? [cur, ...filteredItemTypes] : filteredItemTypes;
  };

  // ── HS Stock panel — derive unique HS codes + per-HS bill totals ────
  //
  // We aggregate the bill's items by their HS Code (taken from the
  // picked Item Type, since the row's HSCode field comes from the
  // catalog). This drives:
  //   • the request to /tax-claim/hs-stock-summary (which HS codes
  //     does this bill touch?)
  //   • the per-HS rows in the panel (current bill's qty + value
  //     contribution to each HS)
  //
  // Items without an HS code (rows that haven't picked an Item Type
  // yet) are silently dropped — they show up as "—" in the row and
  // contribute nothing to any HS bucket.
  const billHsAggregate = useMemo(() => {
    const map = new Map(); // hsCode → { hsCode, name, qty, value }
    for (const it of items) {
      const hs = (it.hsCode || "").trim();
      if (!hs) continue;
      const qty = parseFloat(it.quantity) || 0;
      const lineTotal = parseFloat(it.lineTotal) || qty * (parseFloat(it.unitPrice) || 0);
      const existing = map.get(hs) || {
        hsCode: hs,
        name: it.itemTypeName || "",
        qty: 0,
        value: 0,
      };
      existing.qty += qty;
      existing.value += lineTotal;
      // Keep the most-recently-seen item-type name as the display
      // label. If two item types share an HS code (rare but legal),
      // last-write-wins is fine for the panel header.
      if (it.itemTypeName) existing.name = it.itemTypeName;
      map.set(hs, existing);
    }
    return Array.from(map.values()).sort((a, b) => b.value - a.value);
  }, [items]);

  // Stable key over all the inputs that affect the claim summary —
  // HS codes, qty/value per HS, bill date, GST rate, period. Changing
  // any one re-fetches; identical state means the same payload to the
  // server so we don't refetch on unrelated re-renders.
  const claimRequestKey = useMemo(() => {
    const rows = billHsAggregate.map((r) => `${r.hsCode}:${r.qty}:${r.value}`).join("|");
    return `${rows}|${billDate}|${gstRate}|${claimPeriod}`;
  }, [billHsAggregate, billDate, gstRate, claimPeriod]);

  // Manual refresh trigger — bumped by the panel's "↻ Refresh" button.
  // Lets the operator pull fresh numbers if a colleague imported FBR
  // Annexure-A or recorded purchases in another tab while this bill is
  // open. Without it the panel only refetches when bill state changes.
  const [claimRefreshTick, setClaimRefreshTick] = useState(0);

  // Tax Claim Panel collapse state.
  // Default closed — keeps the form quiet on first open.
  // Auto-opens ONCE the first time the bill has any HS-mapped row
  // (i.e. the operator picks an item type), so the warnings are
  // immediately visible. After that initial auto-open, the user
  // controls the toggle and we never auto-reopen even when content
  // changes — they've already read the warnings, no need to nag.
  const [claimPanelOpen, setClaimPanelOpen] = useState(false);
  const [claimAutoOpened, setClaimAutoOpened] = useState(false);
  useEffect(() => {
    if (!claimAutoOpened && billHsAggregate.length > 0) {
      setClaimPanelOpen(true);
      setClaimAutoOpened(true);
    }
  }, [billHsAggregate.length, claimAutoOpened]);

  useEffect(() => {
    if (!SHOW_TAX_CLAIM_PANEL) return; // panel hidden → skip the per-edit fetch
    if (!forceItemTypeAndQty) return;
    if (!invoice?.companyId) return;
    if (billHsAggregate.length === 0) {
      setClaimSummary(null);
      return;
    }
    let cancelled = false;
    // 250ms debounce — typing "100" in qty fires 3 state updates
    // back-to-back; without this the server sees 3 requests and the
    // panel flickers. Cancelled-flag still guards against late
    // resolves from now-stale fetches.
    const timer = setTimeout(async () => {
      setClaimLoading(true);
      try {
        const res = await getClaimSummary({
          companyId: invoice.companyId,
          billDate: billDate || new Date().toISOString(),
          billGstRate: parseFloat(gstRate) || 0,
          billRows: billHsAggregate.map((r) => ({
            hsCode: r.hsCode,
            itemTypeName: r.name,
            qty: r.qty,
            value: r.value,
          })),
          periodCode: claimPeriod,
        });
        if (cancelled) return;
        setClaimSummary(res);
      } catch {
        if (!cancelled) setClaimSummary(null);
      } finally {
        if (!cancelled) setClaimLoading(false);
      }
    }, 250);
    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [forceItemTypeAndQty, invoice?.companyId, claimRequestKey, claimRefreshTick]);

  // Inline "+ New Item Type" handler — when the operator saves a new
  // catalog row, append it to the in-memory itemTypes list AND
  // refetch the canonical list so usage counters / FBR-derived fields
  // stay current. The ItemTypeForm's onSaved hands back the
  // newly-created row.
  const onItemTypeCreated = (created) => {
    if (created) {
      setItemTypes((prev) => {
        const exists = prev.some((it) => it.id === created.id);
        return exists ? prev : [...prev, created];
      });
    }
    // Best-effort refresh; if it fails the inline append above keeps
    // the dropdown usable. Pass companyId so the refreshed list keeps
    // the per-company on-hand sort applied on initial load.
    getItemTypes(invoice?.companyId)
      .then((r) => setItemTypes(r.data || []))
      .catch(() => {
        /* silent */
      });
    setShowAddItemType(false);
  };

  const updateItem = (index, field, value) => {
    setItems((prev) => {
      const next = [...prev];
      next[index] = { ...next[index], [field]: value };
      // Recalculate lineTotal
      const qty = parseFloat(next[index].quantity) || 0;
      const price = parseFloat(next[index].unitPrice) || 0;
      next[index].lineTotal = Math.round(qty * price * 100) / 100;
      return next;
    });
  };

  // Reset all bill rows back to their bill-mode source-of-truth values.
  // Restores qty + unit_price + lineTotal + item type + HS code +
  // description + everything else exactly as it was loaded — undoes
  // every invoice-mode tweak in one shot. Lets the operator "start
  // over" with the tax-claim optimization without manually unwinding
  // each row.
  //
  // 2026-05-11: added. Triggered by the Tax Claim panel's "Reset to
  // original bill values" button (panel header).
  const resetItemsToOriginal = () => {
    setItems(
      originalItemsRef.current.map((it) =>
        forceItemTypeAndQty ? withTaxUom(it, itemTypes) : { ...it },
      ),
    );
  };

  // Apply a tax-claim optimization suggestion to the bill row(s) for a
  // given HS code. Three outcomes:
  //   • "applied"     — exactly one row carries this HS; we set its qty
  //                     + unitPrice and recompute lineTotal. Subtotal
  //                     is preserved (the backend's clean-factorization
  //                     guarantees qty × unitPrice === original lineTotal).
  //   • "distributed" — multiple rows share this HS (2026-05-11). We
  //                     distribute the suggested aggregate qty across
  //                     the contributing rows proportionally to each
  //                     row's lineTotal share, snapping each row to a
  //                     clean integer divisor of its lineTotal cents so
  //                     qty_i × unit_price_i = the row's original
  //                     subtotal EXACTLY. The aggregate qty sums to
  //                     (≈) the HS-level suggested qty — the §8B claim
  //                     math runs on the HS total so small deltas are
  //                     fine. Per-row unit prices differ when the row
  //                     lineTotals differ.
  //   • "missing"     — no row found (shouldn't happen if panel is
  //                     showing this HS, but guard anyway).
  // Returns the outcome so the panel can render an inline notice with
  // the actual per-row breakdown.
  const applyOptimizationToHs = (hsCode, opt) => {
    // Back-compat: callers that still pass (hsCode, qty, unitPrice) get
    // a synthetic opt object. New callers pass the full optimization
    // snapshot which carries the realistic band needed for per-row
    // band-aware divisor selection.
    if (typeof opt === "number") {
      opt = {
        suggestedQty: arguments[1],
        suggestedUnitPrice: arguments[2],
        realisticBandLow: 0,
        realisticBandHigh: Number.POSITIVE_INFINITY,
      };
    }
    const totalQty = Number(opt.suggestedQty) || 0;
    const suggestedUnitPrice = Number(opt.suggestedUnitPrice) || 0;
    const bandLow = Number(opt.realisticBandLow) || 0;
    const bandHigh = Number(opt.realisticBandHigh) || Number.POSITIVE_INFINITY;
    const bandLowCents = Math.round(bandLow * 100);
    const bandHighCents = Number.isFinite(bandHigh)
      ? Math.round(bandHigh * 100)
      : Number.MAX_SAFE_INTEGER;

    const matchingIndices = items
      .map((it, i) => ({ it, i }))
      .filter(({ it }) => (it.hsCode || "").trim() === hsCode)
      .map(({ i }) => i);
    if (matchingIndices.length === 0) return { status: "missing", count: 0 };

    // ── Single-row path (fast & exact) ──
    if (matchingIndices.length === 1) {
      const idx = matchingIndices[0];
      setItems((prev) => {
        const next = [...prev];
        const qty = totalQty;
        const price = suggestedUnitPrice;
        next[idx] = {
          ...next[idx],
          quantity: qty,
          unitPrice: price,
          lineTotal: Math.round(qty * price * 100) / 100,
        };
        return next;
      });
      return { status: "applied", count: 1 };
    }

    // ── Multi-row distribution path (2026-05-11) ──
    // Each contributing row keeps its own lineTotal exactly preserved;
    // qty + unit_price are re-decomposed so the SUM of qty across rows
    // approximates the HS-level suggested total qty.
    //
    // Algorithm per row:
    //   1. Compute the "fair share" target qty
    //          = totalQty × (lineTotal_i / totalValue)
    //      (last row inherits whatever qty is left so the sum lands as
    //      close to totalQty as the clean-factorization grid allows).
    //   2. Enumerate ALL integer divisors of lineTotal_i × 100. Each
    //      divisor d gives a clean unit_price = lineTotal_i / d to two
    //      decimals — no drift on that row.
    //   3. Among divisors whose unit_price lands in [bandLow, bandHigh]
    //      pick the one closest to the target qty (audit-defensible).
    //   4. If no in-band divisor exists, fall back to the divisor
    //      closest to target regardless of band, and flag the row as
    //      out-of-band so the inline notice warns the operator.
    const contributing = matchingIndices.map((idx) => {
      const it = items[idx];
      const q = parseFloat(it.quantity) || 0;
      const p = parseFloat(it.unitPrice) || 0;
      const lt = parseFloat(it.lineTotal) || q * p;
      return { idx, lineTotal: lt };
    });
    const totalValue = contributing.reduce((s, r) => s + r.lineTotal, 0);

    let remainingQty = totalQty;
    const distributions = [];
    for (let i = 0; i < contributing.length; i++) {
      const isLast = i === contributing.length - 1;
      const row = contributing[i];
      const cents = Math.round(row.lineTotal * 100);

      // Zero-lineTotal guard (#7): a bill row with no subtotal has no
      // meaningful factorization. Skip — preserve the existing qty /
      // unit_price on that row and don't write any distribution entry
      // for it. The aggregate sum will just fall short by however much
      // the empty row "owed".
      if (cents <= 0) continue;

      // Target qty for THIS row. Last row absorbs the rounding so the
      // aggregate sum matches the suggestion as closely as possible.
      let target;
      if (isLast) {
        target = Math.max(1, remainingQty);
      } else {
        const ideal =
          totalValue > 0 ? totalQty * (row.lineTotal / totalValue) : totalQty / contributing.length;
        target = Math.max(1, Math.round(ideal));
        // Leave at least 1 qty available per remaining row.
        const minLeft = contributing.length - i - 1;
        target = Math.min(target, Math.max(1, remainingQty - minLeft));
      }

      // Enumerate divisors with the SAME three-tier preference as the
      // backend's main HS suggestion (#3 — was missing here, frontend
      // would pick "below floor" Tier 3 when an "above ceiling" Tier 2
      // sat slightly further from target qty but was the safer audit
      // direction). Now mirrors TaxClaimService:
      //   Tier 1: unit_price ∈ [bandLow, bandHigh] — largest qty wins
      //           (= lowest in-band price = most claim while defensible)
      //   Tier 2: unit_price > bandHigh — largest qty wins (= unit price
      //           closest to ceiling from above; safe direction — high
      //           prices don't trigger fabrication concerns)
      //   Tier 3: unit_price < bandLow — closest to target qty wins
      //           (operator gets a usable suggestion but the row badge
      //           flags it as out-of-band so the operator can re-think)
      let bestTier1 = 0;
      let bestTier2 = 0;
      let bestTier3 = 0;
      let bestTier3Dist = Number.POSITIVE_INFINITY;
      for (let d = 1; d * d <= cents; d++) {
        if (cents % d !== 0) continue;
        const d2 = cents / d;
        for (const cand of [d, d2]) {
          if (cand < 1) continue;
          const unitCents = cents / cand;
          if (unitCents >= bandLowCents && unitCents <= bandHighCents) {
            if (cand > bestTier1) bestTier1 = cand;
          } else if (unitCents > bandHighCents) {
            if (cand > bestTier2) bestTier2 = cand;
          } else {
            const dist = Math.abs(cand - target);
            if (dist < bestTier3Dist) {
              bestTier3Dist = dist;
              bestTier3 = cand;
            }
          }
        }
      }
      let chosenQty;
      let chosenInBand = false;
      if (bestTier1 > 0) {
        chosenQty = bestTier1;
        chosenInBand = true;
      } else if (bestTier2 > 0) {
        chosenQty = bestTier2;
        chosenInBand = false;
      } else if (bestTier3 > 0) {
        chosenQty = bestTier3;
        chosenInBand = false;
      } else {
        chosenQty = target;
        chosenInBand = false;
      }
      const unitPrice = chosenQty > 0 ? Math.round(cents / chosenQty) / 100 : 0;
      const recomposed = Math.round(chosenQty * unitPrice * 100) / 100;

      distributions.push({
        idx: row.idx,
        qty: chosenQty,
        unitPrice,
        lineTotal: recomposed,
        originalLineTotal: row.lineTotal,
        inBand: chosenInBand,
      });

      remainingQty -= chosenQty;
    }

    // Commit the distribution to items[] in a single setItems pass.
    setItems((prev) => {
      const next = [...prev];
      for (const d of distributions) {
        next[d.idx] = {
          ...next[d.idx],
          quantity: d.qty,
          unitPrice: d.unitPrice,
          lineTotal: d.lineTotal,
        };
      }
      return next;
    });

    const distributedTotalQty = distributions.reduce((s, d) => s + d.qty, 0);
    const anyOutOfBand = distributions.some((d) => !d.inBand);
    return {
      status: "distributed",
      count: distributions.length,
      distributions,
      distributedTotalQty,
      suggestedTotalQty: totalQty,
      anyOutOfBand,
    };
  };

  // Apply a catalog row to one bill line. Sets ItemType + the inherited FBR
  // fields (HS Code, Sale Type). The UOM (+ its FbrUOMId) is adopted from the
  // Item Type ONLY in Invoice mode (the FBR-classification tab). In Bills mode
  // the line keeps its own challan/physical UOM — picking an Item Type there
  // must not change the unit. (Description is only filled when empty, never
  // overwritten.)
  const _applyItemTypeToRow = (current, newId, pickedType) => {
    const next = { ...current };
    next.itemTypeId = newId || null;
    if (pickedType) {
      next.itemTypeName = pickedType.name || "";
      next.hsCode = pickedType.hsCode || "";
      next.saleType = pickedType.saleType || "";
      if (!billsMode) {
        next.uom = pickedType.uom || "";
        next.fbrUOMId = pickedType.fbrUOMId || null;
      }
      if (!next.description?.trim()) next.description = pickedType.name || "";
    } else {
      next.itemTypeName = "";
      next.hsCode = "";
      next.saleType = "";
      if (!billsMode) {
        next.uom = "";
        next.fbrUOMId = null;
      }
    }
    return next;
  };

  const updateItemType = (index, newId, pickedType) => {
    setItems((prev) => {
      const next = [...prev];
      const oldHs = (next[index].hsCode || "").trim();
      const newHs = (pickedType?.hsCode || "").trim();
      const hsChanged = oldHs !== newHs;
      next[index] = _applyItemTypeToRow(next[index], newId, pickedType);

      // Invoice-mode rule (2026-05-11): when the operator switches the
      // HS code on a row, the qty + unit_price applied for the previous
      // HS's optimization suggestion no longer make sense — the new HS
      // has a different bank, a different break-even, a different
      // realistic price band. Reset that row's qty + unit_price +
      // lineTotal back to the bill-mode source-of-truth values so the
      // operator starts the new HS's optimization from a clean slate.
      //
      // We do NOT touch other fields (item type, UOM, description,
      // saleType) — _applyItemTypeToRow already set those to the new
      // catalog row's values. Only the price/qty primitives reset.
      //
      // Bill mode (`billsMode`) is the source of truth — never auto-
      // reset there. The operator's typed qty/price IS the bill.
      if (!billsMode && hsChanged) {
        const orig = originalItemsRef.current[index];
        if (orig) {
          next[index] = {
            ...next[index],
            quantity: orig.quantity,
            unitPrice: orig.unitPrice,
            lineTotal: orig.lineTotal,
          };
        }
      }
      return next;
    });
  };

  // Bulk apply — sets the same ItemType on every row in one shot.
  // Good when the operator has 20+ items that should all be classified
  // the same way (typical for single-category sale bills).
  // Passing newId=null + pickedType=null clears ItemType + UoM + HS Code
  // + Sale Type on every row (the dedicated "Clear from all" button).
  const applyItemTypeToAll = (newId, pickedType, mode = "all") => {
    setItems((prev) =>
      prev.map((row, idx) => {
        // mode === "empty" → only fill rows that don't have an Item Type yet
        if (mode === "empty" && row.itemTypeId) return row;
        const oldHs = (row.hsCode || "").trim();
        const newHs = (pickedType?.hsCode || "").trim();
        const hsChanged = oldHs !== newHs;
        let nextRow = _applyItemTypeToRow(row, newId, pickedType);
        // Same invoice-mode reset rule as updateItemType — applied per
        // row when the bulk apply actually changed the HS code on it.
        if (!billsMode && hsChanged) {
          const orig = originalItemsRef.current[idx];
          if (orig) {
            nextRow = {
              ...nextRow,
              quantity: orig.quantity,
              unitPrice: orig.unitPrice,
              lineTotal: orig.lineTotal,
            };
          }
        }
        return nextRow;
      }),
    );
  };

  // "Send back for re-adjustment" (Invoice mode): revert the FBR overlay so
  // the bill returns to the Tax Sheet worklist for the consultant. We re-send
  // every line's PHYSICAL bill values (item type + qty + price from
  // originalItemsRef — never the overlay) through the adjustment path. The
  // server deletes the overlay whenever a row matches its bill line, then
  // re-syncs stock (SyncInvoiceStockMovementsAsync) — reverting the classified
  // item's OUT because the effective type falls back to the no-HS bill type.
  // Only offered pre-submission (a submitted bill is locked) and only when an
  // overlay actually exists to revert.
  const handleSendBackForReadjustment = async () => {
    setError("");
    setSaving(true);
    setConfirmingSendBack(false);
    try {
      const rows = (originalItemsRef.current || []).map((bi) => ({
        id: bi.id || 0,
        itemTypeId: bi.itemTypeId || null,
        quantity: parseFloat(bi.quantity) || 0,
        unitPrice: parseFloat(bi.unitPrice) || 0,
      }));
      await updateInvoiceItemTypesAndQty(invoiceId, rows, "adjustment");
      onSaved();
    } catch (e) {
      setError(
        e?.response?.data?.error ||
          e?.response?.data?.message ||
          "Failed to send back for re-adjustment. Please try again.",
      );
      setSaving(false);
    }
  };

  // ── Grouped-by-Item-Type view (invoice mode) ──────────────────────
  // FBR submission + the Tax Invoice print collapse every line sharing an
  // Item Type into ONE row (summed qty + summed value — see
  // FbrService.PostInvoiceAsync / InvoiceService.GetPrintTaxInvoiceAsync).
  // This view mirrors that exactly so the operator edits the invoice at
  // the same granularity FBR receives: a bill of 10 lines (5 hardware + 5
  // chemical) shows as 2 editable rows.
  //
  // Grouping is a PURE LENS over items[]: the group editors below write
  // straight back into the underlying lines, so Save, the total-
  // preservation guard, and the tax-claim panel all keep reading items[]
  // untouched. Group key = itemTypeId (the name is derived from it); a
  // line without an Item Type gets its own singleton group so nothing is
  // ever hidden.
  // Round half-away-from-zero at 2dp on a value already scaled to paisa, so
  // the browser's binary floats cannot drift a rupee figure.
  const toPaisa = (v) => Math.round((Number(v) || 0) * 100);

  // Spread an EXACT group target across the group's underlying lines.
  //
  // Allocation is done in PAISA (integers), proportionally to each line's
  // quantity, with the remainder handed to the largest line. Rounding each
  // line independently is exactly what leaves a few paisa unaccounted for, so
  // the last share is computed as "target minus everything already given out"
  // rather than rounded on its own: SUM(line totals) == target, always.
  //
  // Each line then carries its own exactLineTotal, and the SERVER derives the
  // unit price from it (see UpdateInvoiceItemTypeRow.ExactLineTotal) - the
  // price computed here is for display only.
  // Which of a group's lines may carry a fraction. One Item Type can cover a KG
  // line and a Nos line, and the answer belongs to the unit rather than to the
  // group, so it is asked per line and the split honours it (2026-09-23).
  const consultantAdjustment = forceItemTypeAndQty && !billsMode;
  const splitTaxQuantity = (total, weights, group) =>
    consultantAdjustment
      ? splitConsultantQuantity(total, weights)
      : splitGroupQuantity(total, weights, { decimalOk: groupDecimalOk(group) });
  const groupDecimalOk = (group) =>
    group.lineIndices.map((i) => isDecimalUnit(items[i]?.uom || group.uom, units));
  const groupAllowsDecimal = (group) => groupDecimalOk(group).some(Boolean);

  // Write the group's lines from an exact target and a set of whole quantities.
  // Both come from the operator; only the RATE is derived.
  const writeExact = (next, group, targetPaisa, qtys) => {
    const idxs = group.lineIndices;
    const qtyTotal = qtys.reduce((a, b) => a + b, 0);
    if (qtyTotal <= 0) return next;

    let biggest = 0;
    for (let k = 1; k < qtys.length; k++) if (qtys[k] > qtys[biggest]) biggest = k;

    let handedOut = 0;
    const shares = qtys.map((q, k) => {
      if (k === biggest) return null;
      const share = Math.floor((targetPaisa * q) / qtyTotal);
      handedOut += share;
      return share;
    });
    shares[biggest] = targetPaisa - handedOut;

    idxs.forEach((itemIdx, k) => {
      const lineTotal = shares[k] / 100;
      const q = qtys[k];
      next[itemIdx] = {
        ...next[itemIdx],
        quantity: String(q),
        unitPrice: q > 0 ? String(Number((lineTotal / q).toFixed(12))) : "0",
        lineTotal,
        exactLineTotal: lineTotal,
      };
    });
    return next;
  };

  // Operator changed the QUANTITY while an exact total is in force: re-split the
  // quantity, then re-allocate the same target over it. Both in ONE pass, or the
  // two functional updates would race and the rate would follow a stale qty.
  const setGroupExactQty = (group, rawQty) => {
    // Round to a whole number ONLY when no line in the group can hold a
    // fraction. A consultant filing 1.61 KG against an exact 1,565 line was
    // silently rounded to 2 here before anything else could see the value
    // (INV-3922, 2026-09-23).
    const decimalOk = groupDecimalOk(group);
    const raw = Number(rawQty) || 0;
    const qty = decimalOk.some(Boolean) ? Math.round(raw * 10000) / 10000 : Math.round(raw);
    const targetPaisa = toPaisa(exactTotals[group.key]);
    if (qty <= 0 || !Number.isFinite(targetPaisa) || targetPaisa <= 0) return;
    setItems((prev) => {
      const next = [...prev];
      const weights = group.lineIndices.map(
        (i) => parseFloat(originalItemsRef.current[i]?.quantity) || 1,
      );
      const { shares } = splitTaxQuantity(qty, weights, group);
      return writeExact(next, group, targetPaisa, shares);
    });
  };

  const setGroupExactTotal = (group, rawValue) => {
    clearedExactKeys.current.delete(group.key);
    setExactTotals((prev) => ({ ...prev, [group.key]: rawValue }));

    const targetPaisa = toPaisa(rawValue);
    if (!Number.isFinite(targetPaisa) || targetPaisa <= 0) return;

    setItems((prev) => {
      const next = [...prev];
      const idxs = group.lineIndices;
      const qtys = idxs.map((i) => parseFloat(next[i]?.quantity) || 0);
      const qtyTotal = qtys.reduce((a, b) => a + b, 0);
      if (qtyTotal <= 0) return prev;

      return writeExact(next, group, targetPaisa, qtys);
    });
  };

  // Explicit un-lock. Drops the per-line authority as well as the typed target,
  // so nothing keeps overriding the operator's manual qty / price afterwards.
  const clearGroupExactTotal = (group) => {
    clearedExactKeys.current.add(group.key);
    setExactTotals((prev) => {
      const next = { ...prev };
      delete next[group.key];
      return next;
    });
    setItems((prev) => {
      const next = [...prev];
      for (const i of group.lineIndices) {
        const { exactLineTotal, ...rest } = next[i] || {};
        next[i] = rest;
      }
      return next;
    });
  };

  const itemGroups = useMemo(() => {
    const map = new Map();
    items.forEach((it, idx) => {
      const key = taxGroupKey(it, idx);
      const g = map.get(key) || {
        key,
        itemTypeId: it.itemTypeId || null,
        itemTypeName: it.itemTypeName || "",
        uom: it.uom || "",
        hsCode: it.hsCode || "",
        saleType: it.saleType || "",
        description: it.description || "",
        lineIndices: [],
        totalQty: 0,
        totalValue: 0,
        // Live-bill reference (the drift target). billQty/billValue sum the
        // CURRENT bill (editableItems._bill*) so the UI can show "bill: N"
        // beneath the consultant's adjusted qty / unit price when the bill has
        // changed since they filed. billQty falls back to the shown qty when a
        // line carries no bill stash (non-overlaid line).
        billQty: 0,
        billValue: 0,
      };
      const qty = parseFloat(it.quantity) || 0;
      const val =
        it.lineTotal != null ? Number(it.lineTotal) : qty * (parseFloat(it.unitPrice) || 0);
      g.lineIndices.push(idx);
      g.totalQty += qty;
      g.totalValue += val;
      // Current-bill totals for the drift reference.
      g.billQty += it._billQty != null ? Number(it._billQty) : qty;
      g.billValue += it._billLineTotal != null ? Number(it._billLineTotal) : val;
      // Prefer the most complete catalog-derived labels across the group's
      // lines (they should all match, but be defensive against blanks).
      if (it.itemTypeName) g.itemTypeName = it.itemTypeName;
      if (it.hsCode) g.hsCode = it.hsCode;
      if (it.saleType) g.saleType = it.saleType;
      if (it.uom) g.uom = it.uom;
      map.set(key, g);
    });
    return Array.from(map.values()).map((g) => {
      // Round the running sums so float addition artefacts (0.1+0.2…) don't
      // surface in the qty/value cells.
      const totalQty = Math.round(g.totalQty * 10000) / 10000;
      const totalValue = Math.round(g.totalValue * 100) / 100;
      const billQty = Math.round(g.billQty * 10000) / 10000;
      const billValue = Math.round(g.billValue * 100) / 100;
      return {
        ...g,
        totalQty,
        totalValue,
        billQty,
        billValue,
        // Weighted-average bill unit price (Σ bill value / Σ bill qty) — the
        // drift-reference unit price shown beneath the editable one.
        billUnitPrice: billQty > 0 ? Math.round((billValue / billQty) * 100) / 100 : 0,
        // Weighted-average unit price (Σvalue / Σqty). FBR itself never
        // carries a grouped unit price — it takes summed qty + summed value —
        // so this is a display/entry convenience only.
        // Up to 12dp, trailing zeros trimmed by Number(): a clean rate still
        // reads "219.5", but a derived one shows its real value rather than a
        // 2dp rounding that does NOT reproduce the line total. Rounding here is
        // what made an exact-total row display 219.5 while it had actually
        // stored 219.496587843199.
        unitPrice: totalQty > 0 ? Number((totalValue / totalQty).toFixed(12)) : 0,
      };
    });
  }, [items]);

  // Set a uniform unit price on every line in a group and recompute each
  // line total. Every line in an FBR group ships under one grouped price
  // anyway, so a single per-line price is faithful to the submission.
  const setGroupUnitPrice = (group, newPrice) => {
    const parsed = parseFloat(newPrice);
    const price = isNaN(parsed) ? 0 : parsed;
    setItems((prev) => {
      const next = [...prev];
      group.lineIndices.forEach((i) => {
        const qty = parseFloat(next[i].quantity) || 0;
        next[i] = { ...next[i], unitPrice: price, lineTotal: Math.round(qty * price * 100) / 100 };
      });
      return next;
    });
  };

  // Set a group's TOTAL quantity, distributed across its lines in proportion
  // to each line's ORIGINAL bill quantity (a fixed, stable reference).
  //
  // Why original — not the live — quantities: the Qty field is a controlled
  // input, so the operator clears + retypes it digit-by-digit. Distributing by
  // the *live* line quantities was self-poisoning: clearing zeroed every line,
  // the first keystroke dumped the whole remainder onto line 1, and every
  // later proportional split then kept 100 % of the weight on line 1 — leaving
  // the other lines stuck at 0, which the Save guard rejects (qty must be > 0).
  // Original quantities never mutate, so the split is deterministic regardless
  // of the typing sequence. Even split only when the bill genuinely had no
  // quantities to weight by.
  //
  // Integer-only UOMs (Pcs / SET) stay whole: shares are floored and the
  // remainder handed out largest-fraction-first (a "7" across two lines →
  // 4 + 3, never 3.5 + 3.5, which the backend rejects). Decimal UOMs (KG,
  // Liter, …) distribute to 4 dp with the last line absorbing the rounding so
  // the lines always re-sum to the entered total.
  const setGroupQty = (group, newTotalQty) => {
    const parsed = parseFloat(newTotalQty);
    const target = isNaN(parsed) ? 0 : parsed;
    setItems((prev) => {
      const next = [...prev];
      const idxs = group.lineIndices;
      const weights = idxs.map((i) => parseFloat(originalItemsRef.current[i]?.quantity) || 0);
      const { shares } = splitTaxQuantity(target, weights, group);

      idxs.forEach((i, k) => {
        const price = parseFloat(next[i].unitPrice) || 0;
        const q = shares[k];
        next[i] = { ...next[i], quantity: q, lineTotal: Math.round(q * price * 100) / 100 };
      });
      return next;
    });
  };

  // A grouped row whose typed total cannot give every underlying line a unit
  // (fewer units than lines, or nothing typed yet). Save must explain it in
  // the grouped row's own terms — the zero lines are not on screen.
  const groupsWithZeroLines = (rows) =>
    itemGroups.filter((g) => g.lineIndices.some((i) => (parseFloat(rows[i]?.quantity) || 0) <= 0));
  const zeroQtyGroupMessage = (rows) => {
    const bad = groupsWithZeroLines(rows);
    if (bad.length === 0) return null;
    const g = bad[0];
    const n = g.lineIndices.length;
    const name = g.itemTypeName || g.description || "This item";
    return consultantAdjustment
      ? `This tax group needs a positive quantity at the supported precision.`
      : n > 1
        ? `“${name}” is grouped from ${n} lines, so its quantity must be at least ${n} — one whole unit per line — ` +
          `and it is ${g.totalQty.toLocaleString("en-PK")}. Enter a larger quantity, or switch to Individual lines to change lines one by one.`
        : `“${name}” needs a quantity greater than 0.`;
  };

  // Reclassify an entire group to a different Item Type — applies to every
  // line in the group. Reuses the per-row helper so UOM / HS Code / Sale
  // Type inherit from the picked catalog row, and honours the same
  // invoice-mode qty/price reset that updateItemType applies on HS change.
  const updateGroupItemType = (group, newId, pickedType) => {
    setItems((prev) => {
      const next = [...prev];
      group.lineIndices.forEach((i) => {
        const oldHs = (next[i].hsCode || "").trim();
        const newHs = (pickedType?.hsCode || "").trim();
        const hsChanged = oldHs !== newHs;
        next[i] = _applyItemTypeToRow(next[i], newId, pickedType);
        if (!billsMode && hsChanged) {
          const orig = originalItemsRef.current[i];
          if (orig) {
            next[i] = {
              ...next[i],
              quantity: orig.quantity,
              unitPrice: orig.unitPrice,
              lineTotal: orig.lineTotal,
            };
          }
        }
      });
      return next;
    });
  };

  // The TOGGLE is offered only when switching actually changes something —
  // with one line per Item Type the two views list the same rows.
  // Company policy "Print original bill lines on tax invoices": always separate lines, so there is nothing to choose.
  const originalLinesOnly = !!invoice?.taxInvoiceUseOriginalBillLines;
  const showGroupToggle = !billsMode && items.length > 0 && !originalLinesOnly;
  // ...but the grouped row is where the adjustment controls live (Qty & Unit
  // Price vs Exact Line Total), so it renders on the Invoices tab regardless.
  // Gating it on `showGroupToggle` meant a SINGLE-LINE bill fell through to the
  // plain table, where Line Total is static text — so the one control that sets
  // an exact total was unreachable on exactly the bills that most need it. A
  // live bill printed 220,000.20 against a 220,000.00 total with no way to
  // correct it (2026-09-18).
  const renderGrouped = !billsMode && groupedView && !originalLinesOnly;
  // The sum of the line table's columns; below it the columns would crush.
  const lineTableMin = 170 + 140 + 100 + 96 + 190 + 100 + (billsMode ? 0 : 90) + 130;

  // Derived: what's the common Item Type across rows? Used to drive
  // the bulk picker's `value` so the dropdown actually reflects what's
  // applied (pre-fix it always showed the placeholder even after apply).
  // Falls back to "" when rows diverge — operator can still re-pick or
  // clear from there.
  const commonItemTypeId = useMemo(() => {
    if (!items || items.length === 0) return "";
    const first = items[0]?.itemTypeId;
    if (!first) return "";
    return items.every((r) => r.itemTypeId === first) ? String(first) : "";
  }, [items]);

  const subtotal = items.reduce((s, i) => s + (parseFloat(i.lineTotal) || 0), 0);
  const gstAmount = Math.round(((subtotal * (parseFloat(gstRate) || 0)) / 100) * 100) / 100;
  // Preview only — the server re-derives further tax from its own subtotal.
  const furtherTaxAmount =
    furtherTaxRate === null || furtherTaxRate === ""
      ? 0
      : Math.round(((subtotal * (Number(furtherTaxRate) || 0)) / 100) * 100) / 100;
  const grandTotal = subtotal + gstAmount + furtherTaxAmount;

  // Field-level gating booleans, derived once for clarity:
  //   • lockNonItemType — locks every BILL-level field outside the
  //     Item Type picker (GST rate, dates, payment terms, etc.) AND
  //     the line-item fields that aren't qty/price (description, UOM,
  //     HS code, sale type). True in both narrow modes.
  //   • lockQty — locks the Qty cell. Unlocks in ItemType+Qty mode.
  //   • lockPrice — locks the UnitPrice cell. Unlocks in ItemType+Qty
  //     mode (the "narrow" mode now covers price too — used during
  //     FBR classification when an operator splits one line into
  //     multiple HS-coded lines and redistributes the price). Backend
  //     enforces a total-preservation guard so this can't be abused
  //     to alter the bill amount.
  //   • lockItemType — locks the Item Type picker (full read-only).
  const lockNonItemType = readOnly || itemTypeOnlyMode || itemTypeAndQtyMode;
  const lockQty = readOnly || itemTypeOnlyMode;
  const lockPrice = readOnly || itemTypeOnlyMode;
  const lockItemType = readOnly;

  // ── Total preservation (narrow-edit guard) ───────────────────────
  // When the operator can edit qty/price (itemTypeAndQtyMode), the
  // server enforces "new subtotal must equal original subtotal within
  // a small tolerance" so the bill amount the buyer paid can't change.
  // Mirror the check client-side so Save is disabled with a clear
  // running diff instead of producing a 400 from the server.
  // Pulled from the server (Invoice:NarrowEditTotalTolerancePkr in appsettings)
  // via /api/auth/me → AuthContext → user.appConfig. Fallback 2 keeps the
  // form functional during the brief window before /me has resolved.
  const NARROW_EDIT_TOLERANCE_PKR = user?.appConfig?.narrowEditTolerancePkr ?? 2;
  // Original subtotal — captured ONCE when the bill loads, before any
  // edits. Lives separately from the live `items` so the diff stays
  // meaningful as the operator types.
  const originalSubtotal = useMemo(
    () => Number(invoice?.subtotal) || 0,
    [invoice?.id], // re-pin only when the bill switches
  );
  const currentSubtotal = useMemo(() => {
    return items.reduce((acc, i) => {
      const q = parseFloat(i.quantity) || 0;
      const p = parseFloat(i.unitPrice) || 0;
      return acc + q * p;
    }, 0);
  }, [items]);
  const subtotalDiff = currentSubtotal - originalSubtotal;
  const totalsMatch = Math.abs(subtotalDiff) <= NARROW_EDIT_TOLERANCE_PKR;
  // "Exact" means it rounds to Rs. 0.00 at paisa precision - a stricter, and
  // far more reassuring, state than merely being inside the tolerance window.
  const totalsExact = Math.abs(subtotalDiff) < 0.005;
  // Show the indicator only when narrow edit + price/qty are unlocked,
  // i.e. itemTypeAndQtyMode. Full-edit mode lets the operator change
  // the total freely; itemTypeOnlyMode locks both qty and price so
  // there's nothing to indicate.
  const showTotalsGuard = itemTypeAndQtyMode;

  // ── Exact Line Total is the DEFAULT adjustment method ──────────────────
  // The consultant's job on this screen is: pick the item type that carries
  // the right HS code, then say how many units it really was. The VALUE must
  // not move — the bill's own total is what the ±2 PKR guard (and FBR) expect
  // — so the total is seeded from the BILL and the unit price is derived from
  // whatever quantity they type. Seeding the target only; the lines themselves
  // are rewritten when the operator actually changes the qty or the total, so
  // simply opening a bill never re-decomposes it.
  //
  // Re-seeds under the NEW key after a reclassification (the group key is the
  // item type), which is exactly when the operator needs the total again, and
  // skips any group they deliberately switched back to Qty & Unit Price.
  useEffect(() => {
    if (!showTotalsGuard || lockQty) return;
    setExactTotals((prev) => {
      const next = { ...prev };
      let changed = false;
      for (const g of itemGroups) {
        if (next[g.key] != null || clearedExactKeys.current.has(g.key)) continue;
        // The bill's own value for these lines — never the adjusted one, which
        // may already have drifted from it.
        const billValue = g.lineIndices.reduce((sum, i) => {
          const o = originalItemsRef.current?.[i];
          const lt = parseFloat(o?.lineTotal);
          if (Number.isFinite(lt)) return sum + lt;
          return sum + (parseFloat(o?.quantity) || 0) * (parseFloat(o?.unitPrice) || 0);
        }, 0);
        const target = Math.round((billValue > 0 ? billValue : g.totalValue || 0) * 100) / 100;
        if (target > 0) {
          next[g.key] = target.toFixed(2);
          changed = true;
        }
      }
      return changed ? next : prev;
    });
  }, [itemGroups, showTotalsGuard, lockQty]);
  // Buyer reassignment: only meaningful for standalone bills (no
  // linked challan) AND only in full-edit mode. Challan-linked bills
  // would diverge from their challan if the buyer changed, so the
  // backend rejects the change and we lock it client-side.
  const isChallanLinked = !!(invoice?.challanNumbers && invoice.challanNumbers.length > 0);
  const lockClient = lockNonItemType || isChallanLinked;
  const savedPoDate = invoice?.poDate ? toLocalYmd(invoice.poDate) : "";
  const linkedPoChanged =
    isChallanLinked &&
    !invoice.poVariesByChallan &&
    (poNumber.trim() !== (invoice.poNumber || "").trim() ||
      (poNumber.trim() ? poDate : "") !== savedPoDate);
  // Renumbering is gated TIGHTER than editing. A bill whose submit is in
  // flight ("Submitting"), whose outcome is unknown ("Uncertain"), or that FBR
  // accepted (an IRN, or "Submitted") was filed under its current number, so
  // changing it here would leave our copy disagreeing with FBR's — mirrors the
  // server's own refusal in InvoiceService.UpdateAsync.
  const billNumberLock = (() => {
    if (readOnly) return "Read-only.";
    if (lockNonItemType) return "Not editable in this mode.";
    const st = invoice?.fbrStatus;
    if (invoice?.fbrIRN)
      return `Filed with FBR (IRN ${invoice.fbrIRN}) — the number cannot change.`;
    if (st === "Submitted") return "Submitted to FBR — the number cannot change.";
    if (st === "Submitting") return "A submission is in flight — the number cannot change.";
    if (st === "Uncertain")
      return "FBR may already hold this bill — reset its submission before renumbering.";
    return "";
  })();

  // ── Soft stock warning (2026-09-11) ─────────────────────────────────
  // Only HS-coded item types move stock, and only the invoice-mode
  // classification decides which HS type a line leaves stock under, so
  // this is where an oversell becomes visible. The dropdown list already
  // carries each item type's on-hand (`availableQty`, per company); that
  // figure INCLUDES this invoice's own OUT rows, so what this invoice
  // currently takes is added back before the edited lines are subtracted:
  //     projected = availableQty + posted(this invoice) − planned(edited)
  // Below zero → inline warning on the line and a confirm on Save. Bill
  // mode never warns (non-HS lines carry no stock). Server-side the same
  // check runs after the stock sync; with Company.StockGuardHardBlock on
  // it refuses the save outright.
  const stockProjection = useMemo(() => {
    const map = new Map();
    if (billsMode) return map;
    const byId = new Map((itemTypes || []).map((it) => [it.id, it]));
    const tracked = (id) => {
      const it = byId.get(id);
      return !!(it && it.hsCode && String(it.hsCode).trim() && it.availableQty != null);
    };
    const bump = (id, field, qty) => {
      if (!id || !tracked(id)) return;
      const it = byId.get(id);
      const cur = map.get(id) || {
        name: it.name,
        onHandNow: Number(it.availableQty) || 0,
        posted: 0,
        planned: 0,
      };
      cur[field] += qty;
      map.set(id, cur);
    };
    for (const bi of originalItemsRef.current || []) {
      const adj = bi.adjustment;
      const effType = adj?.adjustedItemTypeId ?? bi.itemTypeId;
      const effQty = parseFloat(adj?.adjustedQuantity ?? bi.quantity) || 0;
      bump(effType, "posted", effQty);
    }
    for (const it of items) {
      bump(it.itemTypeId, "planned", parseFloat(it.quantity) || 0);
    }
    for (const w of map.values()) {
      w.onHand = w.onHandNow + w.posted; // on-hand as if this invoice did not exist
      w.projected = w.onHand - w.planned; // on-hand after this save
    }
    return map;
  }, [items, itemTypes, billsMode]);
  const stockNegatives = useMemo(
    () => Array.from(stockProjection.values()).filter((w) => w.projected < 0),
    [stockProjection],
  );
  const fmtQty = (n) => Number(n).toLocaleString("en-PK", { maximumFractionDigits: 4 });
  const stockWarnFor = (itemTypeId) => {
    if (effectiveReadOnly) return null;
    const w = stockProjection.get(itemTypeId);
    if (!w || w.projected >= 0) return null;
    return (
      <div
        style={styles.stockHint}
        title="This item type is HS-coded, so this quantity leaves stock. The figure is on-hand after this save."
      >
        <MdWarning size={11} style={{ verticalAlign: "-1px", marginRight: 3 }} />
        Out of stock for {w.name}: on-hand {fmtQty(w.onHand)}, this bill takes {fmtQty(w.planned)},
        leaves {fmtQty(w.projected)}
      </div>
    );
  };

  const handleSave = async (
    e,
    completeReview = !!(invoice?.fbrReviewRequired && forceItemTypeAndQty && !billsMode),
  ) => {
    e.preventDefault();
    setError("");
    if (items.length === 0) return setError("No items to save.");

    // Item Type is required on every line so the invoice can always group
    // by it (Bills + Invoices tabs alike). Guard every save path.
    const unclassified = items.filter((i) => !i.itemTypeId).length;
    if (
      unclassified > 0 &&
      !billsMode &&
      !(itemTypeAndQtyMode && forceItemTypeAndQty && !billsMode && !completeReview)
    ) {
      return setError(
        `Select an Item Type for every line — ${unclassified} line${unclassified === 1 ? "" : "s"} still missing one. ` +
          `Use "Apply same Item Type to all" to classify in bulk.`,
      );
    }

    // Soft stock warning: the operator decides. Cancel keeps the form open
    // with everything they typed. (Hard-block companies are refused by the
    // server regardless of this answer.)
    if (!billsMode && stockNegatives.length > 0) {
      const lines = stockNegatives
        .map(
          (w) =>
            `${w.name}: on-hand ${fmtQty(w.onHand)}, this bill takes ${fmtQty(w.planned)}, leaves ${fmtQty(w.projected)}`,
        )
        .join("\n");
      const ok = await confirm({
        title: "You are out of this inventory",
        message: `Saving takes stock below zero for:\n${lines}\n\nSave anyway?`,
        variant: "warning",
        confirmText: "Save anyway",
        cancelText: "Go back",
      });
      if (!ok) return;
    }

    setSaving(true);
    try {
      if (itemTypeOnlyMode) {
        // Narrow path — only re-classify lines by ItemType. Server enforces
        // the same restriction (PATCH /invoices/{id}/itemtypes route is
        // gated by invoices.manage.update.itemtype).
        await updateInvoiceItemTypes(
          invoiceId,
          items.map((i) => ({ id: i.id || 0, itemTypeId: i.itemTypeId || null })),
          invoice.groupTaxInvoiceByItemType,
        );
      } else if (itemTypeAndQtyMode) {
        // Narrow path — Item Type + Qty + UnitPrice. Same back-end
        // model (UpdateInvoiceItemTypesDto), but the .qty endpoint sets
        // allowQuantityEdit=true so the service honours qty AND price.
        // Total-preservation guard: new Σ(qty × unitPrice) must equal
        // the original Subtotal within ±2 PKR (server-side enforced).
        if (items.some((i) => (parseFloat(i.quantity) || 0) <= 0)) {
          // In the grouped view the offending line is not on screen; name the
          // group and the smallest total that works instead.
          return setError(
            (renderGrouped && zeroQtyGroupMessage(items)) || "Quantity must be greater than 0.",
          );
        }
        if (items.some((i) => (parseFloat(i.unitPrice) || 0) <= 0)) {
          return setError("Unit price must be greater than 0.");
        }
        if (!totalsMatch) {
          return setError(
            `Bill total mismatch: original Rs. ${originalSubtotal.toLocaleString("en-PK", { maximumFractionDigits: 2 })} ` +
              `vs current Rs. ${currentSubtotal.toLocaleString("en-PK", { maximumFractionDigits: 2 })} ` +
              `(diff Rs. ${subtotalDiff.toLocaleString("en-PK", { maximumFractionDigits: 2 })}). ` +
              `Adjust qty / unit price so totals match within Rs. ${NARROW_EDIT_TOLERANCE_PKR}, or use full-edit access to change the bill amount.`,
          );
        }
        // writeMode (2026-05-11): Invoice-mode saves go through the
        // dual-book overlay so the printed bill keeps its real
        // qty/price. Bill-mode saves on this narrow path (rare —
        // billsMode normally takes the full-edit branch) stay on the
        // original "write straight to InvoiceItem" semantics.
        const writeMode = forceItemTypeAndQty && !billsMode ? "adjustment" : "bill";
        await updateInvoiceItemTypesAndQty(
          invoiceId,
          items.map((i) => ({
            id: i.id || 0,
            itemTypeId: i.itemTypeId || null,
            quantity: parseFloat(i.quantity) || 0,
            unitPrice: parseFloat(i.unitPrice) || 0,
            // Present only for lines under an authoritative exact total. The
            // server re-derives the unit price from it rather than trusting the
            // one above, which is what makes the saved lines re-sum exactly.
            exactLineTotal: i.exactLineTotal != null ? Number(i.exactLineTotal) : null,
          })),
          writeMode,
          invoice.groupTaxInvoiceByItemType,
          { completeConsultantReview: completeReview, reviewVersion: invoice.fbrReviewVersion },
        );
      } else {
        // Full edit path — same validation as before.
        if (items.some((i) => !i.description?.trim()))
          return setError("All items must have a description.");
        if (items.some((i) => (parseFloat(i.quantity) || 0) <= 0)) {
          return setError(
            (renderGrouped && zeroQtyGroupMessage(items)) || "Quantity must be greater than 0.",
          );
        }
        if (items.some((i) => (parseFloat(i.unitPrice) || 0) < 0))
          return setError("Unit price cannot be negative.");

        // Re-write paymentTerms to keep the [SNxxx] tag in sync with the
        // operator's scenario choice — same convention as the create form
        // so FbrService's auto-detect routes the right scenarioId on submit.
        const cleaned = (paymentTerms || "").replace(/^\s*\[\s*SN\d{3}\s*\]\s*/i, "").trim();
        const ptToSave = scenarioCode
          ? `[${scenarioCode}] ${cleaned || chosenScenario?.description || ""}`.trim()
          : cleaned || null;

        await updateInvoice(invoiceId, {
          date: billDate || null,
          gstRate: parseFloat(gstRate),
          taxTreatment,
          // null, not 0 — only null clears the tax.
          furtherTaxRate:
            furtherTaxRate === null || furtherTaxRate === "" ? null : parseFloat(furtherTaxRate),
          withholdingTaxRate:
            withholdingTaxRate === null || withholdingTaxRate === ""
              ? null
              : parseFloat(withholdingTaxRate),
          withholdingTaxAmount:
            withholdingTaxAmount === null || withholdingTaxAmount === ""
              ? null
              : parseFloat(withholdingTaxAmount),
          groupTaxInvoiceByItemType: invoice.groupTaxInvoiceByItemType,
          paymentTerms: ptToSave,
          manualChallanNumber: isChallanLinked ? undefined : manualChallanNumber.trim(),
          ...(billsMode && !isChallanLinked ? { site: site.trim() } : {}),
          ...(billsMode && (!isChallanLinked || linkedPoChanged)
            ? { poNumber: poNumber.trim(), poDate: poNumber.trim() && poDate ? poDate : null }
            : {}),
          notes: notes.trim() || null,
          ...(billsMode ? { freightCharges: Number(freightCharges || 0) } : {}),
          documentType: documentType || null,
          paymentMode: paymentMode || null,
          // Only send clientId when it would actually change — backend
          // refuses to reassign on challan-linked bills, so omitting the
          // field on those (when locked) avoids a needless 400.
          clientId: !lockClient && clientId ? parseInt(clientId) : null,
          // null = "not mentioned", which is what an unchanged number means —
          // the server then leaves it alone.
          invoiceNumber: (() => {
            if (billNumberLock) return null;
            const parsed = Number((billNumber || "").trim());
            if (!Number.isInteger(parsed) || parsed <= 0) return null;
            return parsed === invoice?.invoiceNumber ? null : parsed;
          })(),
          items: items.map((i) => ({
            id: i.id || 0,
            deliveryItemId: i.deliveryItemId || null,
            // When ItemTypeId is set, backend re-derives HS/UOM/Sale Type from it.
            itemTypeId: i.itemTypeId || null,
            description: i.description,
            // parseFloat preserves decimals (12.5 KG, 0.0004 Carat).
            // Server-side validation rejects fractions for integer-only UOMs.
            quantity: parseFloat(i.quantity) || 0,
            uom: i.uom || "",
            unitPrice: parseFloat(i.unitPrice),
            hsCode: i.hsCode || null,
            fbrUOMId: i.fbrUOMId || null,
            saleType: i.saleType || null,
            rateId: i.rateId || null,
          })),
        });
      }
      // Uploads on this edit form attach immediately (the bill already has an
      // id), so flush is a harmless no-op — kept for pattern consistency.
      if (invoiceId) {
        try {
          await attachmentRef.current?.flush(invoiceId);
        } catch {
          /* attachments best-effort */
        }
      }
      onSaved({
        reviewCompleted: completeReview,
        reviewPending: invoice.fbrReviewRequired && !completeReview,
      });
    } catch (err) {
      setError(err.response?.data?.error || "Failed to save bill.");
    } finally {
      setSaving(false);
    }
  };

  // Backdrop click is a no-op — protects in-progress edits. Dismiss
  // via the X in the header or the Cancel button.
  return (
    <div data-admin-backdrop="" style={formStyles.backdrop}>
      <div
        data-admin-dialog=""
        style={{ ...formStyles.modal, maxWidth: `${modalSizes.xxl}px`, cursor: "default" }}
        onClick={(e) => e.stopPropagation()}
      >
        <div data-admin-header="" style={formStyles.header}>
          <h5 style={formStyles.title}>
            {readOnly
              ? billsMode
                ? "View Bill"
                : "View Invoice"
              : billsMode
                ? "Edit Bill"
                : "Edit Invoice"}{" "}
            {invoice?.fbrInvoiceNumber || `#${invoice?.invoiceNumber || ""}`}
          </h5>
          <button data-admin-close="" style={formStyles.closeButton} onClick={onClose}>
            &times;
          </button>
        </div>
        <form onSubmit={handleSave}>
          <div
            data-admin-body=""
            style={{ ...formStyles.body, maxHeight: "75vh", overflowY: "auto" }}
          >
            {loading ? (
              <div style={{ textAlign: "center", padding: "2rem", color: "var(--k-muted)" }}>
                Loading...
              </div>
            ) : !invoice ? (
              <div style={styles.errorAlert}>Bill not found.</div>
            ) : !invoice.isEditable && !readOnly ? (
              <div style={styles.errorAlert}>
                This bill is cancelled or locked for FBR submission and cannot be edited.
              </div>
            ) : (
              <>
                {error && (
                  <div ref={errRef} style={styles.errorAlert}>
                    {error}
                  </div>
                )}

                {!effectiveReadOnly &&
                  billsMode &&
                  canFullEdit &&
                  !itemTypeOnlyMode &&
                  !itemTypeAndQtyMode &&
                  invoice.isEditable &&
                  invoice.documentType === 4 &&
                  !invoice.isDemo &&
                  !invoice.supplementsInvoiceId && (
                    <div style={{ ...styles.infoBox, flexWrap: "wrap", alignItems: "center" }}>
                      <span>
                        Add or remove whole challans on this bill. Save other bill edits first.
                      </span>
                      <button
                        type="button"
                        disabled={saving}
                        className="k-btn k-btn--secondary k-btn--sm"
                        style={{ marginLeft: "auto" }}
                        onClick={async () => {
                          if (
                            await confirm({
                              title: "Manage bill challans",
                              message:
                                "This works from the saved bill. Any unsaved edits in this form will be discarded after you save challans. Continue?",
                              variant: "info",
                              confirmText: "Manage challans",
                            })
                          ) {
                            setShowChallanEditor(true);
                          }
                        }}
                      >
                        Manage challans
                      </button>
                    </div>
                  )}

                {invoice.fbrReviewRequired && (
                  <div
                    role="status"
                    style={{ ...styles.infoBox, display: "block", overflowWrap: "anywhere" }}
                  >
                    <strong>Needs consultant review — bill changed</strong>
                    <p>
                      The commercial bill is saved. Existing adjustments are preserved, but FBR
                      validation and submission are blocked.
                    </p>
                    <p>
                      {forceItemTypeAndQty && !billsMode
                        ? "Review every current item, classify new items and reconcile the adjusted total to the bill. Save progress to continue later, or Complete review when all items are checked."
                        : "Next: a tax consultant must open this bill in Invoices, check all current items and choose Complete review. Saving bill changes does not complete the review."}
                    </p>
                  </div>
                )}

                {/* Dual-book "adjustment out of date" banner (2026-07-15).
                    Shows on the Invoices tab when the delivery bill was edited
                    after this invoice was reconciled for FBR — the overlay's
                    total no longer matches the bill. Validate/Submit are
                    blocked server-side until the consultant re-adjusts here. */}
                {forceItemTypeAndQty && invoice.fbrAdjustmentStale && (
                  <div
                    style={{
                      display: "flex",
                      gap: "0.6rem",
                      alignItems: "flex-start",
                      padding: "0.8rem 1rem",
                      marginBottom: "0.85rem",
                      borderRadius: "var(--k-radius)",
                      background: "var(--k-warn-bg-3)",
                      border: "1px solid #ffcc80",
                      borderLeft: "4px solid #e65100",
                    }}
                  >
                    <MdWarning
                      size={20}
                      style={{ color: "var(--k-warn)", flexShrink: 0, marginTop: 2 }}
                    />
                    <div
                      style={{
                        fontSize: "var(--k-fs-base)",
                        color: "var(--k-ink)",
                        lineHeight: 1.55,
                      }}
                    >
                      <strong style={{ color: "var(--k-warn)" }}>
                        Bill changed since this invoice was adjusted — re-adjustment needed.
                      </strong>
                      <div style={{ marginTop: 4 }}>
                        You last filed{" "}
                        <strong>
                          Rs.{" "}
                          {Number(invoice.fbrAdjustedSubtotal ?? invoice.subtotal).toLocaleString(
                            "en-PK",
                            { maximumFractionDigits: 2 },
                          )}
                        </strong>{" "}
                        for FBR, but the delivery bill is now{" "}
                        <strong>
                          Rs.{" "}
                          {Number(invoice.subtotal).toLocaleString("en-PK", {
                            maximumFractionDigits: 2,
                          })}
                        </strong>
                        .
                      </div>
                      <div style={{ marginTop: 4 }}>
                        The rows below show <strong>your last adjusted</strong> quantities &amp;
                        unit prices; each <span style={{ color: "var(--k-warn)" }}>“bill: …”</span>{" "}
                        note shows what the bill now says. Re-adjust the grouped Qty / Unit Price so
                        the total matches the bill total (
                        <strong>
                          Rs.{" "}
                          {Number(invoice.subtotal).toLocaleString("en-PK", {
                            maximumFractionDigits: 2,
                          })}
                        </strong>{" "}
                        — see the guard below), then{" "}
                        <strong>
                          {invoice.fbrReviewRequired ? "Complete review" : "Save Adjustments"}
                        </strong>
                        . FBR <strong>Validate</strong> &amp; <strong>Submit</strong> stay blocked
                        until you do.
                      </div>
                    </div>
                  </div>
                )}

                {!readOnly && !billsMode && (
                  <div style={styles.infoBox}>
                    <MdInfo
                      size={16}
                      style={{ color: "var(--k-blue)", flexShrink: 0, marginTop: 2 }}
                    />
                    <div>
                      To add, remove or replace challans, ask an administrator to open Bills → Edit
                      → Manage challans. Review the resulting bill here before FBR submission.
                    </div>
                  </div>
                )}

                {readOnly && (
                  <div style={styles.infoBox}>
                    <MdInfo
                      size={16}
                      style={{ color: "var(--k-blue)", flexShrink: 0, marginTop: 2 }}
                    />
                    <div>
                      <b>Client:</b> {invoice.clientName} · <b>Date:</b>{" "}
                      {invoice.date ? new Date(invoice.date).toLocaleDateString() : "—"}
                      {invoice.challanNumbers?.length > 0 && (
                        <>
                          {" "}
                          · <b>DC#{invoice.challanNumbers.join(", #")}</b>
                        </>
                      )}
                      {/* PO Number / Indent / Site rolled up from linked
                          challans — same fields the bill list card now
                          shows, so the read-only view matches the card
                          and Edit form one-for-one. */}
                      {invoice.poNumber && (
                        <>
                          {" "}
                          · <b>PO:</b> {invoice.poNumber}
                        </>
                      )}
                      {invoice.indentNo && (
                        <>
                          {" "}
                          · <b>Indent:</b> {invoice.indentNo}
                        </>
                      )}
                      {invoice.site && (
                        <>
                          {" "}
                          · <b>Site:</b> {invoice.site}
                        </>
                      )}
                      {invoice.fbrStatus && (
                        <>
                          {" "}
                          · <b>FBR:</b> {invoice.fbrStatus}
                        </>
                      )}
                      {invoice.fbrIRN && (
                        <>
                          {" "}
                          · <b>IRN:</b> {invoice.fbrIRN}
                        </>
                      )}
                    </div>
                  </div>
                )}

                {/* Narrow-permission banner — describes edit rights, so hide
                    it in the read-only View (forceItemTypeAndQty is also set
                    there just to surface the adjusted invoice-mode values). */}
                {!readOnly && itemTypeOnlyMode && (
                  <div style={styles.narrowPermissionBanner}>
                    <MdInfo size={16} style={{ color: colors.warn, flexShrink: 0, marginTop: 2 }} />
                    <div>
                      <b>Item Type only</b> — your role lets you re-classify lines by picking a
                      different Item Type. Quantities, prices, dates, and other fields are read-only
                      here. Ask an administrator to make commercial bill changes on the Bills page.
                    </div>
                  </div>
                )}
                {!readOnly && itemTypeAndQtyMode && (
                  <div style={styles.narrowPermissionBanner}>
                    <MdInfo size={16} style={{ color: colors.warn, flexShrink: 0, marginTop: 2 }} />
                    <div>
                      <b>Consultant adjustment</b> — classify items and adjust quantities and unit
                      prices while keeping the total equal to the commercial bill. Dates, payment
                      terms and commercial bill details are edited by an administrator on Bills.
                    </div>
                  </div>
                )}

                {/* FBR scenario picker — pure UI filter for the Item Type
                    dropdown below. Stays editable even in itemTypeOnlyMode
                    (narrow `invoices.manage.update.itemtype` permission)
                    because picking a scenario doesn't change commercial
                    values; it only narrows which ItemType rows the operator
                    can pick from. The narrow PATCH path doesn't persist
                    paymentTerms, so the [SNxxx] tag only updates on the
                    full-edit save path. */}
                {scenarios.length > 0 && (
                  <div data-admin-form-row="" style={styles.row}>
                    <div style={{ flex: 1, minWidth: 280 }}>
                      <label style={styles.label}>
                        FBR Scenario{" "}
                        <span
                          style={{
                            fontWeight: 400,
                            color: "var(--k-muted)",
                            fontSize: "var(--k-fs-2xs)",
                          }}
                        >
                          filters items below
                        </span>
                      </label>
                      <SearchableSelect
                        items={scenarios.map((s) => ({
                          id: s.code,
                          label: `${s.code} — ${s.description || s.saleType}${s.buyerRegistrationType ? ` · ${s.buyerRegistrationType} buyer` : ""} · ${s.defaultRate}%`,
                          code: s.code,
                          saleType: s.saleType,
                        }))}
                        value={scenarioCode}
                        onChange={(code) => {
                          const value = code ? String(code) : "";
                          setScenarioCode(value);
                          const buyer = clients.find((c) => String(c.id) === String(clientId));
                          if (!lockNonItemType)
                            setFurtherTaxRate(
                              defaultFurtherTaxRate(value, buyer?.registrationType),
                            );
                        }}
                        labelKey="label"
                        searchKeys={["label", "code", "saleType"]}
                        placeholder="— auto-detect from items —"
                        disabled={lockItemType}
                        ariaLabel="FBR Scenario"
                      />
                      {chosenScenario && (
                        <div
                          style={{
                            fontSize: "var(--k-fs-2xs)",
                            color: "var(--k-muted)",
                            marginTop: "0.25rem",
                          }}
                        >
                          <b>{chosenScenario.code}</b> —{" "}
                          {chosenScenario.description || chosenScenario.saleType}. Showing only item
                          types with sale type "{chosenScenario.saleType}".
                        </div>
                      )}
                    </div>
                  </div>
                )}

                {/* Bill-level fields */}
                <BillTaxTreatmentField
                  enabled={!!invoice?.allowNonFbrBills}
                  value={taxTreatment}
                  rate={gstRate}
                  onRateChange={setGstRate}
                  disabled={readOnly || !canFullEdit}
                  onChange={(value) => {
                    setTaxTreatment(value);
                    setGstRate(value === "SRB" ? 15 : value === "NoTax" ? 0 : 18);
                    setFurtherTaxRate(null);
                  }}
                />
                <div data-admin-form-row="" style={styles.row}>
                  <div style={{ flex: 1, minWidth: 180 }}>
                    <BillNumberField
                      companyId={invoice?.companyId}
                      variant="edit"
                      number={billNumber}
                      onNumberChange={setBillNumber}
                      onValidityChange={setBillNumberOk}
                      currentNumber={invoice?.invoiceNumber}
                      lockedReason={billNumberLock}
                      disabled={saving}
                    />
                  </div>
                  <div style={{ flex: 1, minWidth: 240 }}>
                    <label style={styles.label}>
                      Buyer
                      {isChallanLinked && (
                        <span
                          style={{
                            fontWeight: 400,
                            color: "var(--k-muted)",
                            fontSize: "var(--k-fs-2xs)",
                            marginLeft: "0.4rem",
                          }}
                        >
                          locked — set by linked challan
                        </span>
                      )}
                    </label>
                    {/* Show the existing buyer as a fallback option even
                        when not in the loaded clients list (e.g. archived
                        client) so the dropdown never silently changes the
                        buyer just because of an empty options list. */}
                    <SearchableClientSelect
                      clients={[
                        ...(invoice?.clientId && !clients.some((c) => c.id === invoice.clientId)
                          ? [{ id: invoice.clientId, name: invoice.clientName }]
                          : []),
                        ...clients.map((c) => ({
                          ...c,
                          name: `${c.name} (${c.registrationType || "—"}${c.ntn ? ` · NTN ${c.ntn}` : c.cnic ? ` · CNIC ${c.cnic}` : ""})`,
                        })),
                      ]}
                      value={clientId}
                      onChange={(id) => {
                        const value = String(id);
                        setClientId(value);
                        const buyer = clients.find((c) => String(c.id) === value);
                        setFurtherTaxRate(
                          defaultFurtherTaxRate(scenarioCode, buyer?.registrationType),
                        );
                      }}
                      allowClear={false}
                      disabled={lockClient}
                      placeholder="Select buyer…"
                      ariaLabel="Buyer"
                    />
                  </div>
                  <div style={{ flex: 1, minWidth: 140 }}>
                    <label style={styles.label}>Bill Date</label>
                    <input
                      type="date"
                      style={{ ...styles.input, ...(lockNonItemType ? styles.readOnlyInput : {}) }}
                      value={billDate}
                      onChange={(e) => setBillDate(e.target.value)}
                      max={todayYmd()}
                      readOnly={lockNonItemType}
                    />
                  </div>
                  <div
                    style={{
                      display: taxTreatment !== "FBR" ? "none" : undefined,
                      flex: 1,
                      minWidth: 120,
                    }}
                  >
                    <label style={styles.label}>GST Rate (%)</label>
                    <input
                      type="number"
                      style={{ ...styles.input, ...(lockNonItemType ? styles.readOnlyInput : {}) }}
                      value={gstRate}
                      onChange={(e) => setGstRate(e.target.value)}
                      min={0}
                      max={100}
                      step={0.5}
                      readOnly={lockNonItemType}
                    />
                  </div>
                  <div style={{ flex: 1, minWidth: 140 }}>
                    <label style={styles.label}>Payment Terms</label>
                    <input
                      type="text"
                      style={{ ...styles.input, ...(lockNonItemType ? styles.readOnlyInput : {}) }}
                      value={paymentTerms}
                      onChange={(e) => setPaymentTerms(e.target.value)}
                      placeholder="Optional"
                      readOnly={lockNonItemType}
                    />
                  </div>
                  <div style={{ flex: 1, minWidth: 140 }}>
                    <label style={styles.label}>Payment Mode</label>
                    <select
                      style={{ ...styles.input, ...(lockNonItemType ? styles.readOnlyInput : {}) }}
                      value={paymentMode}
                      onChange={(e) => setPaymentMode(e.target.value)}
                      disabled={lockNonItemType}
                    >
                      <option value="">— none —</option>
                      <option>Cash</option>
                      <option>Credit</option>
                      <option>Bank Transfer</option>
                      <option>Cheque</option>
                      <option>Online</option>
                    </select>
                  </div>
                  <div style={{ flex: 1, minWidth: 140 }}>
                    <label style={styles.label}>Document Type</label>
                    <select
                      style={{ ...styles.input, ...(lockNonItemType ? styles.readOnlyInput : {}) }}
                      value={documentType}
                      onChange={(e) => setDocumentType(parseInt(e.target.value))}
                      disabled={lockNonItemType}
                    >
                      <option value={4}>Sale Invoice</option>
                      <option value={9}>Debit Note</option>
                      <option value={10}>Credit Note</option>
                    </select>
                  </div>
                </div>

                {!billsMode && originalLinesOnly && (
                  <div
                    style={{
                      fontSize: "var(--k-fs-sm)",
                      color: "var(--k-muted)",
                      marginBottom: 12,
                    }}
                  >
                    The tax invoice prints your original bill lines, one row per line. Item types
                    and codes you set here are what is filed.
                  </div>
                )}
                {!billsMode && !originalLinesOnly && (
                  <div
                    style={{
                      fontSize: "var(--k-fs-sm)",
                      color: "var(--k-muted)",
                      marginBottom: 12,
                    }}
                  >
                    Consultant groups use the item type’s tax unit. Bill and challan units stay
                    unchanged.
                    {invoice.groupTaxInvoiceByItemType
                      ? " Tax invoice printing uses grouped, adjusted items."
                      : " Tax invoice printing uses individual commercial lines and units."}
                    {" Saving adjustments keeps this print preference."}
                  </div>
                )}

                {/* Items table — no add/remove; only field edits */}
                <div ref={setLinesBox} style={styles.sectionHeadingRow}>
                  <h6 style={{ ...styles.sectionHeading, margin: 0 }}>
                    Items (
                    {renderGrouped
                      ? `${itemGroups.length} item ${itemGroups.length === 1 ? "type" : "types"} · ${items.length} lines`
                      : items.length}
                    )
                  </h6>
                  {/* Grouped ⇄ Individual lines toggle. Grouped view sums qty
                      + value per Item Type — the same shape FBR receives —
                      so the operator edits at submission granularity. Switch
                      to lines to re-classify individual rows or fine-tune a
                      single line. */}
                  {showGroupToggle && (
                    <div style={styles.viewToggle} role="group" aria-label="Item view">
                      <button
                        type="button"
                        onClick={() => setGroupedView(true)}
                        style={{
                          ...styles.viewToggleBtn,
                          ...(groupedView ? styles.viewToggleBtnActive : {}),
                        }}
                        aria-pressed={groupedView}
                        title="Group the consultant editor by Item Type; saving adjustments preserves the print layout"
                      >
                        Grouped by Item Type
                      </button>
                      <button
                        type="button"
                        onClick={() => setGroupedView(false)}
                        style={{
                          ...styles.viewToggleBtn,
                          ...(!groupedView ? styles.viewToggleBtnActive : {}),
                        }}
                        aria-pressed={!groupedView}
                        title="Show every bill line individually"
                      >
                        Individual lines
                      </button>
                      {(canFullEdit || canEditItemTypeAndQty || canEditItemType) &&
                        groupedView !== !!invoice?.groupTaxInvoiceByItemType && (
                          <button
                            type="button"
                            style={styles.viewToggleBtn}
                            disabled={saving}
                            onClick={async () => {
                              setSaving(true);
                              try {
                                await setTaxInvoiceLayout(invoiceId, groupedView);
                                setInvoice((prev) => ({
                                  ...prev,
                                  groupTaxInvoiceByItemType: groupedView,
                                }));
                                onLayoutSaved?.();
                              } catch (err) {
                                setError(
                                  err.response?.data?.error || "Could not save invoice layout.",
                                );
                              } finally {
                                setSaving(false);
                              }
                            }}
                          >
                            Save print layout
                          </button>
                        )}
                    </div>
                  )}
                  {/* "+ New Item Type" fallback — single-item bills don't
                      render the bulk-apply bar, so the button lives here
                      for that case. Multi-item bills get the button
                      inside the bulk-apply row below. Same permission
                      gate (itemtypes.manage.create). */}
                  {!lockItemType && canCreateItemType && items.length <= 1 && (
                    <button
                      type="button"
                      onClick={() => setShowAddItemType(true)}
                      className="k-btn k-btn--secondary k-btn--sm"
                      title="Add a new Item Type to your catalog without leaving this form"
                    >
                      <MdAdd size={14} /> New Item Type
                    </button>
                  )}
                </div>

                {!readOnly && !renderGrouped && (
                  <p style={styles.gridHint}>
                    Pick an <b>Item Type</b> — UOM, HS Code &amp; Sale Type auto-fill from the
                    catalog and
                    <b> cannot be edited inline</b>. To change them, pick a different Item Type or
                    edit the Item Type row on the catalog page.
                  </p>
                )}
                {!readOnly && renderGrouped && (
                  <p style={styles.gridHint}>
                    Showing one row per <b>Item Type</b> — quantity and value are summed across all
                    its lines (the same grouping sent to FBR). Editing <b>Qty</b> spreads the new
                    total across the group's lines; editing <b>Unit Price</b> sets one price for the
                    whole group. Switch to
                    <b> Individual lines</b> to re-classify or fine-tune a single line.
                    {consultantAdjustment &&
                      " The tax group quantity can be smaller than the number of commercial lines. Fractional shares allocate the group internally; the bill and challans keep their original quantities."}
                  </p>
                )}

                {/* Tax Claim Panel — Phase B (Pakistan-compliance).
                    Shows §8A aging, §8B 90% cap, IRIS-reconciled bank
                    only, per-sale qty matching, pending-not-yet-
                    claimable totals, and a carry-forward proxy. Stays
                    informational — the operator can save the bill even
                    when a row reports "no purchase on record" and
                    record the matching purchase later.
                    HIDDEN 2026-07-11 via SHOW_TAX_CLAIM_PANEL — the items
                    table follows straight after the grouped/lines toggle. */}
                {SHOW_TAX_CLAIM_PANEL && forceItemTypeAndQty && billHsAggregate.length > 0 && (
                  <TaxClaimPanel
                    summary={claimSummary}
                    loading={claimLoading}
                    period={claimPeriod}
                    onPeriodChange={setClaimPeriod}
                    onRefresh={() => setClaimRefreshTick((t) => t + 1)}
                    open={claimPanelOpen}
                    onToggle={() => setClaimPanelOpen((v) => !v)}
                    onApplyOptimization={applyOptimizationToHs}
                    onResetToOriginal={resetItemsToOriginal}
                  />
                )}

                {/* Bulk Item Type apply — saves operator the pain of picking
                    the same catalog row 20+ times. Two modes:
                      - "All rows": overwrites Item Type on every row
                      - "Empty rows only": fills only rows that don't have one
                    Available to narrow-perm users too — it's still just an
                    Item Type pick. Shown in both tabs (Item Type is required
                    on every bill); hidden only in grouped view (grouped rows
                    carry their own per-Item-Type picker). */}
                {!lockItemType && items.length > 1 && !renderGrouped && (
                  <div style={styles.bulkApplyBar}>
                    <span style={styles.bulkApplyLabel}>Apply same Item Type to:</span>
                    <select
                      value={bulkApplyMode}
                      onChange={(e) => setBulkApplyMode(e.target.value)}
                      style={{ ...styles.tableInput, maxWidth: 180 }}
                    >
                      <option value="all">All {items.length} rows</option>
                      <option value="empty">Only empty rows</option>
                    </select>
                    <div style={{ flex: "1 1 220px", maxWidth: 280 }}>
                      <SearchableItemTypeSelect
                        items={pickerItemsWithCurrent(commonItemTypeId)}
                        emptyMessage={billsMode ? NON_HS_EMPTY_MESSAGE : undefined}
                        // value derived from the rows themselves so the
                        // dropdown reflects the applied selection. When
                        // all rows share an Item Type, that one shows;
                        // when they diverge (e.g. partial apply, manual
                        // edits) the placeholder returns.
                        value={commonItemTypeId}
                        onChange={(newId, picked) => {
                          // Clearing the picker (× icon) wipes the row
                          // selection too — same behaviour as the
                          // dedicated "Clear from all" button below.
                          if (!newId) {
                            applyItemTypeToAll(null, null, bulkApplyMode);
                            return;
                          }
                          applyItemTypeToAll(parseInt(newId), picked, bulkApplyMode);
                        }}
                        placeholder={
                          bulkApplyMode === "all"
                            ? "— pick to apply to all —"
                            : "— pick to fill empty rows —"
                        }
                        style={styles.tableInput}
                      />
                    </div>
                    {/* Dedicated "Clear from all" — clears Item Type +
                        UoM + HS Code + Sale Type on every row in scope.
                        Disabled when there's nothing to clear so the
                        button doesn't pretend to be active. Important:
                        the row-level clear (× on each row's picker)
                        already wipes those fields per-row; this is the
                        same operation in bulk. */}
                    {(() => {
                      const hasAnyItemType = items.some((r) => r.itemTypeId);
                      return (
                        <button
                          type="button"
                          // Always passes mode="all" — clearing only "empty"
                          // rows is a no-op (they're already empty), so the
                          // button intent is unambiguous: wipe ItemType +
                          // HS Code + UoM + Sale Type from every row.
                          onClick={() => applyItemTypeToAll(null, null, "all")}
                          disabled={!hasAnyItemType}
                          style={{
                            ...styles.inlineAddBtn,
                            color: hasAnyItemType ? "var(--k-danger-ink)" : "#98a4b3",
                            borderColor: hasAnyItemType ? "var(--k-danger-line)" : "#dde1e6",
                            backgroundColor: hasAnyItemType ? "#fff5f5" : "#f5f7fa",
                            cursor: hasAnyItemType ? "pointer" : "not-allowed",
                          }}
                          title="Clear Item Type, HS Code, UoM, and Sale Type from every row"
                        >
                          Clear from all
                        </button>
                      );
                    })()}
                    {/* "+ New Item Type" — placed AFTER the item-type
                        picker so the operator's natural left-to-right
                        flow is "try to find it → can't → add it here". */}
                    {canCreateItemType && (
                      <button
                        type="button"
                        onClick={() => setShowAddItemType(true)}
                        className="k-btn k-btn--secondary k-btn--sm"
                        title="Add a new Item Type to your catalog without leaving this form"
                      >
                        <MdAdd size={14} /> New Item Type
                      </button>
                    )}
                  </div>
                )}

                {(isNarrow || (linesWidth != null && linesWidth - 2 < lineTableMin)) &&
                !renderGrouped ? (
                  <div style={styles.mcards}>
                    {items.map((item, idx) => {
                      const hasItemType = !!item.itemTypeId;
                      return (
                        <div key={item.id || `new-${idx}`} style={styles.mcard}>
                          <div style={styles.mcardHead}>
                            <span style={styles.mnum}>{idx + 1}</span>
                            <div style={{ flex: 1 }}>
                              {lockItemType ? (
                                <div style={styles.readOnlyText}>
                                  {item.itemTypeName || <span style={styles.muted}>—</span>}
                                </div>
                              ) : (
                                <>
                                  <SearchableItemTypeSelect
                                    items={pickerItemsWithCurrent(item.itemTypeId)}
                                    emptyMessage={billsMode ? NON_HS_EMPTY_MESSAGE : undefined}
                                    value={item.itemTypeId || ""}
                                    onChange={(newId, picked) =>
                                      updateItemType(idx, newId ? parseInt(newId) : null, picked)
                                    }
                                    placeholder="Pick item…"
                                    style={{
                                      ...styles.tableInput,
                                      ...(hasItemType ? {} : { borderColor: colors.warn }),
                                    }}
                                  />
                                  {!hasItemType && <div style={styles.requiredHint}>Required</div>}
                                  {stockWarnFor(item.itemTypeId)}
                                </>
                              )}
                            </div>
                          </div>
                          <div style={{ marginBottom: "0.4rem" }}>
                            <label style={styles.mlabel}>Description</label>
                            {lockNonItemType ? (
                              <div style={styles.readOnlyText}>
                                {item.description || <span style={styles.muted}>—</span>}
                              </div>
                            ) : (
                              <LookupAutocomplete
                                companyId={invoice?.companyId}
                                label="Description"
                                endpoint="/lookup/items"
                                value={item.description || ""}
                                onChange={(v) => updateItem(idx, "description", v)}
                                inputClassName=""
                                inputStyle={styles.tableInput}
                              />
                            )}
                          </div>
                          <div style={styles.mgrid3}>
                            <div>
                              <label style={styles.mlabel}>Qty</label>
                              <QuantityInput
                                value={item.quantity ?? 0}
                                onChange={(val) => updateItem(idx, "quantity", val)}
                                unit={item.uom}
                                units={units}
                                disabled={lockQty}
                                readOnly={lockQty}
                                style={{
                                  ...styles.tableInput,
                                  ...(lockQty ? styles.readOnlyInput : {}),
                                  textAlign: "right",
                                }}
                              />
                            </div>
                            <div>
                              <label style={styles.mlabel}>UOM</label>
                              <div style={{ ...styles.readOnlyText }} title="Comes from Item Type">
                                {item.uom || <span style={styles.muted}>—</span>}
                              </div>
                            </div>
                            <div>
                              <label style={styles.mlabel}>Unit Price</label>
                              <input
                                type="number"
                                style={{
                                  ...styles.tableInput,
                                  ...(lockPrice ? styles.readOnlyInput : {}),
                                  textAlign: "right",
                                }}
                                value={item.unitPrice ?? 0}
                                onChange={(e) => updateItem(idx, "unitPrice", e.target.value)}
                                min={0}
                                step={0.01}
                                readOnly={lockPrice}
                              />
                            </div>
                          </div>
                          {!billsMode && (
                            <div style={styles.mkv}>
                              <span style={styles.mlabel}>HS Code</span>
                              <span
                                style={{ fontFamily: "monospace", fontSize: "var(--k-fs-sm)" }}
                                title="Comes from Item Type"
                              >
                                {item.hsCode || <span style={styles.muted}>—</span>}
                              </span>
                            </div>
                          )}
                          <div style={styles.mkv}>
                            <span style={styles.mlabel}>Sale Type</span>
                            <span
                              style={{ fontSize: "var(--k-fs-xs)" }}
                              title="Comes from Item Type"
                            >
                              {item.saleType || <span style={styles.muted}>—</span>}
                            </span>
                          </div>
                          <div style={styles.mamt}>
                            <span>Line Total</span>
                            <b>Rs. {(parseFloat(item.lineTotal) || 0).toLocaleString()}</b>
                          </div>
                        </div>
                      );
                    })}
                  </div>
                ) : (
                  <div data-admin-table-region="" style={styles.tableWrap}>
                    <table style={{ ...styles.table, minWidth: lineTableMin }}>
                      <thead>
                        <tr style={styles.thead}>
                          {/* Item Type is now required on every bill (both
                            tabs) so the invoice can always group by it —
                            shown in Bills mode too, not just Invoices. */}
                          <th style={{ ...styles.th, width: 170, minWidth: 170 }}>
                            Item Type (FBR)
                          </th>
                          <th style={{ ...styles.th, minWidth: 140 }}>Description</th>
                          <th style={{ ...styles.th, width: 100, minWidth: 100 }}>Qty</th>
                          <th style={{ ...styles.th, width: 96, minWidth: 96 }}>UOM</th>
                          <th style={{ ...styles.th, width: 190, minWidth: 190 }}>Unit Price</th>
                          <th style={{ ...styles.th, width: 100, minWidth: 100 }}>Line Total</th>
                          {/* HS Code is FBR data — only relevant on the Invoices
                            tab. Bills mode is pre-FBR data entry, so hide it. */}
                          {!billsMode && (
                            <th style={{ ...styles.th, width: 90, minWidth: 90 }}>HS Code</th>
                          )}
                          <th style={{ ...styles.th, minWidth: 130 }}>Sale Type</th>
                        </tr>
                      </thead>
                      <tbody>
                        {/* Grouped rows — one per Item Type, qty + value
                          summed across its lines. Mirrors the FBR payload.
                          Editing qty/price distributes back into the
                          underlying items[] (see setGroupQty /
                          setGroupUnitPrice); Save reads items[] as always. */}
                        {renderGrouped &&
                          itemGroups.map((group) => {
                            const multi = group.lineIndices.length > 1;
                            const exactRaw = exactTotals[group.key];
                            const exactActive = exactRaw != null;
                            const exactNum = Number(exactRaw);
                            const exactValid =
                              exactActive && Number.isFinite(exactNum) && exactNum > 0;
                            const wholeQty = Math.round(group.totalQty || 0);
                            return (
                              <Fragment key={group.key}>
                                <tr style={multi ? styles.groupedRow : undefined}>
                                  <td style={styles.td}>
                                    {lockItemType ? (
                                      <div style={styles.readOnlyText}>
                                        {group.itemTypeName || <span style={styles.muted}>—</span>}
                                      </div>
                                    ) : (
                                      <SearchableItemTypeSelect
                                        items={pickerItemsWithCurrent(group.itemTypeId)}
                                        emptyMessage={billsMode ? NON_HS_EMPTY_MESSAGE : undefined}
                                        value={group.itemTypeId || ""}
                                        onChange={(newId, picked) =>
                                          updateGroupItemType(
                                            group,
                                            newId ? parseInt(newId) : null,
                                            picked,
                                          )
                                        }
                                        placeholder="Pick item…"
                                        style={styles.tableInput}
                                      />
                                    )}
                                    {stockWarnFor(group.itemTypeId)}
                                  </td>
                                  <td style={styles.td}>
                                    <div style={styles.readOnlyText}>
                                      {group.itemTypeName || group.description || (
                                        <span style={styles.muted}>—</span>
                                      )}
                                    </div>
                                    {multi && (
                                      <div style={styles.groupMeta}>
                                        grouped from {group.lineIndices.length} lines
                                      </div>
                                    )}
                                  </td>
                                  <td style={styles.td}>
                                    {/* Summed quantity for the whole Item Type.
                                  Editing redistributes across the group's
                                  lines (integer-aware) — see setGroupQty. */}
                                    <QuantityInput
                                      value={group.totalQty}
                                      onChange={(val) =>
                                        exactTotals[group.key] != null
                                          ? setGroupExactQty(group, val)
                                          : setGroupQty(group, val)
                                      }
                                      unit={group.uom}
                                      units={units}
                                      disabled={lockQty}
                                      readOnly={lockQty}
                                      integerOnly={!groupAllowsDecimal(group)}
                                      style={{
                                        ...styles.tableInput,
                                        ...(lockQty ? styles.readOnlyInput : {}),
                                        textAlign: "right",
                                      }}
                                    />
                                    {invoice?.fbrAdjustmentStale &&
                                      Math.abs(group.billQty - group.totalQty) > 0.0001 && (
                                        <div
                                          style={{
                                            ...styles.groupMeta,
                                            color: "var(--k-warn)",
                                            textAlign: "right",
                                          }}
                                          title="The bill changed after you adjusted this invoice. This field shows the qty you last filed; the bill now shows this qty. Re-adjust so the total matches the bill."
                                        >
                                          bill: {group.billQty.toLocaleString()}
                                        </div>
                                      )}
                                    {/* Fewer units than lines: the spread has left a
                                  line at zero, which Save (and the server)
                                  refuse. Say so here, next to the number that
                                  caused it, rather than only at Save. */}
                                    {!lockQty &&
                                      multi &&
                                      group.lineIndices.some(
                                        (i) => (parseFloat(items[i]?.quantity) || 0) <= 0,
                                      ) && (
                                        <div
                                          style={{
                                            ...styles.groupMeta,
                                            color: "var(--k-danger)",
                                            textAlign: "right",
                                          }}
                                          title={
                                            consultantAdjustment
                                              ? "Enter a positive tax group quantity."
                                              : `This row is ${group.lineIndices.length} bill lines; every line needs at least one whole unit.`
                                          }
                                        >
                                          {consultantAdjustment
                                            ? "Enter a positive group quantity"
                                            : `needs at least ${group.lineIndices.length} — one per line`}
                                        </div>
                                      )}
                                  </td>
                                  <td
                                    style={{ ...styles.td, ...styles.readOnlyCell }}
                                    title="Comes from Item Type"
                                  >
                                    {group.uom || <span style={styles.muted}>—</span>}
                                  </td>
                                  <td style={styles.td}>
                                    {/* Weighted-average unit price. Editing sets a
                                  single price across every line in the group. */}
                                    <input
                                      type="number"
                                      style={{
                                        ...styles.tableInput,
                                        ...(lockPrice || exactTotals[group.key] != null
                                          ? styles.readOnlyInput
                                          : {}),
                                        textAlign: "right",
                                        minWidth: 150,
                                        fontVariantNumeric: "tabular-nums",
                                      }}
                                      value={group.unitPrice}
                                      onChange={(e) => setGroupUnitPrice(group, e.target.value)}
                                      min={0}
                                      // "any" rather than 0.01: the step attribute is a
                                      // validation constraint too, so 0.01 makes a
                                      // 12dp rate read as invalid in the browser.
                                      step="any"
                                      readOnly={lockPrice || exactTotals[group.key] != null}
                                      title={`${group.unitPrice} — up to 12 decimal places`}
                                    />
                                    {invoice?.fbrAdjustmentStale &&
                                      Math.abs(group.billUnitPrice - group.unitPrice) > 0.005 && (
                                        <div
                                          style={{
                                            ...styles.groupMeta,
                                            color: "var(--k-warn)",
                                            textAlign: "right",
                                          }}
                                          title="Unit price on the current bill. The bill changed after you adjusted this invoice — re-adjust so the group total matches the bill."
                                        >
                                          bill: {group.billUnitPrice.toLocaleString()}
                                        </div>
                                      )}
                                    {!lockPrice && (
                                      <div
                                        style={styles.priceMeta}
                                        title="Weighted average across the grouped lines. Editing sets one price for the whole group. Up to 12 decimal places."
                                      >
                                        {multi ? `avg · all ${group.lineIndices.length} · ` : ""}max
                                        12 dp
                                      </div>
                                    )}
                                  </td>
                                  <td
                                    style={{
                                      ...styles.td,
                                      fontWeight: 600,
                                      color: "var(--k-ink)",
                                      textAlign: "right",
                                    }}
                                  >
                                    {(Math.round(group.totalValue * 100) / 100).toLocaleString()}
                                  </td>
                                  <td
                                    style={{
                                      ...styles.td,
                                      ...styles.readOnlyCell,
                                      fontFamily: "monospace",
                                    }}
                                    title="Comes from Item Type"
                                  >
                                    {group.hsCode || <span style={styles.muted}>—</span>}
                                  </td>
                                  <td
                                    style={{
                                      ...styles.td,
                                      ...styles.readOnlyCell,
                                      fontSize: "var(--k-fs-2xs)",
                                    }}
                                    title="Comes from Item Type"
                                  >
                                    {group.saleType || <span style={styles.muted}>—</span>}
                                  </td>
                                </tr>
                                {/* Adjustment method — only where the operator may
                              actually edit qty/price (the Invoices-tab narrow
                              edit). Read-only views render nothing extra. */}
                                {showTotalsGuard && !lockQty && (
                                  <tr style={styles.adjustRow}>
                                    <td colSpan={8} style={styles.adjustCell}>
                                      <div style={styles.adjustWrap}>
                                        <span style={styles.adjustLabel}>Adjustment method</span>
                                        <div
                                          style={styles.segmented}
                                          role="group"
                                          aria-label="Adjustment method"
                                        >
                                          <button
                                            type="button"
                                            onClick={() => clearGroupExactTotal(group)}
                                            aria-pressed={!exactActive}
                                            style={{
                                              ...styles.segBtn,
                                              ...(!exactActive ? styles.segBtnOn : {}),
                                            }}
                                          >
                                            Qty &amp; Unit Price
                                          </button>
                                          <button
                                            type="button"
                                            onClick={() =>
                                              setGroupExactTotal(
                                                group,
                                                String(Number(group.totalValue || 0).toFixed(2)),
                                              )
                                            }
                                            aria-pressed={exactActive}
                                            style={{
                                              ...styles.segBtn,
                                              ...(exactActive ? styles.segBtnOn : {}),
                                            }}
                                          >
                                            Exact Line Total
                                          </button>
                                        </div>

                                        {exactActive && (
                                          <div style={styles.exactBox}>
                                            <label
                                              style={styles.exactLabel}
                                              htmlFor={`exact-${group.key}`}
                                            >
                                              Exact Line Total (before GST)
                                            </label>
                                            <div
                                              style={{
                                                display: "flex",
                                                alignItems: "center",
                                                gap: "0.4rem",
                                                flexWrap: "wrap",
                                              }}
                                            >
                                              <span style={styles.muted}>Rs.</span>
                                              <input
                                                id={`exact-${group.key}`}
                                                type="number"
                                                min={0}
                                                step="0.01"
                                                value={exactRaw}
                                                onChange={(e) =>
                                                  setGroupExactTotal(group, e.target.value)
                                                }
                                                style={{
                                                  ...styles.tableInput,
                                                  minWidth: 170,
                                                  textAlign: "right",
                                                  fontVariantNumeric: "tabular-nums",
                                                }}
                                              />
                                              <button
                                                type="button"
                                                onClick={() => clearGroupExactTotal(group)}
                                                style={styles.clearExactBtn}
                                              >
                                                Clear Exact Total
                                              </button>
                                            </div>
                                            <div style={styles.groupMeta}>
                                              Enter the exact subtotal this grouped item must equal,
                                              and the Qty above. The unit price is calculated
                                              automatically.
                                            </div>
                                            {exactValid && wholeQty > 0 && (
                                              <div style={styles.exactDerived}>
                                                Qty {wholeQty.toLocaleString("en-PK")} → calculated
                                                unit price{" "}
                                                <strong style={{ fontFamily: "monospace" }}>
                                                  {Number((exactNum / wholeQty).toFixed(12))}
                                                </strong>
                                                <div style={styles.groupMeta}>
                                                  Enter the total and the quantity; the unit price
                                                  is calculated and locked
                                                  {multi &&
                                                    `, and the total is split across the group's ${group.lineIndices.length} lines so they re-sum to it exactly`}
                                                  .
                                                </div>
                                              </div>
                                            )}
                                            {exactActive && !exactValid && (
                                              <div
                                                style={{
                                                  ...styles.groupMeta,
                                                  color: "var(--k-danger)",
                                                }}
                                              >
                                                ✗ Enter an amount greater than zero.
                                              </div>
                                            )}
                                          </div>
                                        )}
                                      </div>
                                    </td>
                                  </tr>
                                )}
                              </Fragment>
                            );
                          })}
                        {!renderGrouped &&
                          items.map((item, idx) => {
                            const hasItemType = !!item.itemTypeId;
                            return (
                              <tr key={item.id || `new-${idx}`}>
                                <td style={styles.td}>
                                  {lockItemType ? (
                                    <div style={styles.readOnlyText}>
                                      {item.itemTypeName || <span style={styles.muted}>—</span>}
                                    </div>
                                  ) : (
                                    <>
                                      <SearchableItemTypeSelect
                                        items={pickerItemsWithCurrent(item.itemTypeId)}
                                        emptyMessage={billsMode ? NON_HS_EMPTY_MESSAGE : undefined}
                                        value={item.itemTypeId || ""}
                                        onChange={(newId, picked) =>
                                          updateItemType(
                                            idx,
                                            newId ? parseInt(newId) : null,
                                            picked,
                                          )
                                        }
                                        placeholder="Pick item…"
                                        style={{
                                          ...styles.tableInput,
                                          ...(hasItemType ? {} : { borderColor: colors.warn }),
                                        }}
                                      />
                                      {!hasItemType && (
                                        <div style={styles.requiredHint}>Required</div>
                                      )}
                                      {stockWarnFor(item.itemTypeId)}
                                    </>
                                  )}
                                </td>
                                <td style={styles.td}>
                                  {lockNonItemType ? (
                                    <div style={styles.readOnlyText}>
                                      {item.description || <span style={styles.muted}>—</span>}
                                    </div>
                                  ) : (
                                    <LookupAutocomplete
                                      companyId={invoice?.companyId}
                                      label="Description"
                                      endpoint="/lookup/items"
                                      value={item.description || ""}
                                      onChange={(v) => updateItem(idx, "description", v)}
                                      inputClassName=""
                                      inputStyle={styles.tableInput}
                                    />
                                  )}
                                </td>
                                <td style={styles.td}>
                                  {/* Uses lockQty (not lockNonItemType) so the
                                  ItemType+Qty narrow mode keeps this cell
                                  editable while everything else stays locked. */}
                                  <QuantityInput
                                    value={item.quantity ?? 0}
                                    onChange={(val) => updateItem(idx, "quantity", val)}
                                    unit={item.uom}
                                    units={units}
                                    disabled={lockQty}
                                    readOnly={lockQty}
                                    style={{
                                      ...styles.tableInput,
                                      ...(lockQty ? styles.readOnlyInput : {}),
                                      textAlign: "right",
                                    }}
                                  />
                                </td>
                                <td
                                  style={{ ...styles.td, ...styles.readOnlyCell }}
                                  title="Comes from Item Type"
                                >
                                  {item.uom || <span style={styles.muted}>—</span>}
                                </td>
                                <td style={styles.td}>
                                  <input
                                    type="number"
                                    style={{
                                      ...styles.tableInput,
                                      ...(lockPrice ? styles.readOnlyInput : {}),
                                      textAlign: "right",
                                    }}
                                    value={item.unitPrice ?? 0}
                                    onChange={(e) => updateItem(idx, "unitPrice", e.target.value)}
                                    min={0}
                                    step={0.01}
                                    readOnly={lockPrice}
                                  />
                                </td>
                                <td
                                  style={{
                                    ...styles.td,
                                    fontWeight: 600,
                                    color: "var(--k-ink)",
                                    textAlign: "right",
                                  }}
                                >
                                  {(parseFloat(item.lineTotal) || 0).toLocaleString()}
                                </td>
                                {!billsMode && (
                                  <td
                                    style={{
                                      ...styles.td,
                                      ...styles.readOnlyCell,
                                      fontFamily: "monospace",
                                    }}
                                    title="Comes from Item Type"
                                  >
                                    {item.hsCode || <span style={styles.muted}>—</span>}
                                  </td>
                                )}
                                <td
                                  style={{
                                    ...styles.td,
                                    ...styles.readOnlyCell,
                                    fontSize: "var(--k-fs-2xs)",
                                  }}
                                  title="Comes from Item Type"
                                >
                                  {item.saleType || <span style={styles.muted}>—</span>}
                                </td>
                              </tr>
                            );
                          })}
                      </tbody>
                    </table>
                  </div>
                )}

                {!effectiveReadOnly && showTotalsGuard && (
                  <div
                    style={{
                      ...styles.totalsBox,
                      background: totalsMatch ? "var(--k-success-bg)" : "var(--k-warn-bg-3)",
                      borderColor: totalsMatch ? "var(--k-success-line)" : "var(--k-warn-line)",
                      borderLeft: `4px solid ${totalsMatch ? "var(--k-success)" : "var(--k-warn)"}`,
                      marginTop: "0.6rem",
                    }}
                  >
                    <div
                      style={{
                        fontSize: "var(--k-fs-xs)",
                        color: "var(--k-muted)",
                        marginBottom: "0.4rem",
                        fontWeight: 600,
                      }}
                    >
                      Total-preservation guard
                      <span
                        style={{
                          color: "var(--k-muted)",
                          fontWeight: 400,
                          marginLeft: "0.4rem",
                        }}
                      >
                        — qty / price edits must keep the bill total within ±Rs.{" "}
                        {NARROW_EDIT_TOLERANCE_PKR} of the original
                      </span>
                    </div>
                    <div style={styles.totalsRow}>
                      <span>
                        Original Bill Total <span style={styles.muted}>(before GST)</span>:
                      </span>
                      <strong>
                        Rs. {originalSubtotal.toLocaleString("en-PK", { maximumFractionDigits: 2 })}
                      </strong>
                    </div>
                    <div style={styles.totalsRow}>
                      <span>
                        Adjusted Invoice Total <span style={styles.muted}>(before GST)</span>:
                      </span>
                      <strong>
                        Rs. {currentSubtotal.toLocaleString("en-PK", { maximumFractionDigits: 2 })}
                      </strong>
                    </div>
                    {/* Spelled out because "Line Total" and "Invoice Total" are
                        different numbers, and entering a GST-inclusive figure
                        into a before-GST field would tax it a second time. */}
                    <div
                      style={{
                        ...styles.totalsRow,
                        fontSize: "var(--k-fs-xs)",
                        color: "var(--k-muted)",
                      }}
                    >
                      <span>
                        with{" "}
                        {taxTreatment === "SRB"
                          ? "SRB sales tax"
                          : taxTreatment === "NoTax"
                            ? "Tax"
                            : "GST"}{" "}
                        ({gstRate}%) this bill comes to:
                      </span>
                      <span>
                        Rs.{" "}
                        {(
                          currentSubtotal +
                          Math.round(currentSubtotal * (Number(gstRate) || 0)) / 100
                        ).toLocaleString("en-PK", { maximumFractionDigits: 2 })}
                      </span>
                    </div>
                    <div
                      style={{
                        ...styles.totalsRow,
                        borderTop: `1px dashed var(--k-line)`,
                        paddingTop: "0.4rem",
                        marginTop: "0.4rem",
                      }}
                    >
                      <span style={{ fontWeight: 700 }}>Difference:</span>
                      <strong
                        style={{
                          fontSize: "var(--k-fs-md)",
                          color: totalsMatch ? "var(--k-success)" : "var(--k-danger-ink)",
                        }}
                      >
                        {totalsMatch ? "✓ " : "✗ "}
                        Rs.{" "}
                        {Math.abs(subtotalDiff) < 0.005
                          ? "0.00"
                          : subtotalDiff.toLocaleString("en-PK", { maximumFractionDigits: 2 })}
                        {totalsExact
                          ? " — Exact match"
                          : totalsMatch
                            ? " (within tolerance — Save enabled)"
                            : ` (exceeds Rs. ${NARROW_EDIT_TOLERANCE_PKR} tolerance — Save blocked)`}
                      </strong>
                    </div>
                  </div>
                )}

                {billsMode && invoice?.poVariesByChallan && (
                  <p style={{ margin: "1rem 0", color: "var(--k-muted)" }}>
                    <b>PO:</b> {invoice.poNumber}. The challans on this bill do not all have the
                    same PO. Change it on each challan: Challans → Edit delivery, PO & bill.
                  </p>
                )}
                {billsMode && !invoice?.poVariesByChallan && (
                  <div
                    style={{
                      marginTop: "1rem",
                      display: "grid",
                      gridTemplateColumns: "repeat(auto-fit, minmax(min(200px, 100%), 1fr))",
                      gap: "0 1rem",
                    }}
                  >
                    <div style={{ ...formStyles.formGroup, minWidth: 0 }}>
                      <label style={formStyles.label}>PO Number (optional)</label>
                      <input
                        type="text"
                        maxLength={100}
                        value={poNumber}
                        onChange={(e) => setPoNumber(e.target.value)}
                        readOnly={lockNonItemType || !invoice?.isEditable}
                        style={{ ...formStyles.input, width: "100%", boxSizing: "border-box" }}
                      />
                    </div>
                    <div style={{ ...formStyles.formGroup, minWidth: 0 }}>
                      <label style={formStyles.label}>PO Date</label>
                      <input
                        type="date"
                        value={poDate}
                        onChange={(e) => setPoDate(e.target.value)}
                        readOnly={lockNonItemType || !invoice?.isEditable}
                        disabled={!poNumber.trim()}
                        style={{ ...formStyles.input, width: "100%", boxSizing: "border-box" }}
                      />
                    </div>
                    {!isChallanLinked && (
                      <>
                        <SiteField
                          value={site}
                          onChange={setSite}
                          clientSites={clients.find((c) => String(c.id) === String(clientId))?.site}
                          readOnly={lockNonItemType || !invoice?.isEditable}
                          label="Site / Department"
                        />
                        <ManualChallanNumberField
                          value={manualChallanNumber}
                          onChange={setManualChallanNumber}
                          readOnly={lockNonItemType || !invoice?.isEditable}
                        />
                      </>
                    )}
                  </div>
                )}
                {billsMode && (
                  <FreightChargesField
                    value={freightCharges}
                    onChange={setFreightCharges}
                    disabled={lockNonItemType || !invoice?.isEditable}
                  />
                )}

                {/* Totals */}
                <div style={styles.totalsBox}>
                  <div style={styles.totalsRow}>
                    <span>Subtotal:</span>
                    <strong>Rs. {subtotal.toLocaleString()}</strong>
                  </div>
                  <div style={styles.totalsRow}>
                    <span>
                      {taxTreatment === "SRB"
                        ? "SRB sales tax"
                        : taxTreatment === "NoTax"
                          ? "Tax"
                          : "GST"}{" "}
                      ({gstRate}%):
                    </span>
                    <strong>Rs. {gstAmount.toLocaleString()}</strong>
                  </div>
                  {billsMode && Number(freightCharges) > 0 && (
                    <div style={styles.totalsRow}>
                      <span>Freight / cartage:</span>
                      <strong>
                        Rs.{" "}
                        {Number(freightCharges).toLocaleString(undefined, {
                          minimumFractionDigits: 2,
                          maximumFractionDigits: 2,
                        })}
                      </strong>
                    </div>
                  )}
                  {!(furtherTaxAmount > 0) &&
                    taxTreatment === "FBR" &&
                    isUnregisteredBuyer(
                      clients.find((c) => String(c.id) === String(clientId))?.registrationType,
                    ) && (
                      <div
                        style={styles.totalsRow}
                        title="This buyer is unregistered and the bill charges no further tax."
                      >
                        <span>Further tax (0%):</span>
                        <span>None charged · FBR is sent 0</span>
                      </div>
                    )}
                  {furtherTaxAmount > 0 && (
                    <div style={styles.totalsRow}>
                      <span>Further tax ({furtherTaxRate}%):</span>
                      <strong>Rs. {furtherTaxAmount.toLocaleString()}</strong>
                    </div>
                  )}
                  <div
                    style={{
                      ...styles.totalsRow,
                      borderTop: `1px solid var(--k-line)`,
                      paddingTop: "0.5rem",
                      marginTop: "0.5rem",
                    }}
                  >
                    <span style={{ fontWeight: 700 }}>Grand Total:</span>
                    <strong style={{ fontSize: "var(--k-fs-lg)", color: "var(--k-blue)" }}>
                      Rs.{" "}
                      {(
                        grandTotal + (billsMode ? Number(freightCharges || 0) : 0)
                      ).toLocaleString()}
                    </strong>
                  </div>
                  {(!billsMode || lockNonItemType || effectiveReadOnly) &&
                    Number(invoice?.withholdingTaxAmount) > 0 && (
                      <>
                        <div style={styles.totalsRow}>
                          <span>
                            Less withholding tax
                            {invoice.withholdingTaxRate != null
                              ? ` (${invoice.withholdingTaxRate}%)`
                              : " (fixed amount)"}
                            :
                          </span>
                          <strong>
                            − Rs.{" "}
                            {Number(invoice.withholdingTaxAmount).toLocaleString("en-PK", {
                              minimumFractionDigits: 2,
                              maximumFractionDigits: 2,
                            })}
                          </strong>
                        </div>
                        <div style={styles.totalsRow}>
                          <span>Collectible:</span>
                          <strong>
                            Rs.{" "}
                            {Number(invoice.collectible).toLocaleString("en-PK", {
                              minimumFractionDigits: 2,
                              maximumFractionDigits: 2,
                            })}
                          </strong>
                        </div>
                        {Number(invoice.amountPaid) > 0 && (
                          <div style={styles.totalsRow}>
                            <span>Paid:</span>
                            <strong>
                              Rs.{" "}
                              {Number(invoice.amountPaid).toLocaleString("en-PK", {
                                minimumFractionDigits: 2,
                                maximumFractionDigits: 2,
                              })}
                            </strong>
                          </div>
                        )}
                        <div
                          style={{ ...styles.totalsRow, fontWeight: 700, color: "var(--k-blue)" }}
                        >
                          <span>Balance due:</span>
                          <strong>
                            Rs.{" "}
                            {Number(invoice.balanceDue).toLocaleString("en-PK", {
                              minimumFractionDigits: 2,
                              maximumFractionDigits: 2,
                            })}
                          </strong>
                        </div>
                      </>
                    )}
                </div>

                {/* Only in the full bill edit. The Invoices-tab narrow edit
                    re-classifies and re-prices lines under a total-preservation
                    guard; letting it change WHICH taxes a filed bill carried
                    would defeat that guard entirely. */}
                {billsMode && !lockNonItemType && (
                  <DocumentTaxFields
                    subtotal={subtotal}
                    freightCharges={Number(freightCharges || 0)}
                    gstAmount={gstAmount}
                    furtherTaxRate={taxTreatment === "FBR" ? furtherTaxRate : undefined}
                    onFurtherTaxRateChange={setFurtherTaxRate}
                    withholdingTaxRate={withholdingTaxRate}
                    withholdingTaxAmount={withholdingTaxAmount}
                    onWithholdingChange={({ rate, amount }) => {
                      setWithholdingTaxRate(rate);
                      setWithholdingTaxAmount(amount);
                    }}
                  />
                )}

                {/* Total-preservation guard — only shown in itemType+qty
                    (+price) mode. Lets the operator see in real time
                    whether their qty/price edits balance back to the
                    original subtotal. Save is blocked until they do. */}
                {!effectiveReadOnly && !billsMode && stockNegatives.length > 0 && (
                  <div
                    style={{
                      ...styles.totalsBox,
                      background: "var(--k-warn-bg-3)",
                      borderColor: "var(--k-warn-line)",
                      borderLeft: "4px solid #e65100",
                      marginTop: "0.6rem",
                    }}
                  >
                    <div
                      style={{
                        fontSize: "var(--k-fs-xs)",
                        color: "var(--k-danger)",
                        marginBottom: "0.4rem",
                        fontWeight: 700,
                        display: "flex",
                        alignItems: "center",
                        gap: "0.35rem",
                      }}
                    >
                      <MdWarning size={16} /> Stock warning — this save takes inventory below zero
                    </div>
                    {stockNegatives.map((w) => (
                      <div key={w.name} style={styles.totalsRow}>
                        <span>{w.name}</span>
                        <strong style={{ color: "var(--k-danger)" }}>
                          on-hand {fmtQty(w.onHand)} − {fmtQty(w.planned)} = {fmtQty(w.projected)}
                        </strong>
                      </div>
                    ))}
                    <div
                      style={{
                        fontSize: "var(--k-fs-xs)",
                        color: "var(--k-muted)",
                        marginTop: "0.35rem",
                      }}
                    >
                      You will be asked to confirm on Save. Companies with the hard stock guard on
                      cannot save this at all.
                    </div>
                  </div>
                )}

                {!effectiveReadOnly && invoice?.fbrStatus === "Validated" && (
                  <div style={styles.warnNote}>
                    ⓘ Editing this bill will clear its FBR validation status. You'll need to
                    re-validate before submitting to FBR.
                  </div>
                )}

                <DocumentNotesEditor
                  value={notes}
                  onChange={setNotes}
                  readOnly={effectiveReadOnly}
                />
                <div style={{ marginTop: "1rem" }}>
                  <AttachmentManager
                    ref={attachmentRef}
                    companyId={invoice.companyId}
                    entityType="Invoice"
                    entityId={invoiceId}
                    mode={effectiveReadOnly ? "view" : "edit"}
                  />
                </div>
              </>
            )}
          </div>
          <div data-admin-footer="" style={formStyles.footer}>
            <button
              data-admin-close=""
              type="button"
              style={{ ...formStyles.button, ...formStyles.cancel }}
              onClick={onClose}
            >
              {readOnly ? "Close" : "Cancel"}
            </button>
            {/* Send back for re-adjustment — Invoice tab only, only while the
                bill is still classifiable (an overlay exists and it is NOT yet
                submitted to FBR). Reverts the FBR overlay + stock so the bill
                returns to the Tax Sheet worklist. Two-step inline confirm
                because it removes classification and moves inventory. */}
            {!readOnly &&
              forceItemTypeAndQty &&
              anyOverlay &&
              canEditItemTypeAndQty &&
              invoice?.fbrStatus !== "Submitted" &&
              invoice?.fbrStatus !== "Submitting" &&
              invoice?.fbrStatus !== "Uncertain" &&
              (confirmingSendBack ? (
                <span
                  style={{ display: "inline-flex", gap: 6, alignItems: "center", flexWrap: "wrap" }}
                >
                  <span
                    style={{ fontSize: "var(--k-fs-xs)", color: "var(--k-warn)", fontWeight: 600 }}
                  >
                    Remove FBR classification &amp; revert stock?
                  </span>
                  <button
                    type="button"
                    disabled={saving}
                    onClick={handleSendBackForReadjustment}
                    style={{
                      ...formStyles.button,
                      backgroundColor: "var(--k-warn)",
                      color: "#fff",
                      opacity: saving ? 0.5 : 1,
                    }}
                  >
                    {saving ? "Sending…" : "Confirm"}
                  </button>
                  <button
                    type="button"
                    disabled={saving}
                    onClick={() => setConfirmingSendBack(false)}
                    style={{ ...formStyles.button, ...formStyles.cancel }}
                  >
                    No
                  </button>
                </span>
              ) : (
                <button
                  type="button"
                  disabled={saving}
                  onClick={() => setConfirmingSendBack(true)}
                  style={{
                    ...formStyles.button,
                    backgroundColor: "var(--k-warn-bg)",
                    color: "var(--k-warn)",
                    border: "1px solid #ffcc80",
                  }}
                  title="Remove the FBR classification (item type / HS) and revert its stock, sending this bill back to the Tax Sheet so the consultant can re-adjust it."
                >
                  ↩ Send back for re-adjustment
                </button>
              ))}
            {!readOnly &&
              invoice?.isEditable &&
              (canFullEdit || canEditItemTypeAndQty || canEditItemType) &&
              (() => {
                // In itemType+qty(+price) mode, block save when totals
                // drift past the tolerance. Tooltip explains the gap.
                const blockedByTotals = showTotalsGuard && !totalsMatch;
                const disabled = saving || blockedByTotals || !billNumberOk;
                return (
                  <>
                    {invoice.fbrReviewRequired && forceItemTypeAndQty && !billsMode && (
                      <button
                        type="button"
                        disabled={saving || blockedByTotals}
                        style={{ ...formStyles.button, ...formStyles.cancel }}
                        onClick={(e) => handleSave(e, false)}
                      >
                        Save progress
                      </button>
                    )}
                    <button
                      type="submit"
                      style={{
                        ...formStyles.button,
                        ...formStyles.submit,
                        opacity: disabled ? 0.5 : 1,
                        cursor: disabled ? "not-allowed" : "pointer",
                      }}
                      disabled={disabled}
                      title={
                        !billNumberOk
                          ? "Enter a bill number that isn't already in use."
                          : blockedByTotals
                            ? `Bill total mismatch: Rs. ${Math.abs(subtotalDiff).toLocaleString("en-PK", { maximumFractionDigits: 2 })} off (tolerance Rs. ${NARROW_EDIT_TOLERANCE_PKR}). Adjust qty / unit price to balance.`
                            : ""
                      }
                    >
                      {saving
                        ? "Saving..."
                        : itemTypeOnlyMode
                          ? "Save Item Types"
                          : itemTypeAndQtyMode
                            ? invoice.fbrReviewRequired && !billsMode
                              ? "Complete review"
                              : "Save Adjustments"
                            : "Save Changes"}
                    </button>
                  </>
                );
              })()}
          </div>
        </form>
      </div>

      {/* Inline Add Item Type modal — shared ItemTypeForm. Inherits
          the bill's scenario so Sale Type is locked and the HS-code
          typeahead filters by it. After save, the new item type is
          appended to the dropdown so the operator can immediately
          pick it for a row. */}
      {showAddItemType && (
        <ItemTypeForm
          companyId={invoice?.companyId}
          scenarioCode={chosenScenario?.code}
          scenarioSaleType={chosenScenario?.saleType}
          onClose={() => setShowAddItemType(false)}
          onSaved={(created) => onItemTypeCreated(created)}
        />
      )}
      {showChallanEditor && (
        <BillChallansEditor
          canAttachToOrder={has("challans.manage.update")}
          invoice={invoice}
          onClose={() => setShowChallanEditor(false)}
          onSaved={(updated) => {
            setShowChallanEditor(false);
            setLoading(true);
            setExactTotals({});
            clearedExactKeys.current.clear();
            setReloadVersion((v) => v + 1);
            onLayoutSaved?.(updated);
          }}
        />
      )}
    </div>
  );
}

// ── Tax Claim Panel (Phase B — Pakistan-compliance shape) ─────────────
//
// Renders the full /tax-claim/claim-summary response:
//
//   • Period selector (this/last month, this quarter, YTD, all-time)
//   • Headline: output tax · matched input · §8B cap · claimable ·
//     §8B carry-forward · prior carry-forward · net new tax
//   • Per HS-code card: bill qty/value, MATCHED qty/value (per-sale
//     match at weighted-avg unit cost) vs available bank, pending-
//     not-yet-claimable totals, aging warnings
//   • Warnings list at bottom for §8B engaged / IRIS-pending /
//     no-purchase situations
//
// Compliance footnote shown at bottom: "Computed under §8A {N}mo / §8B
// {P}% / IRIS ({statuses})" — operators can audit which rules ran.
//
// Strictly informational. The form's Save buttons don't depend on
// this state — operators can save with shortfalls / no purchases and
// reconcile later.
function TaxClaimPanel({
  summary,
  loading,
  period,
  onPeriodChange,
  onRefresh,
  open,
  onToggle,
  onApplyOptimization,
  onResetToOriginal,
}) {
  const fmtMoney = (v) =>
    v == null || isNaN(v)
      ? "—"
      : `Rs. ${Number(v).toLocaleString("en-PK", { maximumFractionDigits: 0 })}`;
  const fmtQty = (v) =>
    v == null || isNaN(v) ? "—" : Number(v).toLocaleString("en-PK", { maximumFractionDigits: 4 });

  const totals = summary?.totals;
  const rows = summary?.rows || [];
  const cfg = summary?.config;
  const periodLabel = summary?.period?.label || "—";
  const warnings = summary?.warnings || [];

  // ── Snapshot store (2026-05-11) ──────────────────────────────────
  // The /tax-claim/claim-summary endpoint recomputes the optimization
  // every time the operator edits qty/unit_price. If we render
  // row.optimization directly, the "Apply this qty+unit_price" target
  // shifts under the operator's foot as soon as they start typing the
  // suggested numbers in. Freeze the FIRST hasSuggestion result per
  // HS code, and only re-snapshot when:
  //   • The HS code drops out of the bill (operator deleted that
  //     line) → garbage-collect its snapshot.
  //   • The operator clicks "↻ Recalculate" on that card.
  //   • The Refresh button at the top is clicked (we wipe all
  //     snapshots so a fresh fetch starts a new freeze).
  const [frozenOptByHs, setFrozenOptByHs] = useState({});
  // Per-HS apply-result indicator: "applied" | "ambiguous" | "missing"
  // | null. Renders an inline notice inside the optimization card.
  const [applyResultByHs, setApplyResultByHs] = useState({});
  // Per-HS "Why this price?" expanded state.
  const [whyOpenByHs, setWhyOpenByHs] = useState({});

  useEffect(() => {
    if (!summary?.rows) return;
    setFrozenOptByHs((prev) => {
      const next = { ...prev };
      // 1) Capture new suggestions
      for (const r of summary.rows) {
        if (r?.optimization?.hasSuggestion && !next[r.hsCode]) {
          next[r.hsCode] = r.optimization;
        }
      }
      // 2) Drop entries for HS codes no longer in the bill
      const liveHs = new Set(summary.rows.map((r) => r.hsCode));
      for (const k of Object.keys(next)) {
        if (!liveHs.has(k)) delete next[k];
      }
      return next;
    });
  }, [summary]);

  // Recalculate one HS — drop the frozen snapshot so the next render
  // re-captures from the current (fresh) row.optimization.
  const handleRecalculate = (hsCode) => {
    setFrozenOptByHs((prev) => {
      const next = { ...prev };
      delete next[hsCode];
      return next;
    });
    setApplyResultByHs((prev) => {
      const next = { ...prev };
      delete next[hsCode];
      return next;
    });
  };

  // Top-level refresh now wipes all snapshots so the operator can
  // re-start with fresh anchors after a colleague imported new
  // Annexure-A rows in another tab.
  const handleTopRefresh = () => {
    setFrozenOptByHs({});
    setApplyResultByHs({});
    if (onRefresh) onRefresh();
  };

  // Reset to original bill values — restores every row's qty +
  // unit_price + lineTotal + item type to what the bill carried when
  // the form first loaded. Wipes our local snapshot store too so the
  // operator starts the optimization journey fresh.
  const handleResetAll = () => {
    if (onResetToOriginal) onResetToOriginal();
    setFrozenOptByHs({});
    setApplyResultByHs({});
    setWhyOpenByHs({});
  };

  const handleApply = (hsCode, opt) => {
    if (!onApplyOptimization) return;
    // Pass the full optimization snapshot so the parent can use the
    // realistic band when distributing across multiple rows that
    // share this HS code (2026-05-11). Falls back to qty/price-only
    // for parents that haven't adopted the new signature.
    const result = onApplyOptimization(hsCode, opt);
    setApplyResultByHs((prev) => ({ ...prev, [hsCode]: result }));
  };

  // When collapsed: show ONLY the title row + a one-line summary chip
  // (claimable Rs / net new tax) so the operator can see "the answer"
  // at a glance without expanding. Click anywhere on the header to
  // toggle.
  const collapsedSummary = (() => {
    const t = summary?.totals || {};
    const claimable = t.claimableThisBill ?? 0;
    const net = t.netNewTax ?? 0;
    const warnCount = (summary?.warnings || []).length;
    return { claimable, net, warnCount };
  })();

  return (
    <section style={styles.taxPanelCard}>
      <header style={styles.taxPanelHeader}>
        <button
          type="button"
          onClick={onToggle}
          style={styles.taxPanelToggle}
          aria-expanded={open}
          title={open ? "Click to collapse" : "Click to expand and review claim details"}
        >
          <div
            style={{
              display: "flex",
              alignItems: "center",
              gap: "0.45rem",
              flexWrap: "wrap",
              flex: 1,
              minWidth: 0,
            }}
          >
            <MdInventory2 size={16} color={"var(--k-teal)"} />
            <strong style={{ fontSize: "var(--k-fs-base)", color: "var(--k-ink)" }}>
              Tax Claim Snapshot
            </strong>
            {loading && (
              <span
                style={{
                  fontSize: "var(--k-fs-2xs)",
                  color: "var(--k-muted)",
                  fontStyle: "italic",
                }}
              >
                updating…
              </span>
            )}
            {/* Collapsed-state quick-glance chip — shows the punchline
                even when the body is hidden. */}
            {!open && summary && (
              <span style={styles.taxCollapsedSummary}>
                <span>
                  Claimable: <strong>{fmtMoney(collapsedSummary.claimable)}</strong>
                </span>
                <span style={{ color: "var(--k-muted)" }}>·</span>
                <span>
                  Net tax: <strong>{fmtMoney(collapsedSummary.net)}</strong>
                </span>
                {collapsedSummary.warnCount > 0 && (
                  <span style={styles.taxCollapsedWarnPill}>
                    ⚠ {collapsedSummary.warnCount} warning
                    {collapsedSummary.warnCount !== 1 ? "s" : ""}
                  </span>
                )}
              </span>
            )}
          </div>
          <span
            style={{
              display: "inline-flex",
              alignItems: "center",
              color: "var(--k-blue)",
              flexShrink: 0,
            }}
          >
            {open ? <MdExpandLess size={20} /> : <MdExpandMore size={20} />}
          </span>
        </button>
        {open && (
          <>
            <div
              style={{
                display: "flex",
                alignItems: "center",
                justifyContent: "flex-end",
                gap: "0.4rem",
                flexWrap: "wrap",
                marginTop: "0.4rem",
              }}
            >
              {onRefresh && (
                <button
                  type="button"
                  onClick={handleTopRefresh}
                  className="k-btn k-btn--secondary k-btn--sm"
                  title="Refresh — pull latest purchases / sales (e.g. after running FBR Annexure-A import in another tab). Also re-anchors any frozen optimization suggestions."
                  disabled={loading}
                >
                  <MdRefresh size={14} /> Refresh
                </button>
              )}
              {onResetToOriginal && (
                <button
                  type="button"
                  onClick={handleResetAll}
                  style={styles.resetBillBtn}
                  title="Reset Qty + Unit Price on every row back to the original bill values (Bill mode source of truth). Undoes any optimization suggestions you've applied in this session."
                >
                  ↺ Reset to bill values
                </button>
              )}
              <select
                value={period}
                onChange={(e) => onPeriodChange(e.target.value)}
                style={styles.periodSelect}
                aria-label="Period"
              >
                <option value="this-month">This Month</option>
                <option value="last-month">Last Month</option>
                <option value="this-quarter">This Quarter</option>
                <option value="year-to-date">Year to Date</option>
                <option value="all-time">All Time</option>
              </select>
            </div>
            <div
              style={{
                fontSize: "var(--k-fs-xs)",
                color: "var(--k-muted)",
                marginTop: "var(--k-fs-2xs)",
              }}
            >
              Per-sale match at weighted-avg cost · §8A {cfg?.agingMonths ?? 6}-month aging · §8B{" "}
              {cfg?.section8BCapPercent ?? 90}% cap · IRIS reconciliation gate · informational only
              — operator can save freely.
            </div>
          </>
        )}
      </header>

      {!open &&
        // Collapsed: stop here. Body, headline, warnings, footer all hidden.
        null}
      {open && (
        <>
          {/* Headline strip — the punchline. 6 numbers on desktop, stacks
          on mobile via auto-fit. Operator's eye lands here first. */}
          <div style={styles.taxPanelHeadline}>
            <HeadlineCell label="This bill — output tax" value={fmtMoney(totals?.billOutputTax)} />
            <HeadlineCell label="Matched input" value={fmtMoney(totals?.matchedInputTax)} />
            <HeadlineCell
              label={`§8B cap (${cfg?.section8BCapPercent ?? 90}%)`}
              value={fmtMoney(totals?.section8BCap)}
              flag={totals?.section8BCapApplied ? "engaged" : null}
            />
            <HeadlineCell
              label="Claimable this bill"
              value={fmtMoney(totals?.claimableThisBill)}
              tone={(totals?.claimableThisBill ?? 0) > 0 ? "good" : "muted"}
            />
            <HeadlineCell
              label="Carry-fwd from prior"
              value={fmtMoney(totals?.carryForwardFromPrior)}
            />
            <HeadlineCell label="Net new tax" value={fmtMoney(totals?.netNewTax)} tone="strong" />
          </div>

          <div style={styles.taxPanelGrid}>
            {rows.map((row) => {
              const bill = row.bill || {};
              const bank = row.bank || {};
              const pending = row.pending || {};
              const manualOnly = row.manualOnly || {};
              const disputed = row.disputed || {};
              const match = row.match || {};
              const status = row.status || "good";

              // Status → colour band + icon + headline copy
              const cfgByStatus = {
                good: { kind: "good", icon: MdCheckCircle, text: "Within input bank" },
                headroom: { kind: "good", icon: MdCheckCircle, text: "Headroom available" },
                shortfall: { kind: "warn", icon: MdWarning, text: "Selling more than matched" },
                "no-purchase": { kind: "danger", icon: MdWarning, text: "No purchases on record" },
                "pending-only": { kind: "warn", icon: MdInfo, text: "Pending IRIS reconciliation" },
                "manual-only": {
                  kind: "warn",
                  icon: MdInfo,
                  text: "Inventory exists, IRN missing",
                },
                "disputed-only": { kind: "danger", icon: MdError, text: "Disputed by IRIS" },
              };
              const sc = cfgByStatus[status] || cfgByStatus["good"];
              const StatusIcon = sc.icon;
              const styleKind =
                sc.kind === "good"
                  ? styles.taxRowGood
                  : sc.kind === "warn"
                    ? styles.taxRowWarn
                    : styles.taxRowDanger;

              // Row hint copy — situation-specific, references actual
              // numbers from the response.
              let hint = "";
              if (status === "no-purchase") {
                hint =
                  "No eligible purchases for this HS code in the period. Output tax has no input backing — record the supplier bill (or import Annexure-A) and re-open this bill to refresh. You can still save now.";
              } else if (status === "disputed-only") {
                hint = `Found ${disputed.billCount} purchase bill${disputed.billCount !== 1 ? "s" : ""} (${fmtQty(disputed.qty)} qty, ${fmtMoney(disputed.value)} value) with status Disputed — IRIS rejected the supplier match. Until you re-issue the bill or contact the supplier to refile, this won't back any input-tax claim.`;
              } else if (status === "manual-only") {
                hint = `Found ${manualOnly.billCount} purchase bill${manualOnly.billCount !== 1 ? "s" : ""} (${fmtQty(manualOnly.qty)} qty, ${fmtMoney(manualOnly.value)} value) entered manually without an IRN. The Stock Dashboard counts this as inventory but FBR won't accept the input-tax claim — backfill the SupplierIRN on the Purchase Bill to unlock ${fmtMoney(manualOnly.tax)} of claimable input tax.`;
              } else if (status === "pending-only") {
                hint = `Found ${pending.billCount} purchase bill${pending.billCount !== 1 ? "s" : ""} (${fmtMoney(pending.tax)} input tax) but they're not yet IRIS-reconciled. Claimable as soon as the supplier files in IRIS.`;
              } else if (status === "shortfall") {
                hint = `${fmtQty(match.unmatchedQty)} qty has no matching purchase — output tax on that portion is pure cost (~${fmtMoney(match.unmatchedQty * (bill.value > 0 ? bill.value / bill.qty : 0) * (totals?.billOutputTax && totals.matchedInputTax >= 0 ? (totals.section8BCap > 0 ? cfg?.section8BCapPercent / 100 : 0) : 0))}). Either record more supplier purchases for this HS or move qty onto a different HS where you have headroom.`;
              } else if (status === "headroom") {
                const extraQty = Math.max(0, bank.availableQty - bill.qty);
                const extraValue = Math.max(0, bank.availableValue - bill.value);
                hint = `${fmtQty(extraQty)} qty / ${fmtMoney(extraValue)} still available under this HS. Tagging more lines here would consume more of the input-tax bank.`;
              } else {
                hint = "Bill qty fully matches available bank — input claim aligned.";
              }

              return (
                <div key={row.hsCode} style={{ ...styles.taxRowCard, ...styleKind }}>
                  <div style={styles.taxRowHeader}>
                    <div
                      style={{
                        display: "flex",
                        alignItems: "center",
                        gap: "0.4rem",
                        flexWrap: "wrap",
                        minWidth: 0,
                      }}
                    >
                      <span style={styles.taxRowHs}>{row.hsCode}</span>
                      {row.itemTypeName && (
                        <span style={styles.taxRowName}>{row.itemTypeName}</span>
                      )}
                    </div>
                    <span
                      style={{
                        display: "inline-flex",
                        alignItems: "center",
                        gap: "0.25rem",
                        fontSize: "var(--k-fs-xs)",
                        fontWeight: 700,
                        color:
                          sc.kind === "good"
                            ? "var(--k-success)"
                            : sc.kind === "warn"
                              ? "var(--k-warn-ink)"
                              : "var(--k-danger-ink-2)",
                        flexShrink: 0,
                      }}
                    >
                      <StatusIcon size={14} />
                      {sc.text}
                    </span>
                  </div>

                  {/* Stats — bill / matched / available / sold (period) */}
                  <div style={styles.taxRowStats}>
                    <RowStat
                      label="This bill"
                      qty={bill.qty}
                      value={bill.value}
                      fmtMoney={fmtMoney}
                      fmtQty={fmtQty}
                    />
                    <RowStat
                      label="Matched (claim)"
                      qty={match.matchedQty}
                      value={null}
                      extra={
                        match.matchedInputTax > 0
                          ? `Rs. ${Number(match.matchedInputTax).toLocaleString("en-PK", { maximumFractionDigits: 0 })} input tax`
                          : null
                      }
                      fmtMoney={fmtMoney}
                      fmtQty={fmtQty}
                      highlight
                    />
                    <RowStat
                      label="Available bank"
                      qty={bank.availableQty}
                      value={bank.availableValue}
                      extra={
                        bank.availableTax > 0
                          ? `Rs. ${Number(bank.availableTax).toLocaleString("en-PK", { maximumFractionDigits: 0 })} input`
                          : null
                      }
                      fmtMoney={fmtMoney}
                      fmtQty={fmtQty}
                    />
                    <RowStat
                      label={`Sold (${periodLabel.toLowerCase()})`}
                      qty={bank.soldQty}
                      value={bank.soldValue}
                      fmtMoney={fmtMoney}
                      fmtQty={fmtQty}
                    />
                  </div>

                  {/* Aging + pending + manual-only + disputed sub-line.
                  Shows whichever signals apply. Each is non-intrusive
                  but visible enough to act on. */}
                  {(bank.expiringWithin30Days ||
                    pending.billCount > 0 ||
                    manualOnly.billCount > 0 ||
                    disputed.billCount > 0) && (
                    <div style={styles.taxRowSubMeta}>
                      {bank.expiringWithin30Days && (
                        <span style={styles.taxRowAging}>
                          ⏰ Oldest purchase ages out within 30 days
                        </span>
                      )}
                      {pending.billCount > 0 && (
                        <span style={styles.taxRowPending}>
                          ℹ {pending.billCount} bill{pending.billCount !== 1 ? "s" : ""} pending
                          IRIS · {fmtMoney(pending.tax)}
                        </span>
                      )}
                      {manualOnly.billCount > 0 && (
                        <span style={styles.taxRowManualOnly}>
                          ⚠ {manualOnly.billCount} bill{manualOnly.billCount !== 1 ? "s" : ""} no
                          IRN · {fmtQty(manualOnly.qty)} qty · would unlock{" "}
                          {fmtMoney(manualOnly.tax)} input tax
                        </span>
                      )}
                      {disputed.billCount > 0 && (
                        <span style={styles.taxRowDisputed}>
                          ✗ {disputed.billCount} bill{disputed.billCount !== 1 ? "s" : ""} disputed
                          by IRIS · {fmtMoney(disputed.tax)} input tax blocked
                        </span>
                      )}
                    </div>
                  )}

                  <div style={styles.taxRowHint}>
                    <MdLightbulb
                      size={13}
                      color="var(--k-muted)"
                      style={{ flexShrink: 0, marginTop: 1 }}
                    />
                    <span>{hint}</span>
                  </div>

                  {/* Optimization suggestion — 2026-05-09 (audit-anchored
                  2026-05-11). We render a FROZEN snapshot of the first
                  meaningful suggestion seen for this HS, not the live
                  row.optimization. That way the target qty + unit_price
                  stays stable while the operator types the suggested
                  values in. "↻ Recalculate" drops the snapshot and
                  re-anchors to the current state. The "Apply" button
                  writes qty + unit_price directly into the matching
                  bill row (when there's exactly one). */}
                  {(() => {
                    const frozenOpt = frozenOptByHs[row.hsCode];
                    const liveOpt = row.optimization;
                    // Show the snapshot if we have one; otherwise fall back
                    // to the live one for the first render before useEffect
                    // captures it.
                    const opt = frozenOpt || (liveOpt?.hasSuggestion ? liveOpt : null);
                    if (!opt) return null;
                    const isFrozen = !!frozenOpt;
                    // Stale detection (#4 — 2026-05-12): trip the hint when
                    // EITHER the live suggestion drifts from the snapshot
                    // (qty / unit_price), OR the underlying purchase bank
                    // shifts in a way that invalidates the snapshot's audit
                    // anchor (band edges or available-qty changed beyond
                    // rounding noise). The second case catches an Annexure-A
                    // import in another tab — the visible qty hasn't moved
                    // but the band the operator is being shown is now stale.
                    const numericDrift =
                      liveOpt?.hasSuggestion &&
                      (Number(frozenOpt?.suggestedQty) !== Number(liveOpt.suggestedQty) ||
                        Number(frozenOpt?.suggestedUnitPrice) !==
                          Number(liveOpt.suggestedUnitPrice));
                    const bankDrift =
                      liveOpt &&
                      frozenOpt &&
                      (Math.abs(
                        Number(frozenOpt.realisticBandLow || 0) -
                          Number(liveOpt.realisticBandLow || 0),
                      ) > 0.01 ||
                        Math.abs(
                          Number(frozenOpt.realisticBandHigh || 0) -
                            Number(liveOpt.realisticBandHigh || 0),
                        ) > 0.01 ||
                        Math.abs(
                          Number(frozenOpt.avgPurchaseUnitCost || 0) -
                            Number(liveOpt.avgPurchaseUnitCost || 0),
                        ) > 0.01);
                    const isStale = isFrozen && (numericDrift || bankDrift);
                    const applyRes = applyResultByHs[row.hsCode];
                    const whyOpen = !!whyOpenByHs[row.hsCode];

                    const riskCfg =
                      opt.auditRiskLevel === "high"
                        ? {
                            style: styles.taxRowOptimizationRiskHigh,
                            label: "High audit risk",
                            icon: MdError,
                          }
                        : opt.auditRiskLevel === "moderate"
                          ? {
                              style: styles.taxRowOptimizationRiskModerate,
                              label: "Moderate audit risk",
                              icon: MdWarning,
                            }
                          : {
                              style: styles.taxRowOptimizationRiskLow,
                              label: "Audit-defensible",
                              icon: MdCheckCircle,
                            };
                    const RiskIcon = riskCfg.icon;
                    const refBills = opt.referencePurchaseBills || [];

                    return (
                      <div style={styles.taxRowOptimization}>
                        <div style={styles.taxRowOptimizationHeader}>
                          <MdAutoAwesome size={14} color="var(--k-blue)" />
                          <span style={styles.taxRowOptimizationTitle}>
                            Maximum-claim suggestion for this HS
                          </span>
                          <span style={styles.taxRowOptimizationDelta}>
                            +{fmtMoney(opt.additionalClaimableInputTax)} extra input tax
                          </span>
                        </div>
                        <div style={styles.taxRowOptimizationGrid}>
                          <div>
                            <div style={styles.taxRowOptimizationLabel}>Suggested Qty</div>
                            <div style={styles.taxRowOptimizationValue}>
                              {fmtQty(opt.suggestedQty)}
                            </div>
                          </div>
                          <div>
                            <div style={styles.taxRowOptimizationLabel}>Suggested Unit Price</div>
                            <div style={styles.taxRowOptimizationValue}>
                              Rs.{" "}
                              {Number(opt.suggestedUnitPrice).toLocaleString("en-PK", {
                                minimumFractionDigits: 2,
                                maximumFractionDigits: 2,
                              })}
                            </div>
                          </div>
                          <div>
                            <div style={styles.taxRowOptimizationLabel}>Current claim</div>
                            <div style={styles.taxRowOptimizationValueMuted}>
                              {fmtMoney(opt.currentMatchedInputTax)}
                            </div>
                          </div>
                          <div>
                            <div style={styles.taxRowOptimizationLabel}>Suggested claim</div>
                            <div style={styles.taxRowOptimizationValueHighlight}>
                              {fmtMoney(opt.suggestedMatchedInputTax)}
                            </div>
                          </div>
                        </div>
                        {/* Audit-risk pill — sits prominently right under the
                      headline numbers so the operator can't miss the
                      "is this safe?" signal. */}
                        <div style={{ ...styles.taxRowOptimizationRiskPill, ...riskCfg.style }}>
                          <RiskIcon size={13} />
                          <strong>{riskCfg.label}</strong>
                          <span style={{ fontWeight: 400 }}>· {opt.auditRiskNote}</span>
                        </div>
                        {/* Subtotal-preservation receipt — proves to the operator
                      that qty × unit_price recomposes to the same bill
                      amount. Green check when exact; amber when there's a
                      tiny rounding drift (rare prime-cents fallback). */}
                        <div style={styles.taxRowOptimizationSubtotalProof}>
                          <span style={{ color: "var(--k-muted)" }}>Recomposed subtotal:</span>{" "}
                          <strong style={{ fontFamily: "ui-monospace, monospace" }}>
                            {fmtQty(opt.suggestedQty)} × Rs.{" "}
                            {Number(opt.suggestedUnitPrice).toLocaleString("en-PK", {
                              minimumFractionDigits: 2,
                              maximumFractionDigits: 2,
                            })}{" "}
                            = {fmtMoney(opt.recomposedSubtotal)}
                          </strong>{" "}
                          <span style={{ color: "var(--k-muted)" }}>
                            (original: {fmtMoney(row.bill.value)})
                          </span>{" "}
                          {opt.exactSubtotalPreserved ? (
                            <span style={styles.taxRowOptimizationExactBadge}>
                              <MdCheckCircle size={12} /> Exact match — no change to bill amount
                            </span>
                          ) : (
                            <span style={styles.taxRowOptimizationDriftBadge}>
                              <MdWarning size={12} /> Drift Rs.{" "}
                              {fmtMoney(
                                Math.abs((opt.recomposedSubtotal || 0) - (row.bill.value || 0)),
                              ).replace("Rs. ", "")}{" "}
                              — within narrow-edit tolerance
                            </span>
                          )}
                        </div>
                        <div style={styles.taxRowOptimizationRationale}>{opt.rationale}</div>

                        {/* Apply + Recalculate controls */}
                        <div style={styles.taxRowOptimizationActions}>
                          <button
                            type="button"
                            style={styles.taxRowOptimizationApplyBtn}
                            onClick={() => handleApply(row.hsCode, opt)}
                            title="Set Qty + Unit Price on the matching bill row(s). When multiple lines share this HS, the qty is distributed across them proportionally to each line's subtotal, with per-row clean factorizations."
                          >
                            <MdCheckCircle size={13} /> Apply suggestion
                          </button>
                          <button
                            type="button"
                            style={styles.taxRowOptimizationRecalcBtn}
                            onClick={() => handleRecalculate(row.hsCode)}
                            title="Re-anchor the suggestion to the current bill state"
                          >
                            <MdRefresh size={13} /> Recalculate
                          </button>
                          <button
                            type="button"
                            style={styles.taxRowOptimizationWhyBtn}
                            onClick={() =>
                              setWhyOpenByHs((p) => ({ ...p, [row.hsCode]: !p[row.hsCode] }))
                            }
                            aria-expanded={whyOpen}
                          >
                            {whyOpen ? <MdExpandLess size={13} /> : <MdExpandMore size={13} />}
                            Why this price?
                          </button>
                          {isStale && (
                            <span style={styles.taxRowOptimizationStaleHint}>
                              {bankDrift
                                ? "Purchase bank changed (likely an Annexure-A import) — click Recalculate for an up-to-date band."
                                : "Underlying bill state changed — click Recalculate for a fresh anchor."}
                            </span>
                          )}
                        </div>

                        {/* Inline apply-result notice */}
                        {applyRes?.status === "applied" && (
                          <div style={styles.taxRowOptimizationApplyOk}>
                            <MdCheckCircle size={13} /> Applied to the matching bill row. Subtotal
                            preserved.
                          </div>
                        )}
                        {applyRes?.status === "distributed" && (
                          <div
                            style={
                              applyRes.anyOutOfBand
                                ? styles.taxRowOptimizationApplyWarn
                                : styles.taxRowOptimizationApplyOk
                            }
                          >
                            {applyRes.anyOutOfBand ? (
                              <MdWarning size={13} style={{ flexShrink: 0, marginTop: 2 }} />
                            ) : (
                              <MdCheckCircle size={13} style={{ flexShrink: 0, marginTop: 2 }} />
                            )}
                            <div
                              style={{
                                display: "flex",
                                flexDirection: "column",
                                gap: "0.3rem",
                                flex: 1,
                                minWidth: 0,
                              }}
                            >
                              <span>
                                <strong>Distributed across {applyRes.count} line items.</strong>{" "}
                                Aggregate qty {applyRes.distributedTotalQty.toLocaleString("en-PK")}
                                {applyRes.distributedTotalQty !== applyRes.suggestedTotalQty &&
                                  ` (suggestion was ${applyRes.suggestedTotalQty.toLocaleString("en-PK")} — rounded to clean per-row factorization)`}
                                . Each row's subtotal preserved exactly.
                                {applyRes.anyOutOfBand &&
                                  " One or more rows landed outside the audit-defensible band — review before saving."}
                              </span>
                              <div style={styles.taxRowOptimizationDistTable}>
                                {applyRes.distributions.map((d, di) => (
                                  <div key={d.idx} style={styles.taxRowOptimizationDistRow}>
                                    <span style={styles.taxRowOptimizationDistLabel}>
                                      Row {di + 1}
                                    </span>
                                    <span style={styles.taxRowOptimizationDistQty}>
                                      {Number(d.qty).toLocaleString("en-PK")} × Rs.{" "}
                                      {Number(d.unitPrice).toLocaleString("en-PK", {
                                        minimumFractionDigits: 2,
                                        maximumFractionDigits: 2,
                                      })}
                                    </span>
                                    <span style={styles.taxRowOptimizationDistTotal}>
                                      = Rs.{" "}
                                      {Number(d.lineTotal).toLocaleString("en-PK", {
                                        minimumFractionDigits: 2,
                                        maximumFractionDigits: 2,
                                      })}
                                    </span>
                                    <span
                                      style={
                                        d.inBand
                                          ? styles.taxRowOptimizationDistBadgeOk
                                          : styles.taxRowOptimizationDistBadgeWarn
                                      }
                                    >
                                      {d.inBand ? "in band" : "out of band"}
                                    </span>
                                  </div>
                                ))}
                              </div>
                            </div>
                          </div>
                        )}
                        {applyRes?.status === "missing" && (
                          <div style={styles.taxRowOptimizationApplyWarn}>
                            <MdWarning size={13} />
                            <span>
                              No bill row found for this HS — open the relevant line and edit
                              manually.
                            </span>
                          </div>
                        )}

                        {/* Why-this-price disclosure — collapsible.
                      Renders the realistic band, math optimum, and the
                      top reference purchase bills that JUSTIFY the
                      suggested unit price. Without this the operator
                      can't defend the number in an audit. */}
                        {whyOpen && (
                          <div style={styles.taxRowOptimizationWhy}>
                            <div style={styles.taxRowOptimizationWhyHeader}>Audit anchor</div>
                            <div style={styles.taxRowOptimizationWhyGrid}>
                              <div>
                                <div style={styles.taxRowOptimizationLabel}>Math optimum</div>
                                <div style={styles.taxRowOptimizationWhyValueMuted}>
                                  Rs.{" "}
                                  {Number(opt.mathOptimalUnitPrice || 0).toLocaleString("en-PK", {
                                    minimumFractionDigits: 2,
                                    maximumFractionDigits: 2,
                                  })}
                                  /unit
                                </div>
                                <div style={styles.taxRowOptimizationWhyHint}>
                                  Price that would fully bind the §8B cap. Ignored if outside the
                                  realistic band.
                                </div>
                              </div>
                              <div>
                                <div style={styles.taxRowOptimizationLabel}>Realistic band</div>
                                <div style={styles.taxRowOptimizationWhyValue}>
                                  Rs.{" "}
                                  {Number(opt.realisticBandLow || 0).toLocaleString("en-PK", {
                                    minimumFractionDigits: 2,
                                    maximumFractionDigits: 2,
                                  })}
                                  {" – "}
                                  Rs.{" "}
                                  {Number(opt.realisticBandHigh || 0).toLocaleString("en-PK", {
                                    minimumFractionDigits: 2,
                                    maximumFractionDigits: 2,
                                  })}
                                  /unit
                                </div>
                                <div style={styles.taxRowOptimizationWhyHint}>
                                  Min actual purchase price → 1.5× weighted-avg cost.
                                </div>
                              </div>
                              <div>
                                <div style={styles.taxRowOptimizationLabel}>Weighted-avg cost</div>
                                <div style={styles.taxRowOptimizationWhyValue}>
                                  Rs.{" "}
                                  {Number(opt.avgPurchaseUnitCost || 0).toLocaleString("en-PK", {
                                    minimumFractionDigits: 2,
                                    maximumFractionDigits: 2,
                                  })}
                                  /unit
                                </div>
                                <div style={styles.taxRowOptimizationWhyHint}>
                                  Across {bank.purchaseBillCount || refBills.length} purchase bill
                                  {(bank.purchaseBillCount || refBills.length) === 1 ? "" : "s"}.
                                </div>
                              </div>
                            </div>
                            {refBills.length > 0 && (
                              <>
                                <div style={styles.taxRowOptimizationWhySubheader}>
                                  Reference purchase bills (audit cross-check)
                                </div>
                                <div style={styles.taxRowOptimizationRefBills}>
                                  {refBills.map((rb) => (
                                    <div
                                      key={rb.purchaseBillId}
                                      style={styles.taxRowOptimizationRefBill}
                                    >
                                      <div style={styles.taxRowOptimizationRefBillNum}>
                                        {rb.billNumber}
                                      </div>
                                      <div style={styles.taxRowOptimizationRefBillMeta}>
                                        {new Date(rb.date).toLocaleDateString("en-PK")} ·{" "}
                                        {fmtQty(rb.qty)} qty · {fmtMoney(rb.value)}
                                      </div>
                                      <div style={styles.taxRowOptimizationRefBillPrice}>
                                        Rs.{" "}
                                        {Number(rb.unitPrice || 0).toLocaleString("en-PK", {
                                          minimumFractionDigits: 2,
                                          maximumFractionDigits: 2,
                                        })}
                                        /unit
                                      </div>
                                    </div>
                                  ))}
                                </div>
                              </>
                            )}
                          </div>
                        )}

                        <div style={styles.taxRowOptimizationWarning}>
                          <MdWarning size={12} style={{ flexShrink: 0, marginTop: 1 }} />
                          <span>
                            <strong>Only apply this if it reflects the real sale.</strong> Use it
                            when invoice granularity should match purchase granularity (kit-priced
                            item bought per-piece, bundled accessories, bulk consumables, etc.).
                            Fabricating qty / under-pricing to harvest input tax is an FBR §3A
                            violation — auditors cross-check qty against delivery challans, stock
                            movements, and the buyer's Annexure-A. Bill-wide §8B cap still applies
                            on save.
                          </span>
                        </div>
                      </div>
                    );
                  })()}
                </div>
              );
            })}
          </div>

          {/* Warnings list — surfaces §8B engaged, IRIS-pending,
          no-purchase situations once at the bottom. Concise, scannable. */}
          {warnings.length > 0 && (
            <div style={styles.taxWarnings}>
              {warnings.map((w, i) => (
                <div key={i} style={styles.taxWarningRow}>
                  <MdInfo
                    size={13}
                    color="var(--k-warn-ink)"
                    style={{ flexShrink: 0, marginTop: 2 }}
                  />
                  <span>{w}</span>
                </div>
              ))}
            </div>
          )}

          {/* Compliance footer — operators can audit which rules fired */}
          {cfg && (
            <div style={styles.taxComplianceFooter}>
              Computed under §8A {cfg.agingMonths}-month aging · §8B {cfg.section8BCapPercent}% cap
              · IRIS allow-list:&nbsp;
              {(cfg.claimableReconciliationStatuses || []).join(", ")}
            </div>
          )}
        </>
      )}
    </section>
  );
}

function HeadlineCell({ label, value, flag, tone }) {
  let valueColor = "var(--k-ink)";
  if (tone === "good") valueColor = "var(--k-success)";
  else if (tone === "muted") valueColor = "var(--k-muted)";
  else if (tone === "strong") valueColor = "var(--k-blue)";
  return (
    <div>
      <div style={styles.taxPanelHeadlineLabel}>
        {label}
        {flag === "engaged" && <span style={styles.taxFlagPill}>engaged</span>}
      </div>
      <div style={{ ...styles.taxPanelHeadlineValue, color: valueColor }}>{value}</div>
    </div>
  );
}

function RowStat({ label, qty, value, extra, fmtMoney, fmtQty, highlight = false }) {
  return (
    <div style={{ minWidth: 0, ...(highlight ? styles.taxStatHighlight : {}) }}>
      <div style={styles.taxStatLabel}>{label}</div>
      <div style={styles.taxStatQty}>
        {fmtQty(qty)} <span style={styles.taxStatUnit}>qty</span>
      </div>
      {value != null && <div style={styles.taxStatValue}>{fmtMoney(value)}</div>}
      {extra && <div style={styles.taxStatExtra}>{extra}</div>}
    </div>
  );
}

const styles = {
  // Mobile stacked-card line items (individual view, rendered below 760px).
  mcards: { display: "flex", flexDirection: "column", gap: "0.6rem" },
  mcard: {
    border: `1px solid var(--k-line)`,
    borderRadius: "var(--k-card-radius)",
    padding: "0.7rem 0.75rem",
    background: "var(--k-surface)",
  },
  mcardHead: { display: "flex", alignItems: "flex-start", gap: "0.5rem", marginBottom: "0.5rem" },
  mnum: {
    flex: "0 0 auto",
    width: 24,
    height: 24,
    borderRadius: "var(--k-r-sm)",
    background: "#f0f3f8",
    color: "var(--k-muted)",
    display: "grid",
    placeItems: "center",
    fontSize: "var(--k-fs-xs)",
    fontWeight: 700,
  },
  mlabel: {
    display: "block",
    fontSize: "var(--k-fs-2xs)",
    textTransform: "uppercase",
    letterSpacing: "0.03em",
    color: "var(--k-muted)",
    fontWeight: 700,
    marginBottom: "0.2rem",
  },
  mgrid3: {
    display: "grid",
    gridTemplateColumns: "1fr 1fr 1fr",
    gap: "0.5rem",
    marginTop: "0.4rem",
  },
  mkv: {
    display: "flex",
    justifyContent: "space-between",
    alignItems: "center",
    marginTop: "0.5rem",
  },
  mamt: {
    display: "flex",
    justifyContent: "space-between",
    alignItems: "center",
    marginTop: "0.55rem",
    paddingTop: "0.45rem",
    borderTop: `1px dashed var(--k-line)`,
    fontSize: "var(--k-fs-base)",
    color: "var(--k-muted)",
  },
  errorAlert: {
    padding: "0.7rem 1rem",
    backgroundColor: "var(--k-danger-bg)",
    color: "var(--k-danger)",
    borderRadius: "var(--k-r-sm)",
    marginBottom: "1rem",
    fontSize: "var(--k-fs-base)",
  },
  warnNote: {
    padding: "0.7rem 1rem",
    backgroundColor: colors.warnBg,
    color: colors.warn,
    borderRadius: "var(--k-r-sm)",
    marginTop: "1rem",
    fontSize: "var(--k-fs-sm)",
    border: `1px solid ${colors.warnBorder}`,
  },
  infoBox: {
    display: "flex",
    alignItems: "flex-start",
    gap: "0.5rem",
    padding: "0.65rem 0.85rem",
    backgroundColor: colors.infoBg,
    color: "var(--k-ink)",
    borderRadius: "var(--k-r-sm)",
    marginBottom: "1rem",
    fontSize: "var(--k-fs-sm)",
    border: `1px solid ${colors.infoBorder}`,
  },
  row: { display: "flex", gap: "0.75rem", marginBottom: "1rem", flexWrap: "wrap" },
  label: {
    display: "block",
    fontSize: "var(--ui-label-size, var(--k-fs-sm))",
    fontWeight: 600,
    color: "var(--k-ink)",
    marginBottom: "var(--ui-label-gap, 0.3rem)",
  },
  input: {
    width: "100%",
    padding: "var(--ui-input-pad, 0.55rem 0.75rem)",
    minHeight: "var(--ui-control-h, 0px)",
    border: `1px solid var(--k-line-strong)`,
    borderRadius: "var(--k-r-sm)",
    fontSize: "var(--ui-input-size, var(--k-fs-base))",
    backgroundColor: `var(--ui-input-bg, var(--k-input-bg))`,
  },
  sectionHeading: {
    margin: "1rem 0 0.5rem",
    fontSize: "var(--k-fs-md)",
    fontWeight: 700,
    color: "var(--k-ink)",
  },
  // Header row that pairs the section title with an inline action
  // (e.g. "+ New Item Type"). Wraps on phones via flex-wrap so the
  // button drops below the heading rather than crushing it.
  sectionHeadingRow: {
    display: "flex",
    alignItems: "center",
    gap: "0.5rem",
    flexWrap: "wrap",
    margin: "1rem 0 0.5rem",
  },
  inlineAddBtn: {
    minHeight: "var(--ui-btn-h, 44px)",
    display: "inline-flex",
    alignItems: "center",
    gap: "0.3rem",
    padding: "0.35rem 0.7rem",
    border: `1px solid var(--k-blue)`,
    borderRadius: "var(--k-radius)",
    backgroundColor: "var(--k-surface)",
    color: "var(--k-blue)",
    fontSize: "var(--k-fs-xs)",
    fontWeight: 600,
    cursor: "pointer",
    fontFamily: "inherit",
    flexShrink: 0,
  },
  // ── Tax Claim Panel styles ────────────────────────────────────────
  taxPanelCard: {
    border: `1px solid var(--k-line)`,
    borderRadius: "var(--k-card-radius)",
    background: "#fbfdff",
    padding: "0.85rem 1rem",
    margin: "0.5rem 0 1rem",
    boxShadow: "var(--k-primary-shadow)",
  },
  taxPanelHeader: {
    display: "flex",
    flexDirection: "column",
    gap: "0.2rem",
    marginBottom: "0.7rem",
    paddingBottom: "0.55rem",
    borderBottom: `1px dashed var(--k-line)`,
  },
  taxPanelHeadline: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(150px, 100%), 1fr))",
    gap: "0.7rem",
    padding: "0.5rem 0.75rem",
    background: "var(--k-surface)",
    border: `1px solid var(--k-line)`,
    borderRadius: "var(--k-radius)",
    marginBottom: "0.85rem",
  },
  taxPanelHeadlineLabel: {
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-muted)",
    textTransform: "uppercase",
    letterSpacing: "0.04em",
    fontWeight: 600,
    marginBottom: "0.15rem",
  },
  taxPanelHeadlineValue: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    fontSize: "var(--k-fs-md)",
    fontWeight: 800,
    color: "var(--k-ink)",
  },
  taxPanelGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(280px, 100%), 1fr))",
    gap: "0.65rem",
  },
  taxRowCard: {
    border: "1px solid",
    borderLeftWidth: 3,
    borderRadius: "var(--k-radius)",
    padding: "0.6rem 0.75rem",
    background: "var(--k-surface)",
    display: "flex",
    flexDirection: "column",
    gap: "0.5rem",
    minWidth: 0,
  },
  taxRowGood: { borderColor: "var(--k-success-line)", borderLeftColor: "var(--k-success)" },
  taxRowWarn: { borderColor: "var(--k-warn-line)", borderLeftColor: "var(--k-warn)" },
  taxRowDanger: { borderColor: "var(--k-danger-line)", borderLeftColor: "var(--k-danger-ink-2)" },
  taxRowHeader: {
    display: "flex",
    alignItems: "center",
    justifyContent: "space-between",
    gap: "0.5rem",
    flexWrap: "wrap",
  },
  taxRowHs: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    fontSize: "var(--k-fs-base)",
    fontWeight: 700,
    color: "var(--k-blue)",
    flexShrink: 0,
  },
  taxRowName: {
    fontSize: "var(--k-fs-xs)",
    color: "var(--k-ink)",
    fontWeight: 600,
    overflow: "hidden",
    display: "-webkit-box",
    WebkitLineClamp: 2,
    WebkitBoxOrient: "vertical",
    overflowWrap: "anywhere",
    minWidth: 0,
  },
  taxRowStats: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(100px, 100%), 1fr))",
    gap: "0.5rem",
  },
  taxStatLabel: {
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-muted)",
    textTransform: "uppercase",
    letterSpacing: "0.05em",
    fontWeight: 600,
    marginBottom: "0.1rem",
  },
  taxStatQty: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    fontSize: "var(--k-fs-base)",
    fontWeight: 700,
    color: "var(--k-ink)",
  },
  taxStatUnit: {
    fontFamily: "inherit",
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 500,
    color: "var(--k-muted)",
    marginLeft: 2,
  },
  taxStatValue: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    fontSize: "var(--k-fs-xs)",
    color: "var(--k-muted)",
    marginTop: 1,
  },
  taxStatExtra: {
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-success)",
    fontWeight: 600,
    marginTop: 1,
  },
  taxRowHint: {
    display: "flex",
    gap: "0.4rem",
    padding: "0.4rem 0.55rem",
    background: "var(--k-surface-2)",
    borderRadius: "var(--k-r-sm)",
    fontSize: "var(--k-fs-xs)",
    color: "var(--k-ink)",
    lineHeight: 1.4,
  },
  // Optimization-suggestion card (2026-05-09).
  // Distinct visual style (blue accent border + light gradient) so it
  // doesn't blend into the regular row stats. The amber warning line
  // at the bottom is the legal caveat — visually heavy on purpose.
  taxRowOptimization: {
    marginTop: "0.5rem",
    padding: "0.6rem 0.7rem",
    background: "linear-gradient(135deg, #e3f2fd 0%, #f0f7ff 70%, #fbfdff 100%)",
    border: "1px solid #90caf9",
    borderLeft: "3px solid #0d47a1",
    borderRadius: "var(--k-radius)",
    display: "flex",
    flexDirection: "column",
    gap: "0.45rem",
  },
  taxRowOptimizationHeader: {
    display: "flex",
    alignItems: "center",
    gap: "0.4rem",
    flexWrap: "wrap",
  },
  taxRowOptimizationTitle: {
    fontSize: "var(--k-fs-xs)",
    fontWeight: 700,
    color: "var(--k-blue)",
    flex: 1,
    minWidth: 0,
  },
  taxRowOptimizationDelta: {
    fontSize: "var(--k-fs-xs)",
    fontWeight: 700,
    color: "var(--k-success-strong)",
    background: "var(--k-success-bg)",
    border: "1px solid #a5d6a7",
    padding: "0.15rem 0.45rem",
    borderRadius: "var(--k-r-pill)",
  },
  taxRowOptimizationGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(120px, 1fr))",
    gap: "0.5rem",
  },
  taxRowOptimizationLabel: {
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-muted)",
    fontWeight: 600,
    textTransform: "uppercase",
    letterSpacing: "0.03em",
    marginBottom: "0.1rem",
  },
  taxRowOptimizationValue: {
    fontSize: "var(--k-fs-md)",
    fontWeight: 800,
    color: "var(--k-blue)",
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  taxRowOptimizationValueMuted: {
    fontSize: "var(--k-fs-base)",
    fontWeight: 600,
    color: "var(--k-muted)",
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    textDecoration: "line-through",
  },
  taxRowOptimizationValueHighlight: {
    fontSize: "var(--k-fs-md)",
    fontWeight: 800,
    color: "var(--k-success-strong)",
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  // Subtotal-preservation receipt — proves qty × unit_price recomposes
  // to the original bill amount. Sits between the grid and rationale.
  // Lives on a white card to stand apart from the gradient background.
  taxRowOptimizationSubtotalProof: {
    fontSize: "var(--k-fs-xs)",
    color: "var(--k-ink)",
    lineHeight: 1.55,
    background: "var(--k-surface)",
    border: "1px solid #cfe3f6",
    borderRadius: "var(--k-r-sm)",
    padding: "0.4rem 0.55rem",
    display: "flex",
    flexWrap: "wrap",
    alignItems: "center",
    gap: "0.35rem",
  },
  taxRowOptimizationExactBadge: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.25rem",
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 700,
    color: "var(--k-success-strong)",
    background: "var(--k-success-bg)",
    border: "1px solid #a5d6a7",
    padding: "0.15rem 0.45rem",
    borderRadius: "var(--k-r-pill)",
    whiteSpace: "nowrap",
  },
  taxRowOptimizationDriftBadge: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.25rem",
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 700,
    color: "var(--k-warn-ink)",
    background: "var(--k-warn-bg-3)",
    border: "1px solid #ffcc80",
    padding: "0.15rem 0.45rem",
    borderRadius: "var(--k-r-pill)",
    whiteSpace: "nowrap",
  },
  taxRowOptimizationRationale: {
    fontSize: "var(--k-fs-xs)",
    color: "var(--k-ink)",
    lineHeight: 1.45,
    background: "var(--k-surface)",
    border: "1px dashed #b3d4f0",
    borderRadius: "var(--k-r-sm)",
    padding: "0.4rem 0.55rem",
  },
  taxRowOptimizationWarning: {
    display: "flex",
    gap: "0.4rem",
    padding: "0.4rem 0.55rem",
    background: "var(--k-warn-bg-3)",
    border: "1px solid #ffcc80",
    borderRadius: "var(--k-r-sm)",
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-warn-ink)",
    lineHeight: 1.45,
  },
  // ── Audit-risk pill (2026-05-11) ─────────────────────────────────
  // Sits directly under the headline grid so the "can this survive an
  // audit?" signal is impossible to miss. Background swaps to match
  // severity.
  taxRowOptimizationRiskPill: {
    display: "flex",
    alignItems: "flex-start",
    gap: "0.4rem",
    padding: "0.4rem 0.55rem",
    borderRadius: "var(--k-r-sm)",
    fontSize: "var(--k-fs-2xs)",
    lineHeight: 1.45,
  },
  taxRowOptimizationRiskLow: {
    background: "var(--k-success-bg)",
    border: "1px solid #a5d6a7",
    color: "var(--k-success-strong)",
  },
  taxRowOptimizationRiskModerate: {
    background: "var(--k-warn-bg-3)",
    border: "1px solid #ffcc80",
    color: "var(--k-warn-ink)",
  },
  taxRowOptimizationRiskHigh: {
    background: "var(--k-danger-bg)",
    border: "1px solid #ef9a9a",
    color: "var(--k-danger)",
  },
  // ── Action row (Apply / Recalculate / Why) ────────────────────────
  taxRowOptimizationActions: {
    display: "flex",
    alignItems: "center",
    gap: "0.4rem",
    flexWrap: "wrap",
  },
  taxRowOptimizationApplyBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.3rem",
    padding: "0.35rem 0.7rem",
    background: "var(--k-success-strong)",
    color: "#fff",
    border: "1px solid #1b5e20",
    borderRadius: "var(--k-r-sm)",
    fontSize: "var(--k-fs-xs)",
    fontWeight: 700,
    cursor: "pointer",
  },
  taxRowOptimizationRecalcBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.3rem",
    padding: "0.35rem 0.65rem",
    background: "var(--k-surface)",
    color: "var(--k-blue)",
    border: "1px solid #90caf9",
    borderRadius: "var(--k-r-sm)",
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 600,
    cursor: "pointer",
  },
  taxRowOptimizationWhyBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.25rem",
    padding: "0.35rem 0.55rem",
    background: "transparent",
    color: "var(--k-blue)",
    border: "1px dashed #90caf9",
    borderRadius: "var(--k-r-sm)",
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 600,
    cursor: "pointer",
  },
  taxRowOptimizationStaleHint: {
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-warn-ink)",
    fontStyle: "italic",
  },
  taxRowOptimizationApplyOk: {
    display: "flex",
    alignItems: "center",
    gap: "0.35rem",
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-success-strong)",
    background: "var(--k-success-bg)",
    border: "1px solid #a5d6a7",
    borderRadius: "var(--k-r-sm)",
    padding: "0.35rem 0.55rem",
  },
  taxRowOptimizationApplyWarn: {
    display: "flex",
    alignItems: "flex-start",
    gap: "0.4rem",
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-warn-ink)",
    background: "var(--k-warn-bg-3)",
    border: "1px solid #ffcc80",
    borderRadius: "var(--k-r-sm)",
    padding: "0.4rem 0.55rem",
    lineHeight: 1.45,
  },
  // Per-row distribution breakdown — rendered inside the apply-result
  // notice when multiple rows share an HS and we auto-split the
  // suggestion (2026-05-11). Compact grid: row-label | qty × unit |
  // line total | in/out-of-band badge.
  taxRowOptimizationDistTable: {
    display: "flex",
    flexDirection: "column",
    gap: "0.25rem",
    marginTop: "0.2rem",
  },
  taxRowOptimizationDistRow: {
    display: "grid",
    gridTemplateColumns: "auto 1fr auto auto",
    gap: "0.45rem",
    alignItems: "center",
    padding: "0.3rem 0.45rem",
    background: "var(--k-surface)",
    border: "1px solid #e0eef8",
    borderRadius: "var(--k-r-xs)",
    fontSize: "var(--k-fs-2xs)",
  },
  taxRowOptimizationDistLabel: {
    fontWeight: 700,
    color: "var(--k-blue)",
  },
  taxRowOptimizationDistQty: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    color: "var(--k-ink)",
  },
  taxRowOptimizationDistTotal: {
    fontWeight: 700,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    color: "var(--k-ink)",
  },
  taxRowOptimizationDistBadgeOk: {
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 700,
    color: "var(--k-success-strong)",
    background: "var(--k-success-bg)",
    border: "1px solid #a5d6a7",
    padding: "0.1rem 0.4rem",
    borderRadius: "var(--k-r-pill)",
    whiteSpace: "nowrap",
  },
  taxRowOptimizationDistBadgeWarn: {
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 700,
    color: "var(--k-warn-ink)",
    background: "var(--k-warn-bg-3)",
    border: "1px solid #ffcc80",
    padding: "0.1rem 0.4rem",
    borderRadius: "var(--k-r-pill)",
    whiteSpace: "nowrap",
  },
  // ── Why-this-price disclosure ─────────────────────────────────────
  // Audit-anchor card that opens on click. Shows the math optimum, the
  // realistic band, weighted-avg cost, and the top reference purchase
  // bills the suggestion was anchored against.
  taxRowOptimizationWhy: {
    background: "var(--k-surface)",
    border: "1px solid #cfe3f6",
    borderRadius: "var(--k-r-sm)",
    padding: "0.55rem 0.7rem",
    display: "flex",
    flexDirection: "column",
    gap: "0.45rem",
  },
  taxRowOptimizationWhyHeader: {
    fontSize: "var(--k-fs-xs)",
    fontWeight: 700,
    color: "var(--k-blue)",
    textTransform: "uppercase",
    letterSpacing: "0.03em",
  },
  taxRowOptimizationWhyGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(160px, 1fr))",
    gap: "0.55rem",
  },
  taxRowOptimizationWhyValue: {
    fontSize: "var(--k-fs-base)",
    fontWeight: 700,
    color: "var(--k-blue)",
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  taxRowOptimizationWhyValueMuted: {
    fontSize: "var(--k-fs-base)",
    fontWeight: 700,
    color: "var(--k-muted)",
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  taxRowOptimizationWhyHint: {
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-muted)",
    lineHeight: 1.4,
    marginTop: "0.15rem",
  },
  taxRowOptimizationWhySubheader: {
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 700,
    color: "var(--k-ink)",
    marginTop: "0.2rem",
  },
  taxRowOptimizationRefBills: {
    display: "flex",
    flexDirection: "column",
    gap: "0.3rem",
  },
  taxRowOptimizationRefBill: {
    display: "grid",
    gridTemplateColumns: "auto 1fr auto",
    gap: "0.5rem",
    alignItems: "center",
    padding: "0.35rem 0.5rem",
    background: "#f5fbff",
    border: "1px solid #e0eef8",
    borderRadius: "var(--k-r-xs)",
    fontSize: "var(--k-fs-2xs)",
  },
  taxRowOptimizationRefBillNum: {
    fontWeight: 700,
    color: "var(--k-blue)",
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  taxRowOptimizationRefBillMeta: {
    color: "var(--k-muted)",
  },
  taxRowOptimizationRefBillPrice: {
    fontWeight: 700,
    color: "var(--k-ink)",
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  // Phase B additions ───────────────────────────────────────────────
  periodSelect: {
    background: "var(--k-surface)",
    color: "var(--k-ink)",
    border: `1px solid var(--k-line-strong)`,
    borderRadius: "var(--k-radius)",
    padding: "0.3rem 0.55rem",
    fontSize: "var(--k-fs-xs)",
    fontWeight: 600,
    cursor: "pointer",
    outline: "none",
    minWidth: 130,
  },
  taxFlagPill: {
    display: "inline-block",
    marginLeft: "0.35rem",
    padding: "0 0.35rem",
    borderRadius: "var(--k-r-pill)",
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 700,
    color: "var(--k-warn-ink)",
    backgroundColor: "var(--k-warn-bg-3)",
    border: "1px solid #ffcc80",
    textTransform: "uppercase",
    letterSpacing: "0.04em",
    verticalAlign: "middle",
  },
  taxStatHighlight: {
    padding: "0.3rem 0.4rem",
    background: "var(--k-success-bg)",
    border: "1px solid #a5d6a7",
    borderRadius: "var(--k-r-sm)",
  },
  taxRowSubMeta: {
    display: "flex",
    flexWrap: "wrap",
    gap: "0.5rem",
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-muted)",
  },
  taxRowAging: {
    color: "var(--k-warn-ink)",
    fontWeight: 600,
  },
  taxRowPending: {
    color: "#0277bd",
    fontWeight: 600,
  },
  taxRowManualOnly: {
    color: "var(--k-warn-ink)",
    fontWeight: 600,
  },
  taxRowDisputed: {
    color: "var(--k-danger)",
    fontWeight: 600,
  },
  // Reset-to-original button — sits beside Refresh in the panel header.
  // Muted amber so it reads as "undo / revert" rather than "destructive".
  resetBillBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.25rem",
    padding: "0.3rem 0.6rem",
    background: "var(--k-warn-bg-3)",
    color: "var(--k-warn-ink)",
    border: "1px solid #ffcc80",
    borderRadius: "var(--k-radius)",
    fontSize: "var(--k-fs-xs)",
    fontWeight: 600,
    cursor: "pointer",
    fontFamily: "inherit",
  },
  // Click-target for the entire title row of the Tax Claim Snapshot.
  // Looks like a row, behaves like a button.
  taxPanelToggle: {
    display: "flex",
    alignItems: "center",
    justifyContent: "space-between",
    gap: "0.5rem",
    width: "100%",
    padding: 0,
    margin: 0,
    border: "none",
    background: "transparent",
    cursor: "pointer",
    textAlign: "left",
    fontFamily: "inherit",
  },
  // Inline summary shown next to the title when the panel is collapsed —
  // gives the operator the punchline (claimable + net + warning count)
  // without expanding.
  taxCollapsedSummary: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.4rem",
    flexWrap: "wrap",
    fontSize: "var(--k-fs-xs)",
    color: "var(--k-ink)",
  },
  taxCollapsedWarnPill: {
    display: "inline-flex",
    alignItems: "center",
    padding: "0.1rem 0.45rem",
    borderRadius: "var(--k-r-pill)",
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 700,
    color: "var(--k-warn-ink)",
    backgroundColor: "var(--k-warn-bg-3)",
    border: "1px solid #ffcc80",
  },
  taxWarnings: {
    marginTop: "0.85rem",
    padding: "0.6rem 0.75rem",
    background: "var(--k-warn-bg-2)",
    border: "1px solid #ffe082",
    borderRadius: "var(--k-radius)",
    display: "flex",
    flexDirection: "column",
    gap: "0.35rem",
  },
  taxWarningRow: {
    display: "flex",
    gap: "0.35rem",
    fontSize: "var(--k-fs-xs)",
    color: "#5d4037",
    lineHeight: 1.4,
  },
  taxComplianceFooter: {
    marginTop: "0.65rem",
    padding: "0.4rem 0",
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-muted)",
    fontStyle: "italic",
    borderTop: `1px dashed var(--k-line)`,
    textAlign: "center",
  },
  tableWrap: {
    width: "100%",
    overflowX: "auto",
    border: `1px solid var(--k-line)`,
    borderRadius: "var(--k-radius)",
  },
  table: { width: "100%", borderCollapse: "collapse", tableLayout: "fixed" },
  thead: { backgroundColor: "var(--k-surface-2)" },
  th: {
    padding: "0.6rem 0.5rem",
    textAlign: "left",
    fontSize: "var(--k-fs-xs)",
    fontWeight: 700,
    color: "var(--k-muted)",
    textTransform: "uppercase",
    letterSpacing: "0.03em",
    borderBottom: `1px solid var(--k-line)`,
  },
  td: {
    padding: "0.4rem 0.5rem",
    fontSize: "var(--k-fs-sm)",
    borderBottom: `1px solid var(--k-line)`,
    verticalAlign: "middle",
  },
  tableInput: {
    width: "100%",
    padding: "0.35rem 0.5rem",
    border: `1px solid var(--k-line-strong)`,
    borderRadius: "var(--k-r-xs)",
    fontSize: "var(--k-fs-sm)",
    backgroundColor: "var(--k-surface)",
  },
  narrowPermissionBanner: {
    display: "flex",
    alignItems: "flex-start",
    gap: "0.5rem",
    padding: "0.65rem 0.85rem",
    backgroundColor: colors.warnBg,
    color: "var(--k-ink)",
    borderRadius: "var(--k-r-sm)",
    marginBottom: "1rem",
    fontSize: "var(--k-fs-sm)",
    border: `1px solid ${colors.warnBorder}`,
    lineHeight: 1.4,
  },
  readOnlyCell: {
    backgroundColor: "var(--k-surface-2)",
    color: "var(--k-ink)",
    fontSize: "var(--k-fs-xs)",
    overflow: "hidden",
    textOverflow: "ellipsis",
    whiteSpace: "nowrap",
  },
  readOnlyInput: {
    backgroundColor: "var(--k-surface-2)",
    cursor: "not-allowed",
    pointerEvents: "none",
  },
  readOnlyText: {
    padding: "0.35rem 0.5rem",
    fontSize: "var(--k-fs-sm)",
    color: "var(--k-ink)",
    fontWeight: 600,
  },
  muted: { color: "#9ca3af", fontStyle: "italic" },
  gridHint: {
    margin: "0.5rem 0 0.6rem",
    fontSize: "var(--k-fs-xs)",
    color: "var(--k-muted)",
    lineHeight: 1.4,
  },
  bulkApplyBar: {
    display: "flex",
    alignItems: "center",
    gap: "0.65rem",
    flexWrap: "wrap",
    padding: "0.55rem 0.85rem",
    marginBottom: "0.65rem",
    borderRadius: "var(--k-radius)",
    border: `1px solid var(--k-line)`,
    backgroundColor: "var(--k-surface-2)",
  },
  bulkApplyLabel: { fontSize: "var(--k-fs-sm)", color: "var(--k-ink)", fontWeight: 500 },
  // Grouped ⇄ Individual lines segmented toggle.
  viewToggle: {
    display: "inline-flex",
    flexWrap: "wrap",
    maxWidth: "100%",
    borderRadius: "var(--k-radius)",
    border: `1px solid var(--k-line-strong)`,
    overflow: "hidden",
    backgroundColor: "var(--k-surface)",
  },
  viewToggleBtn: {
    minHeight: "var(--ui-btn-h, 44px)",
    padding: "0.35rem 0.7rem",
    fontSize: "var(--k-fs-xs)",
    fontWeight: 600,
    color: "var(--k-muted)",
    backgroundColor: "var(--k-surface)",
    border: "none",
    cursor: "pointer",
    whiteSpace: "normal",
  },
  viewToggleBtnActive: { backgroundColor: "var(--k-accent-solid, var(--k-blue))", color: "#fff" },
  // Grouped table affordances.
  groupedRow: { backgroundColor: "#fbfcfe" },
  groupMeta: {
    marginTop: 2,
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-muted)",
    fontStyle: "italic",
  },
  // Static helper copy, so nowrap is safe here — the "never nowrap" rule is
  // about user-supplied names, which collapse into look-alikes when truncated.
  priceMeta: {
    marginTop: 2,
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-muted)",
    fontStyle: "italic",
    whiteSpace: "nowrap",
    textAlign: "right",
  },
  adjustRow: { background: "var(--k-surface-2)" },
  adjustCell: {
    padding: "0.5rem 0.75rem 0.75rem 1.1rem",
    borderBottom: `1px solid var(--k-line)`,
    borderLeft: `3px solid var(--k-blue)`,
  },
  // auto-fit + min() so the controls stack on a phone with no media query
  adjustWrap: { display: "flex", flexWrap: "wrap", alignItems: "flex-start", gap: "0.6rem" },
  adjustLabel: {
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 600,
    color: "var(--k-muted)",
    alignSelf: "center",
  },
  segmented: {
    display: "inline-flex",
    border: `1px solid var(--k-line-strong)`,
    borderRadius: "var(--k-r-sm)",
    overflow: "hidden",
  },
  segBtn: {
    padding: "0.4rem 0.7rem",
    fontSize: "var(--k-fs-xs)",
    border: "none",
    background: "var(--k-surface)",
    color: "var(--k-muted)",
    cursor: "pointer",
    minHeight: "var(--ui-control-h, 36px)",
  },
  segBtnOn: { background: "var(--k-accent-solid, var(--k-blue))", color: "#fff", fontWeight: 600 },
  exactBox: {
    flex: "1 1 min(320px, 100%)",
    background: "var(--k-surface)",
    border: `1px solid var(--k-line)`,
    borderRadius: "var(--k-r-sm)",
    padding: "0.5rem 0.6rem",
  },
  exactLabel: {
    display: "block",
    fontSize: "var(--k-fs-2xs)",
    fontWeight: 600,
    color: "var(--k-ink)",
    marginBottom: "0.3rem",
  },
  exactDerived: { marginTop: "0.35rem", fontSize: "var(--k-fs-xs)", color: "var(--k-ink)" },
  clearExactBtn: {
    padding: "0.35rem 0.6rem",
    fontSize: "var(--k-fs-2xs)",
    borderRadius: "var(--k-r-xs)",
    minHeight: "var(--ui-control-h, 36px)",
    border: `1px solid var(--k-line-strong)`,
    background: "var(--k-surface)",
    color: "var(--k-muted)",
    cursor: "pointer",
  },
  requiredHint: { marginTop: 2, fontSize: "var(--k-fs-2xs)", color: colors.warn, fontWeight: 700 },
  stockHint: {
    marginTop: 2,
    fontSize: "var(--k-fs-2xs)",
    color: "var(--k-danger)",
    fontWeight: 700,
    lineHeight: 1.3,
  },
  totalsBox: {
    marginTop: "1rem",
    padding: "0.75rem 1rem",
    backgroundColor: "var(--k-surface-2)",
    borderRadius: "var(--k-radius)",
    maxWidth: 360,
    marginLeft: "auto",
  },
  totalsRow: {
    display: "flex",
    justifyContent: "space-between",
    fontSize: "var(--k-fs-base)",
    color: "var(--k-ink)",
    padding: "0.2rem 0",
  },
};
