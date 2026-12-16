// The SRO serial an invoice line is given, per rate (offline).
//   node scripts/test_sro_reference.mjs
import { sroDefaults, serialsFor, sroProblem } from "../myapp-frontend/src/utils/sroReference.js";

let passed = 0;
let failed = 0;
const check = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  ok ? passed++ : failed++;
  console.log(`  [${ok ? "PASS" : "FAIL"}] ${name}${ok ? "" : `  got ${JSON.stringify(got)}`}`);
};

const T1 = "EIGHTH SCHEDULE Table 1";
const SN005 = { defaultRate: 5, defaultSroScheduleNo: T1, defaultSroItemSerialNo: "19" };
const one = [{ scheduleNo: "EIGHTH SCHEDULE TABLE 1", serials: ["90"] }];
const many = [
  { scheduleNo: T1, serials: ["88", "90"] },
  { scheduleNo: "Table 2", serials: ["3"] },
];

check("5%: the scenario's own serial", sroDefaults(SN005, 5), { schedule: T1, serial: "19" });
check("10%, FBR not asked: no serial", sroDefaults(SN005, 10), { schedule: T1, serial: "" });
check("10%, one serial: FBR's", sroDefaults(SN005, "10", one).serial, "90");
check("10%, several: the operator's call", sroDefaults(SN005, 10, many).serial, "");
check("no scenario: nothing", sroDefaults(null, 10), { schedule: "", serial: "" });
check("serials follow the schedule", serialsFor(many, "table 2"), ["3"]);
check("no schedule: every serial", serialsFor(many, ""), ["88", "90", "3"]);

const at = (serial, rate, options) =>
  sroProblem({ schedule: T1, serial, scenario: SN005, rate, options });
check("blank serial is named", at("", 10).includes("serial"), true);
check("19 at 10% is questioned offline", at("19", 10).includes("5%"), true);
check("19 at 10% is not in FBR's list", at("19", 10, many).includes("does not list"), true);
check("90 at 10% is fine", at("90", 10, many), "");
check("19 at 5% is fine", at("19", 5), "");

console.log(`\n${passed}/${passed + failed} checks passed`);
process.exit(failed ? 1 : 0);
