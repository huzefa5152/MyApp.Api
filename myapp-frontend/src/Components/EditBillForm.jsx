import { useState, useEffect, useMemo, useRef } from "react";
import BillTaxTreatmentField, {
  isOutsideFbr,
  taxLabel,
  outsideFbrRate,
} from "./BillTaxTreatmentField";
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
  MdDelete,
} from "react-icons/md";
import {
  getInvoiceById,
  updateInvoice,
  updateInvoiceItemTypes,
  updateInvoiceItemTypesAndQty,
  setPrintGrouping,
  getStockPricing,
} from "../api/invoiceApi";
import { getItemTypes } from "../api/itemTypeApi";
import { getNonInventoryItemsByCompany } from "../api/nonInventoryItemApi";
import { getClientsByCompany } from "../api/clientApi";
import { getDivisionsByCompany } from "../api/divisionApi";
import { getAllUnits } from "../api/unitsApi";
import { getClaimSummary } from "../api/taxClaimApi";
import QuantityInput from "./QuantityInput";
import { isDecimalUnit } from "../utils/formatQuantity";
import { getFbrApplicableScenarios } from "../api/fbrApi";
import { formStyles, modalSizes, formShell, formBodyFill, colors } from "../theme";
import {
  ADVANCE_TAX_OPTIONS,
  advanceTaxLabel,
  findAdvanceTax,
  advanceTaxAmount,
  advanceTaxKeyOf,
} from "../config/advanceTax";
import { usePermissions } from "../contexts/PermissionsContext";
import { useAuth } from "../contexts/AuthContext";
import LookupAutocomplete from "./LookupAutocomplete";
import RichText from "./RichText";
import SearchableItemTypeSelect from "./SearchableItemTypeSelect";
import { descriptionAfterPick } from "../utils/lineDescription";
import { lineStock } from "../utils/lineStock";
import LineGoodsNote from "./bill/LineGoodsNote";
import NewItemChip from "./NewItemChip";
import { itemTypesForBook, BOOK_BILL, BOOK_INVOICE } from "../utils/itemTypeBooks";
import { matchesScenarioSaleType, DEFAULT_SALE_TYPE } from "../utils/saleType";
import TaxRateNotice from "./TaxRateNotice";
import BillStep from "./bill/BillStep";
import BillChecklist from "./bill/BillChecklist";
import BillTotals from "./bill/BillTotals";
import {
  BILL_ANCHORS,
  rateBlockText,
  billChecklist,
  salesTaxBase,
  isThirdScheduleSaleType,
} from "../utils/billEntry";
import useImportedTaxRates from "../hooks/useImportedTaxRates";
import useSroOptions from "../hooks/useSroOptions";
import SroReferenceFields from "./bill/SroReferenceFields";
import BulkItemTypeBar from "./BulkItemTypeBar";
import ItemTypeForm from "./ItemTypeForm";
import AttachmentManager from "./AttachmentManager";
import useScrollToError from "../hooks/useScrollToError";
import BillNumberField from "./BillNumberField";
import {
  amountStock,
  fifoQuantityForAmount,
  fifoTierText,
  partUnitNote,
  rowStockQuantity,
} from "../utils/fifoPricing";

// The Customer Portal addresses a document by its NUMBER
// (GET /portal/{token}/invoices/{invoiceNumber}), so changing it breaks a link
// already shared for that bill. The portal's own list still resolves, so this
// is a warning and not a refusal — but the operator is the only one who can
// tell the customer, which is why it is said here rather than left to be found.
const PORTAL_RENUMBER_CAUTION =
  "A portal link already shared for this bill points at its old number and will stop working.";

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
export default function EditBillForm({
  invoiceId,
  onClose,
  onSaved,
  readOnly: readOnlyProp = false,
  billsMode = false,
  fbrEnabled = true,
  stockHardBlock = false,
  inventoryOverlay = false,
}) {
  // FBR-off Invoices tab (2026-08-11): print-grouping selection ONLY — item type,
  // quantity and every other field are read-only so no qty/overlay edit can move
  // stock. Implemented by shadowing readOnly (reuses the proven read-only render:
  // locked cells, hidden Save, "Close" footer). The grouping selector is rendered
  // interactive regardless and persists via the dedicated print-grouping endpoint.
  // 2026-09-02: the FBR-off Invoices tab is NO LONGER read-only. It used to
  // shadow readOnly so that nothing there could move stock, which left the
  // operator with a "View Bill" screen and no Save at all -- the only way to
  // correct a classification or redistribute a line was the Bills tab. The tab
  // now behaves as it always did with FBR on: Item Type, Qty, Unit Price and
  // the line amount are editable, and the total-preservation guard keeps the
  // bill's own total where it was, so a stock movement can only be re-pointed,
  // never invented. Kept as a constant so the grouping-only copy below still
  // has something to hang off if the policy is ever restored.
  const groupingOnly = false;
  // A document brought in by a ledger import carries a TOTAL from the books it
  // came from and no line items -- the workbook records a reference and an
  // amount, never which products were sold, and inventing lines would invent an
  // unauditable fact. UpdateAsync refuses to edit one, so the form must not
  // offer a Save that is certain to fail.
  const [isMigrated, setIsMigrated] = useState(false);
  const readOnly = readOnlyProp || isMigrated;
  // billsMode: true when this form is mounted from the Bills tab. Hides
  // the Item Type column + picker and the bulk-apply toolbar (item-type
  // classification is the Invoices tab's responsibility). Existing item-
  // type bindings on the bill are preserved on save — Bills mode just
  // doesn't expose editing them. HS Code, Sale Type, scenario stay visible.
  //
  // forceItemTypeAndQty: the old Invoices tab forced an item-type / quantity
  // edit kept as an FBR adjustment overlay. The importer has one Invoices
  // screen and never adjusts for FBR (2026-10-28), so it is off for good and
  // every save writes the invoice itself (writeMode "bill").
  const forceItemTypeAndQty = false;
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
  const [items, setItems] = useState([]);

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
  const [itemTypes, setItemTypes] = useState([]);
  // Per-company Non-Inventory Items (GL-account shortcut lines: Freight, Discount, …).
  // Loaded once the bill's company is known; a company with GL off / no items
  // resolves to [] and the picker just shows item types.
  const [nonInvItems, setNonInvItems] = useState([]);
  // Buyer reassignment — only meaningful for standalone bills (no
  // linked challan). Loaded lazily after the bill itself comes back so
  // we know which company's client list to pull. clientId starts as the
  // bill's existing buyer.
  const [clients, setClients] = useState([]);
  const [clientId, setClientId] = useState("");
  // Division is editable here (2026-07-14) — moving a bill re-tags its GL +
  // stock. Populated from the loaded bill; options fetched per company below.
  const [divisions, setDivisions] = useState([]);
  const [divisionId, setDivisionId] = useState("");
  // Units list — gates each row's quantity input on the picked UOM
  // (decimal allowed for KG/Liter/etc., integer-only for Pcs/SET/etc.).
  const [units, setUnits] = useState([]);
  // Grouped-by-Item-Type ⇄ Individual-lines view toggle (invoice mode).
  // Default grouped — mirrors the FBR submission granularity.
  const [groupedView, setGroupedView] = useState(true);
  const [gstRate, setGstRate] = useState(18);
  // SRB / no-tax bill: a sale outside FBR (company switch AllowNonFbrBills).
  const [taxTreatment, setTaxTreatment] = useState("FBR");
  const outsideFbr = isOutsideFbr(taxTreatment);
  // Only a buyer we KNOW is unregistered: an unloaded client list says nothing.
  const billClient = clients.find((c) => String(c.id) === String(clientId));
  const buyerUnregistered =
    !!billClient && (billClient.registrationType || "").toLowerCase() !== "registered";
  // Withholding tax (income tax that sits ON TOP of GST — never changes
  // subtotal / GST / grand total). "none" | "rate" (a %) | "amount" (fixed PKR).
  // Prefilled from the loaded bill below.
  const [whtMode, setWhtMode] = useState("none");
  // Advance income tax (236G/236H) is the mirror of withholding tax, so it is
  // edited the same way. It was on the create forms but not here, which meant
  // a bill issued without it could never have it added -- and one issued with
  // it could not have it corrected.
  const [advTaxKey, setAdvTaxKey] = useState("");
  // What each line's item type is worth on hand, so the LINE AMOUNT can be
  // entered here exactly as it is on the create form: type the amount, and the
  // quantity follows at the stock's own weighted-average cost.
  const [stockPricing, setStockPricing] = useState({});
  const [whtRate, setWhtRate] = useState("");
  // Further tax (s.3(1A)) -- part of the supply's tax, so INSIDE the grand
  // total. Loaded from the bill below; a bill written before further tax
  // existed has none, which reads as an empty field.
  const [furtherTaxRate, setFurtherTaxRate] = useState("");
  const [whtAmount, setWhtAmount] = useState("");
  const [billDate, setBillDate] = useState("");
  // The bill number is editable here, but only while nothing has gone to
  // FBR under it (see billNumberLock below). Held as text so the box can be
  // cleared while typing; null is sent when it is unchanged.
  const [billNumber, setBillNumber] = useState("");
  const [billNumberOk, setBillNumberOk] = useState(true);
  const [paymentTerms, setPaymentTerms] = useState("");
  const [paymentMode, setPaymentMode] = useState("");
  const [documentType, setDocumentType] = useState(4);
  const [loading, setLoading] = useState(true);
  // Bulk-apply mode for the "Apply same Item Type to all rows" UX.
  const [bulkApplyMode, setBulkApplyMode] = useState("all");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");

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
  // Error banner is at the top of a scrollable modal body; on a failed save the
  // user is usually scrolled down at the Save button and never sees it. Scroll
  // it into view whenever an error appears (server 409 or client validation).
  const errorRef = useRef(null);
  useEffect(() => {
    if (error) errorRef.current?.scrollIntoView({ behavior: "smooth", block: "center" });
  }, [error]);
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
        // Parallel fan-out + companyId-aware refire (#5 — 2026-05-12).
        // Round 1: fire invoice / units / item-types together (item-types
        // without companyId for fast first paint — uses legacy alpha
        // sort). Round 2 (kicked off non-blocking after invoice resolves):
        // refetch item-types WITH companyId so the dropdown gets the
        // per-company on-hand sort + AvailableQty chips. Operators in
        // a slow connection see a usable dropdown immediately;
        // everyone else only sees a brief flash before the sorted
        // version replaces it.
        const [{ data }, typesRes, unitsRes] = await Promise.all([
          getInvoiceById(invoiceId),
          getItemTypes().catch(() => ({ data: [] })),
          getAllUnits().catch(() => ({ data: [] })),
        ]);
        setInvoice(data);
        // Bill-mode source-of-truth: every InvoiceItem field as the
        // bill carries it. Used to seed both `items[]` (when no
        // Invoice-mode overlay applies) AND originalItemsRef (which
        // anchors the HS-change reset + the "Reset to bill values"
        // button).
        const billItems = data.items.map((it) => ({ ...it }));

        // Invoice-mode overlay (2026-05-12 — narrowed scope):
        // The InvoiceItemAdjustment overlay carries ONLY the
        // numerical decomposition the operator filed for FBR
        // tax-claim optimization (qty / unit_price / line_total).
        // Item Type / UOM / HS Code / Sale Type / Description are
        // legitimate bill data and live on InvoiceItem — those
        // always render off bi.* directly so the printed bill and
        // Tax Invoice stay accurate. Bill mode ignores the overlay
        // entirely.
        const editableItems = billItems.map((bi) => {
          if (!forceItemTypeAndQty || !bi.adjustment) return { ...bi };
          const adj = bi.adjustment;
          const next = { ...bi };
          if (adj.adjustedQuantity != null) next.quantity = adj.adjustedQuantity;
          if (adj.adjustedUnitPrice != null) next.unitPrice = adj.adjustedUnitPrice;
          if (adj.adjustedLineTotal != null) next.lineTotal = adj.adjustedLineTotal;
          return next;
        });
        setItems(editableItems);
        // originalItemsRef ALWAYS holds the raw bill values — the
        // overlay is never the source of truth.
        originalItemsRef.current = billItems.map((it) => ({ ...it }));
        setItemTypes(typesRes.data || []);
        setUnits(unitsRes.data || []);
        setClientId(data.clientId ? String(data.clientId) : "");
        setDivisionId(data.divisionId ? String(data.divisionId) : "");
        setGstRate(data.gstRate ?? 18);
        setTaxTreatment(data.taxTreatment || "FBR");
        // Print grouping: the importer prints one document, the Invoice
        // (TaxInvoice template), so the toggle reads and writes its flag.
        // null → individual lines.
        setGroupedView(data.printGroupTaxInvoiceByItemType ?? false);
        // Withholding tax — prefill from the loaded bill: a stored rate → rate
        // mode; else a non-zero stored amount → fixed-amount mode; else off.
        if (data.withholdingTaxRate != null) {
          setWhtMode("rate");
          setWhtRate(String(data.withholdingTaxRate));
        } else if (data.withholdingTaxAmount) {
          setWhtMode("amount");
          setWhtAmount(String(data.withholdingTaxAmount));
        } else {
          setWhtMode("none");
        }
        // Further tax is independent of the withholding chain above -- a bill
        // can carry either, both or neither.
        if (data.furtherTaxRate != null && Number(data.furtherTaxRate) > 0) {
          setFurtherTaxRate(String(data.furtherTaxRate));
        }
        setIsMigrated(!!data.isMigrated);
        // Show the choice the bill was issued with, not an empty box.
        setAdvTaxKey(advanceTaxKeyOf(data.advanceTaxSection, data.advanceTaxFilerActive));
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
          // FBR scenarios only apply when the company has FBR integration on.
          if (fbrEnabled) {
            getFbrApplicableScenarios(data.companyId)
              .then(({ data: sc }) => setScenarios(sc?.scenarios || []))
              .catch(() => setScenarios([]));
          }
          // Load the company's clients so the operator can reassign the
          // buyer on a standalone bill (challan-linked bills get the
          // same dropdown but disabled — see lockClient below).
          getClientsByCompany(data.companyId)
            .then((res) => setClients(res.data || []))
            .catch(() => setClients([]));
          // Company's divisions so the bill can be re-homed to another one.
          getDivisionsByCompany(data.companyId)
            .then((res) => setDivisions(res.data || []))
            .catch(() => setDivisions([]));
          // Per-company Non-Inventory Items for the unified item picker.
          getNonInventoryItemsByCompany(data.companyId, true)
            .then((res) => setNonInvItems(res.data || []))
            .catch(() => setNonInvItems([]));
          // Round-2 refire: re-fetch item types WITH companyId so the
          // dropdown gets per-company AvailableQty + on-hand sort. This
          // is non-blocking; the legacy-sort list from Round 1 above is
          // already on screen and gets seamlessly replaced.
          getItemTypes(data.companyId)
            .then((r) => setItemTypes(r.data || []))
            .catch(() => {
              /* keep round-1 list */
            });
        }
      } catch {
        setError("Failed to load bill.");
      } finally {
        setLoading(false);
      }
    };
    load();
  }, [invoiceId]);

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
    () => (outsideFbr ? null : scenarios.find((s) => s.code === scenarioCode) || null),
    [scenarios, scenarioCode, outsideFbr],
  );

  // The SRO reference shows when the scenario needs one, or a line carries one
  // from before a scenario change, which would otherwise file unseen.
  const sroOptions = useSroOptions(invoice?.companyId, chosenScenario, gstRate, billDate);
  const showSro =
    !outsideFbr &&
    (!!chosenScenario?.requiresSroReference ||
      items.some((i) => i.sroScheduleNo?.trim() || i.sroItemSerialNo?.trim()));
  const updateSro = (index, patch) =>
    setItems((prev) => prev.map((row, i) => (i === index ? { ...row, ...patch } : row)));

  // ── The rate the goods came in at ─────────────────────────────────────────
  // Same check as the create forms (Helpers/ImportedTaxRate): an edit that
  // leaves an item billed at a rate its GD / opening stock contradicts is
  // refused unless the scenario matches or a reason is written. The bill's own
  // stored reason is the starting value, so re-saving an overridden bill does
  // not ask again.
  const [rateReason, setRateReason] = useState("");
  useEffect(() => {
    if (invoice) setRateReason(invoice.taxRateOverrideReason || "");
  }, [invoice?.id]); // eslint-disable-line react-hooks/exhaustive-deps
  const pickedItemKey = items.map((it) => it.itemTypeId || "").join(",");
  const pickedItemIds = useMemo(
    () =>
      pickedItemKey
        .split(",")
        .map(Number)
        .filter((n) => n > 0),
    [pickedItemKey],
  );
  const widenForRate =
    chosenScenario &&
    (chosenScenario.saleType || "").trim().toLowerCase() !== DEFAULT_SALE_TYPE.toLowerCase()
      ? Number(chosenScenario.defaultRate)
      : null;
  const rateCheck = useImportedTaxRates(
    invoice?.companyId,
    outsideFbr ? [] : pickedItemIds,
    gstRate,
    { widenForRate },
  );
  const rateSplitNeeded = rateCheck.billRates.length > 1;
  // On this form the GST rate is its own field and does not follow the
  // scenario, so the one-click fix sets both.
  const rateSuggestion = useMemo(() => {
    if (rateCheck.enforced.length === 0 || rateCheck.billRates.length !== 1) return null;
    const target = rateCheck.billRates[0];
    const matches = scenarios.filter((sc) => Number(sc.defaultRate) === target);
    if (matches.length !== 1) return null;
    const sc = matches[0];
    return {
      label: `Bill under ${sc.code} (${target}%)`,
      hint: sc.defaultSroScheduleNo
        ? `Files under SRO schedule ${sc.defaultSroScheduleNo} with FBR's catalog serial: confirm the serial for these goods before filing.`
        : null,
      onApply: () => {
        setScenarioCode(sc.code);
        setGstRate(target);
      },
    };
  }, [rateCheck.enforced.length, rateCheck.billRates, scenarios]);
  // Saving is refused (here and on the server) until the scenario matches or a
  // reason is written, so the button says so instead of looking live. A reason
  // the bill was already saved with is prefilled above, so an overridden bill
  // stays saveable as it is.
  const rateBlocked = !readOnly && rateCheck.enforced.length > 0 && !rateReason.trim();

  // Item types compatible with the chosen scenario. Empty selection ("auto")
  // shows ALL item types — same fallback as the create form.
  // This one form serves both tabs, so the book follows the tab: the Bills
  // tab is the commercial book (no HS code) and the Invoices tab is the filed
  // one (HS code required). Off the overlay, both see every item type exactly
  // as they do today.
  const filteredItemTypes = useMemo(() => {
    const forBook = itemTypesForBook(
      itemTypes,
      inventoryOverlay,
      billsMode ? BOOK_BILL : BOOK_INVOICE,
    );
    // The scenario's sale-type filter belongs to the FILED book. It exists to
    // stop a mixed-sale-type bill that FBR rejects with 0052 -- but under the
    // overlay the bill is not what gets filed, and a commercial no-HS item
    // carries no sale type at all, so applying both filters leaves the picker
    // empty and the operator with nothing to choose.
    // On the Invoices tab the sale type still matters -- that IS the filing.
    if (inventoryOverlay && billsMode) return forBook;
    if (!chosenScenario) return forBook;
    // An item type with NO sale type counts as the standard-rate default
    // (utils/saleType.js) -- otherwise the bill's own item vanished from
    // this list and the picker rendered blank on edit.
    // Two exceptions keep the scenario an operator must use usable: an item
    // already on the bill is never hidden, and goods this company imported at
    // the scenario's rate are let in though they carry no sale type of their own.
    const onBill = new Set(pickedItemIds);
    return forBook.filter(
      (it) =>
        matchesScenarioSaleType(it, chosenScenario.saleType) ||
        onBill.has(Number(it.id)) ||
        rateCheck.importedAtRate.has(Number(it.id)),
    );
  }, [
    itemTypes,
    chosenScenario,
    inventoryOverlay,
    billsMode,
    pickedItemIds,
    rateCheck.importedAtRate,
  ]);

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

  // Prices for the item types actually on this bill.
  //
  // Fetched on BOTH tabs. Bills mode derives a quantity from the cost; the
  // Invoices tab does not, but it still needs the on-hand figure so a line
  // asking for more than exists can say so there as well.
  const pricedItemTypeIds = useMemo(
    () => [...new Set(items.map((i) => i.itemTypeId).filter(Boolean))].sort().join(","),
    [items],
  );
  useEffect(() => {
    const companyId = invoice?.companyId;
    if (!companyId || !pricedItemTypeIds) return;
    let cancelled = false;
    getStockPricing(companyId, pricedItemTypeIds, billDate)
      .then(({ data }) => {
        if (cancelled) return;
        setStockPricing(Object.fromEntries((data || []).map((x) => [x.itemTypeId, x])));
      })
      .catch(() => {
        /* pricing is a convenience; qty and rate stay typeable */
      });
    return () => {
      cancelled = true;
    };
  }, [invoice?.companyId, pricedItemTypeIds, billDate]);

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

  // Enter the line AMOUNT and let the rest follow. Two derivations, because
  // the two tabs mean different things by it:
  //
  //   Bills tab, plain standalone bill  -- the amount buys stock, so the
  //     quantity follows at the stock's weighted-average cost, exactly as on
  //     the create form (whole units unless the UOM allows decimals, and the
  //     amount snaps to what quantity x rate actually makes, so the bill sums
  //     to the figures on screen).
  //
  //   Anything else (Invoices tab, a challan-driven bill, an item with no
  //     stock) -- the QUANTITY is fixed and the rate absorbs the change. That
  //     is what redistributing a bill across lines means, and the
  //     total-preservation guard still watches the bill's own total.
  const updateLineTotal = (index, raw) => {
    setItems((prev) => {
      const next = [...prev];
      const row = { ...next[index], lineTotal: raw };
      const total = parseFloat(raw);
      if (!(total > 0)) {
        next[index] = row;
        return next;
      }

      const price = stockPricing[row.itemTypeId];
      const cost = Number(price?.unitCost);
      if (billsMode && isPlainStandalone && price?.canPrice && cost > 0) {
        // The typed amount is the source of truth: quantity rounds to a WHOLE
        // number and the rate absorbs the rounding, so the line comes to
        // exactly what was entered. The UOM does not decide the precision here
        // -- see the note in StandaloneInvoiceForm.deriveFromTotal.
        // FIFO by GD: the amount walks the GDs the sale will drain, in order.
        const rawQty = fifoQuantityForAmount(price, total) ?? total / cost;
        const qty = Math.max(1, Math.round(rawQty));
        const rate = Math.round((total / qty) * 1e12) / 1e12;
        next[index] = {
          ...row,
          quantity: String(qty),
          unitPrice: String(rate),
          // Stock gives up what the amount buys, not the whole units billed.
          amountStock: amountStock(rawQty, qty, rate, row.itemTypeId),
          lineTotal: String(Math.round(total * 100) / 100),
        };
        return next;
      }

      // No stock to price from (a challan-driven bill, the Invoices tab, or an
      // item with nothing on hand). The line's OWN quantity is the base, and it
      // is rounded to a whole number for the same reason as above: an entered
      // amount always yields a whole quantity, whatever the unit allows. The
      // rate then absorbs the rounding, so the line still comes to exactly what
      // was typed.
      //
      // Leaving the quantity alone here was the gap: a bill carrying 2099.9998
      // KG kept all four decimals and only the rate moved, so entering an
      // amount on an existing line never tidied the quantity the way the create
      // form does.
      const baseQty = parseFloat(row.quantity) || 0;
      const qty = baseQty > 0 ? Math.max(1, Math.round(baseQty)) : 1;
      const rate = Math.round((total / qty) * 1e12) / 1e12;
      next[index] = {
        ...row,
        quantity: String(qty),
        unitPrice: String(rate),
        lineTotal: String(Math.round(total * 100) / 100),
      };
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
    setItems(originalItemsRef.current.map((it) => ({ ...it })));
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

  // Apply a catalog row to one bill line. Sets ItemType + the inherited
  // FBR fields (UOM, HS Code, Sale Type, FbrUOMId). Clearing the
  // ItemType wipes the inherited fields so stale data doesn't ship to FBR.
  const _applyItemTypeToRow = (current, newId, pickedType) => {
    const next = { ...current };
    next.itemTypeId = newId || null;
    // Any catalog pick (or clear) replaces a pending new item.
    next.newItemType = null;
    // An item type and a non-inventory item are mutually exclusive on a line.
    if (newId) next.nonInventoryItemId = null;
    if (pickedType) {
      next.itemTypeName = pickedType.name || "";
      next.uom = pickedType.uom || "";
      next.fbrUOMId = pickedType.fbrUOMId || null;
      next.hsCode = pickedType.hsCode || "";
      next.saleType = pickedType.saleType || "";
      // utils/lineDescription.js: fill when empty or still the previous
      // item's own text; a typed description is never overwritten.
      next.description = descriptionAfterPick(
        current.description,
        current.itemTypeName,
        pickedType,
      );
    } else {
      next.itemTypeName = "";
      next.uom = "";
      next.fbrUOMId = null;
      next.hsCode = "";
      next.saleType = "";
    }
    return next;
  };

  // Non-Inventory pick — mutually exclusive with an item type. Records the
  // non-inv id, clears the item-type binding + inherited FBR fields, and
  // prefills description / UOM / price only when those are still empty
  // (this is a sales bill, so use the item's defaultSalePrice).
  const updateNonInventory = (index, n) => {
    setItems((prev) =>
      prev.map((row, i) => {
        if (i !== index) return row;
        if (!n) return { ...row, nonInventoryItemId: null };
        const next = {
          ...row,
          nonInventoryItemId: n.id,
          itemTypeId: null,
          itemTypeName: "",
          uom: row.uom,
          hsCode: "",
          saleType: "",
          fbrUOMId: null,
          newItemType: null,
        };
        next.description = descriptionAfterPick(row.description, row.itemTypeName, n);
        if (!row.uom?.trim()) next.uom = n.unitName || "";
        if ((!row.unitPrice || Number(row.unitPrice) === 0) && n.defaultSalePrice != null) {
          next.unitPrice = n.defaultSalePrice;
          next.lineTotal =
            Math.round((parseFloat(row.quantity) || 0) * n.defaultSalePrice * 100) / 100;
        }
        return next;
      }),
    );
  };

  // The stock guard as this form knows it (the page passes the company's hard
  // block). Only used for a pending NEW item, which has nothing on hand.
  const stockCompany = { inventoryTrackingEnabled: true, stockBlocksSale: stockHardBlock };
  // An FBR HS code the company has no item for: the line carries a PENDING
  // new item, made by the server inside the save's transaction.
  const pickNewItem = (index, pending) => {
    setItems((prev) =>
      prev.map((row, i) =>
        i !== index
          ? row
          : {
              ...row,
              itemTypeId: null,
              nonInventoryItemId: null,
              newItemType: pending,
              itemTypeName: pending.name,
              hsCode: pending.hsCode || "",
              uom: row.uom || pending.uom || "",
              fbrUOMId: pending.fbrUOMId || null,
              saleType: pending.saleType || "",
              description: descriptionAfterPick(row.description, row.itemTypeName, pending),
            },
      ),
    );
  };
  const renameNewItem = (index, name) => {
    setItems((prev) =>
      prev.map((row, i) =>
        i !== index || !row.newItemType
          ? row
          : {
              ...row,
              newItemType: { ...row.newItemType, name },
              itemTypeName: name,
              description: descriptionAfterPick(row.description, row.itemTypeName, { name }),
            },
      ),
    );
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

  // Bulk-apply a NON-INVENTORY item (charge) to all / empty rows — mirrors
  // updateNonInventory so the bulk picker's Non-Inventory section behaves like
  // the per-row one.
  const applyNonInvToAll = (n, mode = "all") => {
    if (!n) return;
    setItems((prev) =>
      prev.map((row) => {
        if (mode === "empty" && (row.itemTypeId || row.nonInventoryItemId)) return row;
        const next = {
          ...row,
          nonInventoryItemId: n.id,
          itemTypeId: null,
          itemTypeName: "",
          hsCode: "",
          saleType: "",
          fbrUOMId: null,
        };
        next.description = descriptionAfterPick(row.description, row.itemTypeName, n);
        if (!row.uom?.trim()) next.uom = n.unitName || "";
        if ((!row.unitPrice || Number(row.unitPrice) === 0) && n.defaultSalePrice != null) {
          next.unitPrice = n.defaultSalePrice;
          next.lineTotal =
            Math.round((parseFloat(row.quantity) || 0) * n.defaultSalePrice * 100) / 100;
        }
        return next;
      }),
    );
  };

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

  // An imported document has no lines to add up, so summing items[] showed
  // Rs. 0 on a document whose card correctly showed its real total -- it read
  // as data loss. Use what is stored.
  const computedSubtotal = items.reduce((s, i) => s + (parseFloat(i.lineTotal) || 0), 0);
  const subtotal = isMigrated ? Number(invoice?.subtotal || 0) : computedSubtotal;
  // 3rd Schedule goods are taxed on MRP x Qty (Helpers/SalesTaxBase). This
  // screen has no MRP box, so a line keeps the retail price it was saved with,
  // moved with its quantity -- exactly what the server does on save.
  const loadedItems = new Map((invoice?.items || []).map((x) => [x.id, x]));
  const taxBase = salesTaxBase(
    items.map((i) => {
      const saved = loadedItems.get(i.id);
      const retail = Number(saved?.fixedNotifiedValueOrRetailPrice) || 0;
      const oldQty = Number(saved?.quantity) || 0;
      const qty = parseFloat(i.quantity) || 0;
      return {
        value: parseFloat(i.lineTotal) || 0,
        retail: retail > 0 && oldQty > 0 ? Math.round((retail / oldQty) * qty * 100) / 100 : 0,
        thirdSchedule:
          !!chosenScenario?.isThirdSchedule ||
          isThirdScheduleSaleType(i.saleType) ||
          isThirdScheduleSaleType(saved?.saleType),
      };
    }),
  );
  const gstAmount = isMigrated
    ? Number(invoice?.gstAmount || 0)
    : Math.round(((taxBase * (parseFloat(gstRate) || 0)) / 100) * 100) / 100;
  // Charged on the NET value of supply, the same base as sales tax. A migrated
  // document keeps the total it was imported with -- it has no lines to
  // recompute from, and inventing one would restate the books.
  const furtherTaxAmount = isMigrated
    ? Number(invoice?.furtherTaxAmount || 0)
    : Math.round(((computedSubtotal * (parseFloat(furtherTaxRate) || 0)) / 100) * 100) / 100;
  const grandTotal = isMigrated
    ? Number(invoice?.grandTotal || 0)
    : subtotal + gstAmount + furtherTaxAmount;

  // Withholding tax — rate-mode = % of the gross (subtotal + GST), rounded to
  // 2dp exactly like the backend (Math.round(x*100)/100). Fixed-amount mode =
  // the typed PKR value. Balance due the buyer pays = grandTotal − WHT.
  const computedWhtAmount = Math.round(grandTotal * (parseFloat(whtRate) || 0)) / 100;
  const whtResolved =
    whtMode === "none" ? 0 : whtMode === "rate" ? computedWhtAmount : parseFloat(whtAmount) || 0;

  // Advance income tax: charged on the amount INCLUDING sales tax, and ADDED to
  // what the customer pays. It never moves Subtotal / GST / Grand Total -- those
  // are the sales-tax invoice, and the FBR payload must not shift.
  const advTaxOption = findAdvanceTax(advTaxKey);
  const grandTotalPreview = grandTotal;
  const advTaxPreview = advanceTaxAmount(grandTotal, advTaxOption?.rate);

  // What the customer actually owes: the bill, less tax withheld, plus advance
  // tax collected. Same identity the server keeps.
  const balanceDue = grandTotal - whtResolved + advTaxPreview;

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
  // The Invoices tab classifies a bill; it does not re-price one. Item type,
  // unit and quantity are open there and the money is not: the bill's own total
  // is held to what it was (the server's total-preservation guard, within a
  // rounding tolerance), so a line can be re-pointed, re-united or split and
  // the buyer is still billed exactly what they were billed. Re-pricing belongs
  // on the Bills tab, where the total is allowed to move.
  // Under the overlay the Invoices tab is where the FILED decomposition is
  // built, so the unit price is editable there too — the server's
  // total-preservation guard is what stops it altering the bill amount.
  const lockPrice = readOnly || itemTypeOnlyMode || (!billsMode && !inventoryOverlay);
  // ...and the unit follows the opposite rule: it is editable exactly where the
  // classification is, because a line can need a unit its catalog row does not
  // carry (the same goods sold by weight on one document, by piece on another).
  const lockUom = readOnly || itemTypeOnlyMode || billsMode;
  const lockItemType = readOnly;

  // ── Grouped-by-Item-Type view (invoice mode) ─────────────────────────
  // FBR submission + the Tax Invoice print collapse every line sharing an
  // Item Type into ONE row (summed qty + summed value). This view mirrors
  // that so the operator edits the invoice at the same granularity FBR
  // receives: a bill of 10 lines (5 hardware + 5 chemical) shows as 2 rows.
  //
  // Grouping is a PURE LENS over items[] — the group editors below write
  // straight back into the underlying lines, so Save, the total-preservation
  // guard and the tax-claim panel all keep reading items[] untouched. Group
  // key = itemTypeId; an unclassified line becomes its own singleton group so
  // nothing is ever hidden.
  const itemGroups = useMemo(() => {
    const map = new Map();
    items.forEach((it, idx) => {
      const key = it.itemTypeId ? `t${it.itemTypeId}` : `u${idx}`;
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
      };
      const qty = parseFloat(it.quantity) || 0;
      const val = parseFloat(it.lineTotal) || qty * (parseFloat(it.unitPrice) || 0);
      g.lineIndices.push(idx);
      g.totalQty += qty;
      g.totalValue += val;
      // Prefer the most complete catalog-derived labels across the group's
      // lines (they should all match, but be defensive against blanks).
      if (it.itemTypeName) g.itemTypeName = it.itemTypeName;
      if (it.hsCode) g.hsCode = it.hsCode;
      if (it.saleType) g.saleType = it.saleType;
      if (it.uom) g.uom = it.uom;
      map.set(key, g);
    });
    return Array.from(map.values()).map((g) => {
      // Round the running sums so float addition artefacts don't surface.
      const totalQty = Math.round(g.totalQty * 10000) / 10000;
      const totalValue = Math.round(g.totalValue * 100) / 100;
      return {
        ...g,
        totalQty,
        totalValue,
        // Weighted-average unit price (Σ value / Σ qty). FBR itself never
        // carries a grouped unit price — it takes summed qty + summed value —
        // so this is a display/entry convenience only.
        unitPrice: totalQty > 0 ? Math.round((totalValue / totalQty) * 100) / 100 : 0,
      };
    });
  }, [items]);

  // Grouping only collapses anything when at least one Item Type spans
  // multiple lines; if every line is its own group, grouped and line views
  // render identically (so no toggle is offered).
  const groupingCollapses = itemGroups.length < items.length;

  // Set a uniform unit price on every line in a group + recompute each line
  // total. Every line in an FBR group ships under one grouped price anyway.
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

  // One unit for every line grouped under an item type. The group IS the item
  // type, so the lines under it cannot honestly carry different units.
  const setGroupUom = (group, newUom) => {
    setItems((prev) => {
      const next = [...prev];
      group.lineIndices.forEach((i) => {
        next[i] = { ...next[i], uom: newUom };
      });
      return next;
    });
  };

  // Set a group's TOTAL quantity, distributed across its lines in proportion
  // to each line's ORIGINAL bill quantity (a fixed, stable reference so the
  // controlled Qty input doesn't self-poison as the operator clears+retypes).
  // Integer-only UOMs (Pcs/SET) stay whole — shares floored, remainder handed
  // out largest-fraction-first; decimal UOMs distribute to 4dp with the last
  // line absorbing the rounding so the lines always re-sum to the entered total.
  const setGroupQty = (group, newTotalQty) => {
    const parsed = parseFloat(newTotalQty);
    const target = isNaN(parsed) ? 0 : parsed;
    setItems((prev) => {
      const next = [...prev];
      const idxs = group.lineIndices;
      let weights = idxs.map((i) => parseFloat(originalItemsRef.current[i]?.quantity) || 0);
      let weightTotal = weights.reduce((s, w) => s + w, 0);
      if (weightTotal <= 0) {
        weights = idxs.map(() => 1);
        weightTotal = idxs.length;
      }
      const allowDecimal = isDecimalUnit(group.uom, units);

      let assigned;
      if (!allowDecimal && Number.isInteger(target)) {
        const shares = weights.map((w) => target * (w / weightTotal));
        assigned = shares.map((s) => Math.floor(s));
        let rem = target - assigned.reduce((a, b) => a + b, 0);
        const order = shares
          .map((s, k) => ({ k, frac: s - Math.floor(s) }))
          .sort((a, b) => b.frac - a.frac);
        for (let j = 0; j < order.length && rem > 0; j++) {
          assigned[order[j].k]++;
          rem--;
        }
      } else {
        assigned = [];
        let remaining = target;
        idxs.forEach((_i, k) => {
          if (k === idxs.length - 1) {
            assigned[k] = Math.round(Math.max(0, remaining) * 10000) / 10000;
          } else {
            const q = Math.round(target * (weights[k] / weightTotal) * 10000) / 10000;
            assigned[k] = q;
            remaining -= q;
          }
        });
      }

      idxs.forEach((i, k) => {
        const price = parseFloat(next[i].unitPrice) || 0;
        const q = assigned[k];
        next[i] = { ...next[i], quantity: q, lineTotal: Math.round(q * price * 100) / 100 };
      });
      return next;
    });
  };

  // Reclassify an entire group to a different Item Type — applies to every
  // line, reusing the per-row helper (so UOM / HS Code / Sale Type inherit)
  // and honouring the same invoice-mode qty/price reset updateItemType
  // applies on an HS change.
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

  // Grouped view is offered only on the Invoices tab (Item Type column
  // visible) and only when grouping actually collapses lines.
  // Print-grouping selector: shown whenever there are items (even a single line —
  // it sets the saved print preference that drives the Bill / Tax Invoice print).
  const showGroupToggle = items.length >= 1;
  // Grouped EDIT table (retotal-able summed rows) only in FBR-on invoice mode when
  // grouping actually collapses lines; never in the read-only grouping-only view
  // or bill mode (there the selector is a pure print preference).
  const renderGrouped = !billsMode && !groupingOnly && groupedView && groupingCollapses;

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
  // Show the indicator only when narrow edit + price/qty are unlocked,
  // i.e. itemTypeAndQtyMode. Full-edit mode lets the operator change
  // the total freely; itemTypeOnlyMode locks both qty and price so
  // there's nothing to indicate.
  const showTotalsGuard = itemTypeAndQtyMode;
  // Buyer reassignment: only meaningful for standalone bills (no
  // linked challan) AND only in full-edit mode. Challan-linked bills
  // would diverge from their challan if the buyer changed, so the
  // backend rejects the change and we lock it client-side.
  // A bill BUILT FROM a challan has each of its lines linked back to a challan
  // line (InvoiceItem.DeliveryItemId). A challan RAISED FROM the bill -- the
  // reverse flow -- leaves those null and only adds a challan number. Judging
  // by the challan NUMBERS alone therefore locked a plain standalone bill's
  // buyer and its add/remove-items the moment a delivery was recorded against
  // it, and told the operator to go and edit the challan instead. The bill is
  // still the source document; it stays editable.
  const isChallanLinked = !!invoice?.items?.some((i) => i.deliveryItemId);
  const hasChallansRaisedFromBill =
    !isChallanLinked && !!(invoice?.challanNumbers && invoice.challanNumbers.length > 0);
  const lockClient = lockNonItemType || isChallanLinked;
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

  // Item add/remove policy (2026-08-08). A bill's items belong to whatever it was
  // created from: a delivery challan, a sales order, or nothing (plain standalone).
  //   • challan-linked → edit items on the challan (the bill auto-syncs)
  //   • SO-linked      → edit items on the sales order
  //   • plain standalone (neither) → add/remove directly here, like the create form.
  const isSoLinked = invoice?.salesOrderId != null;
  const isPlainStandalone = !isChallanLinked && !isSoLinked;
  const canAddRemoveItems =
    isPlainStandalone && canFullEdit && !itemTypeOnlyMode && !itemTypeAndQtyMode && !readOnly;
  const addBlankRow = () =>
    setItems((prev) => [
      ...prev,
      {
        id: 0,
        itemTypeId: null,
        nonInventoryItemId: null,
        description: "",
        quantity: 1,
        uom: "",
        unitPrice: 0,
        lineTotal: 0,
        hsCode: "",
        saleType: "",
        fbrUOMId: null,
      },
    ]);
  const removeRow = (index) => setItems((prev) => prev.filter((_, i) => i !== index));

  // Persist the print-grouping choice immediately (independent of the item/qty
  // Save). Sets the Invoice print's flag; the retired Bill print's flag is left
  // as it was. No-op for a not-yet-created bill.
  const persistGrouping = async (grouped) => {
    setGroupedView(grouped);
    if (!invoiceId) return;
    try {
      await setPrintGrouping(invoiceId, { printGroupTaxInvoiceByItemType: grouped });
    } catch {
      /* non-fatal — the print reflects whatever was last saved */
    }
  };

  // How much a line wants versus how much there is to give it.
  //
  // On an EDIT the bill has already taken its stock, so on-hand is net of what
  // this very line booked. That quantity is therefore added back before the
  // comparison -- without it an over-issued bill could never be corrected,
  // because every quantity, including a smaller one, would look like a
  // shortage. Matching is by item type: re-pointing a line at a different item
  // frees the old one and draws on the new, and only the new one is in play.
  const shortfallFor = (row, index) => {
    const price = stockPricing[row.itemTypeId];
    // canPrice is false when there is nothing on hand or the stock carries no
    // value. Billing an item with no stock is a supported flow, so lines the
    // system cannot price are left alone.
    if (!price?.canPrice) return null;
    // Measured on what leaves stock, which on a line priced from an amount
    // is what the amount buys rather than the whole units billed.
    const want = rowStockQuantity(row) ?? parseFloat(row.quantity);
    if (!(want > 0)) return null;
    const orig = originalItemsRef.current[index];
    const alreadyTaken =
      orig && orig.itemTypeId === row.itemTypeId
        ? parseFloat(orig.stockQuantity ?? orig.quantity) || 0
        : 0;
    const have = Number(price.availableQuantity) + alreadyTaken;
    if (!(want > have)) return null;
    return {
      want,
      have,
      short: want - have,
      uom: price.uom || row.uom || "",
      unitCost: Number(price.unitCost) || 0,
      name: price.itemTypeName || row.itemTypeName || row.description || "this item",
    };
  };

  const handleSave = async (e) => {
    e.preventDefault();
    setError("");
    if (items.length === 0) return setError("No items to save.");

    // Never let an edit issue more than is on hand -- when the company asks for
    // that (Company.StockGuardHardBlock). With the policy off the row still
    // carries the warning; the save is the operator's call, which is what the
    // server does too, so the form and the server agree either way.
    // Checked before the per-tab validation, because it applies to every path.
    if (items.some((it) => it.newItemType && !it.newItemType.name?.trim()))
      return setError("Name every new item before saving.");
    if (
      items.some(
        (it) =>
          it.newItemType &&
          lineStock({ pending: it.newItemType, quantity: it.quantity, company: stockCompany })
            .blocksSave,
      )
    )
      return setError(
        "A new item has no stock and this company does not sell below zero. Record its stock first.",
      );
    const over = items.map((it, i) => shortfallFor(it, i)).filter(Boolean);
    if (stockHardBlock && over.length > 0) {
      return setError(
        "Not enough stock: " +
          over
            .map(
              (sf) =>
                `${sf.name} — ${sf.have.toLocaleString(undefined, { maximumFractionDigits: 2 })} ${sf.uom} available to this bill, ` +
                `this line needs ${sf.want.toLocaleString(undefined, { maximumFractionDigits: 2 })} ${sf.uom}`,
            )
            .join("; ") +
          ". Lower the amount or the quantity.",
      );
    }

    if (rateCheck.enforced.length > 0 && !rateReason.trim()) {
      return setError(
        `Some goods came in at a different sales tax rate than the ${gstRate}% this bill charges. ` +
          "Switch to the matching scenario, or give a reason for charging this rate.",
      );
    }

    setSaving(true);
    // Division re-home (2026-07-14) — sent on every save path so the bill can
    // be moved on both the Bills and Invoices tabs. `updateDivision` opts in so
    // other callers that omit it never clobber the stored division.
    const divisionPayload = {
      updateDivision: true,
      divisionId: divisionId ? parseInt(divisionId) : null,
      // Merged into all three save paths. While the rates disagree it is the
      // typed reason ("" = none, so the server refuses rather than keeping an
      // old one the operator erased); otherwise null, and the server clears it.
      taxRateOverrideReason: rateCheck.enforced.length > 0 ? rateReason.trim() : null,
    };
    try {
      if (itemTypeOnlyMode) {
        // Narrow path — only re-classify lines by ItemType. Server enforces
        // the same restriction (PATCH /invoices/{id}/itemtypes route is
        // gated by invoices.manage.update.itemtype).
        await updateInvoiceItemTypes(
          invoiceId,
          items.map((i) => ({ id: i.id || 0, itemTypeId: i.itemTypeId || null })),
          divisionPayload,
        );
      } else if (itemTypeAndQtyMode) {
        // Narrow path — Item Type + Qty + UnitPrice. Same back-end
        // model (UpdateInvoiceItemTypesDto), but the .qty endpoint sets
        // allowQuantityEdit=true so the service honours qty AND price.
        // Total-preservation guard: new Σ(qty × unitPrice) must equal
        // the original Subtotal within ±2 PKR (server-side enforced).
        // Every line must be classified — an Item Type OR a Non-Inventory item.
        if (items.some((i) => !i.itemTypeId && !i.nonInventoryItemId && !i.newItemType)) {
          return setError("Every line must have an Item Type or Non-Inventory item selected.");
        }
        if (items.some((i) => (parseFloat(i.quantity) || 0) <= 0)) {
          return setError("Quantity must be greater than 0.");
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
        // Always "bill": the importer never writes the FBR adjustment
        // overlay (InvoiceItemAdjustment), only the invoice's own lines.
        const writeMode = "bill";
        await updateInvoiceItemTypesAndQty(
          invoiceId,
          items.map((i) => ({
            id: i.id || 0,
            itemTypeId: i.itemTypeId || null,
            // Forward-compatible: the narrow endpoint's DTO does not yet persist
            // this, but sending it keeps the payload aligned with the full-edit
            // path for when server support lands.
            nonInventoryItemId: i.nonInventoryItemId || null,
            quantity: parseFloat(i.quantity) || 0,
            unitPrice: parseFloat(i.unitPrice) || 0,
            // The unit the operator chose for this line. Sent even when it
            // matches the catalog's: the server applies it after the item type
            // has re-seeded UOM, so it is what keeps a deliberate unit from
            // being reset by picking an item type.
            uom: (i.uom || "").trim() || null,
          })),
          writeMode,
          divisionPayload,
        );
      } else {
        // Full edit path — same validation as before.
        if (items.some((i) => !i.description?.trim()))
          return setError("All items must have a description.");
        if (items.some((i) => (parseFloat(i.quantity) || 0) <= 0))
          return setError("Quantity must be greater than 0.");
        if (items.some((i) => (parseFloat(i.unitPrice) || 0) < 0))
          return setError("Unit price cannot be negative.");
        // Every line must be classified — an Item Type OR a Non-Inventory item.
        // Only enforced when the Item Type column is available (Invoices-side
        // full edit); Bills-mode hides the column and defers classification.
        if (
          !billsMode &&
          items.some((i) => !i.itemTypeId && !i.nonInventoryItemId && !i.newItemType)
        )
          return setError("Every line must have an Item Type or Non-Inventory item selected.");

        // Re-write paymentTerms to keep the [SNxxx] tag in sync with the
        // operator's scenario choice — same convention as the create form
        // so FbrService's auto-detect routes the right scenarioId on submit.
        const cleaned = (paymentTerms || "").replace(/^\s*\[\s*SN\d{3}\s*\]\s*/i, "").trim();
        const ptToSave =
          scenarioCode && !outsideFbr
            ? `[${scenarioCode}] ${cleaned || chosenScenario?.description || ""}`.trim()
            : cleaned || null;

        await updateInvoice(invoiceId, {
          date: billDate || null,
          gstRate: parseFloat(gstRate),
          taxTreatment,
          // Withholding tax: rate-mode ships the %, fixed-amount mode ships null
          // rate + the typed amount. Backend recomputes/clamps the amount.
          withholdingTaxRate: whtMode === "rate" ? parseFloat(whtRate) || 0 : null,
          withholdingTaxAmount: whtResolved,
          // 0 clears the charge, which the server distinguishes from absent.
          furtherTaxRate:
            !outsideFbr && parseFloat(furtherTaxRate) > 0 ? parseFloat(furtherTaxRate) : 0,
          // The server owns the rate and the amount (Helpers/AdvanceTaxRates);
          // the form only states the section and the filer status. A null
          // section is "None" and clears it.
          // "" is how this form says None; null would mean "not mentioned",
          // which leaves the bill's existing choice alone.
          advanceTaxSection: advTaxOption?.section ?? "",
          advanceTaxFilerActive: advTaxOption ? advTaxOption.filerActive : null,
          paymentTerms: ptToSave,
          documentType: documentType || null,
          paymentMode: paymentMode || null,
          ...divisionPayload,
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
            itemTypeId: i.newItemType ? null : i.itemTypeId || null,
            // A pending new item: the server makes it in this save's transaction.
            newItemType: i.newItemType
              ? {
                  placeholderId: i.newItemType.placeholderId || null,
                  name: i.newItemType.name.trim(),
                  hsCode: i.newItemType.hsCode,
                  uom: i.uom || i.newItemType.uom || null,
                  fbrUOMId: i.fbrUOMId || i.newItemType.fbrUOMId || null,
                  saleType: i.saleType || i.newItemType.saleType || null,
                }
              : null,
            // Non-Inventory line (Freight / Discount / …) — mutually exclusive
            // with itemTypeId. Round-trips so existing bindings aren't wiped.
            nonInventoryItemId: i.nonInventoryItemId || null,
            description: i.description,
            // parseFloat preserves decimals (12.5 KG, 0.0004 Carat).
            // Server-side validation rejects fractions for integer-only UOMs.
            quantity: parseFloat(i.quantity) || 0,
            // Sent only when this edit priced the line from an amount. A
            // line left alone keeps what it had; one changed by hand goes
            // back to the billed quantity (the server decides both).
            stockQuantity: rowStockQuantity(i) ?? undefined,
            uom: i.uom || "",
            unitPrice: parseFloat(i.unitPrice),
            hsCode: i.hsCode || null,
            fbrUOMId: i.fbrUOMId || null,
            saleType: i.saleType || null,
            rateId: i.rateId || null,
            // null = none, left alone; "" = cleared here.
            sroScheduleNo: i.sroScheduleNo ?? null,
            sroItemSerialNo: i.sroItemSerialNo ?? null,
          })),
        });
      }
      onSaved();
    } catch (err) {
      setError(err.response?.data?.error || "Failed to save bill.");
    } finally {
      setSaving(false);
    }
  };

  // The shared bill layout (Components/bill, utils/billEntry), in the same
  // order as the create screens. The totals keep THIS screen's meaning:
  // balance due is the grand total less withholding plus advance income tax.
  const hasScenarioStep = fbrEnabled && scenarios.length > 0 && !outsideFbr;
  const stepNo = (k) => k - (hasScenarioStep ? 0 : 1);
  const money = (n) =>
    `Rs. ${Number(n || 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
  const totalsOff = showTotalsGuard && !totalsMatch;
  const onRetail = !isMigrated && Math.abs(taxBase - computedSubtotal) >= 0.005;
  const editTotalsRows = [
    {
      key: "subtotal",
      label: "Subtotal",
      amount: subtotal,
      note: "Value of the lines, before tax",
    },
    ...(onRetail
      ? [
          {
            key: "retail",
            label: "Retail value (MRP × Qty)",
            amount: taxBase,
            note: "3rd Schedule goods: sales tax is charged on this",
          },
        ]
      : []),
    {
      key: "gst",
      label: `${taxLabel(taxTreatment)} (${gstRate}%)`,
      amount: gstAmount,
      note: onRetail
        ? `${gstRate}% of the retail value${chosenScenario ? `, scenario ${chosenScenario.code}` : ""}`
        : chosenScenario
          ? `Rate of scenario ${chosenScenario.code}`
          : "Rate charged on this bill",
    },
    ...(furtherTaxAmount > 0
      ? [
          {
            key: "further",
            label: `Further Tax (${furtherTaxRate || Number(invoice?.furtherTaxRate) || 0}%)`,
            amount: furtherTaxAmount,
            note: "s.3(1A), on the value before tax",
          },
        ]
      : // Same line the create forms show: an unregistered buyer charged none.
        !outsideFbr && buyerUnregistered
        ? [
            {
              key: "further",
              label: "Further Tax (0%)",
              amount: 0,
              note: "Buyer is unregistered and no further tax is charged: FBR is sent 0",
            },
          ]
        : []),
    {
      key: "grand",
      label: "Grand Total",
      amount: grandTotal,
      strong: true,
      note: "Value plus sales tax: the invoice total",
    },
    ...(whtResolved > 0
      ? [
          {
            key: "wht",
            label: `Withholding tax${whtMode === "rate" ? ` (${whtRate}%)` : ""}`,
            amount: whtResolved,
            sign: "−",
            note: "Deducted by the buyer (s.153)",
          },
        ]
      : []),
    ...(advTaxPreview > 0
      ? [
          {
            key: "advance",
            label: `Advanced Income Tax ${advTaxOption.section.replace("236", "236-")} (${advTaxOption.rate}%)`,
            amount: advTaxPreview,
            sign: "+",
            note: "Collected on top, outside the FBR invoice",
          },
        ]
      : []),
    ...(whtResolved > 0 || advTaxPreview > 0
      ? [
          {
            key: "balance",
            label: "Balance due",
            amount: balanceDue,
            strong: true,
            note: "What the buyer pays you",
          },
        ]
      : []),
  ];
  const editChecklist = billChecklist({
    billNumberOk,
    rateBlock: rateBlocked
      ? rateBlockText({ suggestion: rateSuggestion, splitNeeded: rateSplitNeeded })
      : null,
    extra: totalsOff
      ? [
          {
            key: "totals",
            label: `Bill total is Rs. ${Math.abs(subtotalDiff).toLocaleString("en-PK", { maximumFractionDigits: 2 })} off: adjust quantities or prices`,
            target: BILL_ANCHORS.items,
          },
        ]
      : [],
  });

  // Backdrop click is a no-op — protects in-progress edits. Dismiss
  // via the X in the header or the Cancel button.
  return (
    <div style={formStyles.backdrop}>
      <div
        style={{ ...formStyles.modal, maxWidth: `${modalSizes.xxl}px`, cursor: "default" }}
        onClick={(e) => e.stopPropagation()}
      >
        <div style={formStyles.header}>
          <div style={{ minWidth: 0 }}>
            <h5 style={formStyles.title}>
              {readOnly ? "Invoice" : "Edit invoice"}{" "}
              {invoice?.fbrInvoiceNumber || `#${invoice?.invoiceNumber || ""}`}
            </h5>
            <div style={styles.headerSub}>
              {readOnly
                ? "What this bill says, in the same steps it was written in. Nothing here can be changed."
                : "Change what this bill says. Saving checks stock and the rate the goods came in at again."}
            </div>
          </div>
          <button style={formStyles.closeButton} onClick={onClose}>
            &times;
          </button>
        </div>
        <form onSubmit={handleSave} style={formShell}>
          <div style={{ ...formStyles.body, ...formBodyFill }}>
            {loading ? (
              <div style={{ textAlign: "center", padding: "2rem", color: colors.textSecondary }}>
                Loading...
              </div>
            ) : !invoice ? (
              <div style={styles.errorAlert}>Invoice not found.</div>
            ) : !invoice.isEditable && !readOnly ? (
              <div style={styles.errorAlert}>
                This bill has been submitted to FBR and cannot be edited.
              </div>
            ) : (
              <>
                {error && (
                  <div ref={errorRef} style={styles.errorAlert}>
                    {error}
                  </div>
                )}

                {isMigrated && (
                  <div style={styles.infoBox}>
                    <MdInfo size={16} style={{ color: colors.blue, flexShrink: 0, marginTop: 2 }} />
                    <div>
                      <b>Imported from your books</b>
                      {invoice?.migratedReference && (
                        <>
                          {" "}
                          — reference <b>{invoice.migratedReference}</b>
                        </>
                      )}
                      . It records the document's <b>total</b>, which is what the ledger import
                      carried; the workbook does not say which items were sold, so there are no
                      lines to show. It counts towards the customer's balance and can be receipted,
                      but it cannot be edited.
                    </div>
                  </div>
                )}

                {!readOnly && isChallanLinked && (
                  <div style={styles.infoBox}>
                    <MdInfo size={16} style={{ color: colors.blue, flexShrink: 0, marginTop: 2 }} />
                    <div>
                      To <b>add or remove items</b>, edit the linked delivery challan
                      {invoice.challanNumbers?.length > 0 && (
                        <>
                          {" "}
                          (<b>DC#{invoice.challanNumbers.join(", DC#")}</b>)
                        </>
                      )}
                      . The bill will sync automatically.
                    </div>
                  </div>
                )}
                {/* Deliveries recorded AGAINST this bill. Informational: the
                    bill is the source document, so its lines stay editable
                    here. Reducing a line below what has already gone out is
                    what the challan plan's remaining figure guards. */}
                {!readOnly && hasChallansRaisedFromBill && (
                  <div style={styles.infoBox}>
                    <MdInfo size={16} style={{ color: colors.blue, flexShrink: 0, marginTop: 2 }} />
                    <div>
                      Delivered on <b>DC#{invoice.challanNumbers.join(", DC#")}</b>, raised from
                      this bill. Editing the lines here does not change those challans.
                    </div>
                  </div>
                )}
                {!readOnly && !isChallanLinked && isSoLinked && (
                  <div style={styles.infoBox}>
                    <MdInfo size={16} style={{ color: colors.blue, flexShrink: 0, marginTop: 2 }} />
                    <div>
                      This bill is linked to <b>Sales Order #{invoice.salesOrderId}</b>. To
                      <b> add or remove items</b>, update the sales order — the bill follows it.
                    </div>
                  </div>
                )}

                {readOnly && (
                  <div style={styles.infoBox}>
                    <MdInfo size={16} style={{ color: colors.blue, flexShrink: 0, marginTop: 2 }} />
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

                {/* Narrow-permission banner */}
                {itemTypeOnlyMode && !groupingOnly && (
                  <div style={styles.narrowPermissionBanner}>
                    <MdInfo size={16} style={{ color: colors.warn, flexShrink: 0, marginTop: 2 }} />
                    <div>
                      <b>Item Type only</b> — your role lets you re-classify lines by picking a
                      different Item Type. Quantities, prices, dates, and other fields are read-only
                      here. Ask an administrator to grant <code>invoices.manage.update</code> for
                      full edit access.
                    </div>
                  </div>
                )}
                {itemTypeAndQtyMode && !groupingOnly && (
                  <div style={styles.narrowPermissionBanner}>
                    <MdInfo size={16} style={{ color: colors.warn, flexShrink: 0, marginTop: 2 }} />
                    <div>
                      {forceItemTypeAndQty ? (
                        <>
                          {/* Set by the Invoices TAB, not by the role -- telling a
                              full administrator to go and ask an administrator for
                              a permission they already hold was nonsense. */}
                          <b>Classification view</b> — item type, unit and quantity are editable
                          here, and the bill's own total is held to what it was, so a line can be
                          re-pointed or split without changing what the buyer was billed. Prices and
                          the line amount belong to the bill, along with dates, GST rate, payment
                          terms and the buyer: edit those on the
                          <b>Bills</b> tab.
                        </>
                      ) : (
                        <>
                          <b>Item Type + Quantity only</b> — your role lets you re-classify lines
                          and adjust quantity. Prices, dates, payment terms, and other fields are
                          read-only. Ask an administrator to grant{" "}
                          <code>invoices.manage.update</code> for full edit access.
                        </>
                      )}
                    </div>
                  </div>
                )}
                {groupingOnly && (
                  <div style={styles.narrowPermissionBanner}>
                    <MdInfo size={16} style={{ color: colors.warn, flexShrink: 0, marginTop: 2 }} />
                    <div>
                      <b>Print grouping only</b> — this company's FBR integration is off, so item
                      type, quantity and other fields are edited on the <b>Bills</b> tab. Here you
                      can only choose how the <b>Tax Invoice</b> prints —{" "}
                      <b>Grouped by Item Type</b> vs <b>Individual lines</b>; the choice saves
                      immediately and does not change the Bill.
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
                {fbrEnabled && scenarios.length > 0 && !outsideFbr && (
                  <BillStep
                    id={BILL_ANCHORS.scenario}
                    n={1}
                    title="FBR Scenario"
                    status={readOnly ? "view" : rateBlocked ? "warn" : "done"}
                    help={
                      readOnly
                        ? null
                        : "The scenario sets the sale type every line files under. The GST rate is set in Buyer & invoice details."
                    }
                    summary={
                      chosenScenario ? (
                        <>
                          <span
                            style={{
                              fontWeight: 700,
                              color: colors.blue,
                              fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
                            }}
                          >
                            {chosenScenario.code}
                          </span>
                          <span>·</span>
                          <span>{chosenScenario.saleType}</span>
                          <span>·</span>
                          <span>{chosenScenario.defaultRate}% GST</span>
                        </>
                      ) : (
                        <span style={{ fontStyle: "italic", color: colors.textSecondary }}>
                          Auto-detect from items
                        </span>
                      )
                    }
                  >
                    <div style={styles.row}>
                      <div style={{ flex: 1, minWidth: 280 }}>
                        <label style={styles.label}>
                          FBR Scenario{" "}
                          <span
                            style={{
                              fontWeight: 400,
                              color: colors.textSecondary,
                              fontSize: "0.7rem",
                            }}
                          >
                            sets every line's sale type
                          </span>
                        </label>
                        <select
                          style={{ ...styles.input, ...(lockItemType ? styles.readOnlyInput : {}) }}
                          value={scenarioCode}
                          onChange={(e) => setScenarioCode(e.target.value)}
                          disabled={lockItemType}
                        >
                          <option value="">— auto-detect from items —</option>
                          {scenarios.map((s) => (
                            <option key={s.code} value={s.code}>
                              {s.code} — {s.description || s.saleType}
                              {s.buyerRegistrationType ? ` · ${s.buyerRegistrationType} buyer` : ""}
                              {` · ${s.defaultRate}%`}
                            </option>
                          ))}
                        </select>
                        {chosenScenario && (
                          <div
                            style={{
                              fontSize: "0.7rem",
                              color: colors.textSecondary,
                              marginTop: "0.25rem",
                            }}
                          >
                            <b>{chosenScenario.code}</b> —{" "}
                            {chosenScenario.description || chosenScenario.saleType}. Every line
                            files as "{chosenScenario.saleType}".
                          </div>
                        )}
                      </div>
                    </div>
                  </BillStep>
                )}

                {/* ── Buyer & bill details ─────────────── */}
                <BillStep
                  id={BILL_ANCHORS.details}
                  n={stepNo(2)}
                  title="Buyer & invoice details"
                  status={readOnly ? "view" : billNumberOk ? "done" : "warn"}
                  help={
                    readOnly
                      ? null
                      : "The buyer, number, dates and taxes of this bill. A greyed field is set by a linked challan or by your role."
                  }
                  summary={
                    <>
                      <span style={{ fontWeight: 600 }}>{invoice?.clientName}</span>
                      <span>·</span>
                      <span>
                        {invoice?.date ? new Date(invoice.date).toLocaleDateString() : "—"}
                      </span>
                    </>
                  }
                >
                  <BillTaxTreatmentField
                    enabled={!!invoice?.allowNonFbrBills}
                    value={taxTreatment}
                    rate={gstRate}
                    onRateChange={setGstRate}
                    disabled={readOnly || lockNonItemType}
                    onChange={(value) => {
                      setTaxTreatment(value);
                      setGstRate(isOutsideFbr(value) ? outsideFbrRate(value) : 18);
                      if (isOutsideFbr(value)) setFurtherTaxRate("");
                    }}
                  />
                  <div style={styles.fieldGrid}>
                    <div style={{ minWidth: 180 }}>
                      <BillNumberField
                        companyId={invoice?.companyId}
                        divisionId={invoice?.divisionId}
                        variant="edit"
                        number={billNumber}
                        onNumberChange={setBillNumber}
                        onValidityChange={setBillNumberOk}
                        currentNumber={invoice?.invoiceNumber}
                        lockedReason={billNumberLock}
                        changeCaution={PORTAL_RENUMBER_CAUTION}
                        disabled={saving}
                      />
                    </div>
                    <div style={{ gridColumn: "1 / -1", minWidth: 0 }}>
                      <label style={styles.label}>
                        Buyer
                        {isChallanLinked && (
                          <span
                            style={{
                              fontWeight: 400,
                              color: colors.textSecondary,
                              fontSize: "0.7rem",
                              marginLeft: "0.4rem",
                            }}
                          >
                            locked — set by linked challan
                          </span>
                        )}
                      </label>
                      <select
                        style={{ ...styles.input, ...(lockClient ? styles.readOnlyInput : {}) }}
                        value={clientId}
                        onChange={(e) => setClientId(e.target.value)}
                        disabled={lockClient}
                      >
                        {/* Show the existing buyer as a fallback option even
                          when not in the loaded clients list (e.g. archived
                          client) so the dropdown never silently changes the
                          buyer just because of an empty options list. */}
                        {invoice?.clientId && !clients.some((c) => c.id === invoice.clientId) && (
                          <option value={invoice.clientId}>{invoice.clientName}</option>
                        )}
                        {clients.map((c) => (
                          <option key={c.id} value={c.id}>
                            {c.name} ({c.registrationType || "—"}
                            {c.ntn ? ` · NTN ${c.ntn}` : c.cnic ? ` · CNIC ${c.cnic}` : ""})
                          </option>
                        ))}
                      </select>
                    </div>
                    {/* Division is editable (2026-07-14) — moving the bill re-tags
                      its GL entry + stock movements to the chosen division. Shown
                      whenever the company has divisions; disabled only in
                      read-only view. Not gated by lockNonItemType so it can be
                      changed on the Invoices tab too. */}
                    {divisions.length > 0 && (
                      <div style={{ flex: 1, minWidth: 140 }}>
                        <label style={styles.label}>Division</label>
                        <select
                          style={{ ...styles.input, ...(readOnly ? styles.readOnlyInput : {}) }}
                          value={divisionId}
                          onChange={(e) => setDivisionId(e.target.value)}
                          disabled={readOnly}
                        >
                          <option value="">— Company-wide (no division) —</option>
                          {divisions.map((d) => (
                            <option key={d.id} value={d.id}>
                              {d.name}
                            </option>
                          ))}
                        </select>
                      </div>
                    )}
                    <div style={{ flex: 1, minWidth: 140 }}>
                      <label style={styles.label}>Invoice date</label>
                      <input
                        type="date"
                        style={{
                          ...styles.input,
                          ...(lockNonItemType ? styles.readOnlyInput : {}),
                        }}
                        value={billDate}
                        onChange={(e) => setBillDate(e.target.value)}
                        max={todayYmd()}
                        readOnly={lockNonItemType}
                      />
                    </div>
                    <div
                      style={{ flex: 1, minWidth: 120, display: outsideFbr ? "none" : undefined }}
                    >
                      <label style={styles.label}>GST Rate (%)</label>
                      <input
                        type="number"
                        style={{
                          ...styles.input,
                          ...(lockNonItemType ? styles.readOnlyInput : {}),
                        }}
                        value={gstRate}
                        onChange={(e) => setGstRate(e.target.value)}
                        min={0}
                        max={100}
                        step={0.5}
                        readOnly={lockNonItemType}
                      />
                    </div>
                    <div style={{ flex: 1, minWidth: 140 }}>
                      <label style={styles.label}>Withholding Tax</label>
                      <select
                        style={{
                          ...styles.input,
                          ...(lockNonItemType ? styles.readOnlyInput : {}),
                        }}
                        value={whtMode}
                        onChange={(e) => setWhtMode(e.target.value)}
                        disabled={lockNonItemType}
                        title="Income tax withheld on top of GST — reduces the balance due, not the bill total"
                      >
                        <option value="none">None</option>
                        <option value="rate">Rate %</option>
                        <option value="amount">Fixed amount</option>
                      </select>
                    </div>
                    <div
                      style={{ flex: 1, minWidth: 120, display: outsideFbr ? "none" : undefined }}
                    >
                      <label style={styles.label}>Further Tax (%)</label>
                      <input
                        type="number"
                        style={{
                          ...styles.input,
                          ...(lockNonItemType ? styles.readOnlyInput : {}),
                        }}
                        value={furtherTaxRate}
                        onChange={(e) => setFurtherTaxRate(e.target.value)}
                        min={0}
                        step={0.01}
                        readOnly={lockNonItemType}
                        placeholder="0"
                        title="Further tax under s.3(1A), charged on the value excluding sales tax and ADDED to the grand total."
                      />
                    </div>
                    {whtMode === "rate" && (
                      <div style={{ flex: 1, minWidth: 120 }}>
                        <label style={styles.label}>WHT Rate (%)</label>
                        <input
                          type="number"
                          style={{
                            ...styles.input,
                            ...(lockNonItemType ? styles.readOnlyInput : {}),
                          }}
                          value={whtRate}
                          onChange={(e) => setWhtRate(e.target.value)}
                          min={0}
                          step={0.01}
                          readOnly={lockNonItemType}
                          placeholder="e.g. 5.5"
                        />
                      </div>
                    )}
                    {whtMode === "amount" && (
                      <div style={{ flex: 1, minWidth: 120 }}>
                        <label style={styles.label}>WHT Amount (Rs.)</label>
                        <input
                          type="number"
                          style={{
                            ...styles.input,
                            ...(lockNonItemType ? styles.readOnlyInput : {}),
                          }}
                          value={whtAmount}
                          onChange={(e) => setWhtAmount(e.target.value)}
                          min={0}
                          step={0.01}
                          readOnly={lockNonItemType}
                          placeholder="0.00"
                        />
                      </div>
                    )}
                    {/* Advance Income Tax — sits beside Withholding Tax because
                      it is the same shape of charge, in the opposite direction:
                      withholding REDUCES what is collectible, advance tax ADDS
                      to it. Neither moves the bill's own total. */}
                    <div style={{ flex: 1, minWidth: 170 }}>
                      <label style={styles.label}>Advance Income Tax</label>
                      <select
                        style={{
                          ...styles.input,
                          ...(lockNonItemType ? styles.readOnlyInput : {}),
                        }}
                        value={advTaxKey}
                        onChange={(e) => setAdvTaxKey(e.target.value)}
                        disabled={lockNonItemType}
                        title="Section 236G / 236H, charged on the amount INCLUDING sales tax and added to what the customer pays"
                      >
                        <option value="">None</option>
                        {ADVANCE_TAX_OPTIONS.map((o) => (
                          <option key={o.key} value={o.key}>
                            {advanceTaxLabel(o)}
                          </option>
                        ))}
                      </select>
                      {advTaxOption && (
                        <div
                          style={{ fontSize: "0.7rem", color: colors.textSecondary, marginTop: 3 }}
                        >
                          {advTaxOption.rate}% of{" "}
                          {Number(grandTotalPreview).toLocaleString(undefined, {
                            maximumFractionDigits: 2,
                          })}
                          {" = "}
                          <b>
                            Rs.{" "}
                            {Number(advTaxPreview).toLocaleString(undefined, {
                              minimumFractionDigits: 2,
                              maximumFractionDigits: 2,
                            })}
                          </b>
                        </div>
                      )}
                    </div>
                    <div style={{ flex: 1, minWidth: 140 }}>
                      <label style={styles.label}>Payment Terms</label>
                      <input
                        type="text"
                        style={{
                          ...styles.input,
                          ...(lockNonItemType ? styles.readOnlyInput : {}),
                        }}
                        value={paymentTerms}
                        onChange={(e) => setPaymentTerms(e.target.value)}
                        placeholder="Optional"
                        readOnly={lockNonItemType}
                      />
                    </div>
                    <div style={{ flex: 1, minWidth: 140 }}>
                      <label style={styles.label}>Payment Mode</label>
                      <select
                        style={{
                          ...styles.input,
                          ...(lockNonItemType ? styles.readOnlyInput : {}),
                        }}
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
                        style={{
                          ...styles.input,
                          ...(lockNonItemType ? styles.readOnlyInput : {}),
                        }}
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
                </BillStep>

                {/* ── Items ─────────────── */}
                <BillStep
                  id={BILL_ANCHORS.items}
                  n={stepNo(3)}
                  title="Items"
                  status={readOnly ? "view" : rateBlocked || totalsOff ? "warn" : "done"}
                  help={
                    readOnly
                      ? null
                      : "Change item types, quantities and prices here. A line marked in red came in at a different sales tax rate."
                  }
                  summary={
                    <span>
                      {items.length} line{items.length === 1 ? "" : "s"} · {money(subtotal)} before
                      tax
                    </span>
                  }
                >
                  {/* Items table — no add/remove; only field edits */}
                  <div style={styles.sectionHeadingRow}>
                    <span style={styles.itemsCount}>
                      {items.length} line{items.length === 1 ? "" : "s"}
                    </span>
                    {/* "+ New Item Type" fallback — single-item bills don't
                      render the bulk-apply bar, so the button lives here
                      for that case. Multi-item bills get the button
                      inside the bulk-apply row below. Same permission
                      gate (itemtypes.manage.create). */}
                    {forceItemTypeAndQty && canCreateItemType && items.length <= 1 && (
                      <button
                        type="button"
                        onClick={() => setShowAddItemType(true)}
                        style={styles.inlineAddBtn}
                        title="Add a new Item Type to your catalog without leaving this form"
                      >
                        <MdAdd size={14} /> New Item Type
                      </button>
                    )}
                  </div>

                  {!readOnly && (
                    <p style={styles.gridHint}>
                      Pick an <b>Item Type</b> — UOM, HS Code &amp; Sale Type auto-fill from the
                      catalog and
                      <b> cannot be edited inline</b>. To change them, pick a different Item Type or
                      edit the Item Type row on the catalog page.
                    </p>
                  )}

                  {/* Tax Claim Panel — Phase B (Pakistan-compliance).
                    Shows §8A aging, §8B 90% cap, IRIS-reconciled bank
                    only, per-sale qty matching, pending-not-yet-
                    claimable totals, and a carry-forward proxy. Stays
                    informational — the operator can save the bill even
                    when a row reports "no purchase on record" and
                    record the matching purchase later. */}
                  {/* Hidden at the operator's request (2026-09-02): it is purely
                    informational and took over the top of the Invoices-tab edit
                    screen. The panel and its endpoint are kept so it can be
                    switched back on. */}
                  {false && forceItemTypeAndQty && billHsAggregate.length > 0 && (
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
                    Item Type pick. Hidden in Bills mode. */}
                  {/* Bulk "apply same Item Type to all lines" — shared component
                    (retains the picked value; carries the inline create shortcut).
                    Hidden in Bills mode / when item type is locked. */}
                  {!billsMode && !lockItemType && (
                    <BulkItemTypeBar
                      itemCount={items.length}
                      itemTypes={filteredItemTypes}
                      nonInventoryItems={nonInvItems}
                      divisionId={divisionId}
                      onApplyItemType={(id, picked, mode) => applyItemTypeToAll(id, picked, mode)}
                      onApplyNonInv={(n, mode) => applyNonInvToAll(n, mode)}
                      onClearAll={() => applyItemTypeToAll(null, null, "all")}
                      anyTagged={items.some((r) => r.itemTypeId)}
                    />
                  )}

                  {/* Grouped ⇄ Individual lines toggle (invoice mode). Grouped
                    view sums qty + value per Item Type — the same shape FBR
                    receives. Only shown when grouping collapses lines. */}
                  {showGroupToggle && (
                    <div
                      style={{
                        display: "flex",
                        alignItems: "center",
                        justifyContent: "space-between",
                        gap: "0.75rem",
                        flexWrap: "wrap",
                        margin: "0.75rem 0 0.5rem",
                      }}
                    >
                      <h6 style={{ ...styles.sectionHeading, margin: 0 }}>
                        Items (
                        {renderGrouped
                          ? `${itemGroups.length} item ${itemGroups.length === 1 ? "type" : "types"} · ${items.length} lines`
                          : `${items.length} lines`}
                        )
                      </h6>
                      <div style={styles.viewToggle} role="group" aria-label="Item view">
                        <button
                          type="button"
                          onClick={() => persistGrouping(true)}
                          style={{
                            ...styles.viewToggleBtn,
                            ...(groupedView ? styles.viewToggleBtnActive : {}),
                          }}
                          aria-pressed={groupedView}
                          title="Group lines by Item Type (summed qty + value) — matches the FBR submission"
                        >
                          Grouped by Item Type
                        </button>
                        <button
                          type="button"
                          onClick={() => persistGrouping(false)}
                          style={{
                            ...styles.viewToggleBtn,
                            ...(!groupedView ? styles.viewToggleBtnActive : {}),
                          }}
                          aria-pressed={!groupedView}
                          title="Print every line with its own description"
                        >
                          Individual lines
                        </button>
                      </div>
                    </div>
                  )}
                  {renderGrouped && (
                    <p style={styles.gridHint}>
                      Showing one row per <b>Item Type</b> — quantity and value are summed across
                      all its lines (the same grouping sent to FBR). Editing <b>Qty</b> spreads the
                      new total across the group's lines; editing <b>Unit Price</b> sets one price
                      for the whole group. Switch to
                      <b> Individual lines</b> to re-classify or fine-tune a single line. This
                      choice is saved and controls how the <b>Tax Invoice</b> prints.
                    </p>
                  )}
                  {showGroupToggle && billsMode && (
                    <p style={styles.gridHint}>
                      Sets how the printed <b>Invoice</b> lays out lines that share an Item Type —{" "}
                      <b>Grouped</b> merges them into one row (summed qty + value, weighted-average
                      price) and <b>grouped rows print the item type name</b>, not the line
                      descriptions; <b>Individual lines</b> prints every line with its own
                      description. Saved on this invoice; affects the printout only (the lines below
                      stay individual for editing).
                    </p>
                  )}

                  <div style={styles.tableWrap}>
                    <table style={styles.table}>
                      <thead>
                        <tr style={styles.thead}>
                          {/* Item Type shows in BOTH modes now — it drives the
                            per-line GL account, not just FBR classification. */}
                          <th style={{ ...styles.th, width: 180, minWidth: 180 }}>Item Type</th>
                          <th style={{ ...styles.th, minWidth: 140 }}>Description</th>
                          <th style={{ ...styles.th, width: 120, minWidth: 120 }}>Qty</th>
                          <th style={{ ...styles.th, width: 110, minWidth: 110 }}>UOM</th>
                          <th style={{ ...styles.th, width: 100, minWidth: 100 }}>Unit Price</th>
                          <th style={{ ...styles.th, width: 100, minWidth: 100 }}>Line Total</th>
                          {/* HS Code is FBR data — only relevant on the Invoices
                            tab. Bills mode is pre-FBR data entry, so hide it. */}
                          {/* Shown on BOTH tabs and whether or not the company
                            files with FBR. An HS code classifies the goods; it
                            is what the item catalog is keyed on and what the
                            operator reconciles against. FbrEnabled decides
                            whether an invoice is SUBMITTED and nothing else
                            (CLAUDE.md 5b-2), so hiding the code behind it left
                            an FBR-off tenant unable to see the classification
                            they had just made. */}
                          <th style={{ ...styles.th, width: 90, minWidth: 90 }}>HS Code</th>
                          {fbrEnabled && <th style={{ ...styles.th, minWidth: 140 }}>Sale Type</th>}
                          {canAddRemoveItems && !renderGrouped && (
                            <th
                              style={{ ...styles.th, width: 44, minWidth: 44 }}
                              aria-label="Remove"
                            />
                          )}
                        </tr>
                      </thead>
                      <tbody>
                        {/* Grouped rows — one per Item Type, qty + value summed
                          across its lines (mirrors the FBR payload). Editing
                          qty/price distributes back into items[] (setGroupQty /
                          setGroupUnitPrice); Save reads items[] as always. */}
                        {renderGrouped &&
                          itemGroups.map((group) => {
                            const multi = group.lineIndices.length > 1;
                            return (
                              <tr key={group.key} style={multi ? styles.groupedRow : undefined}>
                                <td style={styles.td}>
                                  {lockItemType ? (
                                    <div style={styles.readOnlyText}>
                                      {group.itemTypeName || <span style={styles.muted}>—</span>}
                                    </div>
                                  ) : (
                                    <SearchableItemTypeSelect
                                      divisionId={divisionId}
                                      items={filteredItemTypes}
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
                                  {(() => {
                                    const rc = group.itemTypeId
                                      ? rateCheck.checks[group.itemTypeId]
                                      : null;
                                    if (!rc?.warning) return null;
                                    return (
                                      <div
                                        style={
                                          rc.warning.enforce
                                            ? styles.rateChipBad
                                            : styles.rateChipCheck
                                        }
                                      >
                                        {rc.mixed
                                          ? `Came in at ${rc.rates.map((x) => `${x}%`).join(" and ")}`
                                          : `Imported at ${rc.rate}%${rc.source ? ` · ${rc.source}` : ""}`}
                                      </div>
                                    );
                                  })()}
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
                                  {/* Summed quantity for the whole Item Type. Editing
                                  redistributes across the group's lines — see setGroupQty. */}
                                  <QuantityInput
                                    value={group.totalQty}
                                    onChange={(val) => setGroupQty(group, val)}
                                    unit={group.uom}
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
                                  style={
                                    lockUom ? { ...styles.td, ...styles.readOnlyCell } : styles.td
                                  }
                                  title={
                                    lockUom
                                      ? "Comes from Item Type"
                                      : "Applies to every line grouped here"
                                  }
                                >
                                  {lockUom ? (
                                    group.uom || <span style={styles.muted}>—</span>
                                  ) : (
                                    <LookupAutocomplete
                                      label="Unit"
                                      endpoint="/lookup/units"
                                      value={group.uom || ""}
                                      onChange={(v) => setGroupUom(group, v)}
                                      inputClassName=""
                                      inputStyle={styles.tableInput}
                                    />
                                  )}
                                </td>
                                <td style={styles.td}>
                                  {/* Weighted-average unit price. Editing sets a
                                  single price across every line in the group. */}
                                  <input
                                    type="number"
                                    style={{
                                      ...styles.tableInput,
                                      ...(lockPrice ? styles.readOnlyInput : {}),
                                      textAlign: "right",
                                    }}
                                    value={group.unitPrice}
                                    onChange={(e) => setGroupUnitPrice(group, e.target.value)}
                                    min={0}
                                    step="any"
                                    readOnly={lockPrice}
                                  />
                                  {multi && !lockPrice && (
                                    <div
                                      style={styles.groupMeta}
                                      title="Weighted average across the grouped lines. Editing sets one price for the whole group."
                                    >
                                      avg · applies to all {group.lineIndices.length}
                                    </div>
                                  )}
                                </td>
                                <td
                                  style={{
                                    ...styles.td,
                                    fontWeight: 600,
                                    color: colors.textPrimary,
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
                                {fbrEnabled && (
                                  <td
                                    style={{
                                      ...styles.td,
                                      ...styles.readOnlyCell,
                                      fontSize: "0.72rem",
                                    }}
                                    title="Comes from Item Type"
                                  >
                                    {group.saleType || <span style={styles.muted}>—</span>}
                                  </td>
                                )}
                              </tr>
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
                                      {item.itemTypeName ||
                                        (item.nonInventoryItemName ? (
                                          item.nonInventoryItemName
                                        ) : (
                                          <span style={styles.muted}>—</span>
                                        ))}
                                    </div>
                                  ) : (
                                    <SearchableItemTypeSelect
                                      divisionId={divisionId}
                                      items={filteredItemTypes}
                                      value={item.itemTypeId || ""}
                                      onChange={(newId, picked) =>
                                        updateItemType(idx, newId ? parseInt(newId) : null, picked)
                                      }
                                      nonInventoryItems={nonInvItems}
                                      nonInventoryValue={item.nonInventoryItemId || ""}
                                      onPickNonInventory={(n) => updateNonInventory(idx, n)}
                                      companyId={invoice?.companyId}
                                      offerFbrCodes
                                      pendingNew={item.newItemType || null}
                                      onPickNewItem={(n) => pickNewItem(idx, n)}
                                      placeholder="Pick item…"
                                      style={styles.tableInput}
                                    />
                                  )}
                                  {!readOnly && (
                                    <NewItemChip
                                      pending={item.newItemType || null}
                                      onRename={(name) => renameNewItem(idx, name)}
                                      stock={
                                        item.newItemType
                                          ? lineStock({
                                              pending: item.newItemType,
                                              quantity: item.quantity,
                                              company: stockCompany,
                                            })
                                          : null
                                      }
                                      quantity={item.quantity}
                                      uom={item.uom}
                                      companyId={invoice?.companyId}
                                      fbrOn={fbrEnabled}
                                      onStocked={(saved) => {
                                        setItemTypes((prev) => [
                                          saved,
                                          ...prev.filter((t) => t.id !== saved.id),
                                        ]);
                                        updateItemType(idx, saved.id, saved);
                                      }}
                                    />
                                  )}
                                  {!readOnly && (
                                    <LineGoodsNote
                                      companyId={invoice?.companyId}
                                      itemTypeId={item.itemTypeId}
                                      description={item.description}
                                      products={stockPricing[item.itemTypeId]?.products}
                                    />
                                  )}
                                  {(() => {
                                    const rc = item.itemTypeId
                                      ? rateCheck.checks[item.itemTypeId]
                                      : null;
                                    if (!rc?.warning) return null;
                                    return (
                                      <div
                                        style={
                                          rc.warning.enforce
                                            ? styles.rateChipBad
                                            : styles.rateChipCheck
                                        }
                                      >
                                        {rc.mixed
                                          ? `Came in at ${rc.rates.map((x) => `${x}%`).join(" and ")}`
                                          : `Imported at ${rc.rate}%${rc.source ? ` · ${rc.source}` : ""}`}
                                      </div>
                                    );
                                  })()}
                                </td>
                                <td style={styles.td}>
                                  {lockNonItemType ? (
                                    <div style={styles.readOnlyText}>
                                      {item.description ? (
                                        <RichText text={item.description} />
                                      ) : (
                                        <span style={styles.muted}>—</span>
                                      )}
                                    </div>
                                  ) : (
                                    <LookupAutocomplete
                                      label="Description"
                                      endpoint="/lookup/items"
                                      value={item.description || ""}
                                      onChange={(v) => updateItem(idx, "description", v)}
                                      inputClassName=""
                                      inputStyle={styles.tableInput}
                                      multiline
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
                                  style={
                                    lockUom ? { ...styles.td, ...styles.readOnlyCell } : styles.td
                                  }
                                  title={
                                    lockUom
                                      ? "Comes from Item Type"
                                      : "Defaults from the Item Type; change it for this line only"
                                  }
                                >
                                  {lockUom ? (
                                    item.uom || <span style={styles.muted}>—</span>
                                  ) : (
                                    <LookupAutocomplete
                                      label="Unit"
                                      endpoint="/lookup/units"
                                      value={item.uom || ""}
                                      onChange={(v) => updateItem(idx, "uom", v)}
                                      inputClassName=""
                                      inputStyle={styles.tableInput}
                                    />
                                  )}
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
                                    step="any"
                                    readOnly={lockPrice}
                                  />
                                </td>
                                {/* The line AMOUNT is an input wherever the price
                                is editable -- on the Bills tab it is the way a
                                standalone bill is priced, and on the Invoices
                                tab it is how an amount is moved between lines.
                                A text input, not type=number: the spinner ate
                                a narrow money column, and nobody steps a bill
                                line by 0.01. */}
                                {lockPrice ? (
                                  <td
                                    style={{
                                      ...styles.td,
                                      fontWeight: 600,
                                      color: colors.textPrimary,
                                      textAlign: "right",
                                    }}
                                  >
                                    {(parseFloat(item.lineTotal) || 0).toLocaleString()}
                                  </td>
                                ) : (
                                  (() => {
                                    const price = stockPricing[item.itemTypeId];
                                    const fromStock =
                                      billsMode && isPlainStandalone && !!price?.canPrice;
                                    return (
                                      <td style={styles.td}>
                                        <input
                                          type="text"
                                          inputMode="decimal"
                                          style={{
                                            ...styles.tableInput,
                                            textAlign: "right",
                                            fontWeight: 700,
                                          }}
                                          value={item.lineTotal ?? ""}
                                          onChange={(e) =>
                                            updateLineTotal(
                                              idx,
                                              e.target.value
                                                .replace(/[^\d.]/g, "")
                                                .replace(/(\..*)\./g, "$1"),
                                            )
                                          }
                                          placeholder="0.00"
                                          title={
                                            fromStock
                                              ? `Enter the amount; the quantity follows at ${Number(price.unitCost).toLocaleString()} per ${price.uom || item.uom || "unit"}`
                                              : "Enter the amount; the quantity stays and the rate follows"
                                          }
                                        />
                                        {fromStock && (
                                          <div
                                            style={{
                                              fontSize: "0.66rem",
                                              color: colors.textSecondary,
                                              marginTop: 2,
                                            }}
                                            title={
                                              fifoTierText(price, price.uom || item.uom) ||
                                              undefined
                                            }
                                          >
                                            {/* Under FIFO the rate is a blend across GDs, so one
                                          GD's unit cost here contradicted the line's rate.
                                          The GD list stays on hover. */}
                                            {price.tiers?.length
                                              ? "at cost, oldest claimed GD first"
                                              : `${Number(price.unitCost).toLocaleString(undefined, { maximumFractionDigits: 4 })} each`}
                                          </div>
                                        )}
                                        {(() => {
                                          // An amount that buys only part of the units the
                                          // invoice will show: say what leaves stock.
                                          const note = partUnitNote(
                                            rowStockQuantity(item),
                                            item.quantity,
                                            item.uom,
                                            item.lineTotal,
                                          );
                                          return note ? (
                                            <div
                                              style={{
                                                fontSize: "0.68rem",
                                                color: colors.textSecondary,
                                                marginTop: 2,
                                              }}
                                            >
                                              {note}
                                            </div>
                                          ) : null;
                                        })()}
                                        {(() => {
                                          // The figures the operator needs to act: what is
                                          // available to this line, what it is asking for, and
                                          // the largest amount that fits.
                                          const sf = shortfallFor(item, idx);
                                          if (!sf) return null;
                                          const fits =
                                            sf.unitCost > 0
                                              ? Math.floor(sf.have) * sf.unitCost
                                              : null;
                                          return (
                                            <div
                                              style={
                                                stockHardBlock
                                                  ? styles.stockOverWarn
                                                  : styles.stockOverSoft
                                              }
                                            >
                                              {stockHardBlock ? (
                                                <>
                                                  Only{" "}
                                                  {sf.have.toLocaleString(undefined, {
                                                    maximumFractionDigits: 2,
                                                  })}{" "}
                                                  {sf.uom} available —{" "}
                                                </>
                                              ) : (
                                                <>
                                                  Stock will go negative:{" "}
                                                  {sf.have.toLocaleString(undefined, {
                                                    maximumFractionDigits: 2,
                                                  })}{" "}
                                                  {sf.uom} available,{" "}
                                                </>
                                              )}
                                              needs{" "}
                                              {sf.want.toLocaleString(undefined, {
                                                maximumFractionDigits: 2,
                                              })}{" "}
                                              {sf.uom} (
                                              {sf.short.toLocaleString(undefined, {
                                                maximumFractionDigits: 2,
                                              })}{" "}
                                              short).
                                              {fits !== null && (
                                                <>
                                                  {" "}
                                                  {stockHardBlock ? "Max amount" : "Worth"}{" "}
                                                  {fits.toLocaleString(undefined, {
                                                    minimumFractionDigits: 2,
                                                    maximumFractionDigits: 2,
                                                  })}
                                                  .
                                                </>
                                              )}
                                            </div>
                                          );
                                        })()}
                                      </td>
                                    );
                                  })()
                                )}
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
                                {fbrEnabled && (
                                  <td
                                    style={{
                                      ...styles.td,
                                      ...styles.readOnlyCell,
                                      fontSize: "0.72rem",
                                    }}
                                    title="Comes from Item Type"
                                  >
                                    {item.saleType || <span style={styles.muted}>—</span>}
                                  </td>
                                )}
                                {canAddRemoveItems && (
                                  <td style={{ ...styles.td, textAlign: "center" }}>
                                    <button
                                      type="button"
                                      onClick={() => removeRow(idx)}
                                      disabled={items.length <= 1}
                                      title={
                                        items.length <= 1
                                          ? "A bill needs at least one item"
                                          : "Remove this line"
                                      }
                                      style={{
                                        ...styles.rowRemoveBtn,
                                        ...(items.length <= 1
                                          ? { opacity: 0.4, cursor: "default" }
                                          : {}),
                                      }}
                                    >
                                      <MdDelete size={16} />
                                    </button>
                                  </td>
                                )}
                              </tr>
                            );
                          })}
                      </tbody>
                    </table>
                  </div>

                  {canAddRemoveItems && !renderGrouped && (
                    <button type="button" onClick={addBlankRow} style={styles.addRowBtn}>
                      <MdAdd size={16} /> Add Row
                    </button>
                  )}

                  {/* Total-preservation guard — only shown in itemType+qty
                    (+price) mode. Lets the operator see in real time
                    whether their qty/price edits balance back to the
                    original subtotal. Save is blocked until they do. */}
                  {showTotalsGuard && (
                    <div
                      style={{
                        ...styles.totalsBox,
                        background: totalsMatch ? colors.successSoft : colors.warnSoft,
                        borderColor: totalsMatch ? colors.successLine : colors.warnLine,
                        borderLeft: `4px solid ${totalsMatch ? "${colors.successDark}" : "${colors.warn}"}`,
                        marginTop: "0.6rem",
                      }}
                    >
                      <div
                        style={{
                          fontSize: "0.78rem",
                          color: colors.textSecondary,
                          marginBottom: "0.4rem",
                          fontWeight: 600,
                        }}
                      >
                        Total-preservation guard
                        <span
                          style={{
                            color: colors.textSecondary,
                            fontWeight: 400,
                            marginLeft: "0.4rem",
                          }}
                        >
                          — qty / price edits must keep the bill total within ±Rs.{" "}
                          {NARROW_EDIT_TOLERANCE_PKR} of the original
                        </span>
                      </div>
                      <div style={styles.totalsRow}>
                        <span>Original subtotal (locked):</span>
                        <strong>
                          Rs.{" "}
                          {originalSubtotal.toLocaleString("en-PK", { maximumFractionDigits: 2 })}
                        </strong>
                      </div>
                      <div style={styles.totalsRow}>
                        <span>Current subtotal:</span>
                        <strong>
                          Rs.{" "}
                          {currentSubtotal.toLocaleString("en-PK", { maximumFractionDigits: 2 })}
                        </strong>
                      </div>
                      <div
                        style={{
                          ...styles.totalsRow,
                          borderTop: `1px dashed ${colors.cardBorder}`,
                          paddingTop: "0.4rem",
                          marginTop: "0.4rem",
                        }}
                      >
                        <span style={{ fontWeight: 700 }}>Difference:</span>
                        <strong
                          style={{
                            fontSize: "1rem",
                            color: totalsMatch ? colors.successDark : colors.error,
                          }}
                        >
                          {totalsMatch ? "✓ " : "✗ "}
                          Rs. {subtotalDiff.toLocaleString("en-PK", { maximumFractionDigits: 2 })}
                          {totalsMatch
                            ? " (within tolerance — Save enabled)"
                            : ` (exceeds Rs. ${NARROW_EDIT_TOLERANCE_PKR} tolerance — Save blocked)`}
                        </strong>
                      </div>
                    </div>
                  )}

                  {invoice?.fbrStatus === "Validated" && (
                    <div style={styles.warnNote}>
                      ⓘ Editing this bill will clear its FBR validation status. You'll need to
                      re-validate before submitting to FBR.
                    </div>
                  )}

                  {showSro && (
                    <SroReferenceFields
                      lines={items}
                      scenario={chosenScenario}
                      rate={gstRate}
                      options={sroOptions}
                      onChange={updateSro}
                      readOnly={lockNonItemType}
                    />
                  )}
                  <div id={BILL_ANCHORS.rate}>
                    <TaxRateNotice
                      enforced={rateCheck.enforced}
                      advisory={rateCheck.advisory}
                      billRate={gstRate}
                      suggestion={rateSuggestion}
                      splitNeeded={rateSplitNeeded}
                      reason={rateReason}
                      onReasonChange={setRateReason}
                      readOnly={readOnly}
                    />
                  </div>
                </BillStep>

                {/* ── Total ─────────────── */}
                <BillStep
                  id={BILL_ANCHORS.taxes}
                  n={stepNo(4)}
                  title="Total"
                  status={readOnly ? "view" : "done"}
                  help={
                    readOnly
                      ? null
                      : "Worked out from the lines and the taxes set in Buyer & invoice details."
                  }
                  summary={
                    <span>
                      Grand total <strong>{money(grandTotal)}</strong>
                    </span>
                  }
                >
                  <BillTotals rows={editTotalsRows} />
                </BillStep>

                {/* Attachments — the bill exists, so uploads bind immediately.
                    Rendered in every tier (read-only view and the narrow
                    item-type modes included): the component permission-gates
                    its own upload / delete buttons. View tier renders
                    mode="view" (no drop-zone / folder affordances) to match
                    the other modules' view modals. */}
                <BillStep
                  id={BILL_ANCHORS.attachments}
                  n={stepNo(5)}
                  title="Attachments"
                  status={readOnly ? "view" : "optional"}
                >
                  <AttachmentManager
                    companyId={invoice.companyId}
                    entityType="Invoice"
                    entityId={invoice.id}
                    mode={readOnly ? "view" : "edit"}
                  />
                </BillStep>
              </>
            )}
          </div>
          <div style={formStyles.footer}>
            {!readOnly && invoice?.isEditable && <BillChecklist items={editChecklist} />}
            <button
              type="button"
              style={{ ...formStyles.button, ...formStyles.cancel }}
              onClick={onClose}
            >
              {readOnly ? "Close" : "Cancel"}
            </button>
            {!readOnly &&
              invoice?.isEditable &&
              (canFullEdit || canEditItemTypeAndQty || canEditItemType) &&
              (() => {
                // In itemType+qty(+price) mode, block save when totals
                // drift past the tolerance. Tooltip explains the gap.
                const blockedByTotals = showTotalsGuard && !totalsMatch;
                const disabled = saving || blockedByTotals || !billNumberOk || rateBlocked;
                return (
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
                        : rateBlocked
                          ? "These goods came in at a different sales tax rate. Switch to the matching scenario, or write a reason in the red box."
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
                          ? "Save Item Types, Unit & Qty"
                          : "Save Changes"}
                  </button>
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
          showGlMapping
          defaultDivisionId={divisionId || null}
          onClose={() => setShowAddItemType(false)}
          onSaved={(created) => onItemTypeCreated(created)}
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
            <MdInventory2 size={16} color={colors.teal} />
            <strong style={{ fontSize: "0.88rem", color: colors.textPrimary }}>
              Tax Claim Snapshot
            </strong>
            {loading && (
              <span
                style={{ fontSize: "0.72rem", color: colors.textSecondary, fontStyle: "italic" }}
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
                <span style={{ color: colors.textSecondary }}>·</span>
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
              color: colors.blue,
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
                  style={styles.refreshBtn}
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
            <div style={{ fontSize: "0.78rem", color: colors.textSecondary, marginTop: "0.4rem" }}>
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
                        fontSize: "0.74rem",
                        fontWeight: 700,
                        color:
                          sc.kind === "good"
                            ? colors.successDark
                            : sc.kind === "warn"
                              ? colors.warnInk
                              : colors.errorInk,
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
                      color={colors.textSecondary}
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
                          <MdAutoAwesome size={14} color={colors.blue} />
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
                          <span style={{ color: colors.textSecondary }}>Recomposed subtotal:</span>{" "}
                          <strong style={{ fontFamily: "ui-monospace, monospace" }}>
                            {fmtQty(opt.suggestedQty)} × Rs.{" "}
                            {Number(opt.suggestedUnitPrice).toLocaleString("en-PK", {
                              minimumFractionDigits: 2,
                              maximumFractionDigits: 2,
                            })}{" "}
                            = {fmtMoney(opt.recomposedSubtotal)}
                          </strong>{" "}
                          <span style={{ color: colors.textSecondary }}>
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
                    color={colors.warnInk}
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
  let valueColor = colors.textPrimary;
  if (tone === "good") valueColor = colors.successDark;
  else if (tone === "muted") valueColor = colors.textSecondary;
  else if (tone === "strong") valueColor = colors.blue;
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
  headerSub: {
    marginTop: 2,
    fontSize: "0.78rem",
    lineHeight: 1.35,
    color: "rgba(255,255,255,0.88)",
  },
  itemsCount: { fontSize: "0.8rem", fontWeight: 600, color: colors.textSecondary },
  errorAlert: {
    padding: "0.7rem 1rem",
    backgroundColor: colors.dangerLight,
    color: colors.danger,
    borderRadius: 6,
    marginBottom: "1rem",
    fontSize: "0.85rem",
  },
  warnNote: {
    padding: "0.7rem 1rem",
    backgroundColor: colors.cautionSoft,
    color: colors.warn,
    borderRadius: 6,
    marginTop: "1rem",
    fontSize: "0.82rem",
    border: `1px solid ${colors.warnLine}`,
  },
  infoBox: {
    display: "flex",
    alignItems: "flex-start",
    gap: "0.5rem",
    padding: "0.65rem 0.85rem",
    backgroundColor: colors.infoSoft,
    color: colors.textPrimary,
    borderRadius: 6,
    marginBottom: "1rem",
    fontSize: "0.82rem",
    border: `1px solid ${colors.infoLine}`,
  },
  row: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(200px, 100%), 1fr))",
    gap: "0.85rem 1rem",
    marginBottom: "1rem",
    alignItems: "end",
  },
  // Even, responsive field grid for the bill-header fields — equal columns
  // that wrap cleanly (no lone last field stretching to full width, which is
  // what made "Document Type" look oversized). Collapses to one column on
  // phones via minmax(min(190px,100%),…). alignItems:end keeps inputs aligned
  // when a label wraps to two lines.
  fieldGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fill, minmax(min(190px, 100%), 1fr))",
    gap: "0.75rem 1rem",
    marginBottom: "1rem",
    alignItems: "end",
  },
  label: {
    display: "block",
    fontSize: "0.82rem",
    fontWeight: 600,
    color: colors.textPrimary,
    marginBottom: "0.3rem",
  },
  input: {
    width: "100%",
    padding: "0.55rem 0.75rem",
    border: `1px solid ${colors.inputBorder}`,
    borderRadius: 6,
    fontSize: "0.85rem",
    backgroundColor: colors.inputBg,
  },
  sectionHeading: {
    margin: "1rem 0 0.5rem",
    fontSize: "0.95rem",
    fontWeight: 700,
    color: colors.textPrimary,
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
    display: "inline-flex",
    alignItems: "center",
    gap: "0.3rem",
    padding: "0.35rem 0.7rem",
    border: `1px solid ${colors.blue}`,
    borderRadius: 8,
    backgroundColor: colors.white,
    color: colors.blue,
    fontSize: "0.78rem",
    fontWeight: 600,
    cursor: "pointer",
    fontFamily: "inherit",
    flexShrink: 0,
  },
  rowRemoveBtn: {
    display: "inline-flex",
    alignItems: "center",
    justifyContent: "center",
    width: 30,
    height: 30,
    padding: 0,
    border: `1px solid ${colors.inputBorder}`,
    borderRadius: 7,
    backgroundColor: colors.white,
    color: colors.danger,
    cursor: "pointer",
  },
  addRowBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.35rem",
    marginTop: "0.6rem",
    padding: "0.45rem 0.9rem",
    border: `1px dashed ${colors.blue}`,
    borderRadius: 8,
    backgroundColor: colors.infoTint,
    color: colors.blue,
    fontSize: "0.85rem",
    fontWeight: 600,
    cursor: "pointer",
    fontFamily: "inherit",
  },
  // ── Tax Claim Panel styles ────────────────────────────────────────
  taxPanelCard: {
    border: `1px solid ${colors.cardBorder}`,
    borderRadius: 12,
    background: colors.infoTint,
    padding: "0.85rem 1rem",
    margin: "0.5rem 0 1rem",
    boxShadow: "0 1px 2px rgba(13,71,161,0.04)",
  },
  taxPanelHeader: {
    display: "flex",
    flexDirection: "column",
    gap: "0.2rem",
    marginBottom: "0.7rem",
    paddingBottom: "0.55rem",
    borderBottom: `1px dashed ${colors.cardBorder}`,
  },
  taxPanelHeadline: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(150px, 100%), 1fr))",
    gap: "0.7rem",
    padding: "0.5rem 0.75rem",
    background: colors.white,
    border: `1px solid ${colors.cardBorder}`,
    borderRadius: 10,
    marginBottom: "0.85rem",
  },
  taxPanelHeadlineLabel: {
    fontSize: "0.7rem",
    color: colors.textSecondary,
    textTransform: "uppercase",
    letterSpacing: "0.04em",
    fontWeight: 600,
    marginBottom: "0.15rem",
  },
  taxPanelHeadlineValue: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    fontSize: "1rem",
    fontWeight: 800,
    color: colors.textPrimary,
  },
  taxPanelGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(280px, 100%), 1fr))",
    gap: "0.65rem",
  },
  taxRowCard: {
    border: "1px solid",
    borderLeftWidth: 3,
    borderRadius: 10,
    padding: "0.6rem 0.75rem",
    background: colors.white,
    display: "flex",
    flexDirection: "column",
    gap: "0.5rem",
    minWidth: 0,
  },
  taxRowGood: { borderColor: colors.successLine, borderLeftColor: colors.successDark },
  taxRowWarn: { borderColor: colors.warnLine, borderLeftColor: colors.warn },
  taxRowDanger: { borderColor: colors.errorLine, borderLeftColor: colors.errorInk },
  taxRowHeader: {
    display: "flex",
    alignItems: "center",
    justifyContent: "space-between",
    gap: "0.5rem",
    flexWrap: "wrap",
  },
  taxRowHs: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    fontSize: "0.85rem",
    fontWeight: 700,
    color: colors.blue,
    flexShrink: 0,
  },
  taxRowName: {
    fontSize: "0.78rem",
    color: colors.textPrimary,
    fontWeight: 600,
    overflow: "hidden",
    textOverflow: "ellipsis",
    whiteSpace: "nowrap",
    minWidth: 0,
  },
  taxRowStats: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(100px, 100%), 1fr))",
    gap: "0.5rem",
  },
  taxStatLabel: {
    fontSize: "0.66rem",
    color: colors.textSecondary,
    textTransform: "uppercase",
    letterSpacing: "0.05em",
    fontWeight: 600,
    marginBottom: "0.1rem",
  },
  taxStatQty: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    fontSize: "0.85rem",
    fontWeight: 700,
    color: colors.textPrimary,
  },
  taxStatUnit: {
    fontFamily: "inherit",
    fontSize: "0.66rem",
    fontWeight: 500,
    color: colors.textSecondary,
    marginLeft: 2,
  },
  taxStatValue: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    fontSize: "0.78rem",
    color: colors.textSecondary,
    marginTop: 1,
  },
  taxStatExtra: {
    fontSize: "0.7rem",
    color: colors.successDark,
    fontWeight: 600,
    marginTop: 1,
  },
  taxRowHint: {
    display: "flex",
    gap: "0.4rem",
    padding: "0.4rem 0.55rem",
    background: colors.surface,
    borderRadius: 6,
    fontSize: "0.74rem",
    color: colors.textPrimary,
    lineHeight: 1.4,
  },
  // Optimization-suggestion card (2026-05-09).
  // Distinct visual style (blue accent border + light gradient) so it
  // doesn't blend into the regular row stats. The amber warning line
  // at the bottom is the legal caveat — visually heavy on purpose.
  taxRowOptimization: {
    marginTop: "0.5rem",
    padding: "0.6rem 0.7rem",
    background: `linear-gradient(135deg, ${colors.infoSoft} 0%, ${colors.infoTint} 70%, ${colors.infoTint} 100%)`,
    border: `1px solid ${colors.infoLine}`,
    borderLeft: `3px solid ${colors.blue}`,
    borderRadius: 8,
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
    fontSize: "0.78rem",
    fontWeight: 700,
    color: colors.blue,
    flex: 1,
    minWidth: 0,
  },
  taxRowOptimizationDelta: {
    fontSize: "0.74rem",
    fontWeight: 700,
    color: colors.successInk,
    background: colors.successSoft,
    border: `1px solid ${colors.successLine}`,
    padding: "0.15rem 0.45rem",
    borderRadius: 999,
  },
  taxRowOptimizationGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(120px, 1fr))",
    gap: "0.5rem",
  },
  taxRowOptimizationLabel: {
    fontSize: "0.68rem",
    color: colors.textSecondary,
    fontWeight: 600,
    textTransform: "uppercase",
    letterSpacing: "0.03em",
    marginBottom: "0.1rem",
  },
  taxRowOptimizationValue: {
    fontSize: "0.95rem",
    fontWeight: 800,
    color: colors.blue,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  taxRowOptimizationValueMuted: {
    fontSize: "0.88rem",
    fontWeight: 600,
    color: colors.textSecondary,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    textDecoration: "line-through",
  },
  taxRowOptimizationValueHighlight: {
    fontSize: "0.95rem",
    fontWeight: 800,
    color: colors.successInk,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  // Subtotal-preservation receipt — proves qty × unit_price recomposes
  // to the original bill amount. Sits between the grid and rationale.
  // Lives on a white card to stand apart from the gradient background.
  taxRowOptimizationSubtotalProof: {
    fontSize: "0.74rem",
    color: colors.textPrimary,
    lineHeight: 1.55,
    background: colors.white,
    border: `1px solid ${colors.infoLine}`,
    borderRadius: 6,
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
    fontSize: "0.68rem",
    fontWeight: 700,
    color: colors.successInk,
    background: colors.successSoft,
    border: `1px solid ${colors.successLine}`,
    padding: "0.15rem 0.45rem",
    borderRadius: 999,
    whiteSpace: "nowrap",
  },
  taxRowOptimizationDriftBadge: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.25rem",
    fontSize: "0.68rem",
    fontWeight: 700,
    color: colors.warnInk,
    background: colors.warnSoft,
    border: `1px solid ${colors.warnLine}`,
    padding: "0.15rem 0.45rem",
    borderRadius: 999,
    whiteSpace: "nowrap",
  },
  taxRowOptimizationRationale: {
    fontSize: "0.74rem",
    color: colors.textPrimary,
    lineHeight: 1.45,
    background: colors.white,
    border: `1px dashed ${colors.infoLine}`,
    borderRadius: 6,
    padding: "0.4rem 0.55rem",
  },
  taxRowOptimizationWarning: {
    display: "flex",
    gap: "0.4rem",
    padding: "0.4rem 0.55rem",
    background: colors.warnSoft,
    border: `1px solid ${colors.warnLine}`,
    borderRadius: 6,
    fontSize: "0.72rem",
    color: colors.warnInk,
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
    borderRadius: 6,
    fontSize: "0.72rem",
    lineHeight: 1.45,
  },
  taxRowOptimizationRiskLow: {
    background: colors.successSoft,
    border: `1px solid ${colors.successLine}`,
    color: colors.successInk,
  },
  taxRowOptimizationRiskModerate: {
    background: colors.warnSoft,
    border: `1px solid ${colors.warnLine}`,
    color: colors.warnInk,
  },
  taxRowOptimizationRiskHigh: {
    background: colors.errorSoft,
    border: `1px solid ${colors.errorLine}`,
    color: colors.errorInk,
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
    background: colors.successInk,
    color: colors.white,
    border: `1px solid ${colors.successInk}`,
    borderRadius: 6,
    fontSize: "0.74rem",
    fontWeight: 700,
    cursor: "pointer",
  },
  taxRowOptimizationRecalcBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.3rem",
    padding: "0.35rem 0.65rem",
    background: colors.white,
    color: colors.blue,
    border: `1px solid ${colors.infoLine}`,
    borderRadius: 6,
    fontSize: "0.72rem",
    fontWeight: 600,
    cursor: "pointer",
  },
  taxRowOptimizationWhyBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.25rem",
    padding: "0.35rem 0.55rem",
    background: "transparent",
    color: colors.blue,
    border: `1px dashed ${colors.infoLine}`,
    borderRadius: 6,
    fontSize: "0.72rem",
    fontWeight: 600,
    cursor: "pointer",
  },
  taxRowOptimizationStaleHint: {
    fontSize: "0.7rem",
    color: colors.warnInk,
    fontStyle: "italic",
  },
  taxRowOptimizationApplyOk: {
    display: "flex",
    alignItems: "center",
    gap: "0.35rem",
    fontSize: "0.72rem",
    color: colors.successInk,
    background: colors.successSoft,
    border: `1px solid ${colors.successLine}`,
    borderRadius: 6,
    padding: "0.35rem 0.55rem",
  },
  taxRowOptimizationApplyWarn: {
    display: "flex",
    alignItems: "flex-start",
    gap: "0.4rem",
    fontSize: "0.72rem",
    color: colors.warnInk,
    background: colors.warnSoft,
    border: `1px solid ${colors.warnLine}`,
    borderRadius: 6,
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
    background: colors.white,
    border: `1px solid ${colors.infoSoft}`,
    borderRadius: 5,
    fontSize: "0.72rem",
  },
  taxRowOptimizationDistLabel: {
    fontWeight: 700,
    color: colors.blue,
  },
  taxRowOptimizationDistQty: {
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    color: colors.textPrimary,
  },
  taxRowOptimizationDistTotal: {
    fontWeight: 700,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
    color: colors.textPrimary,
  },
  taxRowOptimizationDistBadgeOk: {
    fontSize: "0.66rem",
    fontWeight: 700,
    color: colors.successInk,
    background: colors.successSoft,
    border: `1px solid ${colors.successLine}`,
    padding: "0.1rem 0.4rem",
    borderRadius: 999,
    whiteSpace: "nowrap",
  },
  taxRowOptimizationDistBadgeWarn: {
    fontSize: "0.66rem",
    fontWeight: 700,
    color: colors.warnInk,
    background: colors.warnSoft,
    border: `1px solid ${colors.warnLine}`,
    padding: "0.1rem 0.4rem",
    borderRadius: 999,
    whiteSpace: "nowrap",
  },
  // ── Why-this-price disclosure ─────────────────────────────────────
  // Audit-anchor card that opens on click. Shows the math optimum, the
  // realistic band, weighted-avg cost, and the top reference purchase
  // bills the suggestion was anchored against.
  taxRowOptimizationWhy: {
    background: colors.white,
    border: `1px solid ${colors.infoLine}`,
    borderRadius: 6,
    padding: "0.55rem 0.7rem",
    display: "flex",
    flexDirection: "column",
    gap: "0.45rem",
  },
  taxRowOptimizationWhyHeader: {
    fontSize: "0.74rem",
    fontWeight: 700,
    color: colors.blue,
    textTransform: "uppercase",
    letterSpacing: "0.03em",
  },
  taxRowOptimizationWhyGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(160px, 1fr))",
    gap: "0.55rem",
  },
  taxRowOptimizationWhyValue: {
    fontSize: "0.86rem",
    fontWeight: 700,
    color: colors.blue,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  taxRowOptimizationWhyValueMuted: {
    fontSize: "0.86rem",
    fontWeight: 700,
    color: colors.textSecondary,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  taxRowOptimizationWhyHint: {
    fontSize: "0.68rem",
    color: colors.textSecondary,
    lineHeight: 1.4,
    marginTop: "0.15rem",
  },
  taxRowOptimizationWhySubheader: {
    fontSize: "0.72rem",
    fontWeight: 700,
    color: colors.textPrimary,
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
    background: colors.infoTint,
    border: `1px solid ${colors.infoSoft}`,
    borderRadius: 5,
    fontSize: "0.72rem",
  },
  taxRowOptimizationRefBillNum: {
    fontWeight: 700,
    color: colors.blue,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  taxRowOptimizationRefBillMeta: {
    color: colors.textSecondary,
  },
  taxRowOptimizationRefBillPrice: {
    fontWeight: 700,
    color: colors.textPrimary,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  // Phase B additions ───────────────────────────────────────────────
  periodSelect: {
    background: colors.white,
    color: colors.textPrimary,
    border: `1px solid ${colors.inputBorder}`,
    borderRadius: 8,
    padding: "0.3rem 0.55rem",
    fontSize: "0.78rem",
    fontWeight: 600,
    cursor: "pointer",
    outline: "none",
    minWidth: 130,
  },
  taxFlagPill: {
    display: "inline-block",
    marginLeft: "0.35rem",
    padding: "0 0.35rem",
    borderRadius: 99,
    fontSize: "0.62rem",
    fontWeight: 700,
    color: colors.warnInk,
    backgroundColor: colors.warnSoft,
    border: `1px solid ${colors.warnLine}`,
    textTransform: "uppercase",
    letterSpacing: "0.04em",
    verticalAlign: "middle",
  },
  taxStatHighlight: {
    padding: "0.3rem 0.4rem",
    background: colors.successSoft,
    border: `1px solid ${colors.successLine}`,
    borderRadius: 6,
  },
  taxRowSubMeta: {
    display: "flex",
    flexWrap: "wrap",
    gap: "0.5rem",
    fontSize: "0.7rem",
    color: colors.textSecondary,
  },
  taxRowAging: {
    color: colors.warnInk,
    fontWeight: 600,
  },
  taxRowPending: {
    color: colors.blueLight,
    fontWeight: 600,
  },
  taxRowManualOnly: {
    color: colors.warnInk,
    fontWeight: 600,
  },
  taxRowDisputed: {
    color: colors.errorInk,
    fontWeight: 600,
  },
  refreshBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.25rem",
    padding: "0.3rem 0.6rem",
    background: colors.white,
    color: colors.blue,
    border: `1px solid ${colors.blue}`,
    borderRadius: 8,
    fontSize: "0.74rem",
    fontWeight: 600,
    cursor: "pointer",
    fontFamily: "inherit",
  },
  // Reset-to-original button — sits beside Refresh in the panel header.
  // Muted amber so it reads as "undo / revert" rather than "destructive".
  resetBillBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.25rem",
    padding: "0.3rem 0.6rem",
    background: colors.warnSoft,
    color: colors.warnInk,
    border: `1px solid ${colors.warnLine}`,
    borderRadius: 8,
    fontSize: "0.74rem",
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
    fontSize: "0.78rem",
    color: colors.textPrimary,
  },
  taxCollapsedWarnPill: {
    display: "inline-flex",
    alignItems: "center",
    padding: "0.1rem 0.45rem",
    borderRadius: 99,
    fontSize: "0.7rem",
    fontWeight: 700,
    color: colors.warnInk,
    backgroundColor: colors.warnSoft,
    border: `1px solid ${colors.warnLine}`,
  },
  taxWarnings: {
    marginTop: "0.85rem",
    padding: "0.6rem 0.75rem",
    background: colors.cautionSoft,
    border: `1px solid ${colors.cautionLine}`,
    borderRadius: 8,
    display: "flex",
    flexDirection: "column",
    gap: "0.35rem",
  },
  taxWarningRow: {
    display: "flex",
    gap: "0.35rem",
    fontSize: "0.75rem",
    color: colors.neutralInk,
    lineHeight: 1.4,
  },
  taxComplianceFooter: {
    marginTop: "0.65rem",
    padding: "0.4rem 0",
    fontSize: "0.7rem",
    color: colors.textSecondary,
    fontStyle: "italic",
    borderTop: `1px dashed ${colors.cardBorder}`,
    textAlign: "center",
  },
  tableWrap: {
    width: "100%",
    overflowX: "auto",
    border: `1px solid ${colors.cardBorder}`,
    borderRadius: 8,
  },
  table: { width: "100%", borderCollapse: "collapse", minWidth: 1100, tableLayout: "fixed" },
  thead: { backgroundColor: colors.surface },
  th: {
    padding: "0.6rem 0.5rem",
    textAlign: "left",
    fontSize: "0.75rem",
    fontWeight: 700,
    color: colors.textSecondary,
    textTransform: "uppercase",
    letterSpacing: "0.03em",
    borderBottom: `1px solid ${colors.cardBorder}`,
  },
  td: {
    padding: "0.4rem 0.5rem",
    fontSize: "0.82rem",
    borderBottom: `1px solid ${colors.cardBorder}`,
    verticalAlign: "middle",
  },
  rateChipBad: {
    marginTop: 3,
    fontSize: "0.68rem",
    lineHeight: 1.3,
    color: colors.danger,
    fontWeight: 600,
  },
  rateChipCheck: {
    marginTop: 3,
    fontSize: "0.68rem",
    lineHeight: 1.3,
    color: colors.caution,
    fontWeight: 600,
  },
  tableInput: {
    width: "100%",
    padding: "0.35rem 0.5rem",
    border: `1px solid ${colors.inputBorder}`,
    borderRadius: 4,
    fontSize: "0.8rem",
    backgroundColor: colors.white,
  },
  stockOverSoft: {
    marginTop: 3,
    fontSize: "0.66rem",
    lineHeight: 1.35,
    color: colors.cautionInk,
    fontWeight: 700,
    fontVariantNumeric: "tabular-nums",
    textAlign: "left",
  },
  stockOverWarn: {
    marginTop: 3,
    fontSize: "0.66rem",
    lineHeight: 1.35,
    color: colors.error,
    fontWeight: 700,
    fontVariantNumeric: "tabular-nums",
    textAlign: "left",
  },
  narrowPermissionBanner: {
    display: "flex",
    alignItems: "flex-start",
    gap: "0.5rem",
    padding: "0.65rem 0.85rem",
    backgroundColor: colors.cautionSoft,
    color: colors.textPrimary,
    borderRadius: 6,
    marginBottom: "1rem",
    fontSize: "0.82rem",
    border: `1px solid ${colors.warnLine}`,
    lineHeight: 1.4,
  },
  readOnlyCell: {
    backgroundColor: colors.surface,
    color: colors.textPrimary,
    fontSize: "0.78rem",
    overflow: "hidden",
    textOverflow: "ellipsis",
    whiteSpace: "nowrap",
  },
  readOnlyInput: { backgroundColor: colors.surface, cursor: "not-allowed", pointerEvents: "none" },
  readOnlyText: {
    padding: "0.35rem 0.5rem",
    fontSize: "0.8rem",
    color: colors.textPrimary,
    fontWeight: 600,
  },
  muted: { color: colors.muted, fontStyle: "italic" },
  gridHint: {
    margin: "0.5rem 0 0.6rem",
    fontSize: "0.75rem",
    color: colors.textSecondary,
    lineHeight: 1.4,
  },
  // Grouped ⇄ Individual lines segmented toggle + grouped-table affordances.
  viewToggle: {
    display: "inline-flex",
    borderRadius: 8,
    border: `1px solid ${colors.inputBorder}`,
    overflow: "hidden",
    backgroundColor: colors.white,
  },
  viewToggleBtn: {
    padding: "0.35rem 0.7rem",
    fontSize: "0.76rem",
    fontWeight: 600,
    color: colors.textSecondary,
    backgroundColor: colors.white,
    border: "none",
    cursor: "pointer",
    whiteSpace: "nowrap",
  },
  viewToggleBtnActive: { backgroundColor: colors.blue, color: colors.white },
  groupedRow: { backgroundColor: colors.surface },
  groupMeta: {
    marginTop: 2,
    fontSize: "0.68rem",
    color: colors.textSecondary,
    fontStyle: "italic",
  },
  bulkApplyBar: {
    display: "flex",
    alignItems: "center",
    gap: "0.65rem",
    flexWrap: "wrap",
    padding: "0.55rem 0.85rem",
    marginBottom: "0.65rem",
    borderRadius: 8,
    border: `1px solid ${colors.cardBorder}`,
    backgroundColor: colors.infoTint,
  },
  bulkApplyLabel: { fontSize: "0.82rem", color: colors.textPrimary, fontWeight: 500 },
  totalsBox: {
    marginTop: "1rem",
    padding: "0.75rem 1rem",
    backgroundColor: colors.surface,
    borderRadius: 8,
    maxWidth: 360,
    marginLeft: "auto",
  },
  totalsRow: {
    display: "flex",
    justifyContent: "space-between",
    fontSize: "0.88rem",
    color: colors.textPrimary,
    padding: "0.2rem 0",
  },
};
