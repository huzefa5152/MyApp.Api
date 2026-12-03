// The print engine's `or` helper must check EVERY condition it is given.
// It used to take (a, b) only, so a rule naming two customers by NTN and by
// name never matched the second customer. All names and numbers are made up.
// Run: node scripts/test-template-or-helper.mjs
import assert from "node:assert/strict";
import { build } from "esbuild";
import { fileURLToPath } from "node:url";

const bundled = await build({
  stdin: {
    contents: "export { mergeTemplate } from './src/utils/templateEngine.js';",
    resolveDir: fileURLToPath(new URL("../", import.meta.url)),
  },
  bundle: true,
  write: false,
  platform: "node",
  format: "esm",
});
const { mergeTemplate } = await import(
  `data:text/javascript;base64,${Buffer.from(bundled.outputFiles[0].text).toString("base64")}`
);

const rule =
  '{{#each items}}{{#if (or (eq @root.clientNTN "1000001-1") (eq @root.clientName "Alpha Textiles") ' +
  '(eq @root.clientNTN "2000002-2") (eq @root.clientName "Beta Mills"))}}' +
  "{{#if this.hsCode}}HS:{{this.hsCode}}{{/if}}{{/if}}{{/each}}";
const render = (data) => mergeTemplate(rule, { items: [{ hsCode: "3917.1000" }], ...data });

let pass = 0;
const check = (label, fn) => {
  fn();
  pass++;
  console.log(`  PASS ${label}`);
};

check("first condition matches", () =>
  assert.match(render({ clientNTN: "1000001-1" }), /HS:3917\.1000/),
);
check("third condition matches (the second customer's NTN)", () =>
  assert.match(render({ clientNTN: "2000002-2" }), /HS:3917\.1000/),
);
check("fourth condition matches (the second customer's name)", () =>
  assert.match(render({ clientName: "Beta Mills" }), /HS:3917\.1000/),
);
check("no condition matches: nothing prints", () =>
  assert.doesNotMatch(render({ clientNTN: "9999999-9", clientName: "Other" }), /HS:/),
);
check("two conditions still work as before", () => {
  const two = "{{#if (or a b)}}yes{{else}}no{{/if}}";
  assert.match(mergeTemplate(two, { a: false, b: true }), /yes/);
  assert.match(mergeTemplate(two, { a: false, b: false }), /no/);
});

console.log(`\n${pass}/5 checks passed`);
