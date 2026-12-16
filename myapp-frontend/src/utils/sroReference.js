/**
 * The SRO reference (schedule + item serial) an invoice line files under.
 *
 * A serial belongs to the goods and the rate they are taxed at. The scenario's
 * default serial is FBR's for the scenario's OWN rate, so at any other rate
 * (solar panels, 10% under SN005) it names other goods and FBR refuses the
 * invoice with [0078]. There the serial comes from FBR's list for the rate, or
 * is left for the operator to enter.
 *
 * `options` is the server's answer: [{ scheduleNo, serials }], empty when FBR
 * could not be asked. Pure: node scripts/test_sro_reference.mjs.
 */
const same = (a, b) => (a || "").trim().toLowerCase() === (b || "").trim().toLowerCase();

/** What to fill into a line that has no reference yet. */
export function sroDefaults(scenario, rate, options = []) {
  if (!scenario) return { schedule: "", serial: "" };
  const fallback = scenario.defaultSroScheduleNo || "";
  if (Number(rate) === Number(scenario.defaultRate)) {
    return { schedule: fallback, serial: scenario.defaultSroItemSerialNo || "" };
  }
  const listed =
    options.find((o) => same(o.scheduleNo, fallback)) || (options.length === 1 ? options[0] : null);
  return {
    schedule: listed?.scheduleNo || fallback,
    // Only when FBR leaves no choice; several serials are the operator's call.
    serial: listed?.serials?.length === 1 ? listed.serials[0] : "",
  };
}

/** FBR's serials for a line's schedule; every serial when it has none yet. */
export function serialsFor(options = [], schedule) {
  const picked = options.filter((o) => !schedule?.trim() || same(o.scheduleNo, schedule));
  return [...new Set(picked.flatMap((o) => o.serials || []))];
}

/** What is wrong with a line's reference, in words, or "". */
export function sroProblem({ schedule, serial, scenario, rate, options = [] }) {
  if (!schedule?.trim()) return "Enter the SRO schedule.";
  if (!serial?.trim()) return "Enter the SRO item serial number for these goods.";
  const serials = serialsFor(options, schedule);
  if (serials.length > 0 && !serials.some((s) => same(s, serial))) {
    return `FBR does not list serial ${serial.trim()} for ${rate}% goods.`;
  }
  if (
    options.length === 0 &&
    scenario &&
    Number(rate) !== Number(scenario.defaultRate) &&
    same(serial, scenario.defaultSroItemSerialNo)
  ) {
    return `Serial ${serial.trim()} is for ${scenario.defaultRate}% goods. Check the serial for ${rate}%.`;
  }
  return "";
}
