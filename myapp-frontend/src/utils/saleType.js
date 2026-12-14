/**
 * What an item type with no sale type files as.
 *
 * Mirrors Helpers/FbrSaleTypeDefaults.cs (2026-09-10): the HS tariff import
 * creates item types with no sale type, and every real item on a live
 * tenant's bills carried none -- so the scenario filter in the bill forms hid
 * the bill's OWN item from its picker (blank dropdown on edit) while the
 * server refused the filing. An empty sale type means the standard-rate
 * supply unless the company's FBR settings say otherwise.
 */
export const DEFAULT_SALE_TYPE = "Goods at Standard Rate (default)";

/**
 * True when a catalog row belongs in a picker locked to `scenarioSaleType`.
 *
 * A row with no sale type, or with the standard-rate default, fits EVERY
 * scenario: when the bill names a scenario, filing gives each line the
 * scenario's sale type (FbrService, 2026-09-24), so the catalog's value never
 * reaches FBR. The imports save no sale type and the Item Type form starts on
 * the standard-rate default, so filtering on either left SN005 / SN006 /
 * SN007 / SN024 pickers empty. Only a row with another special sale type of
 * its own (Exempt Goods under SN024, say) is kept out.
 */
export function matchesScenarioSaleType(itemType, scenarioSaleType) {
  const target = (scenarioSaleType || "").trim().toLowerCase();
  const own = (itemType?.saleType || "").trim().toLowerCase();
  if (!target || !own || own === DEFAULT_SALE_TYPE.toLowerCase()) return true;
  return own === target;
}

/**
 * True when a company that keeps no stock may pick this item on a bill under
 * `scenario`. Such a company has no GD records, so an item's rate is its own
 * sale type (server: Helpers/ImportedTaxRate.RateOfSaleType): SRO 297(I)/2023
 * is 25%, the standard rate 18%. Under either full-rate scenario both kinds
 * stay in the picker, and the bill's scenario follows the item picked
 * (hooks/useScenarioFollowsGoods); the server keeps one rate per bill.
 */
export function fitsNoStockFullRateBill(itemType, scenario) {
  const rate = Number(scenario?.defaultRate);
  if (rate !== 18 && rate !== 25) return false;
  const own = (itemType?.saleType || "").trim().toLowerCase();
  return (
    !own ||
    own.startsWith("goods at standard rate") ||
    (own.includes("297") && own.includes("2023"))
  );
}

/**
 * True for a scenario whose sale type is "Goods at Reduced Rate" (SN005,
 * SN028). FBR publishes many rates for it -- solar panels at 10%, say -- so
 * the bill's GST rate is chosen from FBR's list (Components/bill/
 * ScenarioRateField) rather than locked to the scenario's headline 5%.
 */
export function isReducedRateScenario(scenario) {
  return (scenario?.saleType || "").trim().toLowerCase().includes("reduced rate");
}
