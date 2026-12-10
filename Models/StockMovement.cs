namespace MyApp.Api.Models
{
    /// <summary>
    /// Source/origin of a stock movement. Tells us which document caused
    /// the change so we can reverse it if the document is deleted, and so
    /// the operator can drill from the stock dashboard back to the bill /
    /// receipt that moved the inventory.
    /// </summary>
    public enum StockMovementSourceType
    {
        OpeningBalance = 0,
        PurchaseBill   = 1,
        Invoice        = 2,
        Adjustment     = 3,
        GoodsReceipt   = 4,
        // A supplier debit note returns goods to the supplier → stock OUT. Kept
        // as its own source so reverse/reconcile filters don't collide with a
        // PurchaseBill/Invoice of the same integer id.
        PurchaseDebitNote = 5,

        /// <summary>
        /// A correction to what the stock is WORTH, with no goods moving. The
        /// quantity was right and the value was not -- a mistyped opening
        /// figure, a write-down, an import that carried the wrong money.
        /// Its own source type so the movement feed can say "revaluation"
        /// rather than showing a quantity movement of zero.
        /// </summary>
        Revaluation = 6,

        /// <summary>
        /// Goods that came IN on a GD through the GD costing import's "New goods
        /// arrived" mode. SourceId is the <see cref="ImportConsignmentLine"/> id,
        /// and that line's StockMovementId points back here, which is what makes
        /// the FIFO walk open a GD pool for it (dated at the GD date) rather than
        /// folding the goods into the opening balance, where they read as
        /// "opening -- not traced to a GD" and a later restatement would absorb
        /// them. The consignment's own journal entry debits Inventory, so the
        /// monthly stock relief skips it like a purchase.
        /// </summary>
        ImportConsignment = 7,
    }

    public enum StockMovementDirection
    {
        In  = 1,
        Out = 2,
    }

    /// <summary>
    /// One immutable inventory event. The on-hand for an item at any moment
    /// is computed as: OpeningBalance + Σ In − Σ Out, scoped by Company and
    /// ItemType. We never UPDATE these rows — if the source document is
    /// edited we INSERT compensating rows so the audit trail stays intact.
    ///
    /// Inventory is opt-in per company via Company.InventoryTrackingEnabled.
    /// While the flag is off, no rows are written here.
    /// </summary>
    public class StockMovement
    {
        public int Id { get; set; }
        public int CompanyId { get; set; }

        /// <summary>
        /// Denormalized from the source document at record time (Invoice /
        /// PurchaseBill / GoodsReceipt DivisionId) so division-restricted
        /// on-hand and movement views don't need per-source joins. Null for
        /// company-level documents, opening balances, and adjustments —
        /// those stay visible to every company member (policy D1). NoAction
        /// FK; unlinked in app code by DivisionService.DeleteAsync. Existing
        /// rows backfilled once by STOCKMOVEMENT_DIVISION_BACKFILL_V1.
        /// </summary>
        public int? DivisionId { get; set; }

        public int ItemTypeId { get; set; }

        public StockMovementDirection Direction { get; set; }

        /// <summary>
        /// Always positive. Signed math is done at query time using
        /// Direction (+ for In, − for Out).
        ///
        /// 2026-05-12: promoted from int to decimal(18,4) to match
        /// InvoiceItem / DeliveryItem / PurchaseItem quantity precision.
        /// Pre-2026-05-12 sales of fractional UOMs (KG, Liter, Carat)
        /// were truncated at the boundary causing on-hand drift; this
        /// promotion makes stock track exactly what was billed.
        /// </summary>
        public decimal Quantity { get; set; }

        /// <summary>
        /// Cost per unit excluding tax, when the SOURCE knows one — a purchase
        /// bill line does, because that is what was paid. decimal(18,4) so a
        /// per-unit cost survives division by an awkward quantity.
        ///
        /// NULL means "value me at the running weighted average". That covers
        /// every outward movement (a sale removes stock at cost, never at the
        /// price it sold for) and stock adjustments, where no price exists at
        /// all. Leaving it null rather than guessing is what lets the sale and
        /// challan paths stay untouched.
        /// </summary>
        public decimal? UnitCostExcludingTax { get; set; }

        /// <summary>Sales tax rate for this movement as a PERCENTAGE, when the
        /// source knows one. Null falls back to the item's opening rate.</summary>
        public decimal? SalesTaxRate { get; set; }

        /// <summary>
        /// A SIGNED correction to the stock's value, applied without moving any
        /// quantity. Set only on a <see cref="StockMovementSourceType.Revaluation"/>
        /// row, whose <see cref="Quantity"/> is 0.
        ///
        /// This exists because value could otherwise only change when quantity
        /// changed: an operator who entered the right count against the wrong
        /// money had no way to fix it. A revaluation is an immutable row like
        /// every other movement, so the correction is auditable and the
        /// weighted-average walk stays the single source of valuation.
        /// </summary>
        public decimal? ValueAdjustmentExcludingTax { get; set; }

        /// <summary>
        /// Cost per unit at ACTUAL (landed) cost, excluding tax, when the
        /// SOURCE knows one — mirrors <see cref="UnitCostExcludingTax"/>
        /// exactly, one field per valuation pool (Helpers/StockValuation runs
        /// the two as parallel accumulators under identical rules).
        ///
        /// NULL means "value me at the running ACTUAL average", the same
        /// contract the selling pool already uses. That is what lets every
        /// write path that does not yet know an actual cost stay untouched,
        /// and an outward movement must never carry one: stock leaving always
        /// costs out at the running actual average, never at a stated figure
        /// — an outward movement is never valued at anything but cost.
        /// </summary>
        public decimal? ActualUnitCostExcludingTax { get; set; }

        /// <summary>
        /// A SIGNED correction to the stock's ACTUAL cost, applied without
        /// moving any quantity — mirrors <see cref="ValueAdjustmentExcludingTax"/>
        /// exactly, one field per pool. Set only on a
        /// <see cref="StockMovementSourceType.Revaluation"/> row (Quantity 0),
        /// which may carry either signed correction, both, or neither: the
        /// selling-value pool and the actual-cost pool are corrected
        /// independently of each other.
        /// </summary>
        public decimal? ActualValueAdjustmentExcludingTax { get; set; }

        /// <summary>
        /// The value (excluding tax) a hand <see cref="StockMovementSourceType.Adjustment"/>
        /// moved when it was SAVED, and keeps moving whatever is entered later
        /// (2026-12-10). Without it the walk re-costs the adjustment on every
        /// read, so a back-dated invoice typed afterwards changed what an
        /// earlier adjustment took out while the value correction saved with it
        /// stayed put (Pak Trade 8424.3000: a reversal worth 700,410 became
        /// 1,807,575). The quantity is still the movement's own. Null = walked
        /// at cost as before; every adjustment saved before this has null.
        /// </summary>
        public decimal? LockedValueExcludingTax { get; set; }

        /// <summary>Actual-cost mirror of <see cref="LockedValueExcludingTax"/>.</summary>
        public decimal? LockedActualValueExcludingTax { get; set; }

        public StockMovementSourceType SourceType { get; set; }

        /// <summary>
        /// Id of the document that triggered this movement. PurchaseBillId
        /// for purchases, InvoiceId for sales, GoodsReceiptId for
        /// receipts, OpeningStockBalanceId for opening, null for free
        /// adjustments.
        /// </summary>
        public int? SourceId { get; set; }

        /// <summary>
        /// Document date — used so on-hand-as-of-date queries make sense
        /// (e.g. opening stock for a financial year).
        /// </summary>
        public DateTime MovementDate { get; set; }

        public string? Notes { get; set; }

        /// <summary>
        /// True when this Adjustment / Revaluation CORRECTS an earlier figure
        /// (a mistyped opening value, an import that carried the wrong money,
        /// matching the client's stock sheet at onboarding) rather than
        /// recording goods lost, damaged or miscounted since.
        ///
        /// It decides where the monthly stock relief posts the value: a
        /// correction goes to the "Stock value corrections" equity account, a
        /// loss to the "Inventory adjustments" expense. Fixing a wrong starting
        /// figure is not the period's trading result; booking it there swung
        /// monthly profit by hundreds of thousands with no business event
        /// behind it (Sep–Oct 2026). Ignored on every other source type.
        /// </summary>
        public bool IsValuationCorrection { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Navigation
        public Company Company { get; set; } = null!;
        public Division? Division { get; set; }
        public ItemType ItemType { get; set; } = null!;
    }
}
