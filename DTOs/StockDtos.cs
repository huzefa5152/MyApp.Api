namespace MyApp.Api.DTOs
{
    /// <summary>
    /// One row on the Stock Dashboard: an item from the catalog with its
    /// current on-hand for the selected company and the most recent
    /// movement date. Drives the at-a-glance "what do we have?" view.
    /// </summary>
    public class StockOnHandRowDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string? HSCode { get; set; }
        public string? UOM { get; set; }

        /// <summary>Every customs declaration behind this item, oldest first —
        /// the dashboard's GD column and part of what its search matches.</summary>
        public List<string> GdNumbers { get; set; } = new();
        // 2026-05-12: promoted to decimal alongside StockMovement.Quantity
        // and OpeningStockBalance.Quantity so fractional UOMs (KG, Liter,
        // Carat) display without truncation.
        public decimal OnHand { get; set; }
        public decimal OpeningBalance { get; set; }
        public decimal TotalIn { get; set; }
        public decimal TotalOut { get; set; }
        public DateTime? LastMovementAt { get; set; }

        // ── Value, alongside the quantity ────────────────────────────────
        // The five figures the client's stock sheet is built from. Tax and the
        // inclusive total are DERIVED from the value and the rate, never stored
        // twice — the source sheet satisfies that identity on every row.

        /// <summary>What the stock on hand is worth, excluding sales tax.</summary>
        public decimal ValueExcludingTax { get; set; }

        /// <summary>Rate applying to this item, as a percentage (18, 25).</summary>
        public decimal SalesTaxRate { get; set; }

        /// <summary>ValueExcludingTax × SalesTaxRate / 100.</summary>
        public decimal SalesTax { get; set; }

        /// <summary>ValueExcludingTax + SalesTax.</summary>
        public decimal ValueIncludingTax { get; set; }

        /// <summary>Weighted-average cost of a single unit on hand.</summary>
        public decimal UnitCost { get; set; }

        /// <summary>
        /// What the OPENING quantity was worth, excluding sales tax -- the
        /// figure the operator entered (or the stock sheet imported) against
        /// the opening balance, not a re-derivation of it. Reported so the
        /// three quantity columns each have their money beside them.
        /// </summary>
        public decimal OpeningValueExcludingTax { get; set; }

        /// <summary>Value that came in, and went out, over the item's life.</summary>
        public decimal ValueIn { get; set; }
        public decimal ValueOut { get; set; }

        // ── Actual (landed) cost, alongside the selling value ────────────────
        // From the GD costing import's OpeningStockBalance.ActualCostExcludingTax,
        // walked by the SAME StockValuation pass as everything else on this row
        // — it DEPLETES as stock sells, exactly like ValueExcludingTax does,
        // never a static opening figure. Zero means not known (nothing imported
        // an actual cost for this item). NULL is a DIFFERENT thing: the caller
        // lacks stock.actualcost.view and StockController redacted these three
        // fields (plus StockMovementRowDto's own pair) before returning the row
        // — never confuse the two, which is exactly why zero was not reused for
        // "not permitted" (a redacted Margin would otherwise render as the
        // FULL selling value, reading like a 100% margin rather than a hidden
        // one).

        /// <summary>What the on-hand quantity actually cost, excluding tax.
        /// Null when the caller lacks <c>stock.actualcost.view</c>.</summary>
        public decimal? ActualCostExcludingTax { get; set; }

        /// <summary>
        /// What the OPENING quantity actually cost — the stored figure the GD
        /// costing import wrote, not a re-derivation, exactly as
        /// <see cref="OpeningValueExcludingTax"/> is for the selling pool.
        ///
        /// Reported so the cost of goods SOLD is answerable: nothing but the GD
        /// costing import puts an actual cost on an opening, and nothing but a
        /// hand adjustment puts one on a movement, so for an importer
        /// <c>opening − on-hand</c> IS what the goods that left actually cost.
        /// Zero means no costing has been imported for this item. Null means
        /// the caller lacks <c>stock.actualcost.view</c> — see above.
        /// </summary>
        public decimal? OpeningActualCostExcludingTax { get; set; }

        /// <summary>Weighted-average ACTUAL cost of a single unit on hand —
        /// the actual-cost pool's own <see cref="UnitCost"/>. Null when the
        /// caller lacks <c>stock.actualcost.view</c>.</summary>
        public decimal? ActualUnitCost { get; set; }

        /// <summary>Selling value less actual cost. Negative is a real state —
        /// stock whose selling value has fallen below what it cost — and must
        /// render as such, never clamped. Null (not a number) when
        /// <see cref="ActualCostExcludingTax"/> is null — a redacted cost must
        /// not produce a Margin that reads as "cost is zero".</summary>
        public decimal? Margin => ValueExcludingTax - ActualCostExcludingTax;

        /// <summary>
        /// Margin as a percentage of selling value, or NULL when there is no
        /// selling value to measure against, or when <see cref="Margin"/>
        /// itself is null (redacted) — the same rule
        /// <see cref="OpeningStockBalanceDto.MarginPercent"/> already applies,
        /// for the same reason: a row can carry a real actual cost with no
        /// selling value yet, and a MarginPercent of 0 would read as breakeven
        /// on a row that is entirely under water.
        /// </summary>
        public decimal? MarginPercent => Margin.HasValue && ValueExcludingTax > 0m
            ? Math.Round(Margin.Value * 100m / ValueExcludingTax, 2, MidpointRounding.AwayFromZero)
            : null;
    }

    /// <summary>
    /// One row on the Stock Movements page — a flat audit feed of every
    /// change to inventory. Filterable by item, source type, date range.
    /// </summary>
    public class StockMovementRowDto
    {
        public int Id { get; set; }
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string Direction { get; set; } = ""; // "In" / "Out"
        public decimal Quantity { get; set; }
        public string SourceType { get; set; } = ""; // PurchaseBill, Invoice, OpeningBalance, ...
        public int? SourceId { get; set; }
        // Human-facing document number for the source (InvoiceNumber /
        // PurchaseBillNumber / GoodsReceiptNumber). SourceId is the internal
        // row id and must NOT be shown to operators — resolve to this. Null
        // for sources without a number (Adjustment / OpeningBalance) or when
        // the source row was since deleted.
        public string? SourceDocNumber { get; set; }
        public DateTime MovementDate { get; set; }
        public string? Notes { get; set; }

        // ── Money, worked out by walking the item's whole history ─────────
        // A movement's cost is the weighted average standing when it happened,
        // so these cannot be read off the row — they come from
        // StockValuation's trace over every movement for that item.

        /// <summary>Cost of one unit, as this movement was valued.</summary>
        public decimal UnitCost { get; set; }

        /// <summary>Quantity × UnitCost — what the movement added to, or took
        /// out of, the stock's value.</summary>
        public decimal Value { get; set; }

        /// <summary>Quantity on hand immediately AFTER this movement.</summary>
        public decimal RunningQuantity { get; set; }

        /// <summary>Value on hand immediately after, excluding sales tax.</summary>
        public decimal RunningValue { get; set; }

        /// <summary>Actual (landed) cost of one unit, as this movement was
        /// valued by the actual-cost pool —
        /// <see cref="MyApp.Api.Helpers.StockValuation.Step"/>'s own figure,
        /// never recomputed. Null when the caller lacks
        /// <c>stock.actualcost.view</c> — see the note on
        /// <see cref="StockOnHandRowDto.ActualCostExcludingTax"/>.</summary>
        public decimal? ActualUnitCost { get; set; }

        /// <summary>Actual cost on hand immediately after this movement,
        /// excluding tax — the actual-cost pool's own running total. Null when
        /// the caller lacks <c>stock.actualcost.view</c>.</summary>
        public decimal? RunningActualValue { get; set; }

        /// <summary>Actual (landed) cost this movement added to, or took out
        /// of, the actual-cost pool -- Quantity x the walk's own unit figure,
        /// before that is rounded for display. Null when the caller lacks
        /// <c>stock.actualcost.view</c>.</summary>
        public decimal? ActualValue { get; set; }

        /// <summary>FIFO by GD only (empty otherwise): which GDs this movement
        /// took its stock from -- or, for a return, went back into.</summary>
        public List<StockMovementAllocationDto> Allocations { get; set; } = new();
    }

    /// <summary>One slice of a movement under FIFO by GD.</summary>
    public class StockMovementAllocationDto
    {
        /// <summary>The GD number, or null for a pool that is not a GD
        /// (untraced opening, other inward stock, a shortfall).</summary>
        public string? GdNumber { get; set; }
        /// <summary>What to call the slice on screen.</summary>
        public string Label { get; set; } = "";
        public DateTime? GdDate { get; set; }
        public bool Claimed { get; set; }
        public decimal Quantity { get; set; }
        public decimal ValueExcludingTax { get; set; }
    }

    public class OpeningStockBalanceDto
    {
        public int? Id { get; set; }
        public int CompanyId { get; set; }
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public decimal Quantity { get; set; }

        /// <summary>Value of that quantity excluding sales tax.</summary>
        public decimal ValueExcludingTax { get; set; }

        /// <summary>Rate as a percentage (18, 25) — matches Invoice.GSTRate.</summary>
        public decimal SalesTaxRate { get; set; }

        /// <summary>Derived, never stored: value × rate / 100.</summary>
        public decimal SalesTax => Math.Round(ValueExcludingTax * SalesTaxRate / 100m, 2, MidpointRounding.AwayFromZero);

        /// <summary>Derived: value + tax.</summary>
        public decimal ValueIncludingTax => ValueExcludingTax + SalesTax;

        /// <summary>What the opening quantity cost, excluding sales tax.
        /// Zero means not known.</summary>
        public decimal ActualCostExcludingTax { get; set; }

        /// <summary>Selling value less actual cost. Negative is a real state —
        /// stock whose selling value has fallen below what it cost — and must
        /// render as such, never clamped.</summary>
        public decimal Margin => ValueExcludingTax - ActualCostExcludingTax;

        /// <summary>
        /// Margin as a percentage of selling value, or NULL when there is no selling
        /// value to measure against.
        ///
        /// Null rather than zero on purpose. A row can carry a real actual cost with
        /// no selling value yet — a GD import sets the cost, and nobody has priced the
        /// item. Margin reports the full negative in that case, and a MarginPercent of
        /// 0 would contradict it, reading as breakeven on a row that is entirely
        /// under water. Null lets the caller render "—" instead of a number that is
        /// not true.
        /// </summary>
        public decimal? MarginPercent => ValueExcludingTax > 0m
            ? Math.Round(Margin * 100m / ValueExcludingTax, 2, MidpointRounding.AwayFromZero)
            : null;
        public DateTime AsOfDate { get; set; }
        public string? Notes { get; set; }
    }

    public class UpsertOpeningBalanceDto
    {
        public int CompanyId { get; set; }
        public int ItemTypeId { get; set; }
        public decimal Quantity { get; set; }

        /// <summary>Value of that quantity excluding sales tax. Optional —
        /// 0 keeps the pre-valuation behaviour of a quantity-only opening.</summary>
        public decimal ValueExcludingTax { get; set; }

        /// <summary>Rate as a percentage (18, 25).</summary>
        public decimal SalesTaxRate { get; set; }

        /// <summary>
        /// What the quantity cost, excluding sales tax.
        ///
        /// NULLABLE, and null means "the caller did not mention it" — the row
        /// keeps the cost it had. Only a supplied value sets it, and 0 clears
        /// it. Same distinction UpdateInvoiceDto.AdvanceTaxSection draws, for
        /// the same reason: the sheet importer, the UI and any API client all
        /// post here, and a caller editing only the quantity must not silently
        /// erase a cost that took an import to establish.
        ///
        /// ValueExcludingTax deliberately keeps its non-nullable overwrite
        /// behaviour — changing that would alter how every current caller
        /// behaves.
        /// </summary>
        public decimal? ActualCostExcludingTax { get; set; }

        public DateTime AsOfDate { get; set; }
        public string? Notes { get; set; }
    }

    /// <summary>How an adjustment states itself.</summary>
    public static class StockAdjustmentModes
    {
        /// <summary>The operator gives the CHANGE: "+10", "-3".</summary>
        public const string Delta = "delta";

        /// <summary>
        /// The operator gives the TRUTH: "it is actually 109 units worth
        /// 80,000". The server works out the change from where the item
        /// currently stands. This is the default, because someone fixing a
        /// mistake knows the right answer, not the size of their error.
        /// </summary>
        public const string Set = "set";
    }

    /// <summary>
    /// What one item's stock is worth, so a bill line can be priced from it.
    ///
    /// The unit price is the stock's WEIGHTED-AVERAGE cost — the same figure
    /// the stock dashboard shows and the same walk that values every movement
    /// (Helpers/StockValuation). Nothing here is a second valuation.
    /// </summary>
    public class StockLinePricingDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string? Uom { get; set; }

        /// <summary>Quantity on hand.</summary>
        public decimal AvailableQuantity { get; set; }

        /// <summary>What that quantity is worth, excluding sales tax.</summary>
        public decimal AvailableValueExcludingTax { get; set; }

        /// <summary>
        /// Value / quantity — the price a line is derived at. Zero when there
        /// is no stock or no value to divide, in which case
        /// <see cref="CanPrice"/> is false and the operator types the figures
        /// themselves.
        /// </summary>
        public decimal UnitCost { get; set; }

        /// <summary>Rate on the stock, as a percentage.</summary>
        public decimal SalesTaxRate { get; set; }

        /// <summary>
        /// False when a unit price cannot be worked out: nothing on hand, or
        /// stock carrying no value. Saying so beats returning a zero the form
        /// would divide by.
        /// </summary>
        public bool CanPrice { get; set; }

        /// <summary>Why pricing is unavailable, for the form to show.</summary>
        public string? Note { get; set; }

        /// <summary>
        /// FIFO by GD only (null otherwise): the GD pools the next sale would
        /// drain, in order. A line amount is walked through them -- the first
        /// GD's units at its cost, then the next GD's -- so the quantity it buys
        /// reflects the GDs it will actually consume. <see cref="UnitCost"/>
        /// is then the first tier's cost.
        /// </summary>
        public List<StockPriceTierDto>? Tiers { get; set; }

        /// <summary>The different products the item holds now (one name per
        /// product, ProductNameMatch), when there is more than one: a sale
        /// takes whichever product's GD comes first.</summary>
        public List<string>? Products { get; set; }
    }

    /// <summary>Whether an invoice line's description fits the item it is on.
    /// <see cref="BetterItemTypeId"/> names the item whose goods it reads like
    /// instead, when there is one.</summary>
    public class InvoiceLineGoodsDto
    {
        public bool FitsItem { get; set; }
        public int? BetterItemTypeId { get; set; }
        public string? BetterItemTypeName { get; set; }
        public string? BetterHsCode { get; set; }
        public string? MatchedProduct { get; set; }
    }

    /// <summary>Restate items to a stock sheet's GD lines under FIFO by GD
    /// (CLAUDE.md 5b-17). <c>Commit</c> false = preview only, nothing written.</summary>
    public class FifoRestatementRequestDto
    {
        public string? SourceFile { get; set; }
        /// <summary>The day the sheet describes; the restatement is dated on it
        /// and quantities are checked as they stood that day. Null = today.</summary>
        public DateTime? AsOf { get; set; }
        public bool Commit { get; set; }
        public List<FifoRestatementLineDto> Lines { get; set; } = new();
    }

    public class FifoRestatementLineDto
    {
        public int ItemTypeId { get; set; }
        public string GdNumber { get; set; } = "";
        public DateTime? GdDate { get; set; }
        public DateTime? ClaimMonth { get; set; }
        public int SourceRow { get; set; }
        public string? Description { get; set; }
        public decimal Quantity { get; set; }
        public decimal ValueExcludingTax { get; set; }
        /// <summary>Percent, e.g. 18.</summary>
        public decimal SalesTaxRate { get; set; }
    }

    public class FifoRestatementItemDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string? HsCode { get; set; }
        public int LineCount { get; set; }
        public decimal OnHand { get; set; }
        public decimal SheetQuantity { get; set; }
        public decimal FifoValue { get; set; }
        public decimal WeightedAverageValue { get; set; }
        public decimal SheetValue { get; set; }
        public decimal LandedValue { get; set; }
        /// <summary>Why this item cannot be restated; null = fine.</summary>
        public string? Error { get; set; }
    }

    /// <summary>An item whose latest stock-sheet match is missing a GD that was
    /// entered after it but dated on or before it (Helpers.BackdatedGdRestatement).</summary>
    public class BackdatedGdItemDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public DateTime MatchedOn { get; set; }
        /// <summary>The anchor is a value correction, not a stock-sheet match.</summary>
        public bool AfterValueCorrection { get; set; }
        public List<BackdatedGdLineDto> Lines { get; set; } = new();
    }

    public class BackdatedGdLineDto
    {
        public string GdNumber { get; set; } = "";
        public DateTime GdDate { get; set; }
        public decimal Quantity { get; set; }
        public decimal ValueExcludingTax { get; set; }
    }

    public class BackdatedGdRestateRequestDto
    {
        /// <summary>False = preview only (writes nothing).</summary>
        public bool Commit { get; set; }
    }

    public class BackdatedGdRestateResultDto
    {
        public bool Committed { get; set; }
        public bool CanCommit { get; set; }
        public List<FifoRestatementItemDto> Items { get; set; } = new();
        /// <summary>The listed items' value now, and after the update.</summary>
        public decimal ValueBefore { get; set; }
        public decimal ValueAfter { get; set; }
        public List<string> Messages { get; set; } = new();
    }

    public class FifoRestatementResultDto
    {
        public bool Committed { get; set; }
        public bool CanCommit { get; set; }
        public List<FifoRestatementItemDto> Items { get; set; } = new();
        /// <summary>Items holding stock that the sheet does not list -- left as they are.</summary>
        public List<FifoRestatementItemDto> NotInSheet { get; set; } = new();
        public decimal FifoValueBefore { get; set; }
        public decimal SheetValue { get; set; }
    }

    public class StockPriceTierDto
    {
        public string? GdNumber { get; set; }
        public bool Claimed { get; set; }
        public decimal Quantity { get; set; }
        public decimal ValueExcludingTax { get; set; }
        public decimal UnitCost { get; set; }
        /// <summary>The product name on the pool's GD line or lot.</summary>
        public string? Description { get; set; }
    }

    public class CreateStockAdjustmentDto
    {
        public int CompanyId { get; set; }
        public int ItemTypeId { get; set; }

        /// <summary>One of <see cref="StockAdjustmentModes"/>. Defaults to
        /// <c>delta</c> so existing callers are unaffected.</summary>
        public string? Mode { get; set; }

        /// <summary>Signed quantity — positive = adjust up, negative = down.
        /// Used in <c>delta</c> mode.</summary>
        public decimal Delta { get; set; }

        /// <summary>
        /// Signed money correction, applied WITHOUT moving any quantity, in
        /// <c>delta</c> mode. This is what makes a wrong value fixable at all:
        /// before it, value could only change when quantity changed, so an
        /// operator who had counted right and valued wrong had nowhere to go.
        /// </summary>
        public decimal? ValueDelta { get; set; }

        /// <summary>In <c>set</c> mode: what the on-hand quantity really is.</summary>
        public decimal? TargetQuantity { get; set; }

        /// <summary>In <c>set</c> mode: what that quantity is really worth,
        /// excluding sales tax.</summary>
        public decimal? TargetValueExcludingTax { get; set; }

        /// <summary>
        /// In <c>set</c> mode: what that quantity actually COST, excluding
        /// sales tax — the actual-cost pool's own <see cref="TargetValueExcludingTax"/>.
        /// Null means the caller did not mention actual cost, so it is left
        /// exactly where it stands (mirrors that field's own null contract).
        /// </summary>
        public decimal? TargetActualCostExcludingTax { get; set; }
        public DateTime MovementDate { get; set; }
        public string? Notes { get; set; }
        /// <summary>The operator has seen that this value change is dated in a later
        /// month than the item's last stock-sheet match, and means that month.
        /// Without it such a change is refused (AY, 4 Dec 2026: an October
        /// correction dated December left October short).</summary>
        public bool ConfirmAfterStockSheet { get; set; }

        /// <summary>
        /// True = this corrects an earlier figure (wrong opening or imported
        /// value, onboarding count), posted to the "Stock value corrections"
        /// equity account. False (default) = a loss of the period — breakage,
        /// shrinkage, count difference — posted to the "Inventory adjustments"
        /// expense. See <see cref="Models.StockMovement.IsValuationCorrection"/>.
        /// </summary>
        public bool IsValuationCorrection { get; set; }

        /// <summary>
        /// What one unit is worth on an adjustment UP, excluding sales tax.
        /// Optional: left null, the stock coming in is valued at the average
        /// already on hand, which is right for a count correction and wrong
        /// only when the operator knows the goods cost something else.
        /// Ignored on an adjustment DOWN — stock leaving is always costed at
        /// the running average.
        /// </summary>
        public decimal? UnitCostExcludingTax { get; set; }

        /// <summary>
        /// What one unit actually COST on an adjustment UP, excluding sales
        /// tax — the actual-cost pool's own <see cref="UnitCostExcludingTax"/>,
        /// under the identical contract: null values the stock coming in at
        /// the actual-cost average already on hand, and it is ignored on an
        /// adjustment DOWN, since stock leaving is always costed at the
        /// running ACTUAL average, never a stated figure.
        /// </summary>
        public decimal? ActualUnitCostExcludingTax { get; set; }

        /// <summary>
        /// Signed ACTUAL-cost correction, applied WITHOUT moving any
        /// quantity, in <c>delta</c> mode — the actual-cost pool's own
        /// <see cref="ValueDelta"/>. This is what makes a wrong landed cost
        /// fixable on its own, the same way <see cref="ValueDelta"/> already
        /// makes a wrong selling value fixable without moving goods.
        /// </summary>
        public decimal? ActualValueDelta { get; set; }

        /// <summary>Rate as a percentage (18, 25). Only read alongside a
        /// stated unit cost.</summary>
        public decimal? SalesTaxRate { get; set; }
    }

    /// <summary>
    /// Month watch (2026-12-11): what in a month will make the books differ from
    /// the consultant's stock sheet, found as it happens rather than at month
    /// end. Each list is one known cause of a past mismatch.
    /// </summary>
    public class StockMonthWatchDto
    {
        public DateTime MonthStart { get; set; }
        public DateTime MonthEnd { get; set; }
        /// <summary>The latest stock-sheet match dated on or before the month's
        /// end; null when the company has never matched one.</summary>
        public StockMonthWatchMatchDto? LastMatch { get; set; }
        /// <summary>Dated on or before the last match, typed after it: each one
        /// moves a month that was equal to the sheet.</summary>
        public List<StockMonthWatchEntryDto> EnteredAfterMatch { get; set; } = new();
        public List<StockMonthWatchEntryDto> HandAdjustments { get; set; } = new();
        public List<StockMonthWatchLineDto> WrongItemLines { get; set; } = new();
        public List<StockBillCostCheckRowDto> CostGapLines { get; set; } = new();
        public List<StockMonthWatchItemDto> BelowZero { get; set; } = new();
        /// <summary>Sum of every list above; 0 means nothing known can make this
        /// month differ from a sheet built the same way.</summary>
        public int IssueCount { get; set; }
        public List<string> Notes { get; set; } = new();
    }

    public class StockMonthWatchMatchDto
    {
        public DateTime Date { get; set; }
        public DateTime EnteredAt { get; set; }
        public string? SourceFile { get; set; }
    }

    public class StockMonthWatchEntryDto
    {
        public int MovementId { get; set; }
        public DateTime MovementDate { get; set; }
        public DateTime EnteredAt { get; set; }
        /// <summary>Invoice, GD arrival, Adjustment, Value correction, ...</summary>
        public string Kind { get; set; } = "";
        /// <summary>Invoice number or GD number, when there is one.</summary>
        public string? Reference { get; set; }
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        /// <summary>Signed: in positive, out negative.</summary>
        public decimal Quantity { get; set; }
        public decimal ValueChangeExcludingTax { get; set; }
        public string? Notes { get; set; }
    }

    public class StockMonthWatchLineDto
    {
        public int InvoiceId { get; set; }
        public int InvoiceNumber { get; set; }
        public DateTime Date { get; set; }
        public string Description { get; set; } = "";
        public decimal Amount { get; set; }
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public int BetterItemTypeId { get; set; }
        public string BetterItemTypeName { get; set; } = "";
        public string? BetterHsCode { get; set; }
    }

    public class StockMonthWatchItemDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string? HsCode { get; set; }
        public decimal Quantity { get; set; }
        public decimal ValueExcludingTax { get; set; }
    }

    /// <summary>Invoice amounts beside the stock cost they took out, for a period.</summary>
    public class StockBillCostCheckDto
    {
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        /// <summary>Lines whose gap is smaller than this are counted in the totals but not listed.</summary>
        public decimal MinGap { get; set; }
        public int InvoiceCount { get; set; }
        /// <summary>Every stock-moving invoice line in the period, at its invoice amount.</summary>
        public decimal BilledExcludingTax { get; set; }
        /// <summary>The same lines at the FIFO cost that left stock.</summary>
        public decimal StockCostOut { get; set; }
        /// <summary>StockCostOut - BilledExcludingTax: how far the stock value sits below a sheet that deducts invoice amounts.</summary>
        public decimal Gap { get; set; }
        public int LinesOverGap { get; set; }
        public bool Truncated { get; set; }
        public List<StockBillCostCheckRowDto> Rows { get; set; } = new();
    }

    public class StockBillCostCheckRowDto
    {
        public int InvoiceId { get; set; }
        public int InvoiceNumber { get; set; }
        public DateTime Date { get; set; }
        public bool IsDebitNote { get; set; }
        public int ItemTypeId { get; set; }
        public string ItemName { get; set; } = "";
        public string? HsCode { get; set; }
        public string? Uom { get; set; }
        /// <summary>The quantity printed on the invoice.</summary>
        public decimal BilledQuantity { get; set; }
        /// <summary>The quantity that left stock.</summary>
        public decimal StockQuantity { get; set; }
        public decimal BilledAmount { get; set; }
        public decimal StockCost { get; set; }
        /// <summary>StockCost - BilledAmount.</summary>
        public decimal Gap { get; set; }
        public string Note { get; set; } = "";
    }

    /// <summary>One source row behind the stock position. Quantities here are
    /// source contributions, not remaining quantities after later sales.</summary>
    public class StockGdDetailDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string? HsCode { get; set; }
        public string Source { get; set; } = "";
        public string GdNumber { get; set; } = "";
        public DateTime? GdDate { get; set; }
        public DateTime? ClaimMonth { get; set; }

        /// <summary>The line behind this row — an opening-sheet line
        /// (<see cref="LotId"/>) or a GD-import line
        /// (<see cref="ConsignmentLineId"/>). Its claim month is edited per line.</summary>
        public int? LotId { get; set; }
        public int? ConsignmentLineId { get; set; }
        /// <summary>A line of the item's latest stock-sheet restatement (FIFO by GD).</summary>
        public int? RestatementLineId { get; set; }
        public int SourceRow { get; set; }
        public string? Description { get; set; }
        public decimal? Quantity { get; set; }
        public decimal? ValueExcludingTax { get; set; }
        public decimal? SalesTaxRate { get; set; }

        /// <summary>FIFO by GD only (null otherwise): what sales have taken
        /// from this line and what it still holds.</summary>
        public decimal? ConsumedQuantity { get; set; }
        public decimal? ConsumedValueExcludingTax { get; set; }
        public decimal? RemainingQuantity { get; set; }
        public decimal? RemainingValueExcludingTax { get; set; }

        /// <summary>FIFO by GD only: the landed cost this line brought in.
        /// Null otherwise, and when the caller lacks <c>stock.actualcost.view</c>.</summary>
        public decimal? ActualCostExcludingTax { get; set; }
    }

    /// <summary>Exactly one of the two ids.</summary>
    public class SetLineClaimMonthDto
    {
        public int? LotId { get; set; }
        public int? ConsignmentLineId { get; set; }
        public DateTime? ClaimMonth { get; set; }
    }

    public class SetGdClaimMonthDto
    {
        public string GdNumber { get; set; } = "";
        public DateTime? ClaimMonth { get; set; }
    }

    /// <summary>
    /// One item on the stock export — one ROW of the customs-lot stock sheet:
    /// the on-hand figures the dashboard shows, plus the customs declaration
    /// they arrived on where the item names exactly one.
    ///
    /// No movement history: the exported sheet is the client's own layout,
    /// which has one row per item and nowhere to nest a drill-down. Movement
    /// detail lives on the Stock Movements page.
    /// </summary>
    public class StockExportItemDto
    {
        public StockOnHandRowDto Summary { get; set; } = new();

        /// <summary>
        /// Customs declaration reference for this item, and its date — the
        /// stock sheet's "GDs No" and "GD Date".
        ///
        /// An item held across several GDs lists them all, comma-separated, so
        /// no row of the sheet is left without its declarations (operators
        /// read a blank GD cell as "no GD", 2026-09-27). Naming only the first
        /// would attribute the whole position to one declaration. Blank now
        /// means only what it says: an item with no GD source at all.
        /// </summary>
        public string? LotRef { get; set; }
        public DateTime? LotDate { get; set; }
        public DateTime? ClaimMonth { get; set; }

        /// <summary>Set instead of <see cref="LotDate"/> / <see cref="ClaimMonth"/>
        /// when the item holds more than one GD: every date / claim month, in
        /// the same order as the GD numbers in <see cref="LotRef"/>.</summary>
        public string? LotDatesText { get; set; }
        public string? ClaimMonthsText { get; set; }

        /// <summary>One entry per GD when the item holds more than one — the
        /// breakdown rows written under the item on the stock sheet. Empty for
        /// a single-GD item, whose own row already is its breakdown.</summary>
        public List<StockExportGdLineDto> GdBreakdown { get; set; } = new();
    }

    /// <summary>What one GD contributed to an item: its source quantity and
    /// value as the sheet / GD import recorded them. Not what is LEFT of that
    /// GD — sales are not allocated to a declaration.</summary>
    public class StockExportGdLineDto
    {
        public string GdNumber { get; set; } = "";
        public DateTime? GdDate { get; set; }
        public string? ClaimText { get; set; }
        public string? Description { get; set; }
        public decimal Quantity { get; set; }
        public decimal ValueExcludingTax { get; set; }
        public decimal? SalesTaxRate { get; set; }

        /// <summary>What sales have taken from this GD, and what it still
        /// holds -- filled only for a company on FIFO by GD, where a sale IS
        /// allocated to a declaration. Null for a weighted-average company,
        /// whose sheet leaves these blank rather than invent a split.</summary>
        public decimal? ConsumedQuantity { get; set; }
        public decimal? ConsumedValueExcludingTax { get; set; }
        public decimal? BalanceQuantity { get; set; }
        public decimal? BalanceValueExcludingTax { get; set; }
    }

    /// <summary>Everything the stock workbook needs, resolved server-side.</summary>
    public class StockExportDto
    {
        public string CompanyName { get; set; } = "";
        public string Title { get; set; } = "Stock Valuation Report";
        public DateTime GeneratedAt { get; set; }

        /// <summary>Provenance line: what shaped this export (search, scope).</summary>
        public List<string> FiltersApplied { get; set; } = new();

        public List<StockExportItemDto> Items { get; set; } = new();
        public List<StockGdDetailDto> GdDetails { get; set; } = new();
    }

    /// <summary>
    /// The month-by-month stock sheet the importer clients keep: one row per
    /// GD line (GD x product), Opening = the line's position when the month
    /// began (plus what arrived during it), Consumed = what that month's
    /// outward movements took from it, Balance = its position when the month
    /// ended. Only a FIFO-by-GD company has GD lines to report.
    /// </summary>
    public class StockMonthlyExportDto
    {
        public string CompanyName { get; set; } = "";
        /// <summary>First day of the reported month.</summary>
        public DateTime Month { get; set; }
        public DateTime GeneratedAt { get; set; }
        public List<string> FiltersApplied { get; set; } = new();
        public List<StockMonthlyLineDto> Lines { get; set; } = new();
        /// <summary>Lines dated after the month that the export left out, and
        /// their value -- stated so the totals can be reconciled.</summary>
        public int LaterLinesOmitted { get; set; }
        public decimal LaterLinesValue { get; set; }
        /// <summary>A stock-sheet restatement fell inside the month, so some
        /// lines' Balance is not Opening minus Consumed.</summary>
        public bool RestatedInMonth { get; set; }
    }

    public class StockMonthlyLineDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public DateTime? ClaimMonth { get; set; }
        public string? GdNumber { get; set; }
        public DateTime? GdDate { get; set; }
        /// <summary>The product as the GD line names it, else the item.</summary>
        public string Description { get; set; } = "";
        public string? HsCode { get; set; }
        public string? Unit { get; set; }
        /// <summary>Percent, e.g. 18.</summary>
        public decimal SalesTaxRate { get; set; }

        public decimal OpeningQuantity { get; set; }
        public decimal OpeningValueExcludingTax { get; set; }
        public decimal ConsumedQuantity { get; set; }
        public decimal ConsumedValueExcludingTax { get; set; }
        public decimal BalanceQuantity { get; set; }
        public decimal BalanceValueExcludingTax { get; set; }

        /// <summary>The part of Opening that ARRIVED during the month (a GD
        /// arrival, a purchase, other stock in). The client's sheet folds it into
        /// Opening; Annex-H1 reports it as "purchased / imported".</summary>
        public decimal ReceivedQuantity { get; set; }
        public decimal ReceivedValueExcludingTax { get; set; }

        /// <summary>What went out on SALES (invoices, net of sale returns) --
        /// Annex-H1's supplies. Consumed carries the same figure.</summary>
        public decimal SoldQuantity { get; set; }
        public decimal SoldValueExcludingTax { get; set; }

        /// <summary>Opening - Consumed - Balance: stock adjustments, revaluations
        /// and restatements, out positive -- Annex-H1's "Other" sign.</summary>
        public decimal OtherQuantity { get; set; }
        public decimal OtherValueExcludingTax { get; set; }

        /// <summary>Landed cost held at the start / end of the month. Null when
        /// the line has none or the caller lacks stock.actualcost.view.</summary>
        public decimal? OpeningActualCostExcludingTax { get; set; }
        public decimal? BalanceActualCostExcludingTax { get; set; }
    }

    /// <summary>One row of the client's stock sheet, as the opening-stock
    /// layout reader returns it (its balance block), plus the operator's pick
    /// when the row could not be matched to an item on its own.</summary>
    public class StockReconcileSheetRowDto
    {
        public int SourceRow { get; set; }
        public string ItemNameOnSheet { get; set; } = "";
        public string? HsCode { get; set; }
        public string? LotRef { get; set; }
        public DateTime? LotDate { get; set; }
        public DateTime? ClaimMonth { get; set; }
        public string? Unit { get; set; }
        public decimal BalanceQuantity { get; set; }
        public decimal BalanceValueExcludingTax { get; set; }
        /// <summary>Percent, e.g. 18.</summary>
        public decimal BalanceSalesTaxRate { get; set; }
        /// <summary>The operator's item for a row the planner could not place;
        /// -1 = leave the row out.</summary>
        public int? ChosenItemTypeId { get; set; }
    }

    /// <summary>Reconcile to my stock sheet: the sheet's rows, the date the sheet
    /// describes, and (on Apply) which items take the sheet's QUANTITY.</summary>
    public class StockReconcileRequestDto
    {
        /// <summary>The day the sheet describes (its month end). Quantity
        /// adjustments are dated here.</summary>
        public DateTime AsOf { get; set; }
        public string? SourceFile { get; set; }
        public List<StockReconcileSheetRowDto> Rows { get; set; } = new();
        /// <summary>Apply only: items whose quantity is corrected to the
        /// sheet's. Null on a plan request = use the proposal.</summary>
        public List<int>? UseSheetQuantityItemTypeIds { get; set; }
        /// <summary>Apply only: true when the sheet's quantities CORRECT the
        /// books (onboarding, a wrong earlier count) rather than record goods
        /// lost since — decides equity vs expense for those adjustments. The
        /// GD-line restatement is always a correction.</summary>
        public bool QuantityDifferencesAreCorrections { get; set; }
        /// <summary>A stock COUNT taken on a day inside a month. Without it the
        /// date must be a month end: a stock sheet describes one, and a month's
        /// sheet dated later turns that month's documents into "late" ones (AY,
        /// Sep 2026 sheet dated 18 Oct).</summary>
        public bool IsStockCount { get; set; }
        /// <summary>Apply only: the operator has checked the rows whose value per
        /// unit differs from the GD the books recorded, and the SHEET is right
        /// (AY, Oct 2026: a draft sheet valued a GD at a fraction of the
        /// recorded GD, and reconciling to it wrote the GD down).</summary>
        public bool AcceptGdValueDifferences { get; set; }
        /// <summary>Apply only: the month was already reconciled to another
        /// sheet, and this one replaces it for every item it lists.</summary>
        public bool ReplaceEarlierReconcile { get; set; }
    }

    /// <summary>A sheet row whose value per unit is not the value per unit the
    /// books recorded for that GD line when the GD was entered.</summary>
    public class StockReconcileGdValueDto
    {
        public int SourceRow { get; set; }
        public string? GdNumber { get; set; }
        public string? HsCode { get; set; }
        public string ItemNameOnSheet { get; set; } = "";
        public decimal SheetQuantity { get; set; }
        public decimal SheetValueExcludingTax { get; set; }
        public decimal SheetUnitValue { get; set; }
        public decimal RecordedUnitValue { get; set; }
        /// <summary>What the books would lose (negative) or gain if this row
        /// were reconciled as it stands: quantity x (sheet - recorded) per unit.</summary>
        public decimal ValueEffect { get; set; }
    }

    /// <summary>A reconcile already applied for the same month end.</summary>
    public class StockReconcileEarlierDto
    {
        public string? SourceFile { get; set; }
        public DateTime EnteredAt { get; set; }
        public int ItemCount { get; set; }
    }

    public class StockReconcileLineDto
    {
        public int SourceRow { get; set; }
        public string GdNumber { get; set; } = "";
        public DateTime? GdDate { get; set; }
        public DateTime? ClaimMonth { get; set; }
        public string? Description { get; set; }
        public string? HsCode { get; set; }
        public decimal SheetQuantity { get; set; }
        /// <summary>What the line will hold after Apply.</summary>
        public decimal Quantity { get; set; }
        public decimal ValueExcludingTax { get; set; }
        public decimal SalesTaxRate { get; set; }
        /// <summary>What the matching GD line holds in the books now, if any.</summary>
        public decimal? CurrentValueExcludingTax { get; set; }
    }

    public class StockReconcileItemDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string? HsCode { get; set; }
        public string? Unit { get; set; }
        public decimal OnHand { get; set; }
        public decimal CurrentValueExcludingTax { get; set; }
        public decimal SheetQuantity { get; set; }
        public decimal SheetValueExcludingTax { get; set; }
        /// <summary>The planner's suggestion: the sheet's quantity is a counted
        /// whole-unit figure that differs from on-hand.</summary>
        public bool ProposeSheetQuantity { get; set; }
        /// <summary>The decision this plan was built with.</summary>
        public bool UseSheetQuantity { get; set; }
        public decimal TargetQuantity { get; set; }
        public decimal TargetValueExcludingTax { get; set; }
        public List<StockReconcileLineDto> Lines { get; set; } = new();
        /// <summary>Why this item cannot be applied; null = fine.</summary>
        public string? Error { get; set; }
        public List<string> Notes { get; set; } = new();
    }

    public class StockReconcileRowIssueDto
    {
        public int SourceRow { get; set; }
        public string ItemNameOnSheet { get; set; } = "";
        public string? HsCode { get; set; }
        public string? GdNumber { get; set; }
        public decimal BalanceQuantity { get; set; }
        public decimal BalanceValueExcludingTax { get; set; }
        public string Reason { get; set; } = "";
        /// <summary>Items the operator may pick for this row.</summary>
        public List<StockReconcileCandidateDto> Candidates { get; set; } = new();
    }

    public class StockReconcileCandidateDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public decimal OnHand { get; set; }
    }

    public class StockReconcilePlanDto
    {
        public DateTime AsOf { get; set; }
        public List<StockReconcileItemDto> Items { get; set; } = new();
        /// <summary>Rows no item could be found for, or more than one fits.</summary>
        public List<StockReconcileRowIssueDto> Unmatched { get; set; } = new();
        /// <summary>Rows with value but no stock to hold it (left as they are).</summary>
        public List<StockReconcileRowIssueDto> NotApplied { get; set; } = new();
        /// <summary>Items holding stock that the sheet does not list -- untouched.</summary>
        public List<StockReconcileCandidateDto> NotInSheet { get; set; } = new();
        public decimal CurrentValueExcludingTax { get; set; }
        public decimal PlannedValueExcludingTax { get; set; }
        public decimal SheetValueExcludingTax { get; set; }
        public bool CanApply { get; set; }
        public bool Applied { get; set; }
        public List<string> Messages { get; set; } = new();
        /// <summary>Rows valued differently from the GD the books recorded.
        /// Apply is refused until they are corrected or accepted.</summary>
        public List<StockReconcileGdValueDto> GdValueDifferences { get; set; } = new();
        /// <summary>Earlier reconciles of the same month end. Apply is refused
        /// until the operator confirms this sheet replaces them.</summary>
        public List<StockReconcileEarlierDto> EarlierReconciles { get; set; } = new();
        /// <summary>When the company was last reconciled to a stock sheet (any
        /// month), and the hand adjustments entered since. Shown so the
        /// operator sees what this sheet is about to overwrite.</summary>
        public DateTime? LastReconciledAt { get; set; }
        public List<StockReconcileAdjustmentDto> AdjustmentsSinceLastReconcile { get; set; } = new();
    }

    public class StockReconcileAdjustmentDto
    {
        public int MovementId { get; set; }
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public DateTime MovementDate { get; set; }
        public DateTime EnteredAt { get; set; }
        /// <summary>Signed: + in, - out.</summary>
        public decimal Quantity { get; set; }
        public decimal ValueChangeExcludingTax { get; set; }
        public string? Notes { get; set; }
        public bool OnThisSheet { get; set; }
    }

    /// <summary>One GD line an item holds now (a FIFO pool), for the split tool.</summary>
    public class StockSplitLineDto
    {
        public string PoolKey { get; set; } = "";
        public string? GdNumber { get; set; }
        public DateTime? GdDate { get; set; }
        public DateTime? ClaimMonth { get; set; }
        public string? Description { get; set; }
        public string? HsCode { get; set; }
        public decimal Quantity { get; set; }
        public decimal ValueExcludingTax { get; set; }
        public decimal ActualValueExcludingTax { get; set; }
        public decimal SalesTaxRate { get; set; }
        /// <summary>Which product the line is (ProductNameMatch.Group): lines
        /// of one product share it; -1 when the line names none.</summary>
        public int ProductGroup { get; set; } = -1;
    }

    /// <summary>An item whose stock is held on GD lines of more than one
    /// product -- the split tool's to-do list.</summary>
    public class StockSplitCandidateDto
    {
        public int ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public List<string> Products { get; set; } = new();
        public decimal Quantity { get; set; }
        public decimal ValueExcludingTax { get; set; }
    }

    /// <summary>Move the chosen GD lines of one item to another item -- an
    /// existing one, or a new one named here.</summary>
    public class StockSplitRequestDto
    {
        public int SourceItemTypeId { get; set; }
        public List<string> PoolKeys { get; set; } = new();
        public int? TargetItemTypeId { get; set; }
        public string? NewItemName { get; set; }
        public string? NewItemUnit { get; set; }
    }

    public class StockSplitResultDto
    {
        public int SourceItemTypeId { get; set; }
        public int TargetItemTypeId { get; set; }
        public string TargetItemTypeName { get; set; } = "";
        public int LinesMoved { get; set; }
        public decimal QuantityMoved { get; set; }
        public decimal ValueMoved { get; set; }
    }
}
