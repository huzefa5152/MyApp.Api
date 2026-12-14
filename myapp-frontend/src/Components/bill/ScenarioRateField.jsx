import { useEffect, useState } from "react";
import { getScenarioRates } from "../../api/invoiceApi";

/**
 * The GST rate of a bill under a reduced-rate scenario (SN005 / SN028).
 *
 * FBR publishes many rates for "Goods at Reduced Rate" (solar panels are 10%,
 * not the scenario's headline 5%), and files only a rate it publishes, so the
 * operator picks from FBR's own list for the invoice date. When FBR cannot be
 * asked (no token, no province, offline) the rate is typed instead, and filing
 * sends it as typed. Every other scenario keeps its locked rate.
 */
export default function ScenarioRateField({
  companyId,
  scenario,
  date,
  value,
  onChange,
  inputStyle,
  labelStyle,
  tagStyle,
}) {
  const [rates, setRates] = useState(null); // null = still asking
  const code = scenario?.code;

  useEffect(() => {
    let alive = true;
    setRates(null);
    if (!companyId || !code) return undefined;
    getScenarioRates(companyId, code, date || undefined)
      .then((res) => alive && setRates(res.data || []))
      .catch(() => alive && setRates([]));
    return () => {
      alive = false;
    };
  }, [companyId, code, date]);

  const current = Number(value);
  const listed = (rates || []).some((r) => Number(r.value) === current);

  return (
    <>
      <label style={{ ...labelStyle, whiteSpace: "nowrap" }}>
        GST Rate (%){" "}
        <span style={tagStyle} title={`${code}: pick the rate FBR publishes for these goods`}>
          FBR rate
        </span>
      </label>
      {rates && rates.length > 0 ? (
        <select
          style={inputStyle}
          value={String(current)}
          onChange={(e) => onChange(Number(e.target.value))}
          title="Rates FBR publishes for reduced-rate goods on this invoice date"
        >
          {!listed && <option value={String(current)}>{current}% (scenario default)</option>}
          {rates.map((r) => (
            <option key={r.value} value={String(Number(r.value))}>
              {r.description}
            </option>
          ))}
        </select>
      ) : (
        <input
          type="number"
          style={inputStyle}
          value={value}
          min={0}
          max={100}
          step={0.5}
          onChange={(e) => onChange(e.target.value)}
          placeholder={rates === null ? "Asking FBR..." : undefined}
          title={
            rates === null
              ? "Asking FBR for its reduced rates"
              : "FBR's rate list could not be read. Type the rate FBR publishes for these goods."
          }
        />
      )}
    </>
  );
}
