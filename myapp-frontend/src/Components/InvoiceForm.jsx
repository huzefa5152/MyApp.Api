import { useState, useEffect, useMemo, useRef } from "react";
import {
  MdSearch,
  MdCheck,
  MdInfo,
  MdLock,
  MdAdd,
  MdPersonAdd,
  MdExpandMore,
  MdExpandLess,
} from "react-icons/md";
import { getPendingChallansByCompany } from "../api/challanApi";
import { getSalesOrdersForPicker } from "../api/salesOrderApi";
import { createInvoice, getLastRatesForChallan } from "../api/invoiceApi";
import { getClientsByCompany } from "../api/clientApi";
import { getItemTypes } from "../api/itemTypeApi";
import { getNonInventoryItemsByCompany } from "../api/nonInventoryItemApi";
import { getAccountsFlat } from "../api/accountApi";
import { getFbrApplicableScenarios } from "../api/fbrApi";
import { saveItemFbrDefaults } from "../api/lookupApi";
import { formStyles, modalSizes, formShell, formBodyFill, colors } from "../theme";
import { todayYmd } from "../utils/dateInput";
import {
  ADVANCE_TAX_OPTIONS,
  advanceTaxLabel,
  findAdvanceTax,
  advanceTaxAmount,
} from "../config/advanceTax";
import { usePermissions } from "../contexts/PermissionsContext";
import SmartItemAutocomplete from "./SmartItemAutocomplete";
import SearchableItemTypeSelect from "./SearchableItemTypeSelect";
import { descriptionAfterPick, autoDescription } from "../utils/lineDescription";
import { lineStock } from "../utils/lineStock";
import NewItemChip from "./NewItemChip";
import { itemTypesForBook, BOOK_BILL } from "../utils/itemTypeBooks";
import {
  matchesScenarioSaleType,
  fitsNoStockFullRateBill,
  isReducedRateScenario,
  DEFAULT_SALE_TYPE,
} from "../utils/saleType";
import TaxRateNotice from "./TaxRateNotice";
import BillStep from "./bill/BillStep";
import BillChecklist from "./bill/BillChecklist";
import BillTotals from "./bill/BillTotals";
import {
  BILL_ANCHORS,
  lineAnchor,
  rateBlockText,
  billChecklist,
  billTotalsRows,
  salesTaxBase,
} from "../utils/billEntry";
import useImportedTaxRates from "../hooks/useImportedTaxRates";
import ScenarioRateField from "./bill/ScenarioRateField";
import useScenarioFollowsGoods from "../hooks/useScenarioFollowsGoods";
import BillTaxTreatmentField, {
  isOutsideFbr,
  taxLabel,
  outsideFbrRate,
  outsideFbrScenario,
} from "./BillTaxTreatmentField";
import BulkItemTypeBar from "./BulkItemTypeBar";
import AccountSelect from "./AccountSelect";
import ClientForm from "./ClientForm";
import DivisionSelect from "./DivisionSelect";
import SearchableSelect from "./SearchableSelect";
import ItemTypeForm from "./ItemTypeForm";
import PermissionLackedHint from "./PermissionLackedHint";
import BillNumberField, { billNumberPayload } from "./BillNumberField";
// 2026-05-08: Same UOM autocomplete the ChallanForm uses, hooked up
// to /lookup/units. Replaces the plain text input on each row's UOM
// cell so operators get the saved-units suggestions instead of having
// to retype "Pcs" / "KG" / etc. each line.
import LookupAutocomplete from "./LookupAutocomplete";
import AttachmentManager from "./AttachmentManager";
import ManualFilingStep, {
  emptyManualFiling,
  keptCodes,
  manualFilingPayload,
} from "./ManualFilingStep";
import { defaultAccountPlaceholder } from "../utils/accountDisplay";

// Per-scenario buyer-kind metadata. Mirrors StandaloneInvoiceForm so the
// two flows behave identically on buyer filtering. See V1.12 §9 + §10.
//   buyerKind drives the client dropdown filter:
//     "b2b-registered"   → only Registered clients
//     "b2b-unregistered" → only Unregistered clients
//     "walk-in"          → only Unregistered clients (counter sale)
//     "either"           → no buyer-type filter
const SCENARIO_META = {
  SN001: { buyerKind: "b2b-registered" },
  SN002: { buyerKind: "b2b-unregistered" },
  SN003: { buyerKind: "either" },
  SN004: { buyerKind: "either" },
  SN005: { buyerKind: "either" },
  SN006: { buyerKind: "either" },
  SN007: { buyerKind: "either" },
  SN008: { buyerKind: "either" },
  SN009: { buyerKind: "either" },
  SN010: { buyerKind: "either" },
  SN011: { buyerKind: "b2b-registered" },
  SN012: { buyerKind: "either" },
  SN013: { buyerKind: "b2b-registered" },
  SN014: { buyerKind: "b2b-registered" },
  SN015: { buyerKind: "either" },
  SN016: { buyerKind: "b2b-registered" },
  SN017: { buyerKind: "either" },
  SN018: { buyerKind: "either" },
  SN019: { buyerKind: "either" },
  SN020: { buyerKind: "either" },
  SN021: { buyerKind: "either" },
  SN022: { buyerKind: "either" },
  SN023: { buyerKind: "either" },
  SN024: { buyerKind: "either" },
  SN025: { buyerKind: "either" },
  SN026: { buyerKind: "walk-in" },
  SN027: { buyerKind: "walk-in" },
  SN028: { buyerKind: "walk-in" },
};

export default function InvoiceForm({
  companyId,
  company,
  onClose,
  onSaved,
  prefillChallanId,
  prefillChallanIds,
  billsMode = false,
  defaultDivisionId,
  canRecordManual = false,
}) {
  // billsMode: true when this form is mounted from the Bills tab. Hides
  // the HS Code and Sale Type columns — those stay Invoice-tab concerns.
  // Item Type affordances (per-row picker, bulk-apply toolbar, "+ New
  // Item Type") are VISIBLE in Bills mode too, and stay optional: a type
  // picked at bill time persists on the line (itemTypeId in the payload)
  // and shows later on the Invoices tab. Picking one still auto-fills the
  // hidden per-item HS/UOM/SaleType state from the catalog entry so the
  // bill lands classified; those values ride along invisibly to the API.
  // The FBR scenario picker is separately fbrEnabled-gated. Description
  // stays the existing challan-style SmartItemAutocomplete.
  const { has } = usePermissions();
  const canCreateClient = has("clients.manage.create");
  const canCreateItemType = has("itemtypes.manage.create");
  // FBR integration toggle (company-level). When off, the bill is a plain
  // non-FBR bill: no scenario step, editable GST, no scenario saved.
  const fbrEnabled = company?.fbrEnabled !== false;
  // "Already filed by hand on FBR's portal?" -- saved and recorded in one request.
  // SRB / no-tax bill: a sale outside FBR (company switch AllowNonFbrBills).
  const [taxTreatment, setTaxTreatment] = useState("FBR");
  const outsideFbr = isOutsideFbr(taxTreatment);
  const showFiling = canRecordManual && fbrEnabled && !outsideFbr;
  const [manualFiling, setManualFiling] = useState(emptyManualFiling);

  const [clients, setClients] = useState([]);
  // Inline create modals — same affordances StandaloneInvoiceForm has
  const [showAddClient, setShowAddClient] = useState(false);
  const [showAddItemType, setShowAddItemType] = useState(false);
  const [pendingItemTypeRowId, setPendingItemTypeRowId] = useState(null);
  const [allChallans, setAllChallans] = useState([]);
  const [selectedClientId, setSelectedClientId] = useState("");
  const [selectedIds, setSelectedIds] = useState([]);
  const [itemPrices, setItemPrices] = useState({});
  // Per-unit printed retail price (MRP) of a 3rd Schedule line. Sent as MRP x
  // Qty in the stored FixedNotifiedValueOrRetailPrice, the same field the
  // No-Challan form fills.
  const [itemMrps, setItemMrps] = useState({});
  const [itemDescriptions, setItemDescriptions] = useState({});
  const [commonPoDate, setCommonPoDate] = useState("");
  // Bill-level customer PO (number + date). Prefilled from the linked Sales
  // Order / selected challans; editable, or typed manually when none exists.
  const [billPoNumber, setBillPoNumber] = useState("");
  const [billPoDate, setBillPoDate] = useState("");
  const [dcSearch, setDcSearch] = useState("");
  const [gstRate, setGstRate] = useState(18);
  // Withholding tax (income tax that sits ON TOP of GST — never changes
  // subtotal / GST / grand total). "none" | "rate" (a %) | "amount" (fixed PKR).
  // Prefilled from the company's default rate below when one is configured.
  const [whtMode, setWhtMode] = useState("none");
  const [whtRate, setWhtRate] = useState("");
  // Further tax (s.3(1A)) -- part of the supply's tax, so it is INSIDE the
  // grand total. Defaults to the statutory 4%; clear it to charge none.
  const [furtherTaxRate, setFurtherTaxRate] = useState(""); // set from the buyer below
  // Advance income tax (236G / 236H). One dropdown: the section and whether the
  // buyer is on the Active Taxpayer List together pick the rate. Empty means
  // none, which is the default -- it must never be charged by accident.
  const [advTaxKey, setAdvTaxKey] = useState("");
  const [whtAmount, setWhtAmount] = useState("");
  const [paymentTerms, setPaymentTerms] = useState("");
  // 2026-05-12: todayYmd() returns LOCAL "YYYY-MM-DD" — pre-fix the UTC
  // slice rolled the calendar day back by one for PKT operators billing
  // before 5am.
  const [invoiceDate, setInvoiceDate] = useState(todayYmd());
  // New bills default to the division currently being filtered on the page
  // (so "filter to a division → New Bill" lands in that division).
  const [divisionId, setDivisionId] = useState(defaultDivisionId ? String(defaultDivisionId) : "");
  // FBR-off flow: optional "start from a Sales Order" picker — selecting one
  // fills the buyer + division and ticks every unbilled challan attached to
  // the order.
  const [salesOrders, setSalesOrders] = useState([]);
  const [salesOrderId, setSalesOrderId] = useState("");
  const [soPickMsg, setSoPickMsg] = useState("");
  const [error, setError] = useState("");
  const [saving, setSaving] = useState(false);
  const [loading, setLoading] = useState(true);
  const attachmentRef = useRef(null);
  // The error banner sits at the top of a scrollable modal body; when a save
  // fails the user is usually scrolled down at the "Create Bill" button, so the
  // message renders off-screen and the click looks like it did nothing. Scroll
  // it into view whenever an error appears (server 409 or client validation).
  const errorRef = useRef(null);
  useEffect(() => {
    if (error) errorRef.current?.scrollIntoView({ behavior: "smooth", block: "center" });
  }, [error]);

  // ── FBR optional fields (per item + invoice-level) ──
  // Document Type is locked to Sale Invoice (4) on the new-bill flow.
  // Credit Note (10) and Debit Note (9) get their own dedicated screens
  // — wiring them into the same form was creating workflow ambiguity
  // (different validation, different ref-bill linkage, different perms),
  // so this form is now Sale-Invoice-only.
  const documentType = 4;
  const [paymentMode, setPaymentMode] = useState("");
  const [itemHsCodes, setItemHsCodes] = useState({});
  const [itemSaleTypes, setItemSaleTypes] = useState({});
  // Overridable UOM per item (starts from challan's unit but can change when
  // user picks an FBR catalog item that has its own UOM)
  const [itemUoms, setItemUoms] = useState({});
  const [itemFbrUomIds, setItemFbrUomIds] = useState({});
  // ── Per-item ItemType (FBR catalog entry) ──
  // When the operator picks an ItemType, HS Code / UOM / Sale Type auto-fill
  // from the catalog entry — same UX as the Edit Bill form. ItemTypeId flows
  // to the backend so the bill line is permanently linked to the catalog.
  const [itemTypes, setItemTypes] = useState([]);
  const [itemTypeIds, setItemTypeIds] = useState({});
  // Per-item Non-Inventory Item id (GL-account shortcut line: Freight / Discount / …),
  // keyed by delivery item id. Mutually exclusive with itemTypeIds[id].
  const [itemNonInvIds, setItemNonInvIds] = useState({});
  // Pending NEW items picked from the FBR HS codes, per challan line
  // ({ placeholderId, name, hsCode, uom, ... }). Sent as newItemType; the
  // server makes the item in the invoice's own transaction.
  const [itemNewTypes, setItemNewTypes] = useState({});
  const [nonInvItems, setNonInvItems] = useState([]);
  // ── Per-line GL account (design §4) ──
  // Which income account each line posts to, keyed by delivery item id.
  // Auto-fills from the picked item type's per-company overlay account and is
  // overridable per row. The Account column + this state only matter when the
  // company has a Chart of Accounts (glOn); GL-off companies never see it and
  // the null accountId lets the posting engine derive as before.
  const [itemAccountIds, setItemAccountIds] = useState({});
  const [accounts, setAccounts] = useState([]);
  const glOn = accounts.length > 0;

  // ── Scenario lock ─────────────────────────────────────────────
  // FBR allows only one sale type per invoice. Operator picks the
  // scenario at bill-creation time → item-type dropdown filters to
  // catalog rows with a compatible sale type → bill is structurally
  // submittable (no mixed-bucket 0052 errors). Empty selection ("auto")
  // means "infer from items" — which is allowed but only works when
  // every item happens to share the same sale type.
  const [scenarios, setScenarios] = useState([]);
  const [scenarioCode, setScenarioCode] = useState("");
  // Step 1 (FBR scenario) is collapsed by default — most bills use the
  // auto-defaulted SN001 and the operator never needs to switch. Steps 2
  // (Buyer) and 3 (Bill Details inputs row) stay expanded by default
  // since they hold required input. Same UX as StandaloneInvoiceForm.
  const [scenarioPickerOpen, setScenarioPickerOpen] = useState(false);
  const [buyerOpen, setBuyerOpen] = useState(true);
  const [billHeaderOpen, setBillHeaderOpen] = useState(true);
  // Bill / Invoice number — same control and same contract as the no-challan
  // form (StandaloneInvoiceForm). "auto" sends invoiceNumber null and the
  // server allocates the next number in this bill's own (per-division)
  // sequence; "custom" sends the typed number verbatim.
  const [billNumberMode, setBillNumberMode] = useState("auto");
  const [billNumber, setBillNumber] = useState("");
  const [billNumberOk, setBillNumberOk] = useState(true);

  // Bulk-apply mode — drives the "Apply same Item Type to: [All / Only empty]"
  // selector above the items grid. Saves 20+ catalog picks when every line on
  // the bill is the same FBR category.
  const [bulkApplyMode, setBulkApplyMode] = useState("all");

  // Apply one catalog ItemType to many lines in one shot. mode = "all"
  // overwrites every row; "empty" only fills rows without an Item Type.
  // Re-uses the per-row state setters so the same auto-fill logic
  // (description default, HSCode/UOM/SaleType inheritance) runs uniformly.
  const applyItemTypeToAll = (newId, picked, mode = "all") => {
    if (!newId || !picked) return;
    setItemTypeIds((prev) => {
      const next = { ...prev };
      const newHs = {},
        newSt = {},
        newUom = {},
        newFbrUom = {},
        clearNi = {},
        newAcct = {},
        newDesc = {};
      for (const item of allItems) {
        const id = item.id;
        if (mode === "empty" && next[id]) continue;
        const prevAuto = autoDescription(itemTypes.find((t) => t.id === next[id]));
        newDesc[id] = { current: itemDescriptions[id] ?? item.description, prevAuto };
        next[id] = parseInt(newId);
        // Stamping an item type clears any non-inventory binding (mutually exclusive).
        clearNi[id] = null;
        // Auto-fill the line's GL account from the item type's per-company
        // sale-account mapping (null → engine derives at post time).
        newAcct[id] = picked.saleAccountId ?? null;
        if (picked.hsCode) newHs[id] = picked.hsCode;
        if (picked.saleType) newSt[id] = picked.saleType;
        if (picked.uom) newUom[id] = picked.uom;
        if (picked.fbrUOMId) newFbrUom[id] = picked.fbrUOMId;
        // The description follows utils/lineDescription.js: a challan's or
        // typed text stays; an empty one, or the previous item's, is refilled.
      }
      // Apply the keyed updates outside this updater so each set runs.
      setTimeout(() => {
        if (Object.keys(newHs).length) setItemHsCodes((p) => ({ ...p, ...newHs }));
        if (Object.keys(newSt).length) setItemSaleTypes((p) => ({ ...p, ...newSt }));
        if (Object.keys(newUom).length) setItemUoms((p) => ({ ...p, ...newUom }));
        if (Object.keys(newFbrUom).length) setItemFbrUomIds((p) => ({ ...p, ...newFbrUom }));
        if (Object.keys(clearNi).length) setItemNonInvIds((p) => ({ ...p, ...clearNi }));
        if (Object.keys(clearNi).length) setItemNewTypes((p) => ({ ...p, ...clearNi }));
        if (Object.keys(newAcct).length) setItemAccountIds((p) => ({ ...p, ...newAcct }));
        if (Object.keys(newDesc).length)
          setItemDescriptions((p) => {
            const out = { ...p };
            for (const [id, d] of Object.entries(newDesc))
              out[id] = descriptionAfterPick(d.current, d.prevAuto, picked);
            return out;
          });
      }, 0);
      return next;
    });
  };

  // Bulk-apply a NON-INVENTORY item (charge) to all / empty rows — mirrors
  // applyItemTypeToAll so the bulk picker's Non-Inventory section behaves like
  // the per-row one.
  const applyNonInvToAll = (n, mode = "all") => {
    if (!n) return;
    for (const item of allItems) {
      const id = item.id;
      if (mode === "empty" && (itemTypeIds[id] || itemNonInvIds[id])) continue;
      handleNonInvPick(item, n);
    }
  };

  // Bulk-clear: drop the Item Type binding (and the inherited HS Code /
  // UOM / Sale Type / FbrUOMId) on every challan-derived item row in
  // one click. Description state is also cleared so the SmartItemAutocomplete
  // falls back to the challan's original description — operator gets a
  // clean slate without losing the challan context.
  const clearAllItemTypes = () => {
    setItemTypeIds({});
    setItemHsCodes({});
    setItemSaleTypes({});
    setItemUoms({});
    setItemFbrUomIds({});
    setItemDescriptions({});
    setItemAccountIds({});
  };

  // Last-billed rate per delivery item, keyed by deliveryItemId.
  // Populated whenever a challan gets ticked (whether via the Generate-Bill
  // shortcut on the Challans page OR by the operator selecting a challan in
  // the Bills > New Bill flow). Operator can still override any row — the
  // per-row hint shows the source bill so they can spot stale rates (e.g.
  // material price has gone up since last bill).
  const [lastRates, setLastRates] = useState({});
  const [autoFilledFromHistory, setAutoFilledFromHistory] = useState(false);
  // Memo of challan ids we've already queried last-rates for, so toggling
  // the same challan on/off doesn't re-hit the API every time.
  const [fetchedRateChallanIds, setFetchedRateChallanIds] = useState(() => new Set());

  useEffect(() => {
    const load = async () => {
      try {
        const [challanRes, clientRes, typesRes, scenarioRes] = await Promise.all([
          getPendingChallansByCompany(companyId),
          getClientsByCompany(companyId),
          getItemTypes(companyId).catch(() => ({ data: [] })),
          fbrEnabled
            ? getFbrApplicableScenarios(companyId).catch(() => ({ data: { scenarios: [] } }))
            : Promise.resolve({ data: { scenarios: [] } }),
        ]);
        // SO-mandatory billing (company flag): only offer challans linked to a
        // Sales Order. The backend rejects billing an unlinked challan anyway,
        // so this keeps the picker honest.
        const billableChallans = company?.requireSalesOrderForBilling
          ? (challanRes.data || []).filter((c) => c.salesOrderId != null)
          : challanRes.data;
        setAllChallans(billableChallans);
        setClients(clientRes.data);
        setItemTypes(typesRes.data || []);
        setScenarios(scenarioRes.data?.scenarios || []);

        // Generate-Bill shortcut from the Challans page: when a challanId is
        // passed in, derive its client and pre-tick the challan. The user
        // lands directly on the items/prices step. The actual rate fetch +
        // price prefill is handled by the selectedIds-change effect below,
        // so the same code path serves both this shortcut and the regular
        // Bills > New Bill flow when the operator ticks a challan manually.
        // If the challan is no longer in the pending list (someone else
        // billed it in between) we fall back to the empty state silently.
        // One challan (Generate Bill on the Challans page) OR many (Generate
        // Bill on a Sales Order — all its unbilled challans at once). Only
        // pre-ticks challans still in the pending/unbilled list; the client is
        // taken from the first match. If none match (billed since), fall back
        // to the empty state silently.
        const prefillIds =
          prefillChallanIds && prefillChallanIds.length
            ? prefillChallanIds
            : prefillChallanId
              ? [prefillChallanId]
              : [];
        if (prefillIds.length) {
          const matched = billableChallans.filter((c) => prefillIds.includes(c.id));
          if (matched.length) {
            setSelectedClientId(String(matched[0].clientId));
            setSelectedIds(matched.map((c) => c.id));
          }
        }
      } catch {
        setError("Failed to load data.");
      } finally {
        setLoading(false);
      }
    };
    load();
  }, [companyId, prefillChallanId, prefillChallanIds]);

  // Load sales orders once for the "start from an order" picker — offered
  // in both FBR modes. NO status filter: fully-delivered orders auto-close,
  // so an unbilled-but-delivered order is typically "Closed" by billing
  // time — the options memo below decides what's offerable. Page-walking
  // helper: the server clamps pageSize at 100.
  useEffect(() => {
    getSalesOrdersForPicker(companyId)
      .then((items) => setSalesOrders(items))
      .catch(() => setSalesOrders([]));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [companyId]);

  // Per-company Non-Inventory Items (GL-account shortcut lines: Freight, Discount, …).
  // A company with GL off / no items resolves to [] and the picker shows none.
  useEffect(() => {
    if (!companyId) {
      setNonInvItems([]);
      return;
    }
    getNonInventoryItemsByCompany(companyId, true)
      .then(({ data }) => setNonInvItems(data || []))
      .catch(() => setNonInvItems([]));
  }, [companyId]);

  // GL accounts (income side highlighted) for the per-line Account picker.
  // Empty when GL isn't set up / the caller lacks accounting.coa.view → the
  // Account column stays hidden and lines post to the derived default.
  useEffect(() => {
    if (!companyId) {
      setAccounts([]);
      return;
    }
    getAccountsFlat(companyId)
      .then(({ data }) => setAccounts((data || []).filter((a) => a.isActive)))
      .catch(() => setAccounts([]));
  }, [companyId]);

  // Whenever a challan gets newly ticked (either via the Generate-Bill
  // prefill or a manual click in the Bills > New Bill flow), fetch the
  // last-billed rate for each of its items and merge them into lastRates.
  // Pre-fill itemPrices ONLY for items the operator has not already typed
  // a price into — never overwrite manual entries. fetchedRateChallanIds
  // prevents re-fetching when the user toggles the same challan on/off.
  useEffect(() => {
    const newIds = selectedIds.filter((id) => !fetchedRateChallanIds.has(id));
    if (newIds.length === 0) return;

    let cancelled = false;
    (async () => {
      const updates = {};
      const priceUpdates = {};
      let filledAny = false;
      for (const cid of newIds) {
        try {
          const r = await getLastRatesForChallan(companyId, cid);
          (r.data || []).forEach((row) => {
            updates[row.deliveryItemId] = row;
            if (row.lastUnitPrice != null) {
              priceUpdates[row.deliveryItemId] = String(row.lastUnitPrice);
              filledAny = true;
            }
          });
        } catch {
          // Non-fatal — operator can still type prices manually.
        }
      }
      if (cancelled) return;
      setFetchedRateChallanIds((prev) => {
        const next = new Set(prev);
        newIds.forEach((id) => next.add(id));
        return next;
      });
      if (Object.keys(updates).length > 0) {
        setLastRates((prev) => ({ ...prev, ...updates }));
      }
      if (Object.keys(priceUpdates).length > 0) {
        // Only fill prices for items the operator hasn't typed into yet.
        setItemPrices((prev) => {
          const next = { ...prev };
          Object.entries(priceUpdates).forEach(([k, v]) => {
            if (!next[k]) next[k] = v;
          });
          return next;
        });
        if (filledAny) setAutoFilledFromHistory(true);
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [selectedIds, companyId, fetchedRateChallanIds]);

  // Decorate scenarios with local meta — same shape as StandaloneInvoiceForm.
  const enrichedScenarios = useMemo(
    () =>
      scenarios.map((s) => ({
        ...s,
        meta: SCENARIO_META[s.code] || { buyerKind: "either" },
      })),
    [scenarios],
  );

  // The chosen scenario's full record (sale type + rate + buyerKind) — drives
  // GST rate, item-type filter, AND the client dropdown filter.
  const chosenScenario = useMemo(
    () =>
      outsideFbr
        ? outsideFbrScenario(taxTreatment)
        : enrichedScenarios.find((s) => s.code === scenarioCode) || null,
    [enrichedScenarios, scenarioCode, outsideFbr, taxTreatment],
  );
  const changeTaxTreatment = (value) => {
    setTaxTreatment(value);
    if (isOutsideFbr(value)) {
      setGstRate(outsideFbrRate(value));
      setFurtherTaxRate("");
    } else setGstRate(enrichedScenarios.find((s) => s.code === scenarioCode)?.defaultRate ?? 18);
  };
  // A 3rd Schedule scenario (SN008 / SN027) is taxed on the retail price, so it
  // needs one on every line. Read from the scenario record the server sends
  // (TaxScenarios.IsThirdSchedule), not from a list of codes kept here.
  const needsRetail = !!chosenScenario?.isThirdSchedule;
  const retailOf = (item) => {
    const mrp = parseFloat(itemMrps[item.id]) || 0;
    const qty = Number(item.quantity) || 0;
    return needsRetail && mrp > 0 && qty > 0 ? Math.round(mrp * qty * 100) / 100 : 0;
  };

  // Item types compatible with the chosen scenario. When no scenario is
  // chosen, ALL item types are visible (pre-existing behaviour). When a
  // scenario is locked in, only items whose stored saleType matches the
  // scenario's saleType are surfaced — preventing the operator from
  // building a mixed-sale-type bill that FBR will reject with 0052.
  // A bill built from a challan is still the COMMERCIAL book, so the overlay
  // narrows it to item types with no HS code exactly as the standalone form
  // does -- the challan route must not be a way round the split.
  const overlayOn = !!company?.inventoryOverlayEnabled;
  // A company that keeps no stock: each item's rate is its sale type.
  const noStock = company?.inventoryTrackingEnabled === false;
  // filteredItemTypes is defined below the bill's lines (allItems), which it needs.

  // When operator picks a scenario, snap the GST Rate to that scenario's
  // canonical rate. Field is read-only while a scenario is locked — same
  // behaviour as StandaloneInvoiceForm. Switch scenario to change rate.
  useEffect(() => {
    if (!outsideFbr && chosenScenario) setGstRate(chosenScenario.defaultRate);
  }, [chosenScenario, outsideFbr]);

  // Default to SN001 when applicable. Most operators bill registered
  // B2B at standard rate; opening on SN001 saves a click. We only set
  // it once after scenarios load AND when the form isn't already
  // showing a different value (e.g. the prefillChallanId path may
  // have its own implicit context later). If SN001 isn't applicable
  // for this company's profile, fall through to the empty / "auto-
  // detect" state.
  useEffect(() => {
    if (!scenarioCode && scenarios.length > 0) {
      const sn001 = scenarios.find((s) => s.code === "SN001");
      if (sn001) setScenarioCode("SN001");
    }
  }, [scenarios, scenarioCode]);

  // Auto-default Payment Mode based on the buyer's registration status.
  // Company-level config (FBR Settings) provides the default per bucket;
  // when those are blank we fall back to "Credit" (registered) and
  // "Cash" (unregistered) — same fallback the FBR Settings tooltip
  // documents. Re-runs whenever the operator changes client so the
  // dropdown stays consistent with the buyer. The operator can still
  // override the dropdown afterwards — their selection survives until
  // they pick a different client.
  useEffect(() => {
    if (!selectedClientId) return;
    const client = clients.find((c) => String(c.id) === String(selectedClientId));
    if (!client) return;
    const registered = (client.registrationType || "").toLowerCase() === "registered";
    const fromCompany = registered
      ? company?.fbrDefaultPaymentModeRegistered
      : company?.fbrDefaultPaymentModeUnregistered;
    setPaymentMode(fromCompany || (registered ? "Credit" : "Cash"));
  }, [
    selectedClientId,
    clients,
    company?.fbrDefaultPaymentModeRegistered,
    company?.fbrDefaultPaymentModeUnregistered,
  ]);

  // Further tax (s.3(1A)) is charged on a supply to an UNREGISTERED buyer. The
  // form used to open on 4% for every bill, so a registered buyer was billed 4%
  // on top -- and FBR's sandbox accepts it, so nothing downstream objected.
  // Follows the buyer the way Payment Mode does above: 4% for an unregistered
  // buyer, none for a registered one; the operator can still change it.
  useEffect(() => {
    if (!selectedClientId) return;
    const client = clients.find((c) => String(c.id) === String(selectedClientId));
    if (!client) return;
    const registered = (client.registrationType || "").toLowerCase() === "registered";
    setFurtherTaxRate(registered || outsideFbr ? "" : "4");
  }, [selectedClientId, clients, outsideFbr]);

  // Prefill the WHT rate from the company default (rate-mode) when one is
  // configured. Runs once when the default becomes available; the primitive
  // dependency stays stable afterward so it never clobbers operator edits.
  useEffect(() => {
    if (company?.defaultWithholdingTaxRate != null) {
      setWhtMode("rate");
      setWhtRate(String(company.defaultWithholdingTaxRate));
    }
  }, [company?.defaultWithholdingTaxRate]);

  // Filter challans for selected client, sorted by DC# descending
  const clientChallans = selectedClientId
    ? allChallans
        .filter((c) => c.clientId === parseInt(selectedClientId))
        .sort((a, b) => b.challanNumber - a.challanNumber)
    : [];

  // Further filter by DC search (challan number, PO, or item descriptions)
  const filteredChallans = useMemo(() => {
    const term = dcSearch.trim().toLowerCase();
    const base = !term
      ? clientChallans
      : clientChallans.filter(
          (c) =>
            c.challanNumber.toString().includes(term) ||
            (c.poNumber && c.poNumber.toLowerCase().includes(term)) ||
            c.items?.some((item) => item.description?.toLowerCase().includes(term)),
        );
    // Pin CHECKED challans to the top so a Sales-Order auto-selection (or a
    // manual tick) doesn't get lost among hundreds of pending DCs. Stable
    // sort preserves the existing DC#-descending order within each group.
    return [...base].sort(
      (a, b) => (selectedIds.includes(b.id) ? 1 : 0) - (selectedIds.includes(a.id) ? 1 : 0),
    );
  }, [clientChallans, dcSearch, selectedIds]);

  // Reset selections when client changes
  const handleClientChange = (e) => {
    setSelectedClientId(e.target.value);
    setSelectedIds([]);
    setItemPrices({});
    setItemDescriptions({});
    setCommonPoDate("");
    setBillPoNumber("");
    setBillPoDate("");
    setDcSearch("");
    setError("");
    // Also clear any leftover rate-history state so the warning banner and
    // per-row hints don't persist across an unrelated client.
    setLastRates({});
    setAutoFilledFromHistory(false);
    setFetchedRateChallanIds(new Set());
  };

  // Orders offered by the picker: any order that still has at least one UNBILLED
  // challan linked to it (billable = Pending / Imported / No PO — a customer PO
  // is NOT required, "No PO" counts). Fully-delivered orders stay in as long as
  // an unbilled challan remains; an order whose challans are all billed drops
  // out (nothing left to bill here). Cancelled orders never show. Narrowed to
  // the form's division when one is picked; the label carries the delivery
  // status + unbilled-challan count. Picking one auto-ticks its unbilled challans.
  const salesOrderOptions = useMemo(() => {
    const list = divisionId
      ? salesOrders.filter((o) => o.divisionId === parseInt(divisionId))
      : salesOrders;
    return list
      .map((o) => ({ o, pending: allChallans.filter((c) => c.salesOrderId === o.id).length }))
      .filter(({ o, pending }) => pending > 0 && o.status !== "Cancelled")
      .sort((a, b) => b.pending - a.pending || b.o.salesOrderNumber - a.o.salesOrderNumber)
      .map(({ o, pending }) => ({
        ...o,
        _label: `SO #${o.salesOrderNumber} — ${o.clientName}${o.fulfillmentStatus ? ` · ${o.fulfillmentStatus}` : ""} (${pending} unbilled DC${pending !== 1 ? "s" : ""})${o.divisionName ? ` · ${o.divisionName}` : ""}`,
      }));
  }, [salesOrders, allChallans, divisionId]);

  // Everything a Sales Order pick populates, back to a blank form. Also
  // runs when the picker is CLEARED — the operator asked for a clean slate
  // when the order is removed, not a half-populated leftover.
  const resetSalesOrderDetails = () => {
    setSelectedClientId("");
    setDivisionId(defaultDivisionId ? String(defaultDivisionId) : "");
    setSelectedIds([]);
    setItemPrices({});
    setItemDescriptions({});
    setCommonPoDate("");
    setBillPoNumber("");
    setBillPoDate("");
    setDcSearch("");
    setError("");
    setLastRates({});
    setAutoFilledFromHistory(false);
    setFetchedRateChallanIds(new Set());
  };

  // Picking a Sales Order = pick its buyer + tick every unbilled challan
  // attached to the order in one shot. Same reset semantics as a manual
  // client change — including fetchedRateChallanIds, so last-billed rates
  // refetch and prefill prices for the newly ticked challans.
  const handleSalesOrderPick = (id) => {
    setSalesOrderId(id ? String(id) : "");
    if (!id) {
      setSoPickMsg("");
      resetSalesOrderDetails();
      return;
    }
    const so = salesOrders.find((o) => String(o.id) === String(id));
    if (!so) return;
    const soChallans = allChallans.filter((c) => c.salesOrderId === so.id);
    resetSalesOrderDetails();
    setSelectedClientId(so.clientId ? String(so.clientId) : "");
    setDivisionId(so.divisionId ? String(so.divisionId) : "");
    setSelectedIds(soChallans.map((c) => c.id));
    // Prefill the bill's customer PO from the order (operator can still edit).
    if (so.customerPoNumber) setBillPoNumber(so.customerPoNumber);
    if (so.customerPoDate) setBillPoDate(String(so.customerPoDate).slice(0, 10));
    setSoPickMsg(
      soChallans.length
        ? `Selected ${soChallans.length} unbilled challan${soChallans.length !== 1 ? "s" : ""} from Sales Order #${so.salesOrderNumber}.`
        : `Sales Order #${so.salesOrderNumber} has no unbilled challans — create a challan for it first, or tick challans manually below.`,
    );
  };

  const toggleChallan = (id) => {
    setSelectedIds((prev) => (prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]));
  };

  const selectAll = () => {
    const visible = filteredChallans.map((c) => c.id);
    const allSelected = visible.every((id) => selectedIds.includes(id));
    if (allSelected) {
      setSelectedIds((prev) => prev.filter((id) => !visible.includes(id)));
    } else {
      setSelectedIds((prev) => [...new Set([...prev, ...visible])]);
    }
  };

  const selectedChallans = clientChallans.filter((c) => selectedIds.includes(c.id));
  const allItems = selectedChallans.flatMap((c) =>
    c.items.map((item) => ({ ...item, challanNumber: c.challanNumber })),
  );
  // The lines as the "Already filed" step groups them by HS code.
  const filingLines = allItems.map((i) => ({
    itemTypeId: itemNewTypes[i.id] ? "new" : itemTypeIds[i.id] || null,
    itemTypeName:
      itemNewTypes[i.id]?.name || itemTypes.find((t) => t.id === itemTypeIds[i.id])?.name,
    description: itemDescriptions[i.id] || i.description,
    hsCode: itemHsCodes[i.id],
    quantity: i.quantity,
    uom: itemUoms[i.id] || i.unit,
  }));

  // ── The rate the goods came in at ─────────────────────────────────────────
  // Same check the standalone form makes (Helpers/ImportedTaxRate on the
  // server): an item this company imported at one rate, billed at another, is
  // refused on save unless the scenario matches or a reason is written.
  const [rateReason, setRateReason] = useState("");
  const pickedItemKey = allItems.map((i) => itemTypeIds[i.id] || "").join(",");
  const pickedItemIds = useMemo(
    () =>
      pickedItemKey
        .split(",")
        .map(Number)
        .filter((n) => n > 0),
    [pickedItemKey],
  );
  const widenForRate =
    !outsideFbr &&
    chosenScenario &&
    (chosenScenario.saleType || "").trim().toLowerCase() !== DEFAULT_SALE_TYPE.toLowerCase()
      ? Number(chosenScenario.defaultRate)
      : null;
  const rateCheck = useImportedTaxRates(companyId, outsideFbr ? [] : pickedItemIds, gstRate, {
    widenForRate,
  });

  const filteredItemTypes = useMemo(() => {
    const forBook = itemTypesForBook(itemTypes, overlayOn, BOOK_BILL);
    // The scenario's sale-type filter belongs to the FILED book. It exists to
    // stop a mixed-sale-type bill that FBR rejects with 0052 -- but under the
    // overlay the bill is not what gets filed, and a commercial no-HS item
    // carries no sale type at all, so applying both filters leaves the picker
    // empty and the operator with nothing to choose.
    if (overlayOn) return forBook;
    if (!chosenScenario || outsideFbr) return forBook;
    // An item type with NO sale type counts as the standard-rate default
    // (utils/saleType.js) -- otherwise the bill's own item vanished from
    // this list and the picker rendered blank on edit. Two further
    // exceptions keep the scenario an operator must use usable: an item already
    // on the bill is never hidden, and goods this company imported at the
    // scenario's rate are let in though they carry no sale type of their own.
    const onBill = new Set(pickedItemIds);
    return forBook.filter(
      (it) =>
        matchesScenarioSaleType(it, chosenScenario.saleType) ||
        onBill.has(Number(it.id)) ||
        rateCheck.importedAtRate.has(Number(it.id)) ||
        (noStock && fitsNoStockFullRateBill(it, chosenScenario)),
    );
  }, [
    itemTypes,
    chosenScenario,
    overlayOn,
    pickedItemIds,
    rateCheck.importedAtRate,
    outsideFbr,
    noStock,
  ]);

  // One click to the scenario whose rate the goods came in at. This form has no
  // per-line SRO fields: the server fills the scenario's SRO schedule and serial
  // when a line carries none, so switching the scenario is the whole fix.
  const rateSplitNeeded = rateCheck.billRates.length > 1;
  const rateSuggestion = useMemo(() => {
    if (rateCheck.enforced.length === 0 || rateCheck.billRates.length !== 1) return null;
    const target = rateCheck.billRates[0];
    const matches = enrichedScenarios.filter((sc) => Number(sc.defaultRate) === target);
    if (matches.length !== 1) return null;
    const sc = matches[0];
    return {
      code: sc.code,
      rate: target,
      label: `Bill under ${sc.code} (${target}%)`,
      hint: sc.defaultSroScheduleNo
        ? `Files under SRO schedule ${sc.defaultSroScheduleNo} with FBR's catalog serial: confirm the serial for these goods before filing.`
        : null,
      onApply: () => setScenarioCode(sc.code),
    };
  }, [rateCheck.enforced.length, rateCheck.billRates, enrichedScenarios]);
  // Saving is refused (here and on the server) until the scenario matches or a
  // reason is written, so the button says so instead of looking live.
  const rateBlocked = rateCheck.enforced.length > 0 && !rateReason.trim();
  // Until the operator picks one, the scenario follows the goods: 25% goods
  // move the bill to SN024 by themselves (hooks/useScenarioFollowsGoods).
  const scenarioFollow = useScenarioFollowsGoods({
    suggestion: rateSuggestion,
    billRates: rateCheck.billRates,
    scenarios: enrichedScenarios,
    scenarioCode,
    setScenarioCode,
  });

  // Prefill the bill PO from the selected challans (they carry the order's PO)
  // when the operator hasn't set one yet — covers the "Generate Bill from order"
  // path where challans are preselected without calling handleSalesOrderPick.
  useEffect(() => {
    const po = selectedChallans.map((c) => c.poNumber).find((p) => p && p.trim());
    const pod = selectedChallans.map((c) => c.poDate).find((d) => d);
    if (po) setBillPoNumber((prev) => prev || po);
    if (pod) setBillPoDate((prev) => prev || String(pod).slice(0, 10));
    // 2026-08-11 fix: reflect the originating Sales Order in the SO dropdown when
    // the bill was launched from a sales order (challans preselected via
    // prefillChallanIds). Only sets the dropdown value — buyer + challans are
    // already prefilled, so we deliberately don't re-run handleSalesOrderPick.
    const soId = selectedChallans.map((c) => c.salesOrderId).find((s) => s);
    if (soId) setSalesOrderId((prev) => prev || String(soId));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedIds]);

  // Seed each challan-derived line with the Item Type (or Non-Inventory item)
  // it already carries from the delivery challan. A bill made from a Sales
  // Order flows SO → challan → bill: CreateChallanFromOrderAsync copies the
  // SO line's ItemTypeId onto the challan's DeliveryItem, but this form kept
  // every picker blank — so the operator had to re-pick a type for every line
  // (and the "every line must be classified" guard blocked submit until they
  // did). Seed the stored type/charge so it shows already-selected, mirroring
  // exactly what a manual pick sets (bound HS / UOM / SaleType / account +
  // description lock) — a seeded row is indistinguishable from a picked one.
  // Only UNTOUCHED rows are seeded: once state holds a value (a pick) or null
  // (a clear) it's never overwritten, and only lines that actually carry a
  // classification are seeded — unclassified challan lines stay blank as before.
  useEffect(() => {
    const rows = selectedChallans.flatMap((c) => c.items || []);
    if (rows.length === 0) return;
    const sType = {},
      sNonInv = {},
      sHs = {},
      sSt = {},
      sUom = {},
      sFbrUom = {},
      sAcct = {};
    for (const it of rows) {
      const id = it.id;
      // A number (picked) or explicit null (cleared) means the operator owns
      // this row — leave it. Only undefined (never touched) gets seeded.
      if (itemTypeIds[id] !== undefined || itemNonInvIds[id] !== undefined) continue;
      if (it.nonInventoryItemId) {
        sNonInv[id] = it.nonInventoryItemId;
      } else if (it.itemTypeId) {
        sType[id] = it.itemTypeId;
        const t = (itemTypes || []).find((x) => x.id === it.itemTypeId);
        if (t) {
          sAcct[id] = t.saleAccountId ?? null;
          if (t.hsCode) sHs[id] = t.hsCode;
          if (t.saleType) sSt[id] = t.saleType;
          if (t.uom) sUom[id] = t.uom;
          if (t.fbrUOMId) sFbrUom[id] = t.fbrUOMId;
          // Item Type sets ONLY the FBR fields — never the Description. The
          // line keeps the challan's own product text (seeded from the SO),
          // so a classified line no longer shows the Item Type name as its
          // description.
        }
      }
    }
    // Existing state wins over the seed (spread `p` last) so a concurrent
    // operator edit is never clobbered by a late-running seed.
    if (Object.keys(sType).length) setItemTypeIds((p) => ({ ...sType, ...p }));
    if (Object.keys(sNonInv).length) setItemNonInvIds((p) => ({ ...sNonInv, ...p }));
    if (Object.keys(sHs).length) setItemHsCodes((p) => ({ ...sHs, ...p }));
    if (Object.keys(sSt).length) setItemSaleTypes((p) => ({ ...sSt, ...p }));
    if (Object.keys(sUom).length) setItemUoms((p) => ({ ...sUom, ...p }));
    if (Object.keys(sFbrUom).length) setItemFbrUomIds((p) => ({ ...sFbrUom, ...p }));
    if (Object.keys(sAcct).length) setItemAccountIds((p) => ({ ...sAcct, ...p }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedIds, itemTypes, allChallans]);

  const subtotal = allItems.reduce((sum, item) => {
    const price = parseFloat(itemPrices[item.id]) || 0;
    return sum + item.quantity * price;
  }, 0);
  // 3rd Schedule lines are taxed on MRP x Qty (Helpers/SalesTaxBase); every
  // other line on its value, so this is the subtotal on any other bill.
  const taxBase = salesTaxBase(
    allItems.map((item) => ({
      value: item.quantity * (parseFloat(itemPrices[item.id]) || 0),
      retail: retailOf(item),
      thirdSchedule: needsRetail,
    })),
  );
  const gstAmount = Math.round(((taxBase * gstRate) / 100) * 100) / 100;
  // Charged on the NET value of supply, the same base as sales tax.
  const furtherTaxAmount =
    Math.round(((subtotal * (parseFloat(furtherTaxRate) || 0)) / 100) * 100) / 100;
  const grandTotal = subtotal + gstAmount + furtherTaxAmount;

  // Withholding tax — rate-mode = % of the gross (subtotal + GST), rounded to
  // 2dp exactly like the backend (Math.round(x*100)/100). Fixed-amount mode =
  // the typed PKR value. Balance due the buyer pays = grandTotal − WHT.
  const computedWhtAmount = Math.round(grandTotal * (parseFloat(whtRate) || 0)) / 100;
  const whtResolved =
    whtMode === "none" ? 0 : whtMode === "rate" ? computedWhtAmount : parseFloat(whtAmount) || 0;
  const balanceDue = grandTotal - whtResolved;
  // Charged on the total INCLUDING sales tax, and ADDED to it -- the opposite of
  // withholding tax above, which is deducted. The server recomputes it from the
  // same table (Helpers/AdvanceTaxRates); this is what the operator sees first.
  const advTaxOption = findAdvanceTax(advTaxKey);
  const advTaxResolved = advanceTaxAmount(grandTotal, advTaxOption?.rate);
  const totalWithAdvTax = grandTotal + advTaxResolved;

  const allPricesValid =
    allItems.length > 0 &&
    allItems.every((i) => itemPrices[i.id] && parseFloat(itemPrices[i.id]) > 0);
  // Every line must be complete before the bill can be created: a classification
  // (Item Type OR Non-Inventory item), a non-empty description, qty > 0, and
  // unit price > 0. Gates the Create Bill button (disabled until all pass).
  // A brand-new item has nothing on hand; a hard-block company refuses that
  // sale on the server (never loosened), so the line says so before save.
  const newItemStock = (i) =>
    itemNewTypes[i.id]
      ? lineStock({ pending: itemNewTypes[i.id], quantity: i.quantity, company })
      : null;
  // Goods kept in stock by a hand filing never leave it, so they cannot run short.
  const newItemBlocks = (i) =>
    !!newItemStock(i)?.blocksSave && !keptCodes(manualFiling).has((itemHsCodes[i.id] || "").trim());
  const handleNewItemPick = (item, pending) => {
    const id = item.id;
    const prevAuto =
      itemNewTypes[id]?.name || autoDescription(itemTypes.find((t) => t.id === itemTypeIds[id]));
    setItemNewTypes((p) => ({ ...p, [id]: pending }));
    setItemTypeIds((p) => ({ ...p, [id]: null }));
    setItemNonInvIds((p) => ({ ...p, [id]: null }));
    setItemAccountIds((p) => ({ ...p, [id]: null }));
    setItemHsCodes((p) => ({ ...p, [id]: pending.hsCode || "" }));
    setItemSaleTypes((p) => ({ ...p, [id]: pending.saleType || "" }));
    setItemFbrUomIds((p) => ({ ...p, [id]: pending.fbrUOMId || null }));
    if (pending.uom) setItemUoms((p) => ({ ...p, [id]: p[id] || pending.uom }));
    setItemDescriptions((p) => ({
      ...p,
      [id]: descriptionAfterPick(p[id] ?? item.description, prevAuto, pending),
    }));
  };
  const renameNewItem = (item, name) => {
    const id = item.id;
    const prev = itemNewTypes[id]?.name || "";
    setItemNewTypes((p) => ({ ...p, [id]: { ...p[id], name } }));
    setItemDescriptions((p) => ({
      ...p,
      [id]: descriptionAfterPick(p[id] ?? item.description, prev, { name }),
    }));
  };
  const clearNewItem = (id) => setItemNewTypes((p) => (p[id] ? { ...p, [id]: null } : p));

  const allLinesComplete =
    allItems.length > 0 &&
    allItems.every((i) => {
      const hasPick = !!(
        itemTypeIds[i.id] ||
        itemNonInvIds[i.id] ||
        itemNewTypes[i.id]?.name?.trim()
      );
      if (newItemBlocks(i)) return false;
      const desc = ((itemDescriptions[i.id] ?? i.description) || "").trim();
      const qty = Number(i.quantity) || 0;
      const price = parseFloat(itemPrices[i.id]) || 0;
      const mrpOk = !needsRetail || (parseFloat(itemMrps[i.id]) || 0) > 0;
      return hasPick && desc.length > 0 && qty > 0 && price > 0 && mrpOk;
    });
  // What a line still needs, in the words on screen -- the same test as
  // allLinesComplete above, spelt out for the footer checklist.
  const lineProblem = (i) => {
    const parts = [];
    if (!(itemTypeIds[i.id] || itemNonInvIds[i.id] || itemNewTypes[i.id]))
      parts.push("pick an item type");
    if (itemNewTypes[i.id] && !itemNewTypes[i.id].name?.trim()) parts.push("name the new item");
    if (newItemBlocks(i)) parts.push("the new item has no stock — record its stock first");
    if (!((itemDescriptions[i.id] ?? i.description) || "").trim()) parts.push("type a description");
    if (!((Number(i.quantity) || 0) > 0)) parts.push("the challan quantity is zero");
    if (!((parseFloat(itemPrices[i.id]) || 0) > 0)) parts.push("enter the Unit Price");
    if (needsRetail && !((parseFloat(itemMrps[i.id]) || 0) > 0))
      parts.push("enter the MRP (retail price per unit)");
    return parts.join(", ");
  };

  const handlePriceChange = (itemId, value) => {
    setItemPrices((prev) => ({ ...prev, [itemId]: value }));
  };

  const handleDescriptionChange = (itemId, value) => {
    setItemDescriptions((prev) => ({ ...prev, [itemId]: value }));
  };

  // Fires when user picks an item from SmartItemAutocomplete dropdown.
  // `picked` has { name, hsCode, uom, fbrUOMId, saleType, source }.
  // Auto-fills HS Code / UOM / Sale Type in one shot.
  const handleItemPick = (itemId, picked) => {
    setItemDescriptions((p) => ({ ...p, [itemId]: picked.name || p[itemId] }));
    if (picked.hsCode) setItemHsCodes((p) => ({ ...p, [itemId]: picked.hsCode }));
    if (picked.uom) setItemUoms((p) => ({ ...p, [itemId]: picked.uom }));
    if (picked.fbrUOMId) setItemFbrUomIds((p) => ({ ...p, [itemId]: picked.fbrUOMId }));
    if (picked.saleType) setItemSaleTypes((p) => ({ ...p, [itemId]: picked.saleType }));
  };

  // Non-Inventory pick — mutually exclusive with an item type. Records the
  // non-inv id, clears the item-type binding + inherited FBR fields, and
  // prefills description / UOM / price only when those are still empty
  // (this is a sales bill, so use the item's defaultSalePrice).
  const handleNonInvPick = (item, n) => {
    const id = item.id;
    if (!n) {
      setItemNonInvIds((p) => ({ ...p, [id]: null }));
      return;
    }
    setItemNonInvIds((p) => ({ ...p, [id]: n.id }));
    setItemTypeIds((p) => ({ ...p, [id]: null }));
    clearNewItem(id);
    // A non-inventory item posts to its own mapped account — clear any per-line
    // override so that mapping governs.
    setItemAccountIds((p) => ({ ...p, [id]: null }));
    setItemHsCodes((p) => ({ ...p, [id]: "" }));
    setItemSaleTypes((p) => ({ ...p, [id]: "" }));
    setItemFbrUomIds((p) => ({ ...p, [id]: null }));
    const prevAuto = autoDescription(itemTypes.find((t) => t.id === itemTypeIds[id]));
    setItemDescriptions((p) => ({
      ...p,
      [id]: descriptionAfterPick(p[id] ?? item.description, prevAuto, n),
    }));
    const curUom = (itemUoms[id] ?? item.unit) || "";
    if (!curUom.trim()) setItemUoms((p) => ({ ...p, [id]: n.unitName || "" }));
    if ((!itemPrices[id] || Number(itemPrices[id]) === 0) && n.defaultSalePrice != null) {
      setItemPrices((p) => ({ ...p, [id]: String(n.defaultSalePrice) }));
    }
  };

  const handleSubmit = async (e) => {
    e.preventDefault();
    setError("");

    if (!selectedClientId) return setError("Select a client first.");
    if (selectedIds.length === 0) return setError("Select at least one challan.");
    if (!company || company.startingInvoiceNumber === 0)
      return setError(
        "Starting invoice number has not been set for this company. Please set it in the Companies page first.",
      );

    if (billNumberMode === "custom" && !billNumberOk)
      return setError("Enter a bill number that isn't already in use, or switch back to Auto.");
    if (manualFiling.on && !manualFiling.portalNumber.trim())
      return setError('Enter the invoice number used on FBR\'s portal, or untick "Already filed".');

    const missingPrices = allItems.filter(
      (i) => !itemPrices[i.id] || parseFloat(itemPrices[i.id]) <= 0,
    );
    if (missingPrices.length > 0) return setError("Enter unit price for all items.");

    // Every line on a bill must be classified — an Item Type OR a Non-Inventory item.
    const missingPick = allItems.filter(
      (i) => !itemTypeIds[i.id] && !itemNonInvIds[i.id] && !itemNewTypes[i.id],
    );
    if (missingPick.length > 0)
      return setError("Every line must have an Item Type or Non-Inventory item selected.");
    if (allItems.some((i) => itemNewTypes[i.id] && !itemNewTypes[i.id].name?.trim()))
      return setError("Name every new item before saving.");
    if (allItems.some(newItemBlocks))
      return setError(
        "A new item has no stock and this company does not sell below zero. Record its stock first.",
      );
    if (rateCheck.enforced.length > 0 && !rateReason.trim())
      return setError(
        `Some goods came in at a different sales tax rate than the ${gstRate}% this bill charges. ` +
          "Switch to the matching scenario, or give a reason for charging this rate.",
      );

    setSaving(true);
    try {
      // Backfill the PO date onto selected challans that don't have one, using
      // the bill's PO date (the "PO Date" field the operator sees/edits).
      const poDateUpdates = {};
      if (billPoDate) {
        const isoDate = new Date(billPoDate).toISOString();
        for (const dc of selectedChallans) {
          if (!dc.poDate) {
            poDateUpdates[dc.id] = isoDate;
          }
        }
      }

      // Prepend the chosen scenario tag to paymentTerms so FbrService's
      // auto-detector routes the submission to the right scenarioId. The
      // tag pattern is "[SNxxx]" — see FbrService.PostInvoiceAsync.
      const paymentTermsToSave =
        !outsideFbr && scenarioCode
          ? `[${scenarioCode}] ${paymentTerms || chosenScenario?.description || ""}`.trim()
          : paymentTerms || null;

      const { data: created } = await createInvoice({
        date: new Date(invoiceDate).toISOString(),
        companyId,
        divisionId: divisionId ? parseInt(divisionId) : null,
        clientId: parseInt(selectedClientId),
        gstRate: parseFloat(gstRate),
        taxTreatment,
        // null = Auto (server allocates the next number in sequence).
        invoiceNumber: billNumberPayload(billNumberMode, billNumber),
        // Withholding tax: rate-mode ships the %, fixed-amount mode ships null
        // rate + the typed amount. Backend recomputes/clamps the amount.
        withholdingTaxRate: whtMode === "rate" ? parseFloat(whtRate) || 0 : null,
        withholdingTaxAmount: whtResolved,
        furtherTaxRate:
          !outsideFbr && parseFloat(furtherTaxRate) > 0 ? parseFloat(furtherTaxRate) : null,
        advanceTaxSection: advTaxOption?.section ?? null,
        advanceTaxFilerActive: advTaxOption ? advTaxOption.filerActive : null,
        paymentTerms: paymentTermsToSave,
        documentType: documentType || null,
        paymentMode: paymentMode || null,
        challanIds: selectedIds,
        // Sent only when the rates disagree; the server ignores it otherwise.
        taxRateOverrideReason: rateCheck.enforced.length > 0 ? rateReason.trim() || null : null,
        items: allItems.map((item) => ({
          deliveryItemId: item.id,
          unitPrice: parseFloat(itemPrices[item.id]),
          description: itemDescriptions[item.id] || item.description,
          // ItemType link (new) — when set, backend re-derives HS/UOM/SaleType from catalog
          itemTypeId: itemNewTypes[item.id] ? null : itemTypeIds[item.id] || null,
          // A pending new item: made by the server in the invoice's transaction.
          newItemType: itemNewTypes[item.id]
            ? {
                placeholderId: itemNewTypes[item.id].placeholderId || null,
                name: itemNewTypes[item.id].name.trim(),
                hsCode: itemNewTypes[item.id].hsCode,
                uom: itemUoms[item.id]?.trim() || item.unit || itemNewTypes[item.id].uom || null,
                fbrUOMId: itemFbrUomIds[item.id] || itemNewTypes[item.id].fbrUOMId || null,
                saleType:
                  (chosenScenario ? chosenScenario.saleType : itemSaleTypes[item.id]?.trim()) ||
                  itemNewTypes[item.id].saleType ||
                  null,
              }
            : null,
          // Non-Inventory line (Freight / Discount / …) — mutually exclusive with itemTypeId.
          nonInventoryItemId: itemNonInvIds[item.id] || null,
          // Per-line GL income account (auto-filled from the item type's overlay,
          // overridable). Server validates against the company CoA; null → derived.
          accountId: itemAccountIds[item.id] || null,
          // Optional FBR fields — sent only if user filled them in (or auto-filled from picked ItemType)
          uom: itemUoms[item.id]?.trim() || null,
          fbrUOMId: itemFbrUomIds[item.id] || null,
          hsCode: itemHsCodes[item.id]?.trim() || null,
          // Sale Type: when a scenario is locked in, EVERY line ships the
          // scenario's saleType regardless of any per-row override. Mixed-
          // saletype bills get rejected by FBR with [0052]. The per-row
          // select is only consulted in auto-detect (no scenario) mode.
          saleType: chosenScenario
            ? chosenScenario.saleType
            : itemSaleTypes[item.id]?.trim() || null,
          // 3rd Schedule: MRP x Qty, which the tax is charged on and FBR is sent.
          fixedNotifiedValueOrRetailPrice: needsRetail ? retailOf(item) || null : null,
        })),
        poDateUpdates,
        manualFbrFiling: showFiling ? manualFilingPayload(manualFiling, filingLines) : null,
        poNumber: billPoNumber.trim() || null,
        poDate: billPoDate ? new Date(billPoDate).toISOString() : null,
      });

      // ── Remember FBR defaults per item description ──
      // Next time the user invoices the same item, HS Code / Sale Type / UOM
      // will auto-fill from these saved defaults. Best-effort — don't fail the
      // overall bill creation if a save fails.
      const rememberPromises = allItems
        .filter((item) => {
          const hs = itemHsCodes[item.id]?.trim();
          const st = chosenScenario ? chosenScenario.saleType : itemSaleTypes[item.id]?.trim();
          const uom = itemUoms[item.id]?.trim();
          const fbrUom = itemFbrUomIds[item.id];
          return hs || st || uom || fbrUom;
        })
        .map((item) => {
          const name = (itemDescriptions[item.id] || item.description)?.trim();
          if (!name) return Promise.resolve();
          return saveItemFbrDefaults({
            name,
            hsCode: itemHsCodes[item.id]?.trim() || null,
            // Same scenario-wins precedence as the submit payload above.
            saleType: chosenScenario
              ? chosenScenario.saleType
              : itemSaleTypes[item.id]?.trim() || null,
            uom: itemUoms[item.id]?.trim() || item.unit || null,
            fbrUOMId: itemFbrUomIds[item.id] || null,
          }).catch(() => {});
        });
      await Promise.all(rememberPromises);

      // Upload attachments staged before the bill had an id. Best-effort —
      // the bill is already saved.
      try {
        if (created?.id) await attachmentRef.current?.flush(created.id);
      } catch {
        /* attachments are best-effort */
      }

      onSaved(created);
    } catch (err) {
      setError(err.response?.data?.error || "Failed to create invoice.");
    } finally {
      setSaving(false);
    }
  };

  // Clients that have at least one billable challan. The buyer picked via
  // the Sales-Order shortcut stays visible even with zero — the operator
  // must SEE the buyer land; the picker hint explains what's missing.
  const clientsWithChallans = clients.filter(
    (cl) =>
      allChallans.some((ch) => ch.clientId === cl.id) || String(cl.id) === String(selectedClientId),
  );

  // Apply the scenario's buyer-kind filter on top of the with-challan
  // filter — same logic StandaloneInvoiceForm uses.
  //   b2b-registered   → only Registered clients
  //   b2b-unregistered → only Unregistered clients
  //   walk-in          → only Unregistered clients (counter sale, rare with challans)
  //   either           → no filter
  // The currently-selected buyer always stays visible even when it doesn't
  // match the scenario's buyer kind (e.g. seeded by the Sales-Order pick) —
  // hiding it would make the pick look like it silently failed; FBR
  // validation still catches a genuine scenario/buyer mismatch at submit.
  const clientsForScenario = useMemo(() => {
    const base = (() => {
      if (!chosenScenario) return clientsWithChallans;
      const k = chosenScenario.meta.buyerKind;
      if (k === "b2b-registered")
        return clientsWithChallans.filter(
          (c) => (c.registrationType || "").toLowerCase() === "registered",
        );
      if (k === "b2b-unregistered" || k === "walk-in")
        return clientsWithChallans.filter(
          (c) => (c.registrationType || "").toLowerCase() !== "registered",
        );
      return clientsWithChallans;
    })();
    if (selectedClientId && !base.some((c) => String(c.id) === String(selectedClientId))) {
      const sel = clientsWithChallans.find((c) => String(c.id) === String(selectedClientId));
      if (sel) return [sel, ...base];
    }
    return base;
  }, [clientsWithChallans, chosenScenario, selectedClientId]);

  // Re-fetchers for inline creates so the new buyer / item type lands
  // in the dropdowns immediately. Keep the original useEffect for first
  // load — these helpers just refresh on demand.
  const refreshClients = async () => {
    const { data } = await getClientsByCompany(companyId);
    setClients(data || []);
    return data || [];
  };
  const refreshItemTypes = async () => {
    const { data } = await getItemTypes(companyId);
    setItemTypes(data || []);
    return data || [];
  };

  const onClientCreated = async (created) => {
    setShowAddClient(false);
    await refreshClients();
    if (created?.id) setSelectedClientId(String(created.id));
  };

  const onItemTypeCreated = async (created) => {
    setShowAddItemType(false);
    await refreshItemTypes();
    // The "+ New Item Type" button now lives once in the items header bar
    // (not per-row), so we don't auto-stamp the new type onto a specific
    // row. The operator picks it via the per-row dropdown OR the bulk-
    // apply toolbar — explicit and undoable. created is unused here but
    // kept on the signature for parity with onClientCreated.
    setPendingItemTypeRowId(null);
  };

  // Account labels for the per-line Account (GL) column: the resolved company
  // default (named, shown when a line carries no explicit account) + a helper
  // naming a non-inventory line's own mapped sale account.
  const defaultSaleAccountLabel = defaultAccountPlaceholder(
    accounts,
    company?.defaultSalesAccountId,
  );
  const nonInvSaleAccountLabel = (nonInvId) => {
    const n = nonInvItems.find((x) => String(x.id) === String(nonInvId));
    return n?.saleAccountName ? `→ ${n.saleAccountName}` : "→ Suspense";
  };

  // The shared bill layout (Components/bill, utils/billEntry): numbered steps,
  // a totals panel that says where each figure comes from, and a footer that
  // lists what is left -- each item a link to its step or line.
  const selectedClient = clients.find((c) => String(c.id) === String(selectedClientId)) || null;
  const buyerRegistered = selectedClient
    ? (selectedClient.registrationType || "").toLowerCase() === "registered"
    : null;
  const detailsVisible =
    (chosenScenario || !fbrEnabled) && !!selectedClientId && company?.startingInvoiceNumber > 0;
  const checklist = billChecklist({
    needsScenario: fbrEnabled,
    hasScenario: !!chosenScenario,
    hasBuyer: !!selectedClientId,
    billNumberOk: !(billNumberMode === "custom" && !billNumberOk),
    rateBlock: rateBlocked
      ? rateBlockText({ suggestion: rateSuggestion, splitNeeded: rateSplitNeeded })
      : null,
    lines: detailsVisible
      ? allItems
          .map((it, i) => ({ key: it.id, n: i + 1, problem: lineProblem(it) }))
          .filter((l) => l.problem)
      : [],
    extra: [
      ...(company && company.startingInvoiceNumber === 0
        ? [
            {
              key: "startno",
              label: "Set this company's starting bill number (Companies page)",
              target: BILL_ANCHORS.buyer,
            },
          ]
        : []),
      ...(detailsVisible && selectedIds.length === 0
        ? [{ key: "challans", label: "Tick the challans to bill", target: BILL_ANCHORS.challans }]
        : []),
    ],
  });
  const totalsRows = billTotalsRows({
    subtotal,
    gstRate,
    gstAmount,
    taxBase,
    scenarioCode: chosenScenario?.code || null,
    furtherTaxRate,
    furtherTaxAmount,
    buyerRegistered,
    outsideFbr,
    grandTotal,
    withholdingAmount: whtResolved,
    withholdingRate: whtMode === "rate" ? whtRate : null,
    balanceDue,
    advanceTaxAmount: advTaxResolved,
    advanceTaxSection: advTaxOption?.section,
    advanceTaxRate: advTaxOption?.rate,
    totalWithAdvance: totalWithAdvTax,
  }).map((r) =>
    r.key === "gst" && outsideFbr
      ? { ...r, label: `${taxLabel(taxTreatment)} (${gstRate}%)`, note: "Not sent to FBR" }
      : r,
  );
  // Without FBR there is no scenario step, so every later step moves up one.
  const stepNo = (k) => k - (fbrEnabled && !outsideFbr ? 0 : 1);
  const money = (n) =>
    `Rs. ${Number(n || 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;

  // Backdrop click is a no-op — bills can hold a lot of typed data and
  // a stray click shouldn't wipe it. Dismiss via X or Cancel.
  return (
    <div style={formStyles.backdrop}>
      <div
        style={{ ...formStyles.modal, maxWidth: `${modalSizes.xxl}px`, cursor: "default" }}
        onClick={(e) => e.stopPropagation()}
      >
        <div style={formStyles.header}>
          <div style={{ minWidth: 0 }}>
            <h5 style={formStyles.title}>New invoice — from delivery challans</h5>
            <div style={styles.headerSub}>
              Invoice goods already delivered: choose the buyer, tick their challans, then price
              each line. Each step turns green when it is complete.
            </div>
          </div>
          <button style={formStyles.closeButton} onClick={onClose}>
            &times;
          </button>
        </div>
        <form onSubmit={handleSubmit} style={formShell}>
          <div style={{ ...formStyles.body, ...formBodyFill }}>
            {error && (
              <div ref={errorRef} style={styles.errorAlert}>
                {error}
              </div>
            )}

            {loading ? (
              <div style={{ textAlign: "center", padding: "2rem", color: colors.textSecondary }}>
                Loading...
              </div>
            ) : (
              <>
                {/* Optional "start from a Sales Order" (both FBR modes) —
                    fills the buyer + division and ticks every unbilled
                    challan attached to the order. Clearing it resets those
                    details. */}
                <div style={{ marginBottom: "1rem" }}>
                  <label style={styles.label}>
                    Sales Order{" "}
                    <span style={{ fontWeight: 400, color: colors.textSecondary }}>
                      (optional — fills the buyer and selects its challans)
                    </span>
                  </label>
                  {salesOrderOptions.length === 0 ? (
                    <p style={{ color: colors.textSecondary, fontSize: "0.82rem", margin: 0 }}>
                      No sales orders with unbilled challans{divisionId ? " in this division" : ""}{" "}
                      — pick a buyer and challans below.
                    </p>
                  ) : (
                    <SearchableSelect
                      items={salesOrderOptions}
                      value={salesOrderId}
                      onChange={handleSalesOrderPick}
                      labelKey="_label"
                      searchKeys={["salesOrderNumber", "clientName", "customerPoNumber"]}
                      placeholder="— Start from a sales order —"
                    />
                  )}
                  {soPickMsg && (
                    <div
                      style={{
                        fontSize: "0.78rem",
                        color: colors.teal,
                        fontWeight: 600,
                        marginTop: 4,
                      }}
                    >
                      {soPickMsg}
                    </div>
                  )}
                </div>

                {/* Step 1 — Pick FBR scenario. Collapsed by default —
                    operator sees a one-line summary of the auto-defaulted
                    scenario and can expand to switch. Auto-collapses on
                    pick so the form scrolls back into Buyer / Items.
                    Same UX as StandaloneInvoiceForm. */}
                <BillTaxTreatmentField
                  enabled={!!company?.allowNonFbrBills}
                  value={taxTreatment}
                  onChange={changeTaxTreatment}
                  rate={gstRate}
                  onRateChange={setGstRate}
                  disabled={saving}
                />
                {fbrEnabled && !outsideFbr && (
                  <BillStep
                    id={BILL_ANCHORS.scenario}
                    n={1}
                    title="FBR Scenario"
                    status={!chosenScenario ? "todo" : rateBlocked ? "warn" : "done"}
                    open={scenarioPickerOpen}
                    onToggle={() => setScenarioPickerOpen((v) => !v)}
                    help="The scenario tells FBR what kind of sale this is, and fixes the sale type and GST rate of every line. Goods imported at 25% switch it to SN024 by themselves, so open this only to choose differently."
                    notice={
                      scenarioFollow.source === "goods" && chosenScenario ? (
                        <div style={{ ...styles.scenarioAutoNote, margin: 0 }}>
                          <MdInfo size={15} style={{ flexShrink: 0, marginTop: 1 }} />
                          <span>
                            Set to{" "}
                            <strong>
                              {chosenScenario.code} ({chosenScenario.defaultRate}%)
                            </strong>{" "}
                            because these goods came in at {chosenScenario.defaultRate}%. Goods at
                            another rate go on a separate bill. Press <strong>Change</strong> if
                            this sale is different.
                          </span>
                        </div>
                      ) : null
                    }
                    summary={
                      chosenScenario ? (
                        <>
                          <span style={styles.scenarioCollapseCode}>{chosenScenario.code}</span>
                          <span>·</span>
                          <span>{chosenScenario.saleType}</span>
                          <span>·</span>
                          <span>{chosenScenario.defaultRate}% GST</span>
                          {chosenScenario.meta.buyerKind === "b2b-registered" && (
                            <span style={{ ...styles.scenarioBadge, ...styles.badgeBlue }}>
                              Registered
                            </span>
                          )}
                          {chosenScenario.meta.buyerKind === "b2b-unregistered" && (
                            <span style={{ ...styles.scenarioBadge, ...styles.badgeOrange }}>
                              Unregistered
                            </span>
                          )}
                          {chosenScenario.meta.buyerKind === "walk-in" && (
                            <span style={{ ...styles.scenarioBadge, ...styles.badgePurple }}>
                              Walk-in
                            </span>
                          )}
                        </>
                      ) : (
                        <span style={styles.scenarioCollapseSummaryMuted}>
                          Pick an FBR scenario to start
                        </span>
                      )
                    }
                  >
                    <div>
                      <p style={styles.stepHint}>
                        Each scenario locks the Sale Type, GST rate, and buyer type. Only the
                        scenarios applicable to your company's profile (
                        {company?.fbrBusinessActivity || "—"} · {company?.fbrSector || "—"}) are
                        listed.
                      </p>
                      {enrichedScenarios.length === 0 ? (
                        <div style={styles.warnAlert}>
                          <MdInfo size={16} /> No FBR scenarios available. Configure Business
                          Activity and Sector on the Company before creating a bill.
                        </div>
                      ) : (
                        <div style={styles.scenarioGrid}>
                          {enrichedScenarios.map((s) => {
                            const active = scenarioCode === s.code;
                            return (
                              <button
                                type="button"
                                key={s.code}
                                onClick={() => {
                                  scenarioFollow.markOperatorChoice();
                                  setScenarioCode(s.code);
                                  setScenarioPickerOpen(false);
                                }}
                                style={{
                                  ...styles.scenarioCard,
                                  borderColor: active ? colors.blue : colors.cardBorder,
                                  backgroundColor: active ? colors.infoSoft : colors.white,
                                }}
                              >
                                <div style={styles.scenarioCardHeader}>
                                  <span style={styles.scenarioCode}>{s.code}</span>
                                  {active && <MdCheck size={16} color={colors.blue} />}
                                </div>
                                <div style={styles.scenarioSaleType}>{s.saleType}</div>
                                <div style={styles.scenarioRate}>{s.defaultRate}% GST</div>
                                <div style={styles.scenarioBadges}>
                                  {s.meta.buyerKind === "b2b-registered" && (
                                    <span style={{ ...styles.scenarioBadge, ...styles.badgeBlue }}>
                                      Registered buyer
                                    </span>
                                  )}
                                  {s.meta.buyerKind === "b2b-unregistered" && (
                                    <span
                                      style={{ ...styles.scenarioBadge, ...styles.badgeOrange }}
                                    >
                                      Unregistered buyer
                                    </span>
                                  )}
                                  {s.meta.buyerKind === "walk-in" && (
                                    <span
                                      style={{ ...styles.scenarioBadge, ...styles.badgePurple }}
                                    >
                                      Walk-in retail
                                    </span>
                                  )}
                                </div>
                              </button>
                            );
                          })}
                        </div>
                      )}
                    </div>
                  </BillStep>
                )}

                {/* Step 2 — Pick a client. Collapsible — expanded by
                    default. Filtered by scenario.buyerKind + "has at least
                    one pending challan". Inline "+ New Buyer" button. */}
                {(chosenScenario || !fbrEnabled) &&
                  (() => {
                    const selectedBuyer = clientsForScenario.find(
                      (c) => String(c.id) === String(selectedClientId),
                    );
                    const pendingCount = selectedBuyer
                      ? allChallans.filter((ch) => ch.clientId === selectedBuyer.id).length
                      : 0;
                    return (
                      <BillStep
                        id={BILL_ANCHORS.buyer}
                        n={stepNo(2)}
                        title={
                          chosenScenario?.meta.buyerKind === "walk-in" ? "Walk-in Buyer" : "Buyer"
                        }
                        status={
                          selectedBuyer
                            ? company && company.startingInvoiceNumber === 0
                              ? "warn"
                              : "done"
                            : "todo"
                        }
                        open={buyerOpen}
                        onToggle={() => setBuyerOpen((v) => !v)}
                        help={
                          outsideFbr
                            ? "Pick the customer. Only buyers with challans waiting to be billed are listed; outside FBR no further tax is charged."
                            : "Pick the customer. Only buyers with challans waiting to be billed, and that fit the scenario, are listed. An unregistered buyer is also charged 4% further tax."
                        }
                        summary={
                          selectedBuyer ? (
                            <>
                              <span style={{ fontWeight: 600 }}>{selectedBuyer.name}</span>
                              <span style={styles.scenarioCollapseMeta}>
                                · {pendingCount} pending DC{pendingCount !== 1 ? "s" : ""}
                              </span>
                              {selectedBuyer.registrationType && (
                                <span
                                  style={{
                                    ...styles.scenarioBadge,
                                    ...((selectedBuyer.registrationType || "").toLowerCase() ===
                                    "registered"
                                      ? styles.badgeBlue
                                      : styles.badgeOrange),
                                  }}
                                >
                                  {selectedBuyer.registrationType}
                                </span>
                              )}
                            </>
                          ) : (
                            <span style={styles.scenarioCollapseSummaryMuted}>Choose a buyer</span>
                          )
                        }
                      >
                        <div style={styles.inlineRow}>
                          {clientsForScenario.length === 0 ? (
                            <div style={{ ...styles.warnAlert, flex: 1 }}>
                              <MdInfo size={16} />
                              No matching{" "}
                              {chosenScenario?.meta.buyerKind === "b2b-registered"
                                ? "Registered"
                                : chosenScenario?.meta.buyerKind === "b2b-unregistered"
                                  ? "Unregistered"
                                  : chosenScenario?.meta.buyerKind === "walk-in"
                                    ? "Unregistered (Walk-in)"
                                    : ""}{" "}
                              clients with pending challans.
                              {canCreateClient
                                ? " Add a buyer below."
                                : " Switch scenarios or ask an admin to add one."}
                            </div>
                          ) : (
                            <div style={{ flex: 1 }}>
                              <SearchableSelect
                                items={clientsForScenario.map((cl) => {
                                  const count = allChallans.filter(
                                    (ch) => ch.clientId === cl.id,
                                  ).length;
                                  return {
                                    ...cl,
                                    _label: `${cl.name} (${count} pending DC${count !== 1 ? "s" : ""})`,
                                  };
                                })}
                                value={selectedClientId}
                                onChange={(id) =>
                                  handleClientChange({ target: { value: id ? String(id) : "" } })
                                }
                                labelKey="_label"
                                searchKeys={["name", "ntn"]}
                                placeholder="— Choose a buyer —"
                              />
                            </div>
                          )}
                          {canCreateClient ? (
                            <button
                              type="button"
                              style={styles.inlineAddBtn}
                              onClick={() => setShowAddClient(true)}
                              title="Create a new buyer without leaving this form"
                            >
                              <MdPersonAdd size={14} /> New Buyer
                            </button>
                          ) : (
                            <PermissionLackedHint
                              perm="clients.manage.create"
                              what="add a new buyer"
                            />
                          )}
                        </div>
                        {company && company.startingInvoiceNumber === 0 && (
                          <div
                            style={{ ...styles.errorAlert, marginTop: "0.5rem", marginBottom: 0 }}
                          >
                            Starting bill number not set for this company. Please configure it in
                            the Companies page.
                          </div>
                        )}
                      </BillStep>
                    );
                  })()}

                {/* Steps 3-6 wait for the scenario and the buyer. They show,
                    folded, so the operator can see the whole road ahead. */}
                {!detailsVisible &&
                  [
                    ["details", 3, "Invoice details"],
                    ["challans", 4, "Challans to invoice"],
                    ["items", 5, "Items"],
                    ["taxes", 6, "Taxes & Total"],
                  ].map(([k, n, t]) => (
                    <BillStep
                      key={k}
                      id={BILL_ANCHORS[k]}
                      n={stepNo(n)}
                      title={t}
                      status="todo"
                      summary={
                        <span style={styles.scenarioCollapseSummaryMuted}>
                          {fbrEnabled && !chosenScenario
                            ? "Opens once a scenario is chosen"
                            : "Opens when the buyer is chosen"}
                        </span>
                      }
                    />
                  ))}

                {/* Step 3 — Bill details (collapsible inputs row) +
                    DC selection + items. Same UX as StandaloneInvoiceForm:
                    the inputs row is collapsible (default open) so the
                    operator can free vertical space for the items grid. */}
                {(chosenScenario || !fbrEnabled) &&
                  selectedClientId &&
                  company?.startingInvoiceNumber > 0 && (
                    <>
                      <BillStep
                        id={BILL_ANCHORS.details}
                        n={stepNo(3)}
                        title="Invoice details"
                        status={billNumberMode === "custom" && !billNumberOk ? "warn" : "done"}
                        open={billHeaderOpen}
                        onToggle={() => setBillHeaderOpen((v) => !v)}
                        toggleLabel={billHeaderOpen ? "Hide" : "Edit"}
                        help="The next bill number and today's date are already filled in. Change them only when this bill needs something different."
                        summary={
                          <>
                            <span>
                              {billNumberMode === "custom" ? `#${billNumber || "—"}` : "Auto #"}
                            </span>
                            <span>·</span>
                            <span>{invoiceDate || "—"}</span>
                            <span>·</span>
                            <span>
                              {gstRate}% {outsideFbr ? taxLabel(taxTreatment) : "GST"}
                            </span>
                            <span>·</span>
                            <span>
                              {documentType === 4
                                ? "Sale Invoice"
                                : documentType === 9
                                  ? "Debit Note"
                                  : documentType === 10
                                    ? "Credit Note"
                                    : "—"}
                            </span>
                            {paymentMode && (
                              <>
                                <span>·</span>
                                <span>{paymentMode}</span>
                              </>
                            )}
                          </>
                        }
                      >
                        <div style={styles.fieldGrid}>
                          <div style={{ flex: 1, minWidth: 180 }}>
                            <BillNumberField
                              companyId={companyId}
                              divisionId={divisionId}
                              mode={billNumberMode}
                              onModeChange={setBillNumberMode}
                              number={billNumber}
                              onNumberChange={setBillNumber}
                              onValidityChange={setBillNumberOk}
                              disabled={saving}
                            />
                          </div>
                          <DivisionSelect
                            companyId={companyId}
                            value={divisionId}
                            onChange={setDivisionId}
                            mode="select"
                            label={
                              <>
                                Division <span style={{ fontWeight: 400 }}>(optional)</span>
                              </>
                            }
                            labelStyle={styles.label}
                            style={styles.input}
                            wrapStyle={{ flex: 1, minWidth: 140 }}
                          />
                          <div style={{ flex: 1, minWidth: 140 }}>
                            <label style={styles.label}>Invoice date</label>
                            <input
                              type="date"
                              style={styles.input}
                              value={invoiceDate}
                              onChange={(e) => setInvoiceDate(e.target.value)}
                            />
                          </div>
                          <div style={{ flex: 1, minWidth: 140 }}>
                            <label style={styles.label}>Payment Terms</label>
                            <input
                              type="text"
                              style={styles.input}
                              value={paymentTerms}
                              onChange={(e) => setPaymentTerms(e.target.value)}
                              placeholder="Optional"
                            />
                          </div>
                          <div style={{ flex: 1, minWidth: 140 }}>
                            <label style={styles.label}>
                              Document Type <span style={styles.optionalTag}>FBR</span>
                            </label>
                            <input
                              type="text"
                              style={{
                                ...styles.input,
                                backgroundColor: colors.infoTint,
                                cursor: "not-allowed",
                              }}
                              value="Sale Invoice"
                              readOnly
                              title="This screen creates Sale Invoices only. Credit / Debit Notes will get their own dedicated screens."
                            />
                          </div>
                          <div style={{ flex: 1, minWidth: 140 }}>
                            <label style={styles.label}>
                              Payment Mode <span style={styles.optionalTag}>FBR</span>
                            </label>
                            <select
                              style={styles.input}
                              value={paymentMode}
                              onChange={(e) => setPaymentMode(e.target.value)}
                            >
                              <option value="">— optional —</option>
                              <option>Cash</option>
                              <option>Credit</option>
                              <option>Bank Transfer</option>
                              <option>Cheque</option>
                              <option>Online</option>
                            </select>
                          </div>
                        </div>
                      </BillStep>

                      {/* ── Step 4: Challans to bill ─────────────── */}
                      <BillStep
                        id={BILL_ANCHORS.challans}
                        n={stepNo(4)}
                        title="Challans to invoice"
                        status={selectedIds.length > 0 ? "done" : "todo"}
                        summary={
                          selectedIds.length > 0 ? (
                            <span>
                              {selectedIds.length} challan{selectedIds.length === 1 ? "" : "s"}{" "}
                              ticked · {allItems.length} line{allItems.length === 1 ? "" : "s"}
                            </span>
                          ) : (
                            <span style={styles.scenarioCollapseSummaryMuted}>
                              Tick the challans to bill
                            </span>
                          )
                        }
                        help="Tick every delivery challan this bill covers. Their lines load below with the quantities delivered."
                      >
                        <div>
                          <div
                            style={{
                              display: "flex",
                              justifyContent: "space-between",
                              alignItems: "center",
                              marginBottom: "0.35rem",
                              flexWrap: "wrap",
                              gap: "0.35rem",
                            }}
                          >
                            <label style={{ ...styles.label, marginBottom: 0 }}>
                              Pending Challans (
                              {dcSearch
                                ? `${filteredChallans.length} / ${clientChallans.length}`
                                : clientChallans.length}
                              )
                            </label>
                            <div style={{ display: "flex", alignItems: "center", gap: "0.5rem" }}>
                              {clientChallans.length > 0 && (
                                <div style={{ position: "relative" }}>
                                  <MdSearch
                                    size={14}
                                    style={{
                                      position: "absolute",
                                      left: 6,
                                      top: "50%",
                                      transform: "translateY(-50%)",
                                      color: colors.textSecondary,
                                    }}
                                  />
                                  <input
                                    type="text"
                                    placeholder="Search DC#, PO, items..."
                                    style={{
                                      ...styles.input,
                                      padding: "0.25rem 0.5rem 0.25rem 1.5rem",
                                      fontSize: "0.78rem",
                                      width: 180,
                                    }}
                                    value={dcSearch}
                                    onChange={(e) => setDcSearch(e.target.value)}
                                  />
                                </div>
                              )}
                              {filteredChallans.length > 1 && (
                                <button
                                  type="button"
                                  style={styles.selectAllBtn}
                                  onClick={selectAll}
                                >
                                  {filteredChallans.every((c) => selectedIds.includes(c.id))
                                    ? "Deselect All"
                                    : "Select All"}
                                </button>
                              )}
                            </div>
                          </div>
                          {clientChallans.length === 0 ? (
                            <p style={{ color: colors.textSecondary, fontSize: "0.85rem" }}>
                              No pending challans for this client.
                            </p>
                          ) : filteredChallans.length === 0 ? (
                            <p style={{ color: colors.textSecondary, fontSize: "0.85rem" }}>
                              No challans match "{dcSearch}".
                            </p>
                          ) : (
                            <>
                              <div style={styles.challanGrid}>
                                {filteredChallans.map((c) => (
                                  <label
                                    key={c.id}
                                    style={{
                                      ...styles.challanCard,
                                      borderColor: selectedIds.includes(c.id)
                                        ? colors.blue
                                        : colors.cardBorder,
                                      backgroundColor: selectedIds.includes(c.id)
                                        ? colors.infoSoft
                                        : colors.white,
                                    }}
                                  >
                                    <input
                                      type="checkbox"
                                      checked={selectedIds.includes(c.id)}
                                      onChange={() => toggleChallan(c.id)}
                                      style={{ marginRight: "0.5rem", flexShrink: 0 }}
                                    />
                                    <div
                                      style={{
                                        display: "flex",
                                        alignItems: "center",
                                        gap: "0.5rem",
                                        flexWrap: "wrap",
                                      }}
                                    >
                                      <strong>DC #{c.challanNumber}</strong>
                                      <span
                                        style={{ fontSize: "0.78rem", color: colors.textSecondary }}
                                      >
                                        {new Date(c.deliveryDate).toLocaleDateString()} |{" "}
                                        {c.items?.length} items
                                        {c.poNumber ? ` | PO: ${c.poNumber}` : ""}
                                        {c.poDate
                                          ? ` | PO Date: ${new Date(c.poDate).toLocaleDateString()}`
                                          : ""}
                                      </span>
                                    </div>
                                  </label>
                                ))}
                              </div>
                              {selectedIds.length > 0 && (
                                <div
                                  style={{
                                    display: "flex",
                                    gap: "1rem",
                                    flexWrap: "wrap",
                                    marginTop: "0.6rem",
                                  }}
                                >
                                  <div
                                    style={{
                                      display: "flex",
                                      flexDirection: "column",
                                      gap: "0.2rem",
                                      flex: "1 1 180px",
                                    }}
                                  >
                                    <label
                                      style={{
                                        fontSize: "0.82rem",
                                        fontWeight: 600,
                                        color: colors.textSecondary,
                                      }}
                                    >
                                      Customer PO #
                                    </label>
                                    <input
                                      type="text"
                                      placeholder="From order, or enter manually"
                                      style={{
                                        ...styles.input,
                                        padding: "0.3rem 0.5rem",
                                        fontSize: "0.82rem",
                                      }}
                                      value={billPoNumber}
                                      onChange={(e) => setBillPoNumber(e.target.value)}
                                    />
                                  </div>
                                  <div
                                    style={{
                                      display: "flex",
                                      flexDirection: "column",
                                      gap: "0.2rem",
                                    }}
                                  >
                                    <label
                                      style={{
                                        fontSize: "0.82rem",
                                        fontWeight: 600,
                                        color: colors.textSecondary,
                                      }}
                                    >
                                      PO Date
                                    </label>
                                    <input
                                      type="date"
                                      style={{
                                        ...styles.input,
                                        padding: "0.3rem 0.5rem",
                                        fontSize: "0.82rem",
                                        width: "auto",
                                      }}
                                      value={billPoDate}
                                      onChange={(e) => setBillPoDate(e.target.value)}
                                    />
                                  </div>
                                </div>
                              )}
                            </>
                          )}
                        </div>
                      </BillStep>

                      {/* ── Step 5: Items ─────────────── */}
                      <BillStep
                        id={BILL_ANCHORS.items}
                        n={stepNo(5)}
                        title="Items"
                        status={
                          allItems.length === 0 || !allLinesComplete
                            ? "todo"
                            : rateBlocked
                              ? "warn"
                              : "done"
                        }
                        summary={
                          allItems.length > 0 ? (
                            <span>
                              {allItems.length} line{allItems.length === 1 ? "" : "s"} ·{" "}
                              {money(subtotal)} before tax
                            </span>
                          ) : (
                            <span style={styles.scenarioCollapseSummaryMuted}>
                              Lines appear when a challan is ticked
                            </span>
                          )
                        }
                        help="Give every line an item type and a unit price. The quantity comes from the challan. A line marked in red came in at a different sales tax rate."
                      >
                        {/* Scenario-locked Sale Type banner — same affordance
                        as StandaloneInvoiceForm so the operator can see at
                        a glance which sale type every item line will end
                        up with. Hidden when no scenario is picked
                        (auto-detect mode). */}
                        {chosenScenario && !outsideFbr && (
                          <div style={styles.lockedSaleType}>
                            <span style={styles.lockedSaleTypeIcon}>🔒</span>
                            <span>
                              <b>Sale Type locked:</b> {chosenScenario.saleType}
                            </span>
                            <span style={styles.lockedSaleTypeHint}>
                              (every item below uses this — required by {chosenScenario.code})
                            </span>
                          </div>
                        )}

                        {/* Items - unified single-row table (same layout as Edit Bill) */}
                        {allItems.length > 0 && (
                          <div>
                            <div style={styles.itemsHeaderBar}>
                              <span style={styles.itemsCount}>
                                {allItems.length} line{allItems.length === 1 ? "" : "s"}
                              </span>
                              <div
                                style={{
                                  display: "flex",
                                  gap: "0.5rem",
                                  alignItems: "center",
                                  flexWrap: "wrap",
                                }}
                              >
                                {/* 2026-05-13: previously hidden when billsMode
                                was true (Bills tab). Operators asked for
                                the shortcut on every bill-creation flow,
                                so it's now visible in both Bills and
                                Invoices modes. Permission is still
                                checked — no perm → PermissionLackedHint. */}
                                {canCreateItemType ? (
                                  <button
                                    type="button"
                                    style={styles.inlineAddBtn}
                                    onClick={() => setShowAddItemType(true)}
                                    title="Add a new item type to your catalog"
                                  >
                                    <MdAdd size={14} /> New Item Type
                                  </button>
                                ) : (
                                  <PermissionLackedHint
                                    inline
                                    perm="itemtypes.manage.create"
                                    what="add a new item type"
                                  />
                                )}
                                <div style={styles.hintRow}>
                                  <span style={styles.hintPill}>Tip</span>
                                  Pick from <b>SAVED</b> (remembered defaults) or <b>FBR catalog</b>{" "}
                                  to auto-fill HS Code & UOM.
                                </div>
                              </div>
                            </div>

                            {autoFilledFromHistory && (
                              <div
                                style={{
                                  display: "flex",
                                  alignItems: "flex-start",
                                  gap: "0.5rem",
                                  padding: "0.55rem 0.85rem",
                                  marginBottom: "0.5rem",
                                  backgroundColor: colors.cautionSoft,
                                  border: `1px solid ${colors.warnLine}`,
                                  borderRadius: 8,
                                  fontSize: "0.82rem",
                                  color: colors.warn,
                                }}
                              >
                                <span style={{ fontSize: "1rem", lineHeight: 1 }}>⚠</span>
                                <div>
                                  <b>Rates pre-filled from last bill.</b> Verify each unit price
                                  below — material prices may have changed since the previous order.
                                  Override any row that needs a new rate.
                                </div>
                              </div>
                            )}

                            {/* Bulk "apply same Item Type to all lines" — shared
                            component (retains the picked value). Visible in Bills
                            mode too — a type picked at bill time persists to the
                            Invoices tab. */}
                            <BulkItemTypeBar
                              itemCount={allItems.length}
                              itemTypes={filteredItemTypes}
                              nonInventoryItems={nonInvItems}
                              divisionId={divisionId}
                              onApplyItemType={(id, picked, mode) =>
                                applyItemTypeToAll(id, picked, mode)
                              }
                              onApplyNonInv={(n, mode) => applyNonInvToAll(n, mode)}
                              onClearAll={() => clearAllItemTypes()}
                              anyTagged={Object.values(itemTypeIds).some(Boolean)}
                            />

                            <div style={styles.unifiedTableWrap}>
                              <table style={styles.unifiedTable}>
                                <thead>
                                  <tr style={styles.unifiedThead}>
                                    <th style={{ ...styles.unifiedTh, width: "4%" }}>DC#</th>
                                    <th style={{ ...styles.unifiedTh, width: "14%" }}>
                                      Item Type (FBR) *
                                    </th>
                                    <th style={{ ...styles.unifiedTh, width: "16%" }}>
                                      Description
                                    </th>
                                    <th style={{ ...styles.unifiedTh, width: "9%" }}>Qty</th>
                                    <th style={{ ...styles.unifiedTh, width: "8%" }}>UOM</th>
                                    <th style={{ ...styles.unifiedTh, width: "8%" }}>
                                      Unit Price *
                                    </th>
                                    <th style={{ ...styles.unifiedTh, width: "9%" }}>Line Total</th>
                                    {needsRetail && (
                                      <th
                                        style={{
                                          ...styles.unifiedTh,
                                          width: "9%",
                                          backgroundColor: colors.cautionSoft,
                                        }}
                                      >
                                        MRP / unit *
                                      </th>
                                    )}
                                    {needsRetail && (
                                      <th
                                        style={{
                                          ...styles.unifiedTh,
                                          width: "9%",
                                          backgroundColor: colors.cautionSoft,
                                        }}
                                      >
                                        MRP × Qty
                                      </th>
                                    )}
                                    {/* Account (GL) — which income account this line's
                                    amount posts to. Shown in BOTH Bills and Invoices
                                    modes when the company has a Chart of Accounts. */}
                                    {glOn && (
                                      <th
                                        style={{ ...styles.unifiedTh, width: "14%" }}
                                        title="GL income account this line posts to"
                                      >
                                        Account (GL)
                                      </th>
                                    )}
                                    {/* HS Code is FBR data — only relevant on the
                                    Invoices tab. Bills mode is pre-FBR data
                                    entry, so hide it. */}
                                    {!billsMode && (
                                      <th style={{ ...styles.unifiedTh, width: "10%" }}>HS Code</th>
                                    )}
                                    {/* Sale Type is FBR-only data — same gating as HS Code.
                                    2026-05-08: was visible in both modes, which broke the symmetry
                                    with EditBillForm's Bills view. */}
                                    {!billsMode && (
                                      <th style={{ ...styles.unifiedTh, width: "22%" }}>
                                        Sale Type
                                      </th>
                                    )}
                                  </tr>
                                </thead>
                                <tbody>
                                  {allItems.map((item) => {
                                    const price = parseFloat(itemPrices[item.id]) || 0;
                                    const displayUom = itemUoms[item.id] ?? item.unit;
                                    return (
                                      <tr
                                        key={item.id}
                                        id={lineAnchor(item.id)}
                                        style={styles.unifiedRow}
                                      >
                                        <td
                                          style={{
                                            ...styles.unifiedTd,
                                            fontSize: "0.76rem",
                                            color: colors.textSecondary,
                                          }}
                                        >
                                          {item.challanNumber}
                                        </td>
                                        <td style={styles.unifiedTd}>
                                          {/* Picking an ItemType auto-fills HS Code, UOM, SaleType,
                                          FbrUOMId on this row — identical behaviour to EditBillForm.
                                          The '+ New Item Type' affordance lives once above the grid
                                          (was per-row before — moved to declutter the table). */}
                                          <SearchableItemTypeSelect
                                            divisionId={divisionId}
                                            items={filteredItemTypes}
                                            value={itemTypeIds[item.id] || ""}
                                            nonInventoryItems={nonInvItems}
                                            nonInventoryValue={itemNonInvIds[item.id] || ""}
                                            onPickNonInventory={(n) => handleNonInvPick(item, n)}
                                            companyId={companyId}
                                            offerFbrCodes
                                            pendingNew={itemNewTypes[item.id] || null}
                                            onPickNewItem={(n) => handleNewItemPick(item, n)}
                                            onChange={(newId, picked) => {
                                              const prevType = itemTypes.find(
                                                (t) => t.id === itemTypeIds[item.id],
                                              );
                                              clearNewItem(item.id);
                                              setItemTypeIds((p) => ({
                                                ...p,
                                                [item.id]: newId ? parseInt(newId) : null,
                                              }));
                                              if (picked) {
                                                // utils/lineDescription.js: fill when empty or still the
                                                // previous item's text; a challan's or typed text stays.
                                                setItemDescriptions((p) => ({
                                                  ...p,
                                                  [item.id]: descriptionAfterPick(
                                                    p[item.id] ?? item.description,
                                                    autoDescription(prevType),
                                                    picked,
                                                  ),
                                                }));
                                                // Picking an ItemType clears any non-inventory binding (mutually exclusive).
                                                setItemNonInvIds((p) => ({
                                                  ...p,
                                                  [item.id]: null,
                                                }));
                                                // Auto-fill the line's GL income account from the item
                                                // type's per-company overlay (null → engine derives).
                                                setItemAccountIds((p) => ({
                                                  ...p,
                                                  [item.id]: picked.saleAccountId ?? null,
                                                }));
                                                if (picked.hsCode)
                                                  setItemHsCodes((p) => ({
                                                    ...p,
                                                    [item.id]: picked.hsCode,
                                                  }));
                                                if (picked.saleType)
                                                  setItemSaleTypes((p) => ({
                                                    ...p,
                                                    [item.id]: picked.saleType,
                                                  }));
                                                if (picked.uom)
                                                  setItemUoms((p) => ({
                                                    ...p,
                                                    [item.id]: picked.uom,
                                                  }));
                                                if (picked.fbrUOMId)
                                                  setItemFbrUomIds((p) => ({
                                                    ...p,
                                                    [item.id]: picked.fbrUOMId,
                                                  }));
                                              } else {
                                                // Clearing the ItemType also clears the bound HS Code,
                                                // Sale Type and UOM — they were inherited from the
                                                // catalog row, so removing the link should remove the
                                                // values too. Otherwise stale FBR fields stay on the
                                                // line and the operator silently ships wrong data.
                                                // Description is left as-is so the operator can keep
                                                // editing or clear via SmartItemAutocomplete.
                                                setItemHsCodes((p) => ({ ...p, [item.id]: "" }));
                                                setItemSaleTypes((p) => ({ ...p, [item.id]: "" }));
                                                setItemUoms((p) => ({ ...p, [item.id]: "" }));
                                                setItemFbrUomIds((p) => ({
                                                  ...p,
                                                  [item.id]: null,
                                                }));
                                                setItemAccountIds((p) => ({
                                                  ...p,
                                                  [item.id]: null,
                                                }));
                                              }
                                            }}
                                            placeholder="— required —"
                                            style={{
                                              padding: "0.3rem 0.5rem",
                                              fontSize: "0.78rem",
                                            }}
                                          />
                                          <NewItemChip
                                            pending={itemNewTypes[item.id] || null}
                                            onRename={(name) => renameNewItem(item, name)}
                                            stock={newItemStock(item)}
                                            quantity={item.quantity}
                                            uom={itemUoms[item.id] || item.unit}
                                            companyId={companyId}
                                            fbrOn={company?.fbrEnabled !== false}
                                            onStocked={(saved) => {
                                              setItemTypes((p) => [
                                                saved,
                                                ...p.filter((t) => t.id !== saved.id),
                                              ]);
                                              clearNewItem(item.id);
                                              setItemTypeIds((p) => ({
                                                ...p,
                                                [item.id]: saved.id,
                                              }));
                                            }}
                                          />
                                          {(() => {
                                            const rc = itemTypeIds[item.id]
                                              ? rateCheck.checks[itemTypeIds[item.id]]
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
                                        <td style={styles.unifiedTd}>
                                          {/* Description is ALWAYS editable and independent of the Item
                                          Type. It seeds from the challan line's own product text
                                          (`?? item.description`) and the operator can search saved
                                          items, pick from the FBR catalog, or type freely. Picking an
                                          Item Type only sets the FBR fields (HS Code / UOM / Sale
                                          Type) — it never overwrites this text. */}
                                          <SmartItemAutocomplete
                                            companyId={companyId}
                                            value={itemDescriptions[item.id] ?? item.description}
                                            onChange={(v) => handleDescriptionChange(item.id, v)}
                                            onPick={(picked) => handleItemPick(item.id, picked)}
                                            style={{
                                              ...styles.input,
                                              padding: "0.3rem 0.5rem",
                                              fontSize: "0.8rem",
                                            }}
                                            placeholder="Search or type item…"
                                            multiline
                                          />
                                        </td>
                                        <td
                                          style={{
                                            ...styles.unifiedTd,
                                            textAlign: "right",
                                            fontSize: "0.82rem",
                                            paddingRight: "0.5rem",
                                          }}
                                        >
                                          {/* Strip trailing zeros so 1.0000 → "1",
                                          12.5000 → "12.5", 0.0004 → "0.0004". */}
                                          {parseFloat(
                                            Number(item.quantity || 0).toFixed(12),
                                          ).toString()}
                                        </td>
                                        <td style={styles.unifiedTd}>
                                          {/* UOM autocomplete (same backing endpoint
                                          as ChallanForm). Pre-fix this was a plain
                                          text input — operators had to retype
                                          "Pcs" / "KG" each row instead of picking
                                          from the saved-units list. */}
                                          <LookupAutocomplete
                                            endpoint="/lookup/units"
                                            value={displayUom || ""}
                                            onChange={(val) =>
                                              setItemUoms((p) => ({ ...p, [item.id]: val }))
                                            }
                                          />
                                        </td>
                                        <td style={styles.unifiedTd}>
                                          <input
                                            type="number"
                                            min={0}
                                            step="any"
                                            style={{
                                              ...styles.input,
                                              padding: "0.3rem 0.5rem",
                                              fontSize: "0.8rem",
                                            }}
                                            value={itemPrices[item.id] || ""}
                                            onChange={(e) =>
                                              handlePriceChange(item.id, e.target.value)
                                            }
                                            placeholder="0.00"
                                          />
                                          {lastRates[item.id]?.lastUnitPrice != null && (
                                            <div
                                              style={{
                                                fontSize: "0.68rem",
                                                marginTop: 2,
                                                lineHeight: 1.2,
                                                whiteSpace: "nowrap",
                                                color:
                                                  parseFloat(itemPrices[item.id]) ===
                                                  parseFloat(lastRates[item.id].lastUnitPrice)
                                                    ? colors.textSecondary
                                                    : colors.successDark,
                                              }}
                                              title={
                                                `Last billed Rs. ${Number(lastRates[item.id].lastUnitPrice).toLocaleString(undefined, { minimumFractionDigits: 2 })}` +
                                                ` on bill #${lastRates[item.id].lastInvoiceNumber}` +
                                                (lastRates[item.id].lastInvoiceDate
                                                  ? ` (${new Date(lastRates[item.id].lastInvoiceDate).toLocaleDateString()})`
                                                  : "") +
                                                ` — matched by ${lastRates[item.id].matchedBy}`
                                              }
                                            >
                                              Last Rs.
                                              {Number(
                                                lastRates[item.id].lastUnitPrice,
                                              ).toLocaleString(undefined, {
                                                minimumFractionDigits: 2,
                                              })}
                                              {lastRates[item.id].lastInvoiceDate && (
                                                <> · #{lastRates[item.id].lastInvoiceNumber}</>
                                              )}
                                              {parseFloat(itemPrices[item.id]) !==
                                                parseFloat(lastRates[item.id].lastUnitPrice) && (
                                                <>
                                                  {" "}
                                                  · <b>edited</b>
                                                </>
                                              )}
                                            </div>
                                          )}
                                        </td>
                                        <td
                                          style={{
                                            ...styles.unifiedTd,
                                            textAlign: "right",
                                            fontWeight: 600,
                                            fontSize: "0.82rem",
                                          }}
                                        >
                                          {(item.quantity * price).toLocaleString(undefined, {
                                            minimumFractionDigits: 2,
                                          })}
                                        </td>
                                        {needsRetail && (
                                          <td
                                            style={{
                                              ...styles.unifiedTd,
                                              backgroundColor: colors.cautionTint,
                                            }}
                                          >
                                            <input
                                              type="number"
                                              min={0}
                                              step="any"
                                              style={{
                                                ...styles.input,
                                                padding: "0.3rem 0.5rem",
                                                fontSize: "0.8rem",
                                                minWidth: `calc(${Math.min(20, Math.max(4, String(itemMrps[item.id] ?? "").length + 1))}ch + 2.4rem)`,
                                              }}
                                              value={itemMrps[item.id] ?? ""}
                                              onChange={(e) =>
                                                setItemMrps((prev) => ({
                                                  ...prev,
                                                  [item.id]: e.target.value,
                                                }))
                                              }
                                              placeholder="MRP"
                                              title="The retail price printed on one unit. 3rd Schedule sales tax is charged on MRP x Qty."
                                            />
                                          </td>
                                        )}
                                        {needsRetail && (
                                          <td
                                            style={{
                                              ...styles.unifiedTd,
                                              textAlign: "right",
                                              fontWeight: 600,
                                              fontSize: "0.82rem",
                                              backgroundColor: colors.cautionTint,
                                            }}
                                          >
                                            {retailOf(item) > 0
                                              ? retailOf(item).toLocaleString(undefined, {
                                                  minimumFractionDigits: 2,
                                                })
                                              : "—"}
                                          </td>
                                        )}
                                        {glOn && (
                                          <td style={styles.unifiedTd}>
                                            <AccountSelect
                                              accounts={accounts}
                                              value={itemAccountIds[item.id] ?? null}
                                              onChange={(v) =>
                                                setItemAccountIds((p) => ({ ...p, [item.id]: v }))
                                              }
                                              side="income"
                                              disabled={!!itemNonInvIds[item.id]}
                                              placeholder={
                                                itemNonInvIds[item.id]
                                                  ? nonInvSaleAccountLabel(itemNonInvIds[item.id])
                                                  : defaultSaleAccountLabel
                                              }
                                              style={{
                                                ...styles.input,
                                                padding: "0.3rem 0.5rem",
                                                fontSize: "0.76rem",
                                              }}
                                            />
                                          </td>
                                        )}
                                        {!billsMode && (
                                          <td
                                            style={{
                                              ...styles.unifiedTd,
                                              backgroundColor: colors.surface,
                                              fontFamily: "monospace",
                                              fontSize: "0.78rem",
                                              color: itemHsCodes[item.id]
                                                ? colors.textPrimary
                                                : colors.textSecondary,
                                              fontStyle: itemHsCodes[item.id] ? "normal" : "italic",
                                            }}
                                            title="HS Code auto-fills from the picked Item Type"
                                          >
                                            {itemHsCodes[item.id] || "—"}
                                          </td>
                                        )}
                                        {!billsMode && (
                                          <td style={styles.unifiedTd}>
                                            {/* Scenario-locked Sale Type — every line on the bill must use
                                          the scenario's saleType (FBR rejects mixed-saletype bills
                                          with [0052]). When a scenario is picked we render this as a
                                          read-only display showing the locked value; when no scenario
                                          is picked (auto-detect mode) we fall back to the per-row
                                          select so legacy mixed-cart bills still work. The submit
                                          payload uses chosenScenario.saleType when set, see
                                          handleSubmit's items.map. */}
                                            {chosenScenario ? (
                                              <input
                                                type="text"
                                                readOnly
                                                value={chosenScenario.saleType}
                                                style={{
                                                  ...styles.input,
                                                  padding: "0.3rem 0.5rem",
                                                  fontSize: "0.78rem",
                                                  backgroundColor: colors.infoTint,
                                                  cursor: "not-allowed",
                                                }}
                                                title={`Locked by ${chosenScenario.code}`}
                                              />
                                            ) : (
                                              <select
                                                style={{
                                                  ...styles.input,
                                                  padding: "0.3rem 0.5rem",
                                                  fontSize: "0.78rem",
                                                }}
                                                value={itemSaleTypes[item.id] || ""}
                                                onChange={(e) =>
                                                  setItemSaleTypes((p) => ({
                                                    ...p,
                                                    [item.id]: e.target.value,
                                                  }))
                                                }
                                              >
                                                <option value="">— select —</option>
                                                <option>Goods at standard rate (default)</option>
                                                <option>Goods at Reduced Rate</option>
                                                <option>Goods at zero-rate</option>
                                                <option>Exempt goods</option>
                                                <option>3rd Schedule Goods</option>
                                                <option>Services</option>
                                                <option>Services (FED in ST Mode)</option>
                                                <option>Goods (FED in ST Mode)</option>
                                                <option>Steel Melting and re-rolling</option>
                                                <option>Toll Manufacturing</option>
                                                <option>Mobile Phones</option>
                                                <option>Petroleum Products</option>
                                                <option>Electric Vehicle</option>
                                                <option>Cement /Concrete Block</option>
                                                <option>Processing/Conversion of Goods</option>
                                                <option>Cotton Ginners</option>
                                                <option>Non-Adjustable Supplies</option>
                                              </select>
                                            )}
                                          </td>
                                        )}
                                      </tr>
                                    );
                                  })}
                                </tbody>
                              </table>
                            </div>
                            <p style={styles.fbrToggleHint}>
                              <b>*</b> Item Type (or a Non-Inventory item) and Unit Price are
                              required on every line.
                              {needsRetail &&
                                " For 3rd Schedule goods enter the MRP per unit too: sales tax is charged on MRP × Qty."}
                              HS Code &amp; Sale Type are optional — needed only when submitting to
                              FBR. They auto-fill when you pick an item.
                              {!canCreateItemType && (
                                <span style={{ marginLeft: 8 }}>
                                  ·{" "}
                                  <PermissionLackedHint
                                    inline
                                    perm="itemtypes.manage.create"
                                    what="add a new item type"
                                  />
                                </span>
                              )}
                            </p>
                          </div>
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
                          />
                        </div>
                      </BillStep>

                      {/* ── Step 6: Taxes & total ─────────────── */}
                      <BillStep
                        id={BILL_ANCHORS.taxes}
                        n={stepNo(6)}
                        title="Taxes & Total"
                        status="done"
                        summary={
                          <span>
                            Grand total <strong>{money(grandTotal)}</strong>
                          </span>
                        }
                        help={
                          outsideFbr
                            ? "Outside FBR: the tax rate is set at the top of the form, and no further tax is charged. Withholding and advance income tax (236G / 236H) work as on any invoice."
                            : "GST follows the scenario. Further tax is added for an unregistered buyer. Withholding is what the buyer deducts from your payment; advance income tax (236G / 236H) is collected on top of the bill."
                        }
                      >
                        <div style={styles.taxGrid}>
                          <div
                            style={{
                              flex: 1,
                              minWidth: 100,
                              display: outsideFbr ? "none" : undefined,
                            }}
                          >
                            {isReducedRateScenario(chosenScenario) ? (
                              <ScenarioRateField
                                companyId={companyId}
                                scenario={chosenScenario}
                                date={invoiceDate}
                                value={gstRate}
                                onChange={setGstRate}
                                inputStyle={styles.input}
                                labelStyle={styles.label}
                                tagStyle={styles.lockedTag}
                              />
                            ) : (
                              <>
                                <label style={{ ...styles.label, whiteSpace: "nowrap" }}>
                                  GST Rate (%)
                                  {chosenScenario && (
                                    <span
                                      style={styles.lockedTag}
                                      title={`Locked by ${chosenScenario.code}`}
                                    >
                                      🔒 locked
                                    </span>
                                  )}
                                </label>
                                <input
                                  type="number"
                                  style={{
                                    ...styles.input,
                                    backgroundColor: chosenScenario
                                      ? colors.infoTint
                                      : colors.inputBg,
                                    cursor: chosenScenario ? "not-allowed" : "text",
                                  }}
                                  value={gstRate}
                                  onChange={(e) => setGstRate(e.target.value)}
                                  readOnly={!!chosenScenario}
                                  title={
                                    chosenScenario
                                      ? `Locked by ${chosenScenario.code}. Switch scenario to change.`
                                      : ""
                                  }
                                  min={0}
                                  max={100}
                                  step={0.5}
                                />
                              </>
                            )}
                          </div>
                          <div style={{ flex: 1, minWidth: 140 }}>
                            <label style={styles.label}>Withholding Tax</label>
                            <select
                              style={styles.input}
                              value={whtMode}
                              onChange={(e) => setWhtMode(e.target.value)}
                              title="Income tax withheld on top of GST — reduces the balance due, not the invoice total"
                            >
                              <option value="none">None</option>
                              <option value="rate">Rate %</option>
                              <option value="amount">Fixed amount</option>
                            </select>
                          </div>
                          <div style={{ flex: 1, minWidth: 190 }}>
                            <label style={styles.label}>Advance Income Tax</label>
                            <select
                              style={styles.input}
                              value={advTaxKey}
                              onChange={(e) => setAdvTaxKey(e.target.value)}
                              title="Advance income tax collected from the buyer under s.236G / s.236H. Charged on the amount including sales tax and added to the total. Leave as None to charge nothing."
                            >
                              <option value="">None</option>
                              {ADVANCE_TAX_OPTIONS.map((o) => (
                                <option key={o.key} value={o.key}>
                                  {advanceTaxLabel(o)}
                                </option>
                              ))}
                            </select>
                          </div>
                          <div
                            style={{
                              flex: 1,
                              minWidth: 120,
                              display: outsideFbr ? "none" : undefined,
                            }}
                          >
                            <label style={styles.label}>Further Tax (%)</label>
                            <input
                              type="number"
                              min={0}
                              step={0.01}
                              style={styles.input}
                              value={furtherTaxRate}
                              onChange={(e) => setFurtherTaxRate(e.target.value)}
                              placeholder="0"
                              title="Further tax under s.3(1A), charged on the value excluding sales tax and ADDED to the grand total. 4% when the buyer is unregistered, none when registered; change it if this sale differs."
                            />
                          </div>
                          {whtMode === "rate" && (
                            <div style={{ flex: 1, minWidth: 120 }}>
                              <label style={styles.label}>WHT Rate (%)</label>
                              <input
                                type="number"
                                min={0}
                                step={0.01}
                                style={styles.input}
                                value={whtRate}
                                onChange={(e) => setWhtRate(e.target.value)}
                                placeholder="e.g. 5.5"
                              />
                            </div>
                          )}
                          {whtMode === "amount" && (
                            <div style={{ flex: 1, minWidth: 120 }}>
                              <label style={styles.label}>WHT Amount (Rs.)</label>
                              <input
                                type="number"
                                min={0}
                                step={0.01}
                                style={styles.input}
                                value={whtAmount}
                                onChange={(e) => setWhtAmount(e.target.value)}
                                placeholder="0.00"
                              />
                            </div>
                          )}
                        </div>
                        <BillTotals rows={totalsRows} />
                      </BillStep>
                    </>
                  )}

                {/* Attachments — staged client-side until the bill is created,
                    then flushed against the new id (see handleSubmit). Never
                    folded away: a staged file must still be mounted to upload. */}
                {showFiling && (
                  <ManualFilingStep
                    n={stepNo(7)}
                    value={manualFiling}
                    onChange={setManualFiling}
                    lines={filingLines}
                    trackStock={!!company?.inventoryTrackingEnabled}
                    disabled={saving}
                  />
                )}
                <BillStep
                  id={BILL_ANCHORS.attachments}
                  n={stepNo(showFiling ? 8 : 7)}
                  title="Attachments"
                  status="optional"
                  help="Optional: the customer's PO, the signed challan, anything to keep with this bill."
                >
                  <AttachmentManager
                    ref={attachmentRef}
                    companyId={companyId}
                    entityType="Invoice"
                    entityId={null}
                    mode="edit"
                  />
                </BillStep>
              </>
            )}
          </div>
          <div style={formStyles.footer}>
            <BillChecklist items={checklist} />
            <button
              type="button"
              style={{ ...formStyles.button, ...formStyles.cancel }}
              onClick={onClose}
            >
              Cancel
            </button>
            <button
              type="submit"
              style={{
                ...formStyles.button,
                ...formStyles.submit,
                opacity:
                  saving ||
                  !selectedClientId ||
                  selectedIds.length === 0 ||
                  !allLinesComplete ||
                  !billNumberOk ||
                  rateBlocked
                    ? 0.6
                    : 1,
                cursor: rateBlocked ? "not-allowed" : undefined,
              }}
              disabled={
                saving ||
                !selectedClientId ||
                selectedIds.length === 0 ||
                !allLinesComplete ||
                !billNumberOk ||
                rateBlocked
              }
              title={
                rateBlocked
                  ? "These goods came in at a different sales tax rate. Switch to the matching scenario, or write a reason in the red box."
                  : undefined
              }
            >
              {saving ? "Saving…" : "Save invoice"}
            </button>
          </div>
        </form>
      </div>

      {/* Inline Add Buyer modal — reuses the regular ClientForm. The
          single-company picker pins to the active company; multi-company
          picker auto-collapses since we pass companies=[]. */}
      {showAddClient && (
        <ClientForm
          client={null}
          companyId={companyId}
          companies={[]}
          fbrEnabled={company?.fbrEnabled !== false}
          onClose={() => setShowAddClient(false)}
          onSaved={(created) => onClientCreated(created)}
        />
      )}

      {/* Inline Add Item Type modal — shared ItemTypeForm used by every
          create / edit entry point (Item Types page, bill forms,
          invoice edit). Inherits the parent bill's scenario so Sale
          Type is locked and the HS-code typeahead filters by it. */}
      {showAddItemType && (
        <ItemTypeForm
          companyId={companyId}
          scenarioCode={chosenScenario?.code}
          scenarioSaleType={chosenScenario?.saleType}
          showGlMapping
          defaultDivisionId={divisionId || null}
          onClose={() => {
            setShowAddItemType(false);
            setPendingItemTypeRowId(null);
          }}
          onSaved={(created) => onItemTypeCreated(created)}
        />
      )}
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
  // The tax inputs sit above the totals they change.
  taxGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fit, minmax(min(170px, 100%), 1fr))",
    gap: "0.65rem",
    marginBottom: "0.85rem",
  },
  row: { display: "flex", gap: "1rem", marginBottom: "1rem", flexWrap: "wrap" },
  // Even, responsive field grid for the bill-detail fields — equal columns
  // that wrap cleanly (no lone last field stretching full width). Collapses to
  // one column on phones; alignItems:end keeps inputs aligned when a label
  // (e.g. "GST Rate (%) 🔒 locked") wraps to two lines.
  fieldGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fill, minmax(min(180px, 100%), 1fr))",
    gap: "0.75rem 1rem",
    marginBottom: "1rem",
    alignItems: "end",
  },
  label: {
    display: "block",
    marginBottom: "0.35rem",
    fontWeight: 600,
    fontSize: "0.85rem",
    color: colors.textSecondary,
  },
  input: {
    width: "100%",
    padding: "0.55rem 0.75rem",
    borderRadius: 8,
    border: `1px solid ${colors.inputBorder}`,
    fontSize: "0.9rem",
    backgroundColor: colors.inputBg,
    color: colors.textPrimary,
    outline: "none",
    boxSizing: "border-box",
  },
  select: {
    width: "100%",
    padding: "0.6rem 0.75rem",
    borderRadius: 8,
    border: `1px solid ${colors.inputBorder}`,
    fontSize: "0.9rem",
    backgroundColor: colors.inputBg,
    color: colors.textPrimary,
    outline: "none",
    cursor: "pointer",
  },
  errorAlert: {
    backgroundColor: colors.dangerLight,
    color: colors.danger,
    padding: "0.65rem 1rem",
    borderRadius: 8,
    marginBottom: "1rem",
    fontWeight: 500,
    border: `1px solid ${colors.danger}30`,
    fontSize: "0.85rem",
  },
  challanGrid: {
    display: "flex",
    flexDirection: "column",
    gap: "0.4rem",
    maxHeight: 200,
    overflowY: "auto",
  },
  challanCard: {
    display: "flex",
    alignItems: "center",
    padding: "0.5rem 0.75rem",
    borderRadius: 8,
    border: "2px solid",
    cursor: "pointer",
    transition: "all 0.2s",
    fontSize: "0.88rem",
  },
  selectAllBtn: {
    padding: "0.25rem 0.6rem",
    borderRadius: 6,
    border: `1px solid ${colors.inputBorder}`,
    backgroundColor: colors.white,
    fontSize: "0.75rem",
    fontWeight: 600,
    color: colors.blue,
    cursor: "pointer",
  },
  itemsTable: { display: "flex", flexDirection: "column", gap: "0.3rem", marginBottom: "1rem" },
  itemsHeader: {
    display: "flex",
    gap: "0.5rem",
    alignItems: "center",
    padding: "0.4rem 0.5rem",
    backgroundColor: colors.surface,
    borderRadius: 6,
    fontSize: "0.75rem",
    fontWeight: 700,
    color: colors.textSecondary,
    textTransform: "uppercase",
  },
  itemRow: {
    display: "flex",
    gap: "0.5rem",
    alignItems: "center",
    padding: "0.4rem 0.5rem",
    borderRadius: 6,
    border: `1px solid ${colors.cardBorder}`,
    backgroundColor: colors.mutedLight,
  },
  totalsBox: {
    display: "flex",
    flexDirection: "column",
    gap: "0.35rem",
    alignItems: "flex-end",
    padding: "1rem",
    backgroundColor: colors.inputBg,
    borderRadius: 8,
    border: `1px solid ${colors.cardBorder}`,
  },
  totalRow: {
    display: "flex",
    gap: "2rem",
    justifyContent: "flex-end",
    fontSize: "0.9rem",
    minWidth: 280,
  },
  poDateInfo: {
    display: "flex",
    alignItems: "center",
    gap: "0.5rem",
    marginTop: "0.5rem",
    padding: "0.5rem 0.75rem",
    borderRadius: 8,
    backgroundColor: colors.infoSoft,
    border: "1px solid #0d47a130",
    flexWrap: "wrap",
  },
  fbrToggleHint: { margin: "0.3rem 0 0", fontSize: "0.75rem", color: colors.textSecondary },
  optionalTag: {
    marginLeft: "0.3rem",
    padding: "0.05rem 0.35rem",
    borderRadius: 4,
    backgroundColor: colors.warnSoft,
    color: colors.warn,
    fontSize: "0.62rem",
    fontWeight: 800,
    letterSpacing: "0.03em",
    textTransform: "uppercase",
  },
  itemsHeaderBar: {
    display: "flex",
    justifyContent: "space-between",
    alignItems: "center",
    flexWrap: "wrap",
    gap: "0.5rem",
    marginBottom: "0.5rem",
  },
  hintRow: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.35rem",
    fontSize: "0.75rem",
    color: colors.textSecondary,
  },
  hintPill: {
    padding: "0.05rem 0.4rem",
    borderRadius: 4,
    backgroundColor: colors.infoSoft,
    color: colors.blue,
    fontSize: "0.65rem",
    fontWeight: 800,
    letterSpacing: "0.03em",
  },
  unifiedTableWrap: {
    width: "100%",
    overflowX: "auto",
    border: `1px solid ${colors.cardBorder}`,
    borderRadius: 8,
  },
  unifiedTable: { width: "100%", borderCollapse: "collapse", minWidth: 1000 },
  unifiedThead: { backgroundColor: colors.surface },
  unifiedTh: {
    padding: "0.5rem 0.45rem",
    textAlign: "left",
    fontSize: "0.7rem",
    fontWeight: 800,
    color: colors.textSecondary,
    textTransform: "uppercase",
    letterSpacing: "0.03em",
    borderBottom: `1px solid ${colors.cardBorder}`,
  },
  unifiedRow: { backgroundColor: colors.white },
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
  unifiedTd: {
    padding: "0.3rem 0.4rem",
    fontSize: "0.8rem",
    borderBottom: `1px solid ${colors.cardBorder}`,
    verticalAlign: "middle",
  },

  // Scenario-locked GST + Sale Type affordances (same look as StandaloneInvoiceForm).
  lockedTag: {
    marginLeft: "0.3rem",
    padding: "0.05rem 0.3rem",
    borderRadius: 4,
    backgroundColor: colors.tealSoft,
    color: colors.tealDark,
    fontSize: "0.62rem",
    fontWeight: 700,
    letterSpacing: "0.03em",
    textTransform: "uppercase",
    whiteSpace: "nowrap",
    display: "inline-block",
  },
  lockedSaleType: {
    display: "flex",
    flexWrap: "wrap",
    alignItems: "center",
    gap: "0.5rem",
    padding: "0.5rem 0.85rem",
    marginBottom: "0.6rem",
    borderRadius: 8,
    backgroundColor: colors.tealSoft,
    border: `1px solid ${colors.tealLine}`,
    color: colors.tealDark,
    fontSize: "0.82rem",
  },
  lockedSaleTypeIcon: { fontSize: "0.85rem" },
  lockedSaleTypeHint: { color: colors.tealDark, opacity: 0.8, fontSize: "0.75rem" },

  // ── Step labels + scenario picker grid (same as StandaloneInvoiceForm) ──
  stepLabel: {
    display: "flex",
    alignItems: "center",
    gap: "0.5rem",
    fontSize: "0.95rem",
    fontWeight: 700,
    color: colors.textPrimary,
    marginBottom: "0.4rem",
  },
  stepNum: {
    display: "inline-flex",
    alignItems: "center",
    justifyContent: "center",
    width: 22,
    height: 22,
    borderRadius: "50%",
    backgroundColor: colors.blue,
    color: colors.white,
    fontSize: "0.78rem",
    fontWeight: 800,
    flexShrink: 0,
  },
  stepHint: {
    margin: "0 0 0.6rem 30px",
    fontSize: "0.78rem",
    color: colors.textSecondary,
    lineHeight: 1.4,
  },
  // Collapsible Step 1 (FBR Scenario picker) — clickable header bar that
  // shows the auto-defaulted scenario summary and toggles the card grid.
  // Mirrors StandaloneInvoiceForm so the two creation flows feel identical.
  scenarioCollapseHeader: {
    display: "flex",
    alignItems: "center",
    gap: "0.6rem",
    width: "100%",
    padding: "0.6rem 0.85rem",
    borderRadius: 10,
    border: `1px solid ${colors.cardBorder}`,
    backgroundColor: colors.infoTint,
    cursor: "pointer",
    fontFamily: "inherit",
    textAlign: "left",
    boxShadow: "none",
    margin: 0,
  },
  scenarioCollapseTitle: {
    fontSize: "0.92rem",
    fontWeight: 700,
    color: colors.textPrimary,
    flexShrink: 0,
  },
  scenarioCollapseSummary: {
    display: "flex",
    alignItems: "center",
    gap: "0.4rem",
    flex: 1,
    fontSize: "0.82rem",
    color: colors.textPrimary,
    flexWrap: "wrap",
    minWidth: 0,
  },
  scenarioCollapseSummaryMuted: {
    flex: 1,
    fontSize: "0.82rem",
    color: colors.textSecondary,
    fontStyle: "italic",
  },
  scenarioCollapseMeta: {
    color: colors.textSecondary,
    fontSize: "0.78rem",
  },
  scenarioCollapseCode: {
    fontWeight: 700,
    color: colors.blue,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace",
  },
  scenarioCollapseChevron: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.2rem",
    color: colors.blue,
    fontWeight: 600,
    fontSize: "0.78rem",
    flexShrink: 0,
  },
  scenarioCollapseChevronLabel: {
    fontSize: "0.78rem",
    fontWeight: 600,
  },
  // The scenario was set from the goods' own records, not by the operator.
  scenarioAutoNote: {
    display: "flex",
    gap: "0.45rem",
    alignItems: "flex-start",
    margin: "0.45rem 0 0",
    padding: "0.5rem 0.75rem",
    border: `1px solid ${colors.blue}33`,
    background: colors.infoSoft,
    borderRadius: 8,
    fontSize: "0.8rem",
    lineHeight: 1.4,
    color: colors.textPrimary,
  },
  scenarioCollapseBody: {
    marginTop: "0.65rem",
    padding: "0.65rem 0.85rem",
    borderRadius: 10,
    border: `1px solid ${colors.cardBorder}`,
    backgroundColor: colors.white,
  },
  warnAlert: {
    display: "flex",
    alignItems: "center",
    gap: "0.5rem",
    padding: "0.65rem 0.85rem",
    borderRadius: 8,
    backgroundColor: colors.cautionSoft,
    border: `1px solid ${colors.warn}30`,
    color: colors.warn,
    fontSize: "0.85rem",
  },
  scenarioGrid: {
    display: "grid",
    gridTemplateColumns: "repeat(auto-fill, minmax(220px, 1fr))",
    gap: "0.6rem",
    marginTop: "0.25rem",
  },
  scenarioCard: {
    textAlign: "left",
    padding: "0.7rem 0.85rem",
    borderRadius: 10,
    border: "2px solid",
    cursor: "pointer",
    display: "flex",
    flexDirection: "column",
    gap: "0.3rem",
    transition: "all 0.15s",
    backgroundColor: colors.white,
    fontFamily: "inherit",
  },
  scenarioCardHeader: { display: "flex", justifyContent: "space-between", alignItems: "center" },
  scenarioCode: {
    fontWeight: 800,
    fontSize: "0.95rem",
    color: colors.blue,
    fontFamily: "monospace",
  },
  scenarioSaleType: {
    fontSize: "0.82rem",
    color: colors.textPrimary,
    fontWeight: 600,
    lineHeight: 1.25,
  },
  scenarioRate: { fontSize: "0.74rem", color: colors.textSecondary },
  scenarioBadges: { display: "flex", flexWrap: "wrap", gap: "0.25rem", marginTop: "0.15rem" },
  scenarioBadge: {
    fontSize: "0.65rem",
    padding: "0.1rem 0.4rem",
    borderRadius: 4,
    fontWeight: 700,
    letterSpacing: "0.02em",
  },
  badgeBlue: { backgroundColor: colors.infoSoft, color: colors.blue },
  badgeOrange: { backgroundColor: colors.warnSoft, color: colors.warn },
  badgePurple: { backgroundColor: colors.violetSoft, color: colors.violetInk },

  // ── Inline create buttons (next to Buyer dropdown + per-row Item Type) ──
  inlineRow: { display: "flex", gap: "0.5rem", alignItems: "stretch", flexWrap: "wrap" },
  inlineAddBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.3rem",
    padding: "0.45rem 0.75rem",
    borderRadius: 6,
    border: `1px solid ${colors.blue}`,
    backgroundColor: colors.white,
    color: colors.blue,
    fontSize: "0.8rem",
    fontWeight: 600,
    cursor: "pointer",
    whiteSpace: "nowrap",
  },
  tinyAddBtn: {
    display: "inline-flex",
    alignItems: "center",
    justifyContent: "center",
    padding: "0.25rem",
    borderRadius: 6,
    border: `1px solid ${colors.blue}`,
    backgroundColor: colors.white,
    color: colors.blue,
    cursor: "pointer",
    flexShrink: 0,
  },
  bulkClearBtn: {
    display: "inline-flex",
    alignItems: "center",
    gap: "0.3rem",
    padding: "0.35rem 0.7rem",
    borderRadius: 6,
    border: `1px solid ${colors.danger}`,
    backgroundColor: colors.white,
    color: colors.danger,
    fontSize: "0.78rem",
    fontWeight: 600,
    cursor: "pointer",
    whiteSpace: "nowrap",
    flexShrink: 0,
  },
};
