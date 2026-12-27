namespace MyApp.Api.Helpers
{
    /// <summary>
    /// Further tax (Sales Tax Act s.3(1A)) on a sales document: the ONE place the
    /// document-level amount and the grand total are worked out.
    ///
    /// Unlike withholding tax, which is DEDUCTED from what the buyer pays, further
    /// tax IS part of the supply's tax. It is charged on the net value, like sales
    /// tax, belongs on the sales-tax invoice, and ADDS to the grand total:
    ///
    ///   GrandTotal = Subtotal + GSTAmount + FurtherTaxAmount
    ///
    /// The rate is what the operator entered, 0 included. FBR is sent the
    /// document's amount and nothing else (see <see cref="Allocate"/>).
    /// </summary>
    public static class FurtherTaxCalculator
    {
        /// <summary>
        /// Bills filed before this moment carried a further tax the bill never
        /// showed: a forced 4% for unregistered buyers. It exists only to describe
        /// those filings truthfully in the preview; nothing new is filed by it.
        /// </summary>
        public static readonly DateTime DocumentRateFiledFrom = new(2026, 12, 27, 15, 58, 0, DateTimeKind.Utc);

        /// <summary>The rate to store: null when there is none. Refuses a rate that is not a percentage.</summary>
        public static decimal? Normalize(decimal? rate)
        {
            if (rate is < 0m or > 100m)
                throw new InvalidOperationException("Further tax must be between 0 and 100 percent.");
            return rate is > 0m ? rate : null;
        }

        /// <summary>The amount for a stored rate, or 0 when there is none.</summary>
        public static decimal Resolve(decimal? rate, decimal subtotal)
        {
            if (rate is null or <= 0m || subtotal <= 0m) return 0m;
            return Math.Round(subtotal * rate.Value / 100m, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>What a sales document comes to once further tax is on it.</summary>
        public static decimal GrandTotal(decimal subtotal, decimal gstAmount, decimal furtherTaxAmount)
            => subtotal + gstAmount + furtherTaxAmount;

        /// <summary>
        /// The rate a new bill starts on when nobody has said: 4% for a buyer
        /// recorded as unregistered at a company that files with FBR, else none.
        /// Only a starting point: a stated rate, zero included, is never replaced.
        /// The bill forms mirror this in <c>utils/furtherTax.js</c>.
        /// </summary>
        public static decimal? DefaultRate(string? buyerRegistrationType, bool fbrEnabled)
            => fbrEnabled && buyerRegistrationType?.Trim().ToLowerInvariant() is "unregistered" or "cnic" ? 4m : null;

        /// <summary>Spreads the saved tax over the filed rows without losing a paisa
        /// when rows are grouped or their values have been adjusted.</summary>
        public static decimal[] Allocate(decimal amount, IReadOnlyList<decimal> values)
        {
            var result = new decimal[values.Count];
            if (amount == 0m) return result;
            var remainingBase = values.Sum(v => Math.Max(0m, v));
            if (amount < 0m || remainingBase <= 0m)
                throw new InvalidOperationException("Further tax requires a positive value of supply.");
            var remaining = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
            for (var i = 0; i < values.Count; i++)
            {
                var value = Math.Max(0m, values[i]);
                if (value == 0m) continue;
                result[i] = Math.Min(remaining, Math.Round(remaining * value / remainingBase, 2, MidpointRounding.AwayFromZero));
                remaining -= result[i];
                remainingBase -= value;
            }
            return result;
        }
    }
}
