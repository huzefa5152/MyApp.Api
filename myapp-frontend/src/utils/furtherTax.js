// Further tax (s.3(1A)) on the bill screens. The server owns the arithmetic
// (Helpers/FurtherTaxCalculator); this shows the same figures while typing.

/** A buyer the record SAYS is unregistered. An unset type says nothing. */
export function isUnregisteredBuyer(registrationType) {
  return ["unregistered", "cnic"].includes(
    String(registrationType || "")
      .trim()
      .toLowerCase(),
  );
}

/**
 * What the box starts on, as text: 4 for an unregistered buyer under the
 * standard-rate scenario of a company that files with FBR, otherwise empty.
 * Only a starting point: the operator may change it, to 0 included.
 */
export function defaultFurtherTaxRate({ fbrEnabled, scenarioCode, registrationType }) {
  return fbrEnabled && scenarioCode === "SN002" && isUnregisteredBuyer(registrationType) ? "4" : "";
}

/** The tax on the net subtotal, to the paisa. */
export function furtherTaxOn(subtotal, rate) {
  return Math.round(((subtotal * (parseFloat(rate) || 0)) / 100) * 100) / 100;
}
