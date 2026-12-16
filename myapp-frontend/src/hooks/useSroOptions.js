import { useEffect, useState } from "react";
import { getScenarioSro } from "../api/invoiceApi";

const NONE = [];

/**
 * FBR's SRO schedules and serials for a scenario at the invoice's rate. Empty
 * while asking, when the scenario needs no SRO, and when FBR cannot be reached:
 * the fields stay typeable either way.
 */
export default function useSroOptions(companyId, scenario, rate, date) {
  const [options, setOptions] = useState(NONE);
  const code = scenario?.requiresSroReference ? scenario.code : "";
  const value = Number(rate);

  useEffect(() => {
    setOptions(NONE);
    if (!companyId || !code || !Number.isFinite(value)) return undefined;
    let alive = true;
    // The rate can be typed, so wait for it to settle.
    const timer = setTimeout(() => {
      getScenarioSro(companyId, code, value, date || undefined)
        .then(({ data }) => alive && setOptions(data?.length ? data : NONE))
        .catch(() => {});
    }, 400);
    return () => {
      alive = false;
      clearTimeout(timer);
    };
  }, [companyId, code, value, date]);

  return options;
}
