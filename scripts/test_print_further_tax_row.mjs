// A document that carries further tax must print it: the grand total includes it,
// and templates saved before the tax existed here have no line for it. The line is
// added while printing (utils/furtherTaxBlock.js), never written to the template.
//
//   node scripts/test_print_further_tax_row.mjs [templates.json]
//   (templates.json: optional [{Id, TemplateType, HtmlContent}] of saved templates)
import { readFileSync } from "node:fs";

const here = new URL("../myapp-frontend/src/utils/", import.meta.url).href;
const load = (f) => import(new URL(f, here).href);
const { mergeTemplate } = await load("templateEngine.js");
const { injectFurtherTaxRow } = await load("furtherTaxBlock.js");
const defaults = await load("defaultTemplates.js");
const starters = async (f) => Object.values(await load(`starters/${f}.js`)).find(Array.isArray);

const base = {
  companyBrandName: "SAMPLE COMPANY",
  invoiceNumber: 501,
  noteNumber: 7,
  date: "2026-12-27T00:00:00Z",
  challanNumbers: [1001],
  challanDates: ["2026-12-27T00:00:00Z"],
  clientName: "Sample",
  buyerName: "Sample",
  subtotal: 150000,
  gstRate: 18,
  gstAmount: 27000,
  amountInWords: "Words",
  items: [
    {
      sNo: 1,
      quantity: 10,
      description: "Item",
      itemTypeName: "Item",
      unitPrice: 15000,
      lineTotal: 150000,
      valueExclTax: 150000,
      gstRate: 18,
      gstAmount: 27000,
      totalInclTax: 177000,
      hsCode: "8481.8090",
      uom: "Pcs",
    },
  ],
};
const without = {
  ...base,
  grandTotal: 177000,
  commercialTotal: 177000,
  totalBeforeFreight: 177000,
  furtherTaxRate: null,
  furtherTaxAmount: 0,
};
const withTax = {
  ...without,
  grandTotal: 183000,
  commercialTotal: 183000,
  totalBeforeFreight: 183000,
  furtherTaxRate: 4,
  furtherTaxAmount: 6000,
};

const templates = [
  { label: "default Bill", html: defaults.defaultBillTemplate },
  { label: "default TaxInvoice", html: defaults.defaultTaxInvoiceTemplate },
];
for (const f of ["bill", "taxInvoice", "creditNote", "debitNote"])
  for (const s of await starters(f))
    templates.push({ label: `${f} starter ${s.id}`, html: s.html });
if (process.argv[2])
  for (const t of JSON.parse(readFileSync(process.argv[2], "utf8").replace(/^\uFEFF/, "")))
    templates.push({ label: `saved ${t.TemplateType} ${t.Id}`, html: t.HtmlContent });

let passed = 0,
  failed = 0;
const check = (name, ok, detail = "") => {
  if (ok) passed++;
  else {
    failed++;
    console.log(`FAIL ${name}${detail ? " -- " + detail : ""}`);
  }
};
const text = (h) =>
  h
    .replace(/<style[\s\S]*?<\/style>/gi, " ")
    .replace(/<[^>]+>/g, " ")
    .replace(/\s+/g, " ");
const cells = (row) =>
  (row.match(/<td\b[^>]*>/gi) || []).reduce(
    (n, td) => n + Number(td.match(/colspan\s*=\s*"?(\d+)/i)?.[1] || 1),
    0,
  );

for (const t of templates) {
  const on = mergeTemplate(t.html, withTax);
  const row =
    (on.match(/<tr\b[^>]*>(?:(?!<\/tr>)[\s\S])*?Further Tax[\s\S]*?<\/tr>/i) || [])[0] || "";
  check(
    `${t.label}: prints the further tax with its rate`,
    /Further Tax \(4%\)/.test(text(on)) && /6,000/.test(text(row)),
    text(row),
  );
  check(`${t.label}: prints it once`, (text(on).match(/Further Tax/gi) || []).length === 1);
  check(`${t.label}: the grand total still prints`, /183,000/.test(text(on)));
  // The new row must span what its neighbour spans, or the table goes ragged.
  const all = on.match(/<tr\b[^>]*>[\s\S]*?<\/tr>/gi) || [];
  const at = all.indexOf(row);
  check(
    `${t.label}: lines up with the next row`,
    at >= 0 && cells(all[at + 1] || "") === cells(row),
    `${cells(row)} vs ${cells(all[at + 1] || "")}`,
  );
  check(
    `${t.label}: nothing is added when there is no further tax`,
    !/Further Tax/i.test(text(mergeTemplate(t.html, without))),
  );
  check(
    `${t.label}: a template that prints it already is left alone`,
    injectFurtherTaxRow(injectFurtherTaxRow(t.html)) === injectFurtherTaxRow(t.html),
  );
}
console.log(`${passed} passed, ${failed} failed (${templates.length} templates)`);
process.exit(failed ? 1 : 0);
